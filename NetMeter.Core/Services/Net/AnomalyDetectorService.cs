namespace TrafficMonitor.Services.Net;

public sealed record AnomalyEvent(
    string Id,
    DateTime TimestampUtc,
    string Severity,   // Critical, Medium, Info
    string Kind,       // SuspiciousPort, TempExe, NightUpload, NewApp
    string App,
    string Title,
    string Detail,
    string RemoteEndpoint);

/// <summary>
/// "Night Watch" Kiber-Xavfsizlik Anomaliya Detektori:
/// - Shubhali portlar (4444, 1337, 6667, 31337, 23, 3389 outbound)
/// - Temp / Public papkadan ishlayotgan noma'lum .exe ulanishlari
/// - Tungi / fon rejimida yuqori Upload (ma'lumot sizishi ehtimoli)
/// - Birinchi marta internetga chiqqan yangi ilovalar
/// </summary>
public sealed class AnomalyDetectorService
{
    private static readonly HashSet<int> SuspiciousPorts = new() { 23, 1337, 4444, 5555, 6667, 6697, 31337 };

    private readonly object _lock = new();
    private readonly LinkedList<AnomalyEvent> _events = new();
    private readonly HashSet<string> _knownApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _cooldown = new(StringComparer.OrdinalIgnoreCase);
    private bool _seeded;

    public List<AnomalyEvent> Recent(int max = 40)
    {
        lock (_lock) return _events.Take(max).ToList();
    }

    public void Clear()
    {
        lock (_lock) _events.Clear();
    }

    public void Evaluate(
        IEnumerable<(string App, string? ExePath, double DownBps, double UpBps)> liveApps,
        IEnumerable<ActiveConnection> connections,
        DateTime now)
    {
        lock (_lock)
        {
            if (!_seeded)
            {
                foreach (var a in liveApps) _knownApps.Add(a.App);
                foreach (var c in connections) if (!string.IsNullOrEmpty(c.ProcessName)) _knownApps.Add(c.ProcessName);
                _seeded = true;
                return;
            }

            bool isNight = now.Hour >= 0 && now.Hour < 6;

            foreach (var a in liveApps)
            {
                if (string.IsNullOrWhiteSpace(a.App) || PacketShaper.ProtectedProcesses.Contains(a.App)) continue;

                // 1) Temp / Public papkadagi shubhali ilova
                if (!string.IsNullOrEmpty(a.ExePath) &&
                    (a.ExePath.Contains("\\Temp\\", StringComparison.OrdinalIgnoreCase) ||
                     a.ExePath.Contains("\\Users\\Public\\", StringComparison.OrdinalIgnoreCase)))
                {
                    RaiseLocked("Critical", "TempExe", a.App, $"Temp executable online: {a.App}", a.ExePath, "", now);
                }

                // 2) Tunda katta Upload (ma'lumot sizishi ehtimoli)
                if (isNight && a.UpBps > 2.5 * 1024 * 1024)
                {
                    RaiseLocked("Medium", "NightUpload", a.App, $"High night upload: {a.App}",
                        $"{Format.Speed(a.UpBps, SpeedUnit.MBps)} at {now:HH:mm}", "", now);
                }

                // 3) Birinchi marta ko'ringan yangi ilova
                if (_knownApps.Add(a.App) && (a.DownBps + a.UpBps) > 4096)
                {
                    RaiseLocked("Info", "NewApp", a.App, $"New app accessed network: {a.App}",
                        a.ExePath ?? "First connection detected", "", now);
                }
            }

            // 4) Shubhali tashqi portlar
            foreach (var c in connections)
            {
                if (string.IsNullOrWhiteSpace(c.ProcessName) || PacketShaper.ProtectedProcesses.Contains(c.ProcessName)) continue;
                if (c.State == "ESTABLISHED" && SuspiciousPorts.Contains(c.RemotePort) && !GeoFirewallService.IsPrivateIp(c.RemoteAddress))
                {
                    RaiseLocked("Critical", "SuspiciousPort", c.ProcessName,
                        $"Suspicious port :{c.RemotePort} ({c.ProcessName})",
                        $"{c.Protocol} → {c.RemoteAddress}:{c.RemotePort}", $"{c.RemoteAddress}:{c.RemotePort}", now);
                }
            }
        }
    }

    private void RaiseLocked(string severity, string kind, string app, string title, string detail, string remote, DateTime now)
    {
        string key = $"{kind}:{app}:{remote}";
        if (_cooldown.TryGetValue(key, out var last) && (now - last).TotalMinutes < 15) return;
        _cooldown[key] = now;

        _events.AddFirst(new AnomalyEvent(Guid.NewGuid().ToString("N")[..8], now.ToUniversalTime(), severity, kind, app, title, detail, remote));
        while (_events.Count > 100) _events.RemoveLast();
    }
}
