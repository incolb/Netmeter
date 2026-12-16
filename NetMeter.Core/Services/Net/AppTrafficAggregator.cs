namespace TrafficMonitor.Services.Net;

public sealed record ProcInfo(string Name, string? Path);

/// <summary>Bir soniyalik oraliqdagi ilova bo'yicha o'zgarish.</summary>
public sealed record AppDelta(string App, string? Path, long Down, long Up);

/// <summary>Ilova + sayt bo'yicha o'zgarish (sayt bo'sh bo'lishi mumkin).</summary>
public sealed record SiteDelta(string App, string Site, long Down, long Up);

public sealed record DrainResult(List<AppDelta> Apps, List<SiteDelta> Sites);

/// <summary>
/// ETW hodisalaridan kelgan baytlarni ilova (jarayon nomi) va sayt bo'yicha yig'adi.
/// Hodisalar boshqa oqimdan keladi, shuning uchun hammasi qulflangan. Drain() hisoblagichlarni nolga tushiradi.
/// </summary>
public sealed class AppTrafficAggregator
{
    private readonly Func<int, ProcInfo> _resolveProc;
    private readonly Func<string?, string?> _resolveHost;
    private readonly object _lock = new();
    private readonly Dictionary<string, (long Down, long Up, string? Path)> _apps = new();
    private readonly Dictionary<(string App, string Site), (long Down, long Up)> _sites = new();
    private readonly Dictionary<int, (ProcInfo Info, DateTime At)> _procCache = new();
    private readonly Dictionary<string, long> _totalDown = new(StringComparer.OrdinalIgnoreCase); // Drain() nolga tushirmaydi

    public AppTrafficAggregator(Func<int, ProcInfo> resolveProc, Func<string?, string?> resolveHost)
    {
        _resolveProc = resolveProc;
        _resolveHost = resolveHost;
    }

    public void Record(int pid, bool download, long bytes, string? remoteIp, DateTime? now = null)
    {
        if (bytes <= 0) return;
        DateTime t = now ?? DateTime.UtcNow;

        lock (_lock)
        {
            ProcInfo info = GetProc(pid, t);
            string? host = _resolveHost(remoteIp);
            string site = host != null ? PlatformCatalog.RegistrableDomain(host) : (remoteIp ?? "?");

            if (download)
            {
                _totalDown.TryGetValue(info.Name, out long td);
                _totalDown[info.Name] = td + bytes;
            }

            _apps.TryGetValue(info.Name, out var a);
            _apps[info.Name] = download ? (a.Down + bytes, a.Up, info.Path ?? a.Path) : (a.Down, a.Up + bytes, info.Path ?? a.Path);

            var key = (info.Name, site);
            _sites.TryGetValue(key, out var s);
            _sites[key] = download ? (s.Down + bytes, s.Up) : (s.Down, s.Up + bytes);
        }
    }

    /// <summary>Ilova boshidan beri qabul qilgan jami baytlar (hech qachon nolga tushmaydi): tezlik chegarasi hisobi uchun.</summary>
    public long TotalDown(string app)
    {
        lock (_lock) return _totalDown.TryGetValue(app, out long v) ? v : 0;
    }

    private ProcInfo GetProc(int pid, DateTime now)
    {
        if (_procCache.TryGetValue(pid, out var c) && (now - c.At).TotalSeconds < 60) return c.Info;
        ProcInfo info;
        try { info = _resolveProc(pid); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            info = new ProcInfo(pid == 0 ? "System Idle" : pid == 4 ? "System" : $"pid {pid}", null);
        }
        if (_procCache.Count > 2000) _procCache.Clear();
        _procCache[pid] = (info, now);
        return info;
    }

    public DrainResult Drain()
    {
        lock (_lock)
        {
            var apps = _apps.Select(kv => new AppDelta(kv.Key, kv.Value.Path, kv.Value.Down, kv.Value.Up)).ToList();
            var sites = _sites.Select(kv => new SiteDelta(kv.Key.App, kv.Key.Site, kv.Value.Down, kv.Value.Up)).ToList();
            _apps.Clear();
            _sites.Clear();
            return new DrainResult(apps, sites);
        }
    }
}
