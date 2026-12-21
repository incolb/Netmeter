using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

public enum PacketVerdict { Allow, Drop, Pending }

public readonly record struct PacketDecision(PacketVerdict Verdict, int DelayMs = 0);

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

    private sealed class Bucket
    {
        public double DownRateBps;
        public double UpRateBps;
        public double DownTokens;
        public double UpTokens;
        public double LastSec;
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
                b.DownRateBps = Math.Max(0, dn);
                b.UpRateBps = Math.Max(0, up);
                b.DownTokens = Math.Min(b.DownTokens, burstDown);
                b.UpTokens = Math.Min(b.UpTokens, burstUp);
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

    // Aniq token-bucket: 250 ms burst (yuqori tezlikda 128 KB bilan chegaralangan — TCP sakrashini aniq jilovlaydi)
    private static double BurstFor(double rateBps) =>
        rateBps <= 0 ? 0 : Math.Clamp(rateBps * 0.25, 4096, 131_072);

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
        EvaluatePaced(app, remoteIp, remotePort, protocol, outbound, packetBytes, nowSec).Verdict;

    /// <summary>
    /// Silliq token-bucket qarori: ozgina kamomadda 1–20 ms pacing (DelayMs) beradi, keskin oshganda Drop qiladi.
    /// Bu TCP oynasini keskin uzmasdan ravon tezlik cheklovini ta'minlaydi.
    /// </summary>
    public PacketDecision EvaluatePaced(string app, string? remoteIp, int remotePort, string protocol, bool outbound, int packetBytes, double nowSec)
    {
        string appKey = NormalizeAppKey(app);
        if (ProtectedProcesses.Contains(appKey)) return new(PacketVerdict.Allow, 0);

        lock (_lock)
        {
            if (KillSwitch) return new(PacketVerdict.Drop, 0);

            if (!string.IsNullOrEmpty(appKey) && _blockedApps.Contains(appKey))
                return new(PacketVerdict.Drop, 0);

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

                return new(f.Action == FilterAction.Block ? PacketVerdict.Drop : PacketVerdict.Allow, 0);
            }

            // Ask-to-Connect
            if (AskToConnect && !string.IsNullOrEmpty(appKey))
            {
                if (_askDecisions.TryGetValue(appKey, out bool allowed))
                {
                    if (!allowed) return new(PacketVerdict.Drop, 0);
                }
                else
                {
                    if (!_pending.ContainsKey(appKey))
                        _pending[appKey] = new AskPendingItem(appKey, remoteIp ?? "", remotePort, DateTime.UtcNow);
                    return new(PacketVerdict.Pending, 0);
                }
            }

            // Aniq token-bucket tezlik cheklovi (TCP ACK sarlavha paketlarini <= 72B o'tkazamiz, payload ni aniq ushlaymiz)
            if (!string.IsNullOrEmpty(appKey) && _buckets.TryGetValue(appKey, out var b))
            {
                if (b.LastSec < 0) b.LastSec = nowSec;
                double dt = Math.Clamp(nowSec - b.LastSec, 0, 1.0);
                b.LastSec = nowSec;

                if (b.DownRateBps > 0)
                    b.DownTokens = Math.Min(BurstFor(b.DownRateBps), b.DownTokens + dt * b.DownRateBps);
                if (b.UpRateBps > 0)
                    b.UpTokens = Math.Min(BurstFor(b.UpRateBps), b.UpTokens + dt * b.UpRateBps);

                if (!outbound && b.DownRateBps > 0)
                {
                    // Kichik TCP boshqaruv (ACK/FIN) paketlarini saqlab, katta ma'lumot paketlarini qat'iy chegaralaymiz
                    if (protocol == "TCP" && packetBytes <= 66) return new(PacketVerdict.Allow, 0);
                    return ConsumeTokensStrict(ref b.DownTokens, b.DownRateBps, packetBytes);
                }
                if (outbound && b.UpRateBps > 0)
                {
                    if (protocol == "TCP" && packetBytes <= 66) return new(PacketVerdict.Allow, 0);
                    return ConsumeTokensStrict(ref b.UpTokens, b.UpRateBps, packetBytes);
                }
            }

            return new(PacketVerdict.Allow, 0);
        }
    }

    private static PacketDecision ConsumeTokensStrict(ref double tokens, double rateBps, int bytes)
    {
        if (tokens >= bytes)
        {
            tokens -= bytes;
            return new(PacketVerdict.Allow, 0);
        }

        double deficit = bytes - tokens;
        double waitMs = (deficit / rateBps) * 1000.0;
        // Kichik kamomadda (<= 20 ms) silliq pacing (DelayMs), ortiqcha burst esa qat'iy Drop!
        if (waitMs <= 20.0 && tokens >= -BurstFor(rateBps) * 0.20)
        {
            tokens -= bytes;
            return new(PacketVerdict.Allow, Math.Clamp((int)Math.Ceiling(waitMs), 1, 20));
        }

        return new(PacketVerdict.Drop, 0);
    }
}
