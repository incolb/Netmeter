using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProxyRouteMode
{
    Direct,
    HttpProxy,
    Socks5,
    Block
}

public sealed class ProxyRouteRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string App { get; set; } = "";
    public ProxyRouteMode Mode { get; set; } = ProxyRouteMode.Socks5;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1080;
    public bool Enabled { get; set; } = true;

    public string EndpointLabel => Mode switch
    {
        ProxyRouteMode.Direct => "DIRECT",
        ProxyRouteMode.Block => "BLOCK",
        _ => $"{Mode.ToString().ToUpperInvariant()} {Host}:{Port}"
    };
}

/// <summary>
/// NetMeter 7.0 — Per-App Split-Tunnel &amp; SOCKS5/HTTP Proxy Routing Manager:
/// Ilova kesimida Direct / SOCKS5 / HTTP Proxy / Block yo'nalishlarini SQLite da saqlaydi,
/// proksi serverga TCP kechikishini sinaydi va PAC/Launch parametr eksportini yaratadi.
/// </summary>
public sealed class SplitTunnelProxyService
{
    private readonly NetMeterDb _db;
    private readonly object _lock = new();
    private readonly List<ProxyRouteRule> _rules = new();

    public SplitTunnelProxyService(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public List<ProxyRouteRule> Rules { get { lock (_lock) return _rules.ToList(); } }

    public void Load()
    {
        try
        {
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id, app, mode, host, port, enabled FROM proxy_routes ORDER BY app;";
                using var r = cmd.ExecuteReader();
                lock (_lock)
                {
                    _rules.Clear();
                    while (r.Read())
                    {
                        var mode = Enum.TryParse<ProxyRouteMode>(r.GetString(2), true, out var m) ? m : ProxyRouteMode.Direct;
                        _rules.Add(new ProxyRouteRule
                        {
                            Id = r.GetString(0),
                            App = r.GetString(1),
                            Mode = mode,
                            Host = r.GetString(3),
                            Port = r.GetInt32(4),
                            Enabled = r.GetInt32(5) == 1
                        });
                    }
                }
                return 0;
            });
        }
        catch { }
    }

    public void Upsert(ProxyRouteRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.App)) return;
        rule.App = rule.App.Trim();
        rule.Host = string.IsNullOrWhiteSpace(rule.Host) ? "127.0.0.1" : rule.Host.Trim();
        rule.Port = Math.Clamp(rule.Port <= 0 ? 1080 : rule.Port, 1, 65535);
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N")[..8];

        lock (_lock)
        {
            _rules.RemoveAll(x => string.Equals(x.Id, rule.Id, StringComparison.OrdinalIgnoreCase)
                               || string.Equals(x.App, rule.App, StringComparison.OrdinalIgnoreCase));
            _rules.Add(rule);
        }

        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO proxy_routes (id, app, mode, host, port, enabled)
                VALUES ($i, $a, $m, $h, $p, $e);
                """;
            cmd.Parameters.AddWithValue("$i", rule.Id);
            cmd.Parameters.AddWithValue("$a", rule.App);
            cmd.Parameters.AddWithValue("$m", rule.Mode.ToString());
            cmd.Parameters.AddWithValue("$h", rule.Host);
            cmd.Parameters.AddWithValue("$p", rule.Port);
            cmd.Parameters.AddWithValue("$e", rule.Enabled ? 1 : 0);
            cmd.ExecuteNonQuery();
        });
    }

    public void Remove(string id)
    {
        lock (_lock) _rules.RemoveAll(x => x.Id == id);
        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM proxy_routes WHERE id = $i;";
            cmd.Parameters.AddWithValue("$i", id);
            cmd.ExecuteNonQuery();
        });
    }

    public static async Task<(bool Ok, int LatencyMs, string Message)> TestProxyAsync(string host, int port, int timeoutMs = 2000)
    {
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            return (false, -1, "Host yoki port noto'g'ri.");
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await tcp.ConnectAsync(host.Trim(), port, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return (true, Math.Max(1, (int)sw.ElapsedMilliseconds), $"✓ Ulanish faol ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            return (false, -1, "Ulanmadi: " + ex.Message);
        }
    }

    /// <summary>Chrome / Edge / Telegram uchun tezkor CLI proksi flag yoki PAC qoidasini yaratadi.</summary>
    public static string BuildLaunchArg(ProxyRouteRule rule) => rule.Mode switch
    {
        ProxyRouteMode.Socks5 => $"--proxy-server=\"socks5://{rule.Host}:{rule.Port}\"",
        ProxyRouteMode.HttpProxy => $"--proxy-server=\"http://{rule.Host}:{rule.Port}\"",
        ProxyRouteMode.Direct => "--no-proxy-server",
        _ => ""
    };

    public string ExportRulesText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# NetMeter 7.0 Per-App Split-Tunnel / Proxy Rules");
        foreach (var r in Rules.Where(x => x.Enabled))
            sb.AppendLine($"{r.App} = {r.EndpointLabel}");
        return sb.ToString();
    }
}
