using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record GeoCountryPoint(string Code, string Name, double Lat, double Lon, int ConnectionCount, bool Blocked, List<string> Apps);

/// <summary>
/// GeoFirewall & Global Aloqa Xaritasi xizmati:
/// - IP -> Davlat (Code, Name, Lat, Lon) keshli aniqlash + PacketPipeline orqali davlat bloklash.
/// </summary>
public sealed class GeoFirewallService
{
    public static readonly Dictionary<string, (string Name, double Lat, double Lon)> CountryCoords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["UZ"] = ("Uzbekistan", 41.3, 69.2), ["US"] = ("United States", 38.9, -97.0),
        ["DE"] = ("Germany", 51.2, 10.4), ["NL"] = ("Netherlands", 52.3, 4.9),
        ["GB"] = ("United Kingdom", 54.0, -2.0), ["FR"] = ("France", 46.6, 2.2),
        ["RU"] = ("Russia", 55.7, 37.6), ["TR"] = ("Turkey", 39.9, 32.8),
        ["AE"] = ("UAE (Dubai)", 25.2, 55.3), ["SG"] = ("Singapore", 1.35, 103.8),
        ["JP"] = ("Japan", 35.7, 139.7), ["KR"] = ("South Korea", 37.5, 127.0),
        ["CN"] = ("China", 35.8, 104.2), ["IN"] = ("India", 20.6, 78.9),
        ["BR"] = ("Brazil", -14.2, -51.9), ["CA"] = ("Canada", 56.1, -106.3),
        ["AU"] = ("Australia", -25.3, 133.8), ["FI"] = ("Finland", 61.9, 25.7),
        ["SE"] = ("Sweden", 60.1, 18.6), ["PL"] = ("Poland", 51.9, 19.1),
        ["UA"] = ("Ukraine", 48.4, 31.2), ["KZ"] = ("Kazakhstan", 48.0, 66.9),
        ["CH"] = ("Switzerland", 46.8, 8.2), ["IE"] = ("Ireland", 53.4, -8.2),
        ["IT"] = ("Italy", 41.9, 12.6), ["ES"] = ("Spain", 40.5, -3.7),
        ["HK"] = ("Hong Kong", 22.3, 114.2), ["TW"] = ("Taiwan", 23.7, 121.0),
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private readonly NetMeterDb? _db;
    private readonly ConcurrentDictionary<string, string> _ipCountry = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly HashSet<string> _blockedCountries = new(StringComparer.OrdinalIgnoreCase);
    private volatile HashSet<string> _blockedSnap = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _whitelistMode;
    private volatile HashSet<string> _allowedSnap = new(StringComparer.OrdinalIgnoreCase);

    public GeoFirewallService(NetMeterDb? db = null) => _db = db;

    public bool HasBlockedCountries => _whitelistMode || _blockedSnap.Count > 0;

    /// <summary>#48 Geo-Fence Oq Ro'yxat (Allowlist) rejimi.</summary>
    public void ConfigureWhitelist(bool enabled, string allowedCsv)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string c in (allowedCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (c.Length == 2) set.Add(c.ToUpperInvariant());
        _allowedSnap = set;
        _whitelistMode = enabled && set.Count > 0;
    }

    public void Load()
    {
        if (_db == null) return;
        try
        {
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT code FROM geo_blocked_countries;";
                using var r = cmd.ExecuteReader();
                lock (_lock)
                {
                    _blockedCountries.Clear();
                    while (r.Read()) _blockedCountries.Add(r.GetString(0).Trim().ToUpperInvariant());
                    _blockedSnap = new HashSet<string>(_blockedCountries, StringComparer.OrdinalIgnoreCase);
                }
                return 0;
            });
        }
        catch { }
    }

    public List<string> GetBlockedCountries() => _blockedSnap.OrderBy(x => x).ToList();

    public void SetCountryBlocked(string code, bool blocked)
    {
        string c = (code ?? "").Trim().ToUpperInvariant();
        if (c.Length != 2) return;
        lock (_lock)
        {
            if (blocked) _blockedCountries.Add(c);
            else _blockedCountries.Remove(c);
            _blockedSnap = new HashSet<string>(_blockedCountries, StringComparer.OrdinalIgnoreCase);
        }
        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = blocked
                        ? "INSERT OR REPLACE INTO geo_blocked_countries (code) VALUES ($c);"
                        : "DELETE FROM geo_blocked_countries WHERE code = $c;";
                    cmd.Parameters.AddWithValue("$c", c);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
    }

    public bool IsIpBlocked(string ip)
    {
        if (string.IsNullOrEmpty(ip)) return false;
        string? cc = _ipCountry.TryGetValue(ip, out string? cached) ? cached : QuickPrefixCountry(ip);
        if (_whitelistMode)
        {
            if (string.IsNullOrEmpty(cc)) return false;
            return !_allowedSnap.Contains(cc);
        }
        var blocked = _blockedSnap;
        if (blocked.Count == 0 || string.IsNullOrEmpty(cc)) return false;
        return blocked.Contains(cc);
    }

    public void RegisterIpCountry(string ip, string countryCode)
    {
        if (!string.IsNullOrWhiteSpace(ip) && !string.IsNullOrWhiteSpace(countryCode) && countryCode.Length == 2)
            _ipCountry[ip] = countryCode.ToUpperInvariant();
    }

    /// <summary>Faol ulanishlardagi tashqi IP larni davlatlarga ajratib xarita nuqtalarini qaytaradi.</summary>
    public async Task<List<GeoCountryPoint>> BuildMapPointsAsync(List<ActiveConnection> connections, CancellationToken ct = default)
    {
        var external = connections
            .Where(c => !string.IsNullOrEmpty(c.RemoteAddress) && !IsPrivateIp(c.RemoteAddress))
            .ToList();

        var unknownIps = external.Select(c => c.RemoteAddress).Distinct()
            .Where(ip => !_ipCountry.ContainsKey(ip))
            .Take(25)
            .ToList();

        if (unknownIps.Count > 0)
            await ResolveBatchAsync(unknownIps, ct).ConfigureAwait(false);

        var groups = new Dictionary<string, (int Count, HashSet<string> Apps)>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in external)
        {
            if (!_ipCountry.TryGetValue(c.RemoteAddress, out string? cc))
                cc = QuickPrefixCountry(c.RemoteAddress);
            if (string.IsNullOrEmpty(cc)) continue;

            if (!groups.TryGetValue(cc, out var g))
                g = (0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            g.Count++;
            if (!string.IsNullOrWhiteSpace(c.ProcessName)) g.Apps.Add(c.ProcessName);
            groups[cc] = g;
        }

        // Bloklangan davlatlarni ham xaritada ko'rsatamiz
        foreach (string bc in _blockedSnap)
            if (!groups.ContainsKey(bc)) groups[bc] = (0, new HashSet<string>());

        var result = new List<GeoCountryPoint>();
        foreach (var kv in groups)
        {
            if (!CountryCoords.TryGetValue(kv.Key, out var info)) continue;
            result.Add(new GeoCountryPoint(kv.Key.ToUpperInvariant(), info.Name, info.Lat, info.Lon,
                kv.Value.Count, _blockedSnap.Contains(kv.Key), kv.Value.Apps.Take(5).ToList()));
        }
        return result.OrderByDescending(p => p.ConnectionCount).ToList();
    }

    private async Task ResolveBatchAsync(List<string> ips, CancellationToken ct)
    {
        try
        {
            string body = JsonSerializer.Serialize(ips.Select(ip => new { query = ip, fields = "query,countryCode,status" }));
            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync("http://ip-api.com/batch", content, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                string? q = el.TryGetProperty("query", out var qp) ? qp.GetString() : null;
                string? cc = el.TryGetProperty("countryCode", out var cp) ? cp.GetString() : null;
                if (!string.IsNullOrEmpty(q) && !string.IsNullOrEmpty(cc) && cc.Length == 2)
                    _ipCountry[q] = cc.ToUpperInvariant();
            }
        }
        catch { }
    }

    /// <summary>Mashhur yirik tarmoqlar uchun tezkor oflayn IP prefiks taxmini.</summary>
    public static string? QuickPrefixCountry(string ip)
    {
        if (ip.StartsWith("149.154.")) return "NL"; // Telegram DC
        if (ip.StartsWith("77.88.") || ip.StartsWith("5.255.") || ip.StartsWith("87.250.") || ip.StartsWith("213.180.")) return "RU"; // Yandex
        if (ip.StartsWith("142.250.") || ip.StartsWith("172.217.") || ip.StartsWith("8.8.") || ip.StartsWith("1.1.1.")) return "US"; // Google / Cloudflare
        if (ip.StartsWith("185.74.") || ip.StartsWith("195.158.") || ip.StartsWith("213.230.")) return "UZ"; // Uztelecom
        if (ip.StartsWith("20.") || ip.StartsWith("52.") || ip.StartsWith("13.") || ip.StartsWith("104.")) return "US"; // Microsoft / Cloud
        if (ip.StartsWith("155.133.") || ip.StartsWith("162.249.") || ip.StartsWith("146.66.")) return "DE"; // Valve / Riot EU
        return null;
    }

    public static bool IsPrivateIp(string ip) =>
        ip is "*" or "0.0.0.0" or "::" or "::1" or "127.0.0.1"
        || ip.StartsWith("10.") || ip.StartsWith("192.168.") || ip.StartsWith("169.254.")
        || ip.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase)
        || ip.StartsWith("fc", StringComparison.OrdinalIgnoreCase)
        || ip.StartsWith("fd", StringComparison.OrdinalIgnoreCase)
        || (ip.StartsWith("172.") && int.TryParse(ip.Split('.').ElementAtOrDefault(1), out int b) && b is >= 16 and <= 31);
}

/// <summary>PacketPipeline plagini: bloklangan davlat IP lariga chiquvchi paketlarni kesadi.</summary>
public sealed class GeoFirewallPacketInspector : IPacketInspector
{
    private readonly GeoFirewallService _geo;
    public string Name => "GeoFirewall";
    public int Priority => 30;
    public bool IsActive => _geo.HasBlockedCountries;

    public GeoFirewallPacketInspector(GeoFirewallService geo) => _geo = geo;

    public PacketAction Inspect(in PacketContext ctx)
    {
        if (!ctx.Outbound) return PacketAction.Pass;
        if (_geo.IsIpBlocked(ctx.Parsed.DstIp))
        {
            if (ctx.Parsed.Protocol == TlsSniParser.ProtoTcp && DnsPacketCodec.TryBuildTcpReset(ctx.RawPacket, out byte[] rst))
                return PacketAction.Reply(rst, flipDirection: true);
            return PacketAction.Drop;
        }
        return PacketAction.Pass;
    }
}
