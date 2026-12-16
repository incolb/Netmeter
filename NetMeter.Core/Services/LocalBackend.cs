using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>
/// Lokal (in-process) trafik dvigateli: xizmat ichida (LocalSystem) yoki xizmat o'chiq bo'lganda UI da ishlaydi.
/// </summary>
public sealed class LocalBackend : ITrafficBackend
{
    private readonly NetMeterDb _db;
    private readonly UsageStore _usage;
    private readonly AppUsageStore _appUsage;
    private readonly MinuteHistory _minutes;
    private readonly NetworkSampler _sampler;
    private readonly EtwNetworkMonitor _etw;
    private readonly PacketShaper _shaper;
    private readonly WinDivertEngine _winDivert;
    private readonly LimitEngine _limits;
    private readonly DownloadThrottler _throttler;
    private readonly UptimeMonitor _uptime;
    private readonly AlertEngine _alerts;

    private AppSettings _settings;
    private CancellationTokenSource? _cts;
    private double _lastDownBps, _lastUpBps;
    private int _ticks;

    public bool IsRemote => false;
    public UsageStore Usage => _usage;
    public AppUsageStore AppUsage => _appUsage;
    public MinuteHistory Minutes => _minutes;
    public EtwNetworkMonitor Etw => _etw;
    public LimitEngine Limits => _limits;
    public PacketShaper Shaper => _shaper;
    public WinDivertEngine WinDivert => _winDivert;
    public UptimeMonitor Uptime => _uptime;
    public AlertEngine Alerts => _alerts;

    public LocalBackend(bool startLoops = true, NetMeterDb? db = null, AppSettings? settings = null)
    {
        _db = db ?? NetMeterDb.Default;
        _settings = settings ?? AppSettings.Load();

        _usage = new UsageStore(_db);
        _usage.Load();

        _appUsage = new AppUsageStore(_db);
        _appUsage.Load();

        _minutes = new MinuteHistory(_db);
        _minutes.Load(DateTime.UtcNow);

        _sampler = new NetworkSampler
        {
            Mode = _settings.AdapterMode,
            SelectedAdapterId = _settings.AdapterId
        };

        _etw = new EtwNetworkMonitor { CountLanTraffic = _settings.CountLanTraffic };
        _shaper = new PacketShaper(_db)
        {
            KillSwitch = _settings.KillSwitch,
            AskToConnect = _settings.AskToConnect
        };
        _shaper.Load();

        _winDivert = new WinDivertEngine(_shaper, _etw.Dns);
        _limits = new LimitEngine(new WindowsFirewall(), (app, from, to) => _appUsage.AppTotal(app, from, to), db: _db);
        _limits.Load();
        _limits.ResetApplied();

        _throttler = new DownloadThrottler(new WindowsProcessController(), app => _etw.Aggregator.TotalDown(app));
        _uptime = new UptimeMonitor(_db, () => _settings.UptimeTarget);
        _alerts = new AlertEngine(_db);

        _uptime.StatusChanged += (online, rec) =>
        {
            if (!_settings.AlertOutage) return;
            if (!online) _alerts.Raise("Outage", "Internet connection lost", $"Target {_settings.UptimeTarget} unreachable");
            else if (rec != null) _alerts.Raise("Restored", "Internet connection restored", $"Outage duration: {rec.DurationSec:0}s");
        };

        if (startLoops) Start();
    }

    public void Start()
    {
        if (_cts != null) return;
        _etw.Start();
        if (_settings.UseWinDivert) _winDivert.Start();
        _uptime.Start();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Task.Run(() => LoopAsync(ct), ct);
        Task.Run(() => ThrottleLoopAsync(ct), ct);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TickOnce(DateTime.Now);
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task ThrottleLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // WinDivert faol bo'lmasa DownloadThrottler zaxira sifatida ishlaydi
                if (!_winDivert.IsRunning)
                    _throttler.Step(DateTime.UtcNow);
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public void TickOnce(DateTime now)
    {
        var sample = _sampler.Take();
        _lastDownBps = sample.DownBps;
        _lastUpBps = sample.UpBps;

        _usage.AddAt(now, sample.DownBytes, sample.UpBytes);
        _minutes.Add(now.ToUniversalTime(), sample.DownBps, sample.UpBps);

        var drain = _etw.Aggregator.Drain();
        foreach (var a in drain.Apps)
        {
            if (a.Path != null) _appUsage.SetPath(a.App, a.Path);
            _appUsage.Add(now, a.App, null, a.Down, a.Up);
        }
        foreach (var s in drain.Sites)
            _appUsage.Add(now, s.App, s.Site, s.Down, s.Up);

        _ticks++;
        if (_ticks % 5 == 0)
        {
            _limits.Evaluate(now);
            _shaper.UpdateCaps(_limits.ShaperCaps(now));
            _throttler.SetCaps(_winDivert.IsRunning ? new Dictionary<string, double>() : _limits.DownloadCaps(now), DateTime.UtcNow);
        }

        if (_ticks % 10 == 0)
        {
            _usage.Save();
            _appUsage.Save();
            _minutes.Save();

            var (td, tu) = _usage.Range(now.Date, now.Date);
            var (bf, bt) = _settings.BillingPeriodRange(now);
            var (bd, bu) = _usage.Range(bf, bt);
            _alerts.Evaluate(_settings, td + tu, bd + bu, now);
        }
    }

    public BackendSnapshot GetSnapshot()
    {
        var now = DateTime.Now;
        var (td, tu) = _usage.Range(now.Date, now.Date);
        var (apps, _) = _appUsage.Range(now.Date, now.Date);
        var rules = _limits.Rules;
        var ruleMap = rules.ToDictionary(r => r.App, StringComparer.OrdinalIgnoreCase);

        var appRows = apps.Select(a =>
        {
            ruleMap.TryGetValue(a.Name, out var r);
            bool blocked = r != null && r.BlockedPeriodKey != null;
            return new AppRowDto(a.Name, _appUsage.GetPath(a.Name), 0, 0, a.Down, a.Up, "", blocked);
        }).ToList();

        return new BackendSnapshot(
            _lastDownBps, _lastUpBps, td, tu,
            _etw.IsRunning, _winDivert.IsRunning, EtwNetworkMonitor.IsElevated, _etw.Error ?? _winDivert.Error,
            _shaper.KillSwitch, _shaper.AskToConnect, _settings.ActiveProfile,
            _uptime.IsOnline, _uptime.TodayUptimePercent(now),
            appRows, rules, _shaper.Filters, _shaper.PendingApps, _alerts.Recent(30));
    }

    public List<ActiveConnection> GetConnections() => ActiveConnectionsService.GetActiveConnections();
    public bool CloseConnection(ActiveConnection conn) => ActiveConnectionsService.CloseTcpConnection(conn);

    public void UpsertRule(LimitRule rule)
    {
        var now = DateTime.Now;
        _limits.Upsert(rule, now);
        _shaper.UpdateCaps(_limits.ShaperCaps(now));
    }

    public void RemoveRule(string app)
    {
        _limits.Remove(app);
        _shaper.UpdateCaps(_limits.ShaperCaps(DateTime.Now));
    }

    public void ManualUnblock(string app) => _limits.ManualUnblock(app, DateTime.Now);

    public void ApplyProfile(LimiterProfile profile)
    {
        _settings.ActiveProfile = profile;
        var now = DateTime.Now;
        _limits.ApplyProfile(profile, now);
        _shaper.UpdateCaps(_limits.ShaperCaps(now));
    }

    public void SetKillSwitch(bool enabled)
    {
        _settings.KillSwitch = enabled;
        _shaper.KillSwitch = enabled;
    }

    public void SetAskToConnect(bool enabled)
    {
        _settings.AskToConnect = enabled;
        _shaper.AskToConnect = enabled;
    }

    public void ResolveAsk(string app, bool allow, bool remember = true) => _shaper.ResolveAsk(app, allow, remember);
    public void UpsertFilter(NetworkFilterRule rule) => _shaper.UpsertFilter(rule);
    public void RemoveFilter(string id) => _shaper.RemoveFilter(id);
    public void AcknowledgeAlerts() => _alerts.AcknowledgeAll();

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _sampler.Mode = settings.AdapterMode;
        _sampler.SelectedAdapterId = settings.AdapterId;
        _etw.CountLanTraffic = settings.CountLanTraffic;
        _shaper.KillSwitch = settings.KillSwitch;
        _shaper.AskToConnect = settings.AskToConnect;
        if (settings.UseWinDivert && !_winDivert.IsRunning) _winDivert.Start();
        else if (!settings.UseWinDivert && _winDivert.IsRunning) _winDivert.Stop();
    }

    public void ClearAllLimitsFromSystem() => _limits.ClearAllFromSystem();

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _usage.Save();
        _appUsage.Save();
        _minutes.Save();
        _winDivert.Dispose();
        _etw.Dispose();
        _uptime.Dispose();
    }
}
