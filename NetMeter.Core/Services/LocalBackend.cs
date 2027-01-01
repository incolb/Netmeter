using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>
/// Lokal (in-process) trafik dvigateli: xizmat ichida (LocalSystem) yoki xizmat o'chiq bo'lganda UI da ishlaydi.
/// Real-vaqt ilova tezliklari, smooth WinDivert 2.2 shaper va in-place live update ni boshqaradi.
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
    private readonly ScheduleEngine _schedules;
    private readonly DnsShieldEngine _shield;
    private readonly LanDnsServerService _lanDns;
    private readonly LanRadarService _lanRadar;
    private readonly GeoFirewallService _geoFirewall;
    private readonly AnomalyDetectorService _anomalies;
    private readonly AutomationEngine _automation;
    private readonly LocalWebHubService _webHub;
    private readonly DownloadHistoryStore _downloadHistory;
    private readonly IdleUsageStore _idleUsage;
    private readonly AppQuotaStore _appQuotas;
    private readonly AppGroupStore _appGroups;
    private readonly DomainThrottleStore _domainThrottles;
    private readonly WifiSignalHistory _wifiHistory;
    private readonly LanFleetDiscoveryService _lanFleet;
    private readonly ArpGuardService _arpGuard = new();
    private ArpGuardStatus? _lastArpStatus;
    private readonly ConcurrentQueue<LivePacketEventDto> _recentPackets = new();
    private bool _paranoiaMode;
    private bool _antiBufferbloatActive;
    private string _lastKnownWifiSsid = "";
    private int _zeroSpeedSec;
    private DateTime _lastSpeedAlarmUtc = DateTime.MinValue;

    private sealed class LiveEntityState
    {
        public double DownBps;
        public double UpBps;
        public double PeakBps;
        public long SessionDown;
        public long SessionUp;
        public string? Related;
        public List<string> Children = new();
        public DateTime LastActiveUtc;
    }

    private readonly ConcurrentDictionary<string, (double DownBps, double UpBps)> _liveRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LiveEntityState> _liveAppStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LiveEntityState> _livePlatformStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LiveEntityState> _liveSiteStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long MinuteId, long Bytes)> _minuteAppBytes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _spikeCooldown = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownLanMacs = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _lastVpnConnected;
    private readonly HashSet<string> _lastBlockedApps = new(StringComparer.OrdinalIgnoreCase);
    private bool _vpnEverObserved;
    private DateTime _lastLoopErrLogUtc = DateTime.MinValue;
    private LimiterProfile? _lastScheduledProfile;

    private AppSettings _settings;
    private CancellationTokenSource? _cts;
    private double _lastDownBps, _lastUpBps;
    private int _ticks;
    private readonly bool _fromService;

    private readonly object _updateLock = new();
    private UpdateStatusDto _updateStatus = new("Idle", UpdateChecker.CurrentVersion);
    private UpdateInfo? _latestUpdateInfo;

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
    public DnsShieldEngine Shield => _shield;
    public LanDnsServerService LanDns => _lanDns;

    public LocalBackend(bool startLoops = true, NetMeterDb? db = null, AppSettings? settings = null, bool fromService = false)
    {
        _db = db ?? NetMeterDb.Default;
        _settings = settings ?? AppSettings.Load();
        _fromService = fromService;

        _usage = new UsageStore(_db);
        _usage.Load();

        _appUsage = new AppUsageStore(_db);
        _appUsage.Load();
        try
        {
            var histApps = _appUsage.Range(DateTime.Today.AddDays(-30), DateTime.Today).Apps;
            foreach (var a in histApps) _knownApps.Add(a.Name);
        }
        catch { }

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

        _shield = new DnsShieldEngine(_db);
        _shield.Load();
        _lanDns = new LanDnsServerService(_shield);
        _lanDns.ConfigureUpstream(_settings.LanDnsUpstreamMode, _settings.LanDnsDohUrl);
        if (startLoops && _shield.GetSnapshot().Config.LanDnsServerEnabled)
            _lanDns.Start();

        _wifiHistory = new WifiSignalHistory(_db);
        _wifiHistory.Load();
        _lanFleet = new LanFleetDiscoveryService(BuildSelfFleetSummary);
        if (startLoops && _settings.LanFleetAutoDiscovery)
            _lanFleet.Start();

        _lanRadar = new LanRadarService(_db);
        _lanRadar.Load();
        foreach (var d in _lanRadar.GetLastDevices())
            if (!string.IsNullOrWhiteSpace(d.Mac)) _knownLanMacs.Add(d.Mac);

        _geoFirewall = new GeoFirewallService(_db);
        _geoFirewall.Load();
        _geoFirewall.ConfigureWhitelist(_settings.GeoWhitelistMode, _settings.GeoAllowedCountries);

        _anomalies = new AnomalyDetectorService();
        _automation = new AutomationEngine(_db);
        _automation.Load();
        _downloadHistory = new DownloadHistoryStore(_db);
        _idleUsage = new IdleUsageStore(_db);
        _appQuotas = new AppQuotaStore(_db);
        _appQuotas.Load();
        _appGroups = new AppGroupStore(_db);
        _domainThrottles = new DomainThrottleStore(_db);
        _paranoiaMode = _settings.ParanoiaMode;

        _winDivert = new WinDivertEngine(_shaper, _etw.Dns, _shield, _geoFirewall);
        _limits = new LimitEngine(new WindowsFirewall(), (app, from, to) => _appUsage.AppTotal(app, from, to), db: _db);
        _limits.Load();
        _limits.ResetApplied();

        _webHub = new LocalWebHubService(
            GetSnapshot,
            SetKillSwitch,
            ApplyProfile,
            lvl =>
            {
                var cfg = _shield.GetSnapshot().Config.Clone();
                cfg.ApplyLevel(lvl);
                _shield.UpdateConfig(cfg);
            },
            (app, block) =>
            {
                var cur = _limits.Rules.FirstOrDefault(r => r.App.Equals(app, StringComparison.OrdinalIgnoreCase)) ?? new LimitRule { App = app };
                cur.ManualBlock = block;
                cur.Enabled = true;
                UpsertRule(cur);
            },
            (app, bps) =>
            {
                var cur = _limits.Rules.FirstOrDefault(r => r.App.Equals(app, StringComparison.OrdinalIgnoreCase)) ?? new LimitRule { App = app };
                cur.DownloadCapBps = Math.Max(0, bps);
                cur.Enabled = true;
                UpsertRule(cur);
            });

        _throttler = new DownloadThrottler(new WindowsProcessController(), app => _etw.Aggregator.TotalDown(app));
        _uptime = new UptimeMonitor(_db, () => _settings.UptimeTarget);
        _alerts = new AlertEngine(_db);
        _schedules = new ScheduleEngine(_db);
        _schedules.Load();

        _uptime.StatusChanged += (online, rec) =>
        {
            if (!online && _settings.AutoReconnectEnabled && !string.IsNullOrWhiteSpace(_lastKnownWifiSsid))
                _ = Task.Run(() => AutoReconnectService.TryReconnectWifi(_lastKnownWifiSsid));

            if (!_settings.AlertOutage) return;
            if (!online)
            {
                _alerts.Raise("Outage", "Internet connection lost", $"Target {_settings.UptimeTarget} unreachable");
                _ = WebhookNotifierService.SendAsync(_settings, "Internet uzildi", $"Manzil: {_settings.UptimeTarget}");
            }
            else if (rec != null)
            {
                _alerts.Raise("Restored", "Internet connection restored", $"Outage duration: {rec.DurationSec:0}s");
                _ = WebhookNotifierService.SendAsync(_settings, "Internet tiklandi", $"Uzilish davomiyligi: {rec.DurationSec:0}s");
            }
        };

        if (startLoops) Start();
    }

    private int _recoveryTicks;
    private int _winDivertRetryAttempts;

    private void TrySelfHealDrivers()
    {
        if (!EtwNetworkMonitor.IsElevated) return;
        if (!_etw.IsRunning)
        {
            try { _etw.Start(); } catch { }
        }
        if (_settings.UseWinDivert && !_winDivert.IsRunning && _winDivertRetryAttempts < 6)
        {
            _winDivertRetryAttempts++;
            try
            {
                if (_winDivert.Start())
                {
                    _winDivertRetryAttempts = 0;
                    SyncShaperNow(DateTime.Now);
                }
            }
            catch { }
        }
    }

    public void Start()
    {
        if (_cts != null) return;
        _etw.Start();
        if (_settings.UseWinDivert)
        {
            _winDivert.Start();
            _limits.SkipQosCaps = _winDivert.IsRunning;
        }
        SyncShaperNow(DateTime.Now);
        _uptime.Start();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Task.Run(() => LoopAsync(ct), ct);
        Task.Run(() => ThrottleLoopAsync(ct), ct);

        // Davriy fon xizmatlari: onlayn filtrlarni avtomatik yuklash/yangilash, log rotatsiyasi va eski bazani tozalash
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000, ct).ConfigureAwait(false);
                _shield.PruneOldStats(90);
                _wifiHistory.PruneOlderThan(30);
                MaintenanceService.RotateErrorLogIfNeeded();
                try { MonthlyReportArchiver.EnsurePreviousMonthArchived(_usage, _appUsage, _settings, _db); } catch { }
                while (!ct.IsCancellationRequested)
                {
                    if (_shield.IsEnabled && _shield.NeedsAutoUpdate)
                        await _shield.UpdateOnlineListsAsync(ct).ConfigureAwait(false);
                    _wifiHistory.PruneOlderThan(30);
                    MaintenanceService.RotateErrorLogIfNeeded();
                    _db.OptimizeAndCheckpoint();
                    await Task.Delay(TimeSpan.FromHours(6), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, ct);
    }

    private void SyncShaperNow(DateTime now)
    {
        _limits.SkipQosCaps = _winDivert.IsRunning;
        var caps = new Dictionary<string, (double DownBps, double UpBps)>(_limits.ShaperCaps(now), StringComparer.OrdinalIgnoreCase);

        // #53 App Groups: guruh umumiy limitini a'zo faol ilovalarga taqsimlash
        foreach (var grp in _appGroups.GetAll())
        {
            if (!grp.Enabled || grp.CapBps <= 0 || grp.Apps.Count == 0) continue;
            var activeMembers = grp.Apps.Where(a => _liveRates.TryGetValue(a, out var lr) && (lr.DownBps + lr.UpBps) > 1024).ToList();
            int div = Math.Max(1, activeMembers.Count);
            double perApp = Math.Max(64 * 1024, (double)grp.CapBps / div);
            foreach (string app in grp.Apps)
            {
                if (caps.TryGetValue(app, out var ex))
                    caps[app] = (ex.DownBps > 0 ? Math.Min(ex.DownBps, perApp) : perApp, ex.UpBps > 0 ? Math.Min(ex.UpBps, perApp) : perApp);
                else
                    caps[app] = (perApp, perApp);
            }
        }

        // #54 Per-Domain Throttle: ayni soniyada cheklangan domendan yuklayotgan ilovaga cheklov qo'llash
        var domRules = _domainThrottles.GetAll().Where(d => d.Enabled && d.CapBps > 0).ToList();
        if (domRules.Count > 0)
        {
            foreach (var (site, st) in _liveSiteStates)
            {
                if (st.DownBps + st.UpBps < 1024 || string.IsNullOrWhiteSpace(st.Related)) continue;
                var hit = domRules.FirstOrDefault(dr => site.Contains(dr.Domain, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    string app = st.Related!;
                    if (caps.TryGetValue(app, out var ex))
                        caps[app] = (ex.DownBps > 0 ? Math.Min(ex.DownBps, hit.CapBps) : hit.CapBps, ex.UpBps);
                    else
                        caps[app] = (hit.CapBps, 0);
                }
            }
        }

        _shaper.UpdateCaps(caps);
        var blockedApps = new HashSet<string>(_limits.BlockedApps(now), StringComparer.OrdinalIgnoreCase);

        // Ilova bo'yicha VPN Kill Switch: tanlangan ilovalar faqat VPN ulanganda ishlaydi!
        foreach (string bound in GetPerAppVpnBlockedApps(_settings.VpnBoundAppsCsv, _lastVpnConnected))
            blockedApps.Add(bound);

        // Split-Tunnel Proxy "Block" rejimidagi ilovalarni yadro darajasida darhol to'sish
        foreach (string pblk in ProxyRoutes.GetBlockedApps())
            blockedApps.Add(pblk);

        _shaper.SetBlockedApps(blockedApps);
        _winDivert.NotifyRulesChanged();

        // Yangi bloklangan ilovalarning allaqachon ochiq TCP ulanishlarini darhol (DELETE_TCB) uzamiz
        var newlyBlocked = new List<string>();
        lock (_lastBlockedApps)
        {
            foreach (string app in blockedApps)
                if (!_lastBlockedApps.Contains(app)) newlyBlocked.Add(app);
            _lastBlockedApps.Clear();
            foreach (string app in blockedApps) _lastBlockedApps.Add(app);
        }
        if (newlyBlocked.Count > 0 && EtwNetworkMonitor.IsElevated)
        {
            _ = Task.Run(() =>
            {
                foreach (string app in newlyBlocked)
                    ActiveConnectionsService.CloseTcpConnectionsForApp(app);
            });
        }

        _throttler.SetCaps(_winDivert.IsRunning ? new Dictionary<string, double>() : _limits.DownloadCaps(now), DateTime.UtcNow);
    }

    /// <summary>VPN uzilgan bo'lsa, VPN ga bog'langan ilovalar ro'yxatini qaytaradi (qolgan internet to'xtamaydi).</summary>
    public static List<string> GetPerAppVpnBlockedApps(string? vpnBoundCsv, bool vpnConnected)
    {
        if (vpnConnected || string.IsNullOrWhiteSpace(vpnBoundCsv)) return new List<string>();
        return vpnBoundCsv
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !string.IsNullOrWhiteSpace(a) && !PacketShaper.ProtectedProcesses.Contains(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void LogBackendErrorRateLimited(string scope, Exception ex)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastLoopErrLogUtc).TotalMinutes < 5) return;
        _lastLoopErrLogUtc = now;
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(AppPaths.ErrorLog, $"[{DateTime.Now:O}] [{scope}] {ex.GetType().Name}: {ex.Message}\n");
        }
        catch { }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        DateTime lastUtc = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                DateTime nowUtc = DateTime.UtcNow;
                // Sleep / Hibernate dan uyg'onganda soat >8 soniya sakraydi -> ETW va WinDivert avtomatik tiklanadi
                if ((nowUtc - lastUtc).TotalSeconds >= 8)
                {
                    _winDivertRetryAttempts = 0;
                    TrySelfHealDrivers();
                }
                lastUtc = nowUtc;

                TickOnce(DateTime.Now);
                if (++_recoveryTicks % 15 == 0)
                    TrySelfHealDrivers();
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { LogBackendErrorRateLimited("LoopAsync", ex); }

            // Delay HAR DOIM try/catch dan tashqarida -> kutilmagan xato bo'lsa ham 100% CPU tight-spin qilmaydi!
            try { await Task.Delay(1000, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ThrottleLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!_winDivert.IsRunning)
                    _throttler.Step(DateTime.UtcNow);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { LogBackendErrorRateLimited("ThrottleLoop", ex); }

            try { await Task.Delay(100, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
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
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPlatforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var utcNow = now.ToUniversalTime();

        long curMin = now.Ticks / TimeSpan.TicksPerMinute;
        long spikeLimit = _settings.AlertSpikeBytesPerMin;

        foreach (var a in drain.Apps)
        {
            seen.Add(a.App);
            if (a.Path != null) _appUsage.SetPath(a.App, a.Path);
            _appUsage.Add(now, a.App, null, a.Down, a.Up);

            // Yangi noma'lum ilova birinchi marta internetga chiqsa ogohlantirish (GlassWire uslubida)
            if (_knownApps.Add(a.App) &&
                _ticks >= 12 &&
                _settings.AlertsEnabled &&
                _settings.AlertNewApp &&
                (a.Down + a.Up) >= 4096 &&
                !PacketShaper.ProtectedProcesses.Contains(a.App))
            {
                string detail = !string.IsNullOrWhiteSpace(a.Path)
                    ? a.Path
                    : $"Ilk tarmoq faolligi ({Format.Volume(a.Down + a.Up, StatsUnit.KB)})";
                _alerts.Raise("NewApp", a.App, detail);
            }

            // 1 daqiqalik trafik sakrashi (Traffic Spike) aniqlash
            if (_settings.AlertsEnabled && spikeLimit > 0 && !PacketShaper.ProtectedProcesses.Contains(a.App))
            {
                long delta = a.Down + a.Up;
                long acc = _minuteAppBytes.TryGetValue(a.App, out var prevMin) && prevMin.MinuteId == curMin
                    ? prevMin.Bytes + delta : delta;
                _minuteAppBytes[a.App] = (curMin, acc);

                if (acc >= spikeLimit &&
                    (!_spikeCooldown.TryGetValue(a.App, out var lastAlert) || (now - lastAlert).TotalMinutes >= 10))
                {
                    _spikeCooldown[a.App] = now;
                    _alerts.Raise("AppSpike", a.App, $"{Format.Volume(acc, StatsUnit.MB)} / 1 min");
                }
            }

            _liveRates.AddOrUpdate(a.App,
                (a.Down, a.Up),
                (_, prev) =>
                {
                    double d = prev.DownBps * 0.4 + a.Down * 0.6;
                    double u = prev.UpBps * 0.4 + a.Up * 0.6;
                    return (d < 1 ? 0 : d, u < 1 ? 0 : u);
                });

            BumpLiveState(_liveAppStates, a.App, a.Down, a.Up, related: null, utcNow);
        }

        // Trafik to'xtagan ilovalarning tezligini silliq 0 ga tushiramiz
        foreach (var k in _liveRates.Keys.ToList())
        {
            if (seen.Contains(k)) continue;
            if (_liveRates.TryGetValue(k, out var prev))
            {
                double d = prev.DownBps * 0.4;
                double u = prev.UpBps * 0.4;
                if (d < 1 && u < 1) _liveRates.TryRemove(k, out _);
                else _liveRates[k] = (d < 1 ? 0 : d, u < 1 ? 0 : u);
            }
        }
        DecayLiveStates(_liveAppStates, seen);

        // Sayt va platformalar bo'yicha real-vaqt tezliklar + ilova <-> platforma bog'lanishi
        var platformTick = new Dictionary<string, (long Down, long Up, string TopApp, long TopAppBytes)>(StringComparer.OrdinalIgnoreCase);
        var siteTick = new Dictionary<string, (long Down, long Up, string TopApp, long TopAppBytes)>(StringComparer.OrdinalIgnoreCase);
        var appTopPlatform = new Dictionary<string, (string Platform, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var appSitesTick = new Dictionary<string, List<(string Site, long Bytes)>>(StringComparer.OrdinalIgnoreCase);
        var platAppsTick = new Dictionary<string, List<(string App, long Bytes)>>(StringComparer.OrdinalIgnoreCase);
        var siteAppsTick = new Dictionary<string, List<(string App, long Bytes)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in drain.Sites)
        {
            _appUsage.AddSiteForApp(now, s.App, s.Site, s.Down, s.Up);
            long tot = s.Down + s.Up;
            if (tot <= 0 || string.IsNullOrWhiteSpace(s.Site)) continue;

            string plat = PlatformCatalog.Platform(s.Site);
            if (siteTick.TryGetValue(s.Site, out var st))
                siteTick[s.Site] = (st.Down + s.Down, st.Up + s.Up, tot > st.TopAppBytes ? s.App : st.TopApp, Math.Max(tot, st.TopAppBytes));
            else
                siteTick[s.Site] = (s.Down, s.Up, s.App, tot);

            if (platformTick.TryGetValue(plat, out var pt))
                platformTick[plat] = (pt.Down + s.Down, pt.Up + s.Up, tot > pt.TopAppBytes ? s.App : pt.TopApp, Math.Max(tot, pt.TopAppBytes));
            else
                platformTick[plat] = (s.Down, s.Up, s.App, tot);

            if (!string.IsNullOrWhiteSpace(s.App))
            {
                if (!appTopPlatform.TryGetValue(s.App, out var ap) || tot > ap.Bytes)
                    appTopPlatform[s.App] = (plat, tot);
                if (!appSitesTick.TryGetValue(s.App, out var asl)) appSitesTick[s.App] = asl = new();
                asl.Add((s.Site, tot));
                if (!platAppsTick.TryGetValue(plat, out var pal)) platAppsTick[plat] = pal = new();
                pal.Add((s.App, tot));
                if (!siteAppsTick.TryGetValue(s.Site, out var sal)) siteAppsTick[s.Site] = sal = new();
                sal.Add((s.App, tot));

                // #5 Mini Wireshark Lite oqim hodisasi
                if (tot >= 512)
                {
                    EnqueuePacket(new LivePacketEventDto(
                        utcNow, s.App, s.Down >= s.Up ? "TCP/TLS" : "TCP/UP",
                        s.Site, plat, 443, tot, s.Down >= s.Up ? "IN" : "OUT", "Allow"));
                }
            }
        }

        foreach (var (appName, (plat, _)) in appTopPlatform)
        {
            if (_liveAppStates.TryGetValue(appName, out var st))
                lock (st) st.Related = plat;
        }
        foreach (var (appName, list) in appSitesTick)
        {
            if (_liveAppStates.TryGetValue(appName, out var st))
                lock (st) st.Children = list.OrderByDescending(x => x.Bytes).Select(x => $"{x.Site} ({Format.Volume(x.Bytes, StatsUnit.MB)})").Take(6).ToList();
        }
        foreach (var (site, v) in siteTick)
        {
            seenSites.Add(site);
            var ch = siteAppsTick.TryGetValue(site, out var l) ? l.OrderByDescending(x => x.Bytes).Select(x => x.App).Distinct().Take(6).ToList() : null;
            BumpLiveState(_liveSiteStates, site, v.Down, v.Up, v.TopApp, utcNow, ch);
        }
        foreach (var (plat, v) in platformTick)
        {
            seenPlatforms.Add(plat);
            var ch = platAppsTick.TryGetValue(plat, out var l) ? l.OrderByDescending(x => x.Bytes).Select(x => x.App).Distinct().Take(6).ToList() : null;
            BumpLiveState(_livePlatformStates, plat, v.Down, v.Up, v.TopApp, utcNow, ch);
        }
        DecayLiveStates(_liveSiteStates, seenSites);
        DecayLiveStates(_livePlatformStates, seenPlatforms);

        // #13 Katta yuklamalar (50 MB+) & #15 Qarovsiz holat (Idle >= 5 daq)
        bool isIdle = IsUserIdle(300);
        foreach (var a in drain.Apps)
        {
            string? topSite = appSitesTick.TryGetValue(a.App, out var ls) ? ls.OrderByDescending(x => x.Bytes).FirstOrDefault().Site : null;
            var doneDl = _downloadHistory.TrackTick(a.App, topSite, a.Down, utcNow);
            if (doneDl != null)
                _alerts.Raise("DownloadComplete", $"Yuklab olish tugadi: {doneDl.App}", $"{Format.Volume(doneDl.Bytes, _settings.StatsUnit)} ({doneDl.DurationSec:0}s)");
            if (isIdle)
                _idleUsage.Record(now, a.App, a.Down, a.Up);
        }
        foreach (var doneDl in _downloadHistory.FlushCompleted(utcNow))
            _alerts.Raise("DownloadComplete", $"Yuklab olish tugadi: {doneDl.App}", $"{Format.Volume(doneDl.Bytes, _settings.StatsUnit)} ({doneDl.DurationSec:0}s)");

        // #24 Kunlik GB kvota & #26 Anti-Bufferbloat
        if (_ticks % 5 == 0)
        {
            EvaluateAppQuotas(now);
            EvaluateAntiBufferbloat();
        }
        // #46 Tezlik chegarasi signali (High Mbps yoki 0 KB/s uzoq turishi)
        if (_settings.SpeedAlarmHighMbps > 0 && (_lastDownBps / 125_000.0) >= _settings.SpeedAlarmHighMbps &&
            (utcNow - _lastSpeedAlarmUtc).TotalMinutes >= 3)
        {
            _lastSpeedAlarmUtc = utcNow;
            _alerts.Raise("SpeedAlarm", "Tezlik chegarasidan oshdi", $"Yuklab olish: {_lastDownBps / 125_000.0:0.1} Mbps >= {_settings.SpeedAlarmHighMbps:0.#} Mbps");
            _ = WebhookNotifierService.SendAsync(_settings, "Tezlik chegarasi", $"{_lastDownBps / 125_000.0:0.1} Mbps");
        }
        if (_settings.SpeedAlarmZeroSec > 0)
        {
            if (_lastDownBps + _lastUpBps < 128) _zeroSpeedSec++; else _zeroSpeedSec = 0;
            if (_zeroSpeedSec == _settings.SpeedAlarmZeroSec)
                _alerts.Raise("SpeedZero", "Trafik to'xtab qoldi", $"{_zeroSpeedSec} soniya davomida 0 KB/s.");
        }

        // #22 ARP Spoofing / Evil Twin & #52 Public/Cafe Wi-Fi Auto-Shield (har 60s)
        if (_ticks % 60 == 5)
        {
            try
            {
                var arp = _arpGuard.CheckNow();
                _lastArpStatus = arp;
                if (!string.IsNullOrWhiteSpace(arp.ActiveSsid)) _lastKnownWifiSsid = arp.ActiveSsid;
                if (!arp.Safe)
                {
                    _alerts.Raise("ArpSpoof", "Tarmoq hujumi ogohlantirishi", arp.AlertMessage);
                    _ = WebhookNotifierService.SendAsync(_settings, "ARP/Evil-Twin xavfi", arp.AlertMessage);
                }

                // #52 Noma'lum ochiq Wi-Fi aniqlansa Paranoia + Ask-to-Connect yoqish
                if (_settings.PublicWifiGuardEnabled && !string.IsNullOrWhiteSpace(arp.ActiveSsid))
                {
                    var trusted = (_settings.TrustedWifiSsids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    bool isTrusted = trusted.Any(t => t.Equals(arp.ActiveSsid, StringComparison.OrdinalIgnoreCase));
                    if (!isTrusted && !_paranoiaMode)
                    {
                        SetParanoiaMode(true);
                        SetAskToConnect(true);
                        _alerts.Raise("PublicWifi", $"Ochiq Wi-Fi qalqoni: {arp.ActiveSsid}", "Noma'lum Wi-Fi — Paranoia va Ask-to-Connect avtomatik yoqildi.");
                    }
                    else if (isTrusted && _paranoiaMode && !_settings.ParanoiaMode)
                    {
                        SetParanoiaMode(false);
                        SetAskToConnect(false);
                    }
                }
            }
            catch { }
        }

        _ticks++;
        if (_ticks % 5 == 0)
        {
            _limits.Evaluate(now);
            SyncShaperNow(now);
        }

        if (_ticks % 120 == 15)
        {
            // Har 2 daqiqada Wi-Fi signalini fonda o'lchab SQLite ga yozish (24s tarix doim to'la bo'lishi uchun)
            _ = Task.Run(() =>
            {
                try
                {
                    var sig = WifiQrService.ReadCurrentWifiSignal();
                    if (sig.Connected || !string.IsNullOrEmpty(sig.Ssid))
                        _wifiHistory.Record(sig.SignalPercent, sig.Ssid, sig.Connected);
                }
                catch { }
            });
        }

        if (_ticks % 30 == 0)
        {
            var schedProf = _schedules.ActiveProfileAt(now);
            if (schedProf.HasValue && schedProf.Value != _lastScheduledProfile)
            {
                _lastScheduledProfile = schedProf.Value;
                ApplyProfile(schedProf.Value);
            }
            else if (!schedProf.HasValue)
            {
                _lastScheduledProfile = null;
            }
        }

        if (_ticks % 10 == 0)
        {
            _usage.Save();
            _appUsage.Save();
            _minutes.Save();
            _shield.SaveStats();

            var (td, tu) = _usage.Range(now.Date, now.Date);
            var (bf, bt) = _settings.BillingPeriodRange(now);
            var (bd, bu) = _usage.Range(bf, bt);
            _alerts.Evaluate(_settings, td + tu, bd + bu, now);

            // Night Watch anomaliya + IF->THEN avtomatlashtirish + Gaming/VPN Autopilot
            try
            {
                var conns = ActiveConnectionsService.GetActiveConnections();
                var liveInfos = _liveRates.Select(kv => (kv.Key, _appUsage.GetPath(kv.Key), kv.Value.DownBps, kv.Value.UpBps));
                _anomalies.Evaluate(liveInfos, conns, now);

                double planPct = _settings.DataPlanEnabled && _settings.PlanLimitBytes > 0
                    ? (bd + bu) * 100.0 / _settings.PlanLimitBytes : 0;
                var vpn = DiagnosticsService.DetectVpnAndNetwork();
                bool prevVpn = _lastVpnConnected;
                _lastVpnConnected = vpn.IsConnected;
                if (_vpnEverObserved && prevVpn != vpn.IsConnected && !string.IsNullOrWhiteSpace(_settings.VpnBoundAppsCsv))
                {
                    SyncShaperNow(now);
                    _alerts.Raise("PerAppVpn",
                        vpn.IsConnected ? "VPN tiklandi — bog'langan ilovalar ochildi" : "VPN uzildi — bog'langan ilovalar to'sildi",
                        _settings.VpnBoundAppsCsv);
                }
                _vpnEverObserved = true;

                var triggered = _automation.Evaluate(_lastDownBps, planPct, vpn, now.ToUniversalTime());
                foreach (var (_, act, msg) in triggered)
                    ExecuteAutomationAction(act, msg);
            }
            catch { }

            // Xotira gigiyenasi: eski spike/minute yozuvlarini har 10 daqiqada tozalash
            if (_ticks % 600 == 0)
            {
                long oldMin = curMin - 5;
                foreach (var k in _minuteAppBytes.Where(kv => kv.Value.MinuteId < oldMin).Select(kv => kv.Key).ToList())
                    _minuteAppBytes.Remove(k);
                foreach (var k in _spikeCooldown.Where(kv => (now - kv.Value).TotalMinutes >= 30).Select(kv => kv.Key).ToList())
                    _spikeCooldown.Remove(k);
            }
        }
    }

    private static void BumpLiveState(ConcurrentDictionary<string, LiveEntityState> map, string key, long down, long up, string? related, DateTime utcNow, List<string>? children = null)
    {
        var st = map.GetOrAdd(key, _ => new LiveEntityState());
        lock (st)
        {
            double d = st.DownBps * 0.4 + down * 0.6;
            double u = st.UpBps * 0.4 + up * 0.6;
            st.DownBps = d < 1 ? 0 : d;
            st.UpBps = u < 1 ? 0 : u;
            double tot = st.DownBps + st.UpBps;
            if (tot > st.PeakBps) st.PeakBps = tot;
            st.SessionDown += Math.Max(0, down);
            st.SessionUp += Math.Max(0, up);
            if (!string.IsNullOrWhiteSpace(related)) st.Related = related;
            if (children != null && children.Count > 0) st.Children = children;
            if (down > 0 || up > 0) st.LastActiveUtc = utcNow;
        }
    }

    private void EnqueuePacket(LivePacketEventDto ev)
    {
        _recentPackets.Enqueue(ev);
        while (_recentPackets.Count > 120) _recentPackets.TryDequeue(out _);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private static bool IsUserIdle(int thresholdSec)
    {
        try
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref lii)) return false;
            uint idleMs = (uint)Environment.TickCount - lii.dwTime;
            return idleMs >= (uint)thresholdSec * 1000u;
        }
        catch { return false; }
    }

    private void EvaluateAppQuotas(DateTime now)
    {
        var quotas = _appQuotas.GetAll();
        if (quotas.Count == 0) return;
        foreach (var q in quotas)
        {
            if (!q.Enabled || q.DailyLimitBytes <= 0) continue;
            long used = _appUsage.AppTotal(q.App, now.Date, now.Date);
            if (used < q.DailyLimitBytes) continue;

            var rule = _limits.Rules.FirstOrDefault(r => r.App.Equals(q.App, StringComparison.OrdinalIgnoreCase)) ?? new LimitRule { App = q.App };
            bool changed = false;
            if (string.Equals(q.Action, "Block", StringComparison.OrdinalIgnoreCase))
            {
                if (!rule.ManualBlock || !rule.Enabled) { rule.ManualBlock = true; rule.Enabled = true; changed = true; }
            }
            else
            {
                if (rule.DownloadCapBps != q.ThrottleBps || !rule.Enabled) { rule.DownloadCapBps = q.ThrottleBps; rule.Enabled = true; changed = true; }
            }
            if (changed)
            {
                _limits.Upsert(rule, now);
                _alerts.Raise("AppQuota", $"Kunlik kvota to'ldi: {q.App}", $"{Format.Volume(used, _settings.StatsUnit)} / {Format.Volume(q.DailyLimitBytes, _settings.StatsUnit)}");
            }
        }
    }

    private void EvaluateAntiBufferbloat()
    {
        if (!_settings.AntiBufferbloatEnabled)
        {
            _antiBufferbloatActive = false;
            return;
        }
        double capDownBps = _settings.LinkCapacityDownMbps * 125_000.0;
        double capUpBps = _settings.LinkCapacityUpMbps * 125_000.0;
        bool congested = (_lastDownBps > capDownBps * 0.85) || (_lastUpBps > capUpBps * 0.85);
        _antiBufferbloatActive = congested;
        if (!congested) return;

        // Fon yuklovchilar (steam, torrent, onedrive, wuauclt, delivery) ni vaqtincha 65% ga tushiramiz
        var caps = new Dictionary<string, (double DownBps, double UpBps)>(_limits.ShaperCaps(DateTime.Now), StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _liveRates)
        {
            string n = kv.Key.ToLowerInvariant();
            if (n.Contains("torrent") || n.Contains("steam") || n.Contains("onedrive") || n.Contains("epic") || n.Contains("tiworker") || n.Contains("svchost"))
            {
                double softD = Math.Max(256 * 1024, capDownBps * 0.65);
                double softU = Math.Max(128 * 1024, capUpBps * 0.65);
                caps[kv.Key] = (softD, softU);
            }
        }
        _shaper.UpdateCaps(caps);
    }

    private static void DecayLiveStates(ConcurrentDictionary<string, LiveEntityState> map, HashSet<string> seen)
    {
        foreach (var (k, st) in map)
        {
            if (seen.Contains(k)) continue;
            lock (st)
            {
                if (st.DownBps == 0 && st.UpBps == 0) continue;
                double d = st.DownBps * 0.4;
                double u = st.UpBps * 0.4;
                st.DownBps = d < 1 ? 0 : d;
                st.UpBps = u < 1 ? 0 : u;
            }
        }
        // Xotirani cheklash: 400 dan oshsa faolsiz eng eski yozuvlarni xavfsiz lock bilan olib tashlaymiz
        if (map.Count > 400)
        {
            var idleCandidates = new List<(string Key, DateTime Last)>();
            foreach (var (k, st) in map)
            {
                lock (st)
                {
                    if (st.DownBps == 0 && st.UpBps == 0)
                        idleCandidates.Add((k, st.LastActiveUtc));
                }
            }
            foreach (var item in idleCandidates.OrderBy(x => x.Last).Take(Math.Max(0, map.Count - 300)))
                map.TryRemove(item.Key, out _);
        }
    }

    public BackendSnapshot GetSnapshot()
    {
        var now = DateTime.Now;
        var (td, tu) = _usage.Range(now.Date, now.Date);
        var (apps, sites) = _appUsage.Range(now.Date, now.Date);
        var platforms = AppUsageStore.GroupByPlatform(sites);
        var rules = _limits.Rules;
        var ruleMap = rules.ToDictionary(r => r.App, StringComparer.OrdinalIgnoreCase);

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var appRows = new List<AppRowDto>(apps.Count + rules.Count);
        var liveApps = new List<LiveEntityRowDto>(apps.Count + rules.Count);

        foreach (var a in apps)
        {
            seenNames.Add(a.Name);
            _liveRates.TryGetValue(a.Name, out var rate);
            ruleMap.TryGetValue(a.Name, out var r);
            bool blocked = r != null && (r.BlockedPeriodKey != null || (r.Enabled && r.ManualBlock));
            string limitText = r == null ? "" : TrafficHub.DescribeLimit(r, _limits.Used(r, now), now);
            string? path = _appUsage.GetPath(a.Name) ?? r?.ExePath;
            appRows.Add(new AppRowDto(a.Name, path, rate.DownBps, rate.UpBps, a.Down, a.Up, limitText, blocked));

            liveApps.Add(BuildLiveEntityDto("App", a.Name, path, _liveAppStates, rate.DownBps, rate.UpBps, a.Down, a.Up, blocked, limitText));
        }

        foreach (var r in rules)
        {
            if (!seenNames.Add(r.App)) continue;
            _liveRates.TryGetValue(r.App, out var rate);
            bool blocked = r.BlockedPeriodKey != null || (r.Enabled && r.ManualBlock);
            string limitText = TrafficHub.DescribeLimit(r, _limits.Used(r, now), now);
            string? path = r.ExePath ?? _appUsage.GetPath(r.App);
            appRows.Add(new AppRowDto(r.App, path, rate.DownBps, rate.UpBps, 0, 0, limitText, blocked));
            liveApps.Add(BuildLiveEntityDto("App", r.App, path, _liveAppStates, rate.DownBps, rate.UpBps, 0, 0, blocked, limitText));
        }

        static bool IsNoiseEndpoint(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            if (GeoFirewallService.IsPrivateIp(name)) return true;
            if (name.StartsWith("224.") || name.StartsWith("239.") || name.StartsWith("255.")) return true;
            // Sof IPv4 manzil bo'lsa Platforma ro'yxatini ifloslantirmasin
            if (System.Net.IPAddress.TryParse(name, out _)) return true;
            return false;
        }

        // Real-vaqt platformalar jadvali (multicast / lokal / xom IP larsiz toza!)
        var platTodayMap = platforms.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var seenPlats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var livePlatforms = new List<LiveEntityRowDto>(platforms.Count + _livePlatformStates.Count);
        foreach (var p in platforms)
        {
            if (IsNoiseEndpoint(p.Name)) continue;
            seenPlats.Add(p.Name);
            string? dom = PlatformCatalog.DomainOf(p.Name);
            livePlatforms.Add(BuildLiveEntityDto("Platform", p.Name, dom, _livePlatformStates, 0, 0, p.Down, p.Up, false, ""));
        }
        foreach (var kv in _livePlatformStates)
        {
            if (IsNoiseEndpoint(kv.Key) || !seenPlats.Add(kv.Key)) continue;
            string? dom = PlatformCatalog.DomainOf(kv.Key);
            livePlatforms.Add(BuildLiveEntityDto("Platform", kv.Key, dom, _livePlatformStates, 0, 0, 0, 0, false, ""));
        }

        // Real-vaqt saytlar jadvali (top 100 eng faol/sarfli, lokal/multicast IP larsiz)
        var seenSiteNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveSites = new List<LiveEntityRowDto>(Math.Min(100, sites.Count + _liveSiteStates.Count));
        foreach (var s in sites.Take(120))
        {
            if (IsNoiseEndpoint(s.Name)) continue;
            seenSiteNames.Add(s.Name);
            liveSites.Add(BuildLiveEntityDto("Site", s.Name, s.Name, _liveSiteStates, 0, 0, s.Down, s.Up, false, ""));
        }
        foreach (var kv in _liveSiteStates)
        {
            if (IsNoiseEndpoint(kv.Key) || !seenSiteNames.Add(kv.Key)) continue;
            liveSites.Add(BuildLiveEntityDto("Site", kv.Key, kv.Key, _liveSiteStates, 0, 0, 0, 0, false, ""));
        }

        static List<LiveEntityRowDto> TopEntities(List<LiveEntityRowDto> src, int max) =>
            src.OrderByDescending(e => (e.DownBps + e.UpBps) > 0 ? 1 : 0)
               .ThenByDescending(e => e.DownBps + e.UpBps)
               .ThenByDescending(e => e.TodayDown + e.TodayUp)
               .Take(max)
               .ToList();

        UpdateStatusDto upd;
        lock (_updateLock) upd = _updateStatus;

        var shieldSnap = _shield.GetSnapshot();
        var shieldSum = new ShieldSummaryDto(
            shieldSnap.Config.Enabled, shieldSnap.BlockedToday, shieldSnap.QueriesToday,
            shieldSnap.SavedBytesToday, shieldSnap.TotalRulesCount);

        var pkts = _recentPackets.ToList();
        foreach (var se in shieldSnap.RecentQueries.Take(20))
        {
            pkts.Add(new LivePacketEventDto(
                se.TimestampUtc, string.IsNullOrWhiteSpace(se.App) ? "DNS" : se.App,
                string.IsNullOrWhiteSpace(se.QueryType) ? "DNS/SNI" : se.QueryType,
                se.Domain, se.Category, 53, 0, "OUT",
                se.Blocked ? "Blocked" : "Allow"));
        }
        pkts = pkts.OrderByDescending(p => p.Utc).Take(120).ToList();

        return new BackendSnapshot(
            _lastDownBps, _lastUpBps, td, tu,
            _etw.IsRunning, _winDivert.IsRunning, EtwNetworkMonitor.IsElevated, _etw.Error ?? _winDivert.Error,
            _shaper.KillSwitch, _shaper.AskToConnect, _settings.ActiveProfile,
            _uptime.IsOnline, _uptime.TodayUptimePercent(now),
            appRows, rules, _shaper.Filters, _shaper.PendingApps, _alerts.Recent(30), upd,
            _schedules.Rules, _uptime.RecentOutages(10), shieldSum,
            TopEntities(liveApps, 100), TopEntities(livePlatforms, 80), TopEntities(liveSites, 100),
            pkts, _appQuotas.GetAll(), _lastArpStatus, _paranoiaMode, _antiBufferbloatActive);
    }

    private static LiveEntityRowDto BuildLiveEntityDto(
        string kind, string name, string? path,
        ConcurrentDictionary<string, LiveEntityState> states,
        double fallbackDown, double fallbackUp,
        long todayDown, long todayUp,
        bool blocked, string limitText)
    {
        if (states.TryGetValue(name, out var st))
        {
            lock (st)
            {
                return new LiveEntityRowDto(
                    kind, name, path, st.Related,
                    st.DownBps > 0 ? st.DownBps : fallbackDown,
                    st.UpBps > 0 ? st.UpBps : fallbackUp,
                    st.PeakBps, st.SessionDown, st.SessionUp,
                    todayDown, todayUp, blocked, limitText, st.LastActiveUtc,
                    st.Children.Count > 0 ? new List<string>(st.Children) : null);
            }
        }
        return new LiveEntityRowDto(kind, name, path, null, fallbackDown, fallbackUp, fallbackDown + fallbackUp, 0, 0, todayDown, todayUp, blocked, limitText, DateTime.MinValue);
    }

    public List<ActiveConnection> GetConnections() => ActiveConnectionsService.GetActiveConnections();
    public bool CloseConnection(ActiveConnection conn) => ActiveConnectionsService.CloseTcpConnection(conn);

    public void UpsertRule(LimitRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.ExePath) && !string.IsNullOrWhiteSpace(rule.App))
            rule.ExePath = _appUsage.GetPath(rule.App) ?? "";
        var now = DateTime.Now;
        _limits.SkipQosCaps = _winDivert.IsRunning;
        _limits.Upsert(rule, now);
        _limits.Evaluate(now);
        SyncShaperNow(now);
    }

    public void RemoveRule(string app)
    {
        var now = DateTime.Now;
        _limits.Remove(app);
        SyncShaperNow(now);
    }

    public void ManualUnblock(string app)
    {
        var now = DateTime.Now;
        _limits.ManualUnblock(app, now);
        SyncShaperNow(now);
    }

    public void ApplyProfile(LimiterProfile profile)
    {
        _settings.ActiveProfile = profile;
        var now = DateTime.Now;
        _limits.SkipQosCaps = _winDivert.IsRunning;
        _limits.ApplyProfile(profile, now);
        _limits.Evaluate(now);
        SyncShaperNow(now);
    }

    public void SetKillSwitch(bool enabled)
    {
        _settings.KillSwitch = enabled;
        _shaper.KillSwitch = enabled;
        _winDivert.NotifyRulesChanged();
    }

    public void SetAskToConnect(bool enabled)
    {
        _settings.AskToConnect = enabled;
        _shaper.AskToConnect = enabled;
        _winDivert.NotifyRulesChanged();
    }

    public void ResolveAsk(string app, bool allow, bool remember = true)
    {
        _shaper.ResolveAsk(app, allow, remember);
        _winDivert.NotifyRulesChanged();
    }

    public void UpsertFilter(NetworkFilterRule rule)
    {
        _shaper.UpsertFilter(rule);
        _winDivert.NotifyRulesChanged();
    }

    public void RemoveFilter(string id)
    {
        _shaper.RemoveFilter(id);
        _winDivert.NotifyRulesChanged();
    }
    public void UpsertSchedule(ScheduleRule rule)
    {
        _schedules.Upsert(rule);
        var p = _schedules.ActiveProfileAt(DateTime.Now);
        if (p.HasValue) { _lastScheduledProfile = p.Value; ApplyProfile(p.Value); }
    }
    public void RemoveSchedule(string id) => _schedules.Remove(id);
    public void AcknowledgeAlerts() => _alerts.AcknowledgeAll();

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _sampler.Mode = settings.AdapterMode;
        _sampler.SelectedAdapterId = settings.AdapterId;
        _etw.CountLanTraffic = settings.CountLanTraffic;
        _shaper.KillSwitch = settings.KillSwitch;
        _shaper.AskToConnect = settings.AskToConnect;
        _geoFirewall.ConfigureWhitelist(settings.GeoWhitelistMode, settings.GeoAllowedCountries);
        _lanDns.ConfigureUpstream(settings.LanDnsUpstreamMode, settings.LanDnsDohUrl);
        if (_cts != null)
        {
            if (settings.LanFleetAutoDiscovery && !_lanFleet.IsRunning) _lanFleet.Start();
            else if (!settings.LanFleetAutoDiscovery && _lanFleet.IsRunning) _lanFleet.Stop();
        }
        if (settings.UseWinDivert && !_winDivert.IsRunning) _winDivert.Start();
        else if (!settings.UseWinDivert && _winDivert.IsRunning) _winDivert.Stop();
        SyncShaperNow(DateTime.Now);
    }

    public void ClearAllLimitsFromSystem()
    {
        _limits.ClearAllFromSystem();
        SyncShaperNow(DateTime.Now);
    }

    public void ClearUsageStats() => _usage.Clear();

    public void ClearAppStats() => _appUsage.Clear();

    public UpdateStatusDto CheckUpdateNow()
    {
        lock (_updateLock)
            _updateStatus = new UpdateStatusDto("Checking", UpdateChecker.CurrentVersion);

        try
        {
            string repo = string.IsNullOrWhiteSpace(_settings.UpdateRepo) ? "incolb/Netmeter" : _settings.UpdateRepo;
            var res = UpdateChecker.CheckDetailedAsync(repo, UpdateChecker.CurrentVersion).GetAwaiter().GetResult();
            lock (_updateLock)
            {
                if (!res.Ok)
                {
                    _updateStatus = new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, Error: res.Error ?? "Network error");
                    return _updateStatus;
                }
                _latestUpdateInfo = res.Info;
                _updateStatus = res.Info == null
                    ? new UpdateStatusDto("UpToDate", UpdateChecker.CurrentVersion)
                    : new UpdateStatusDto("Available", UpdateChecker.CurrentVersion, res.Info.Version, res.Info.Notes);
                return _updateStatus;
            }
        }
        catch (Exception ex)
        {
            lock (_updateLock)
            {
                _updateStatus = new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, Error: ex.Message);
                return _updateStatus;
            }
        }
    }

    public bool ApplyUpdateNow()
    {
        UpdateInfo? info;
        lock (_updateLock) info = _latestUpdateInfo;
        if (info == null)
        {
            CheckUpdateNow();
            lock (_updateLock) info = _latestUpdateInfo;
        }
        if (info == null) return false;

        lock (_updateLock)
            _updateStatus = new UpdateStatusDto("Downloading", UpdateChecker.CurrentVersion, info.Version, info.Notes);

        string updatesDir = Path.Combine(AppPaths.DataDir, "updates");
        string installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string? shaManifest = !string.IsNullOrWhiteSpace(info.Sha256Url)
            ? UpdateChecker.DownloadTextAsync(info.Sha256Url).GetAwaiter().GetResult()
            : null;

        // 1. In-place live update (appni o'chirib qayta o'rnatmasdan)
        if (!string.IsNullOrWhiteSpace(info.UpdateZipUrl))
        {
            string zipPath = Path.Combine(updatesDir, $"NetMeter-{info.Version}-Update.zip");
            if (UpdateChecker.DownloadInstallerAsync(info.UpdateZipUrl, zipPath).GetAwaiter().GetResult())
            {
                if (!string.IsNullOrWhiteSpace(shaManifest) &&
                    !UpdateChecker.VerifySha256(zipPath, shaManifest, "NetMeter-Update.zip"))
                {
                    try { File.Delete(zipPath); } catch { }
                    lock (_updateLock)
                        _updateStatus = new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, info.Version, Error: "SHA256 mismatch");
                    return false;
                }

                lock (_updateLock)
                    _updateStatus = new UpdateStatusDto("Applying", UpdateChecker.CurrentVersion, info.Version, info.Notes);
                if (UpdateChecker.LaunchInPlaceZipUpdate(zipPath, installDir, _fromService))
                    return true;
            }
        }

        // 2. Zaxira: silent installer (agar relizda faqat .exe bo'lsa)
        if (!string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            string exePath = Path.Combine(updatesDir, $"NetMeter-{info.Version}-Installer.exe");
            if (UpdateChecker.DownloadInstallerAsync(info.DownloadUrl, exePath).GetAwaiter().GetResult())
            {
                if (!string.IsNullOrWhiteSpace(shaManifest) &&
                    !UpdateChecker.VerifySha256(exePath, shaManifest, "NetMeter-Installer.exe"))
                {
                    try { File.Delete(exePath); } catch { }
                    lock (_updateLock)
                        _updateStatus = new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, info.Version, Error: "SHA256 mismatch");
                    return false;
                }

                lock (_updateLock)
                    _updateStatus = new UpdateStatusDto("Applying", UpdateChecker.CurrentVersion, info.Version, info.Notes);
                return UpdateChecker.LaunchInstallerSilent(exePath);
            }
        }

        lock (_updateLock)
            _updateStatus = new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, info.Version, Error: "Download failed");
        return false;
    }

    public ShieldSnapshot GetShieldSnapshot() => _shield.GetSnapshot();
    public void UpdateShieldConfig(ShieldConfig config) => _shield.UpdateConfig(config);
    public void AddShieldCustomRule(string domain, bool isAllow) => _shield.AddCustomRule(domain, isAllow);
    public void RemoveShieldCustomRule(string domain) => _shield.RemoveCustomRule(domain);

    public ShieldListUpdateResult UpdateShieldLists()
    {
        var r = _shield.UpdateOnlineListsAsync().GetAwaiter().GetResult();
        return new ShieldListUpdateResult(r.Ok, r.AddedDomains, r.Message);
    }

    public void ClearShieldStats() => _shield.ClearTodayStats();

    public DnsApplyResult ApplyDnsPreset(string presetId)
    {
        var r = DnsSwitcherService.ApplyPreset(presetId);
        if (r.Ok)
        {
            var cfg = _shield.GetSnapshot().Config;
            cfg.ActiveDnsPreset = presetId;
            _shield.UpdateConfig(cfg);
        }
        return new DnsApplyResult(r.Ok, r.Message);
    }

    public ShieldDomainTestResult TestShieldDomain(string domain) => _shield.TestDomain(domain);
    public void UpsertUrlFilterRule(UrlFilterRule rule) => _shield.UpsertUrlRule(rule);
    public void RemoveUrlFilterRule(string id) => _shield.RemoveUrlRule(id);
    public CustomFilterSource? AddCustomFilterUrl(string name, string url, string category) => _shield.AddCustomFilterUrl(name, url, category);
    public void RemoveCustomFilterUrl(string id) => _shield.RemoveCustomFilterUrl(id);
    public void ToggleCustomFilterUrl(string id, bool enabled) => _shield.ToggleCustomFilterUrl(id, enabled);

    public List<LanDeviceInfo> ScanLanDevices()
    {
        var devices = _lanRadar.ScanAsync().GetAwaiter().GetResult();
        if (_settings.AlertsEnabled && _settings.AlertNewLanDevice)
        {
            foreach (var d in devices)
            {
                if (string.IsNullOrWhiteSpace(d.Mac) || d.IsSelf || d.IsGateway || d.Trusted) continue;
                if (_knownLanMacs.Add(d.Mac))
                {
                    string who = !string.IsNullOrWhiteSpace(d.CustomName) ? d.CustomName
                               : !string.IsNullOrWhiteSpace(d.Hostname) ? d.Hostname
                               : d.AutoMacName;
                    _alerts.Raise("NewLanDevice", $"Wi-Fi da yangi qurilma: {who}", $"{d.Ip} · {d.Mac} ({d.Vendor})");
                }
            }
        }
        return devices;
    }
    public List<LanDeviceInfo> GetLanDevices() => _lanRadar.GetLastDevices();
    public void SetLanDeviceTrust(string mac, string customName, bool trusted) => _lanRadar.SetDeviceTrust(mac, customName, trusted);
    public bool SendWakeOnLan(string mac) => LanRadarService.SendWakeOnLan(mac);
    public WifiScanSummary ScanWifiChannels() => LanRadarService.ScanWifiChannels();

    public List<GeoCountryPoint> GetGeoMapPoints() =>
        _geoFirewall.BuildMapPointsAsync(
            GetConnections(),
            ip => _etw.Dns.TryGet(ip),
            app => _liveRates.TryGetValue(app, out var r) ? r.DownBps + r.UpBps : 0)
        .GetAwaiter().GetResult();
    public void SetCountryBlocked(string code, bool blocked) => _geoFirewall.SetCountryBlocked(code, blocked);

    public List<AnomalyEvent> GetAnomalies() => _anomalies.Recent(50);
    public void ClearAnomalies() => _anomalies.Clear();

    public List<AutomationRule> GetAutomationRules() => _automation.Rules;
    public void UpsertAutomationRule(AutomationRule rule) => _automation.Upsert(rule);
    public void RemoveAutomationRule(string id) => _automation.Remove(id);
    public AutopilotStatus GetAutopilotStatus() => _automation.GetStatus();
    public void ConfigureAutopilot(bool gamingAutopilot, bool ssidAutoProfile, bool vpnKillSwitch) =>
        _automation.ConfigureAutopilot(gamingAutopilot, ssidAutoProfile, vpnKillSwitch);

    public WebHubStatus GetWebHubStatus() => _webHub.GetStatus();
    public WebHubStatus SetWebHubRunning(bool running)
    {
        if (running) _webHub.Start(); else _webHub.Stop();
        return _webHub.GetStatus();
    }
    public WebHubStatus AddWebHubSharedFile(string path) { _webHub.AddSharedFile(path); return _webHub.GetStatus(); }
    public WebHubStatus RemoveWebHubSharedFile(string id) { _webHub.RemoveSharedFile(id); return _webHub.GetStatus(); }

    public void SetParanoiaMode(bool enabled)
    {
        _paranoiaMode = enabled;
        _settings.ParanoiaMode = enabled;
        var cfg = _shield.GetSnapshot().Config.Clone();
        if (enabled)
        {
            cfg.ApplyLevel(ProtectionLevel.Terminator);
            cfg.BlockTelemetry = true;
            cfg.BlockTrackers = true;
            cfg.BlockDohBypass = true;
            _shield.UpdateConfig(cfg);
            _alerts.Raise("Paranoia", "Maxfiylik (Paranoia) rejimi yoqildi", "Telemetriya, trekerlar, DoH bypass va reklama yadro darajasida to'sildi.");
        }
        else
        {
            cfg.ApplyLevel(ProtectionLevel.Balanced);
            _shield.UpdateConfig(cfg);
        }
        SyncShaperNow(DateTime.Now);
    }

    public void UpsertAppQuota(AppQuotaRule rule)
    {
        _appQuotas.Upsert(rule);
        EvaluateAppQuotas(DateTime.Now);
        SyncShaperNow(DateTime.Now);
    }

    public void RemoveAppQuota(string app) => _appQuotas.Remove(app);

    public ArpGuardStatus CheckArpGuardNow()
    {
        _lastArpStatus = _arpGuard.CheckNow();
        return _lastArpStatus;
    }

    public LanDnsServerStatus GetLanDnsStatus() => _lanDns.GetStatus();

    public LanDnsServerStatus SetLanDnsRunning(bool running)
    {
        if (running) _lanDns.Start();
        else _lanDns.Stop();

        var cfg = _shield.GetSnapshot().Config.Clone();
        if (cfg.LanDnsServerEnabled != _lanDns.IsRunning)
        {
            cfg.LanDnsServerEnabled = _lanDns.IsRunning;
            _shield.UpdateConfig(cfg);
        }
        return _lanDns.GetStatus();
    }

    public int SyncBrowserExtension() => _shield.SyncBrowserExtensionAndCount();

    // ---- 7.0: Maintenance, Presets, Network Snapshots, Split-Tunnel Proxy & Self-Check ----
    private NetworkSnapshotService? _snapshots;
    private SplitTunnelProxyService? _proxyRoutes;

    private NetworkSnapshotService Snapshots => _snapshots ??= new NetworkSnapshotService(_db);
    private SplitTunnelProxyService ProxyRoutes
    {
        get
        {
            if (_proxyRoutes == null) { _proxyRoutes = new SplitTunnelProxyService(_db); _proxyRoutes.Load(); }
            return _proxyRoutes;
        }
    }

    public MaintenanceScanReport ScanMaintenance() => MaintenanceService.Scan(_db.DbPath);
    public MaintenanceCleanReport CleanLegacyLogs() => MaintenanceService.CleanLegacyFiles();
    public MaintenanceCleanReport OptimizeAndPruneDb(int retentionDays = 180) => MaintenanceService.OptimizeAndPruneDb(_db, retentionDays);
    public SelfCheckReport RunSelfCheck() => MaintenanceService.RunSelfCheck();

    public PresetApplyResult ApplyPresetPack(string packId)
    {
        var res = PresetPackService.Apply(packId, _db);
        if (res.Ok)
        {
            _schedules.Load();
            _automation.Load();
            _appQuotas.Load();
            var p = _schedules.ActiveProfileAt(DateTime.Now);
            if (p.HasValue) ApplyProfile(p.Value);
            SyncShaperNow(DateTime.Now);
            _alerts.Raise("Preset", "NetMeter Preset", res.Message);
        }
        return res;
    }

    public int ClearPresetPacks()
    {
        int n = PresetPackService.ClearAllPresets(_db);
        _schedules.Load();
        _automation.Load();
        _appQuotas.Load();
        SyncShaperNow(DateTime.Now);
        return n;
    }

    public List<NetworkSnapshotSummary> ListNetworkSnapshots() => Snapshots.List();
    public NetworkSnapshotOpResult CreateNetworkSnapshot(string label) => Snapshots.CreateSnapshot(label);
    public NetworkSnapshotOpResult RestoreNetworkSnapshot(string id) => Snapshots.RestoreSnapshot(id);
    public void DeleteNetworkSnapshot(string id) => Snapshots.Delete(id);

    public List<ProxyRouteRule> GetProxyRoutes() => ProxyRoutes.Rules;
    public void UpsertProxyRoute(ProxyRouteRule rule)
    {
        ProxyRoutes.Upsert(rule);
        SyncShaperNow(DateTime.Now);
    }
    public void RemoveProxyRoute(string id)
    {
        ProxyRoutes.Remove(id);
        SyncShaperNow(DateTime.Now);
    }

    public ProxyPacStatus GetProxyPacStatus() => ProxyRoutes.GetPacStatus();
    public ProxyPacStatus SetProxyPacRunning(bool running) =>
        running ? ProxyRoutes.StartPacServer() : ProxyRoutes.StopPacServer();

    public ProxyLaunchResult LaunchProxyApp(string ruleId)
    {
        var rule = ProxyRoutes.Rules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.OrdinalIgnoreCase));
        if (rule == null) return new ProxyLaunchResult(false, "Proksi qoidasi topilmadi.");
        string? knownPath = _appUsage.GetPath(rule.App);
        return SplitTunnelProxyService.LaunchAppWithProxy(rule, knownPath);
    }

    public LanDnsServerStatus SetLanDnsUpstream(string mode, string dohUrl)
    {
        _lanDns.ConfigureUpstream(mode, dohUrl);
        return _lanDns.GetStatus();
    }

    public List<WifiSignalPoint> GetWifiSignalHistory()
    {
        _wifiHistory.Load();
        return _wifiHistory.Recent(180);
    }

    private FleetPeerSummary BuildSelfFleetSummary()
    {
        var today = DateTime.Today;
        var (td, tu) = _usage.Range(today, today);
        var (mf, mt) = _settings.BillingPeriodRange(today);
        var (md, mu) = _usage.Range(mf, mt);
        var sh = _shield.GetSnapshot();
        return new FleetPeerSummary(
            Environment.MachineName,
            DateTime.UtcNow,
            td, tu, md, mu,
            sh.BlockedToday,
            LanDnsServerService.GetPrimaryLanIpv4() ?? "127.0.0.1",
            _lastDownBps,
            _lastUpBps,
            _settings.ActiveProfile.ToString());
    }

    public FleetAggregateSnapshot GetLanFleetSnapshot() => _lanFleet.GetSnapshot();

    public FleetAggregateSnapshot TriggerLanFleetScan()
    {
        if (!_lanFleet.IsRunning) _lanFleet.Start();
        _lanFleet.SendDiscoveryProbe();
        Thread.Sleep(250);
        return _lanFleet.GetSnapshot();
    }

    public bool ExportLanFleetSummary(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        try
        {
            LanFleetSyncService.SaveSummaryToFile(filePath, BuildSelfFleetSummary());
            return true;
        }
        catch { return false; }
    }

    public FleetAggregateSnapshot ImportLanFleetDirectory(string dirPath)
    {
        if (!string.IsNullOrWhiteSpace(dirPath))
            _lanFleet.IngestImportedPeers(LanFleetSyncService.LoadFromDirectory(dirPath));
        return _lanFleet.GetSnapshot();
    }

    private void ExecuteAutomationAction(AutomationAction action, string message)
    {
        _alerts.Raise("Automation", "NetMeter Automation", message);
        switch (action)
        {
            case AutomationAction.ProfileGaming: ApplyProfile(LimiterProfile.Gaming); break;
            case AutomationAction.ProfileWork: ApplyProfile(LimiterProfile.Work); break;
            case AutomationAction.ProfileStrict: ApplyProfile(LimiterProfile.Strict); break;
            case AutomationAction.ProfileNormal: ApplyProfile(LimiterProfile.Normal); break;
            case AutomationAction.EnableKillSwitch: SetKillSwitch(true); break;
            case AutomationAction.SleepPc:
            case AutomationAction.ShutdownPc:
                AutomationEngine.ExecutePowerAction(action);
                break;
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _lanDns.Dispose();
        _lanFleet.Dispose();
        _proxyRoutes?.Dispose();
        _webHub.Dispose();
        _usage.Save();
        _appUsage.Save();
        _minutes.Save();
        _shield.SaveStats();
        _winDivert.Dispose();
        _etw.Dispose();
        _uptime.Dispose();
    }
}
