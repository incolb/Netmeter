using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

public enum PacketVerdict { Allow, Drop, Pending }

public readonly record struct PacketDecision(PacketVerdict Verdict, int DelayMs = 0, bool HardBlock = false);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FilterDirection { Both, Inbound, Outbound }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FilterAction { Block, Allow }

public sealed class NetworkFilterRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string App { get; set; } = "";
    public string RemoteHost { get; set; } = "";
    public int Port { get; set; }
    public string Protocol { get; set; } = "Any"; // Any, TCP, UDP
    public FilterDirection Direction { get; set; } = FilterDirection.Both;
    public FilterAction Action { get; set; } = FilterAction.Block;
    public bool Enabled { get; set; } = true;
}

public sealed record AskPendingItem(string App, string RemoteIp, int RemotePort, DateTime FirstSeenUtc);

/// <summary>
/// NetLimiter 2.1 paket nazoratchisi:
/// - Smooth token-bucket Download/Upload tezlik cheklovi (qisqa pacing + nazoratli drop).
/// - Blocklist (ManualBlock / kvota oshganda) paket darajasida darhol bloklash.
/// - Network Kill Switch (tizim jarayonlarini himoya qilgan holda), Ask-to-Connect va maxsus filtrlar.
/// </summary>
public sealed class PacketShaper
{
    public static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "svchost", "lsass", "csrss", "services", "smss", "wininit",
        "winlogon", "dwm", "NetMeter.Service", "NetMeter", "Idle"
    };

    private sealed class SlidingRateMeter
    {
        private const int Slots = 10; // 10 x 100ms = 1.00 soniyalik aniq sirpanuvchi oyna
        private readonly long[] _bytes = new long[Slots];
        private long _lastSlot = -1;
        private long _sum;

        public long AdvanceAndRead(double nowSec)
        {
            long curSlot = (long)Math.Floor(Math.Max(0, nowSec) * Slots);
            if (_lastSlot < 0)
            {
                _lastSlot = curSlot;
                return 0;
            }
            long diff = curSlot - _lastSlot;
            if (diff <= 0) return _sum;
            if (diff >= Slots)
            {
                Array.Clear(_bytes, 0, Slots);
                _sum = 0;
            }
            else
            {
                for (long i = 1; i <= diff; i++)
                {
                    int idx = (int)((_lastSlot + i) % Slots);
                    _sum -= _bytes[idx];
                    _bytes[idx] = 0;
                }
                if (_sum < 0) _sum = 0;
            }
            _lastSlot = curSlot;
            return _sum;
        }

        public void Record(int bytes)
        {
            if (_lastSlot < 0) _lastSlot = 0;
            int idx = (int)(_lastSlot % Slots);
            _bytes[idx] += bytes;
            _sum += bytes;
        }

        public void Reset()
        {
            Array.Clear(_bytes, 0, Slots);
            _lastSlot = -1;
            _sum = 0;
        }
    }

    private sealed class Bucket
    {
        public double DownRateBps;
        public double UpRateBps;
        public double DownTokens;
        public double UpTokens;
        public double LastSec;
        public readonly SlidingRateMeter DownWindow = new();
        public readonly SlidingRateMeter UpWindow = new();
    }

    private readonly NetMeterDb? _db;
    private readonly object _lock = new();
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _blockedApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<NetworkFilterRule> _filters = new();
    private readonly Dictionary<string, bool> _askDecisions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AskPendingItem> _pending = new(StringComparer.OrdinalIgnoreCase);

    public bool KillSwitch { get; set; }
    public bool AskToConnect { get; set; }

    public PacketShaper(NetMeterDb? db = null) => _db = db;

    public bool HasActiveRules
    {
        get
        {
            lock (_lock)
                return KillSwitch || AskToConnect || _buckets.Count > 0 || _blockedApps.Count > 0 || _filters.Any(f => f.Enabled);
        }
    }

    public void Load()
    {
        if (_db == null) return;
        var (filters, asks) = _db.Query(conn =>
        {
            var fl = new List<NetworkFilterRule>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT json FROM network_filters";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var item = JsonSerializer.Deserialize<NetworkFilterRule>(r.GetString(0));
                    if (item != null) fl.Add(item);
                }
            }
            var ak = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT app, allowed FROM ask_decisions";
                using var r = cmd.ExecuteReader();
                while (r.Read()) ak[r.GetString(0)] = r.GetInt64(1) != 0;
            }
            return (fl, ak);
        });

        lock (_lock)
        {
            _filters.Clear();
            _filters.AddRange(filters);
            _askDecisions.Clear();
            foreach (var (k, v) in asks) _askDecisions[k] = v;
        }
    }

    public void SetBlockedApps(IEnumerable<string> apps)
    {
        lock (_lock)
        {
            _blockedApps.Clear();
            foreach (var a in apps)
            {
                string key = NormalizeAppKey(a);
                if (!string.IsNullOrWhiteSpace(key) && !ProtectedProcesses.Contains(key))
                    _blockedApps.Add(key);
            }
        }
    }

    public void UpdateCaps(IReadOnlyDictionary<string, (double DownBps, double UpBps)> caps)
    {
        lock (_lock)
        {
            foreach (var k in _buckets.Keys.Where(x => !caps.ContainsKey(x)).ToList())
                _buckets.Remove(k);

            foreach (var (app, (dn, up)) in caps)
            {
                string key = NormalizeAppKey(app);
                if (dn <= 0 && up <= 0) { _buckets.Remove(key); continue; }
                double burstDown = BurstFor(dn);
                double burstUp = BurstFor(up);
                if (!_buckets.TryGetValue(key, out var b))
                {
                    b = new Bucket { DownTokens = burstDown, UpTokens = burstUp, LastSec = -1 };
                    _buckets[key] = b;
                }
                bool downLowered = dn > 0 && (b.DownRateBps <= 0 || dn < b.DownRateBps);
                bool upLowered = up > 0 && (b.UpRateBps <= 0 || up < b.UpRateBps);
                b.DownRateBps = Math.Max(0, dn);
                b.UpRateBps = Math.Max(0, up);
                b.DownTokens = Math.Min(b.DownTokens, burstDown);
                b.UpTokens = Math.Min(b.UpTokens, burstUp);
                if (downLowered) b.DownTokens = Math.Min(b.DownTokens, burstDown * 0.5);
                if (upLowered) b.UpTokens = Math.Min(b.UpTokens, burstUp * 0.5);
            }
        }
    }

    /// <summary>Ilova nomini normalizatsiya qiladi (.exe kengaytmasiz, bo'shliqsiz).</summary>
    public static string NormalizeAppKey(string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return "";
        string s = app.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s;
    }

    // Qat'iy token-bucket: 80 ms qisqa burst (min 4 KB, maks 96 KB -> RSC yirik paketlari ham qotmaydi, 1s qat'iy shift esa 1.00x dan oshirmaydi!)
    private static double BurstFor(double rateBps) =>
        rateBps <= 0 ? 0 : Math.Clamp(rateBps * 0.08, Math.Min(rateBps, 4096), 98_304);

    public List<NetworkFilterRule> Filters
    {
        get { lock (_lock) return _filters.ToList(); }
    }

    public void UpsertFilter(NetworkFilterRule rule)
    {
        lock (_lock)
        {
            int idx = _filters.FindIndex(f => f.Id == rule.Id);
            if (idx >= 0) _filters[idx] = rule;
            else _filters.Add(rule);
        }
        _db?.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO network_filters (id, json) VALUES ($id, $j)";
            cmd.Parameters.AddWithValue("$id", rule.Id);
            cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(rule));
            cmd.ExecuteNonQuery();
        });
    }

    public void RemoveFilter(string id)
    {
        lock (_lock) _filters.RemoveAll(f => f.Id == id);
        _db?.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM network_filters WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        });
    }

    public List<AskPendingItem> PendingApps
    {
        get { lock (_lock) return _pending.Values.OrderBy(p => p.FirstSeenUtc).ToList(); }
    }

    public void ResolveAsk(string app, bool allow, bool remember = true)
    {
        lock (_lock)
        {
            _pending.Remove(app);
            if (remember) _askDecisions[app] = allow;
        }
        if (remember)
        {
            _db?.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO ask_decisions (app, allowed, updated_utc) VALUES ($a, $al, $u)";
                cmd.Parameters.AddWithValue("$a", app);
                cmd.Parameters.AddWithValue("$al", allow ? 1 : 0);
                cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O"));
                cmd.ExecuteNonQuery();
            });
        }
    }

    public PacketVerdict Evaluate(string app, string? remoteIp, int remotePort, string protocol, bool outbound, int packetBytes, double nowSec) =>
        EvaluateStrict(app, remoteIp, remotePort, protocol, outbound, packetBytes, packetBytes, nowSec).Verdict;

    public PacketDecision EvaluatePaced(string app, string? remoteIp, int remotePort, string protocol, bool outbound, int packetBytes, double nowSec) =>
        EvaluateStrict(app, remoteIp, remotePort, protocol, outbound, packetBytes, packetBytes, nowSec);

    /// <summary>
    /// Qat'iy NetLimiter v3 qarori:
    /// 1) Kill Switch / Blocklist / Maxsus Blok filtri -> HardBlock=true bilan darhol Drop (+ TCP RST).
    /// 2) Tezlik cheklovi -> 1.00 soniyalik sirpanuvchi qat'iy shift (Hard Ceiling) + 50ms token-bucket:
    ///    belgilangan cheklovdan (masalan 1 MB/s) HECH QACHON yuqoriga sakrab o'tib ketmaydi!
    /// </summary>
    public PacketDecision EvaluateStrict(string app, string? remoteIp, int remotePort, string protocol, bool outbound, int packetBytes, int payloadBytes, double nowSec)
    {
        string appKey = NormalizeAppKey(app);
        if (ProtectedProcesses.Contains(appKey)) return new(PacketVerdict.Allow, 0, false);

        lock (_lock)
        {
            if (KillSwitch) return new(PacketVerdict.Drop, 0, HardBlock: true);

            if (!string.IsNullOrEmpty(appKey) && _blockedApps.Contains(appKey))
                return new(PacketVerdict.Drop, 0, HardBlock: true);

            // Maxsus filtrlar
            foreach (var f in _filters)
            {
                if (!f.Enabled) continue;
                if (!string.IsNullOrEmpty(f.App) && !string.Equals(NormalizeAppKey(f.App), appKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (f.Port > 0 && f.Port != remotePort) continue;
                if (!string.Equals(f.Protocol, "Any", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(f.Protocol, protocol, StringComparison.OrdinalIgnoreCase)) continue;
                if (f.Direction == FilterDirection.Inbound && outbound) continue;
                if (f.Direction == FilterDirection.Outbound && !outbound) continue;
                if (!string.IsNullOrEmpty(f.RemoteHost) &&
                    (remoteIp == null || !remoteIp.Contains(f.RemoteHost, StringComparison.OrdinalIgnoreCase))) continue;

                return f.Action == FilterAction.Block
                    ? new(PacketVerdict.Drop, 0, HardBlock: true)
                    : new(PacketVerdict.Allow, 0, false);
            }

            // Ask-to-Connect
            if (AskToConnect && !string.IsNullOrEmpty(appKey))
            {
                if (_askDecisions.TryGetValue(appKey, out bool allowed))
                {
                    if (!allowed) return new(PacketVerdict.Drop, 0, HardBlock: true);
                }
                else
                {
                    if (!_pending.ContainsKey(appKey))
                        _pending[appKey] = new AskPendingItem(appKey, remoteIp ?? "", remotePort, DateTime.UtcNow);
                    return new(PacketVerdict.Pending, 0, false);
                }
            }

            // Qat'iy tezlik cheklovi: 1 soniyalik qat'iy shift + 50ms token-bucket
            if (!string.IsNullOrEmpty(appKey) && _buckets.TryGetValue(appKey, out var b))
            {
                if (b.LastSec < 0) b.LastSec = nowSec;
                double dt = Math.Clamp(nowSec - b.LastSec, 0, 1.0);
                b.LastSec = nowSec;

                if (b.DownRateBps > 0)
                    b.DownTokens = Math.Min(BurstFor(b.DownRateBps), b.DownTokens + dt * b.DownRateBps);
                if (b.UpRateBps > 0)
                    b.UpTokens = Math.Min(BurstFor(b.UpRateBps), b.UpTokens + dt * b.UpRateBps);

                bool isPureTcpControl = protocol == "TCP" && (payloadBytes == 0 || packetBytes <= 60);

                if (!outbound && b.DownRateBps > 0)
                {
                    if (isPureTcpControl) return new(PacketVerdict.Allow, 0, false);
                    return ConsumeTokensHardCeiling(ref b.DownTokens, b.DownWindow, b.DownRateBps, packetBytes, nowSec);
                }
                if (outbound && b.UpRateBps > 0)
                {
                    if (isPureTcpControl) return new(PacketVerdict.Allow, 0, false);
                    return ConsumeTokensHardCeiling(ref b.UpTokens, b.UpWindow, b.UpRateBps, packetBytes, nowSec);
                }
            }

            return new(PacketVerdict.Allow, 0, false);
        }
    }

    private static PacketDecision ConsumeTokensHardCeiling(
        ref double tokens,
        SlidingRateMeter window,
        double rateBps,
        int bytes,
        double nowSec)
    {
        long usedIn1s = window.AdvanceAndRead(nowSec);
        // 1) Qat'iy 1 soniyalik shift: ruxsat etilgan hajm belgilangan cheklovdan HECH QACHON oshmaydi!
        if (usedIn1s + bytes > rateBps)
            return new(PacketVerdict.Drop, 0, false);

        // 2) Silliq 80ms token-bucket (RSC coalesced > burst bo'lsa ham 1s shift ichida o'tkazib deadlock ni oldini oladi)
        double burst = BurstFor(rateBps);
        if (tokens >= bytes)
        {
            tokens -= bytes;
            window.Record(bytes);
            return new(PacketVerdict.Allow, 0, false);
        }
        if (bytes > burst && tokens >= burst * 0.8)
        {
            tokens = 0;
            window.Record(bytes);
            return new(PacketVerdict.Allow, 0, false);
        }

        return new(PacketVerdict.Drop, 0, false);
    }
}
