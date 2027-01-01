using System.Diagnostics;
using System.IO;
using System.Net;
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

public sealed record ProxyPacStatus(bool Running, string PacUrl, int ActiveRuleCount, string LastError);
public sealed record ProxyLaunchResult(bool Ok, string Message, string? ResolvedPath = null);

/// <summary>
/// NetMeter 7.1 — Per-App Split-Tunnel &amp; SOCKS5/HTTP Proxy Routing Engine:
/// - Ilova kesimida Direct / SOCKS5 / HTTP Proxy / Block yo'nalishlarini SQLite da saqlaydi.
/// - Block qoidalari WinDivert/PacketShaper darajasida real vaqtda majburiy to'siladi.
/// - Haqiqiy SOCKS5 RFC-1928 handshake / HTTP proksi sinovi, 1-klik "Proksi bilan ishga tushirish"
///   va lokal HTTP PAC serveri (http://127.0.0.1:47829/proxy.pac) ni taqdim etadi.
/// </summary>
public sealed class SplitTunnelProxyService : IDisposable
{
    public const int DefaultPacPort = 47829;

    private readonly NetMeterDb _db;
    private readonly object _lock = new();
    private readonly List<ProxyRouteRule> _rules = new();

    private HttpListener? _pacListener;
    private CancellationTokenSource? _pacCts;
    private int _pacPort = DefaultPacPort;
    private string _pacError = "";

    public SplitTunnelProxyService(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public List<ProxyRouteRule> Rules { get { lock (_lock) return _rules.ToList(); } }

    public bool IsPacRunning => _pacListener?.IsListening == true;

    /// <summary>Split-Tunnel da Block qilingan barcha faol ilova nomlari (PacketShaper uchun).</summary>
    public List<string> GetBlockedApps()
    {
        lock (_lock)
        {
            return _rules
                .Where(r => r.Enabled && r.Mode == ProxyRouteMode.Block && !string.IsNullOrWhiteSpace(r.App))
                .Select(r => r.App.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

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

    public static async Task<(bool Ok, int LatencyMs, string Message)> TestProxyAsync(
        string host,
        int port,
        int timeoutMs = 2000,
        ProxyRouteMode? expectedMode = null)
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
            int ms = Math.Max(1, (int)sw.ElapsedMilliseconds);

            if (expectedMode == ProxyRouteMode.Socks5)
            {
                try
                {
                    var ns = tcp.GetStream();
                    // RFC 1928 SOCKS5 greeting: VER=5, NMETHODS=1, METHOD=0 (No Auth)
                    await ns.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, cts.Token).ConfigureAwait(false);
                    byte[] resp = new byte[2];
                    int read = await ns.ReadAsync(resp, cts.Token).ConfigureAwait(false);
                    if (read == 2 && resp[0] == 0x05)
                    {
                        string authInfo = resp[1] == 0x00 ? "NoAuth" : resp[1] == 0x02 ? "User/Pass" : $"Method 0x{resp[1]:X2}";
                        return (true, ms, $"✓ SOCKS5 faol ({ms} ms, {authInfo})");
                    }
                    return (true, ms, $"⚠ TCP port ochiq ({ms} ms), lekin SOCKS5 javobi olinmadi");
                }
                catch
                {
                    return (true, ms, $"✓ TCP port ochiq ({ms} ms)");
                }
            }

            return (true, ms, $"✓ Ulanish faol ({ms} ms)");
        }
        catch (Exception ex)
        {
            return (false, -1, "Ulanmadi: " + ex.Message);
        }
    }

    /// <summary>Chrome / Edge / Brave / Electron uchun tezkor CLI proksi flagini yaratadi.</summary>
    public static string BuildLaunchArg(ProxyRouteRule rule) => rule.Mode switch
    {
        ProxyRouteMode.Socks5 => $"--proxy-server=\"socks5://{rule.Host}:{rule.Port}\"",
        ProxyRouteMode.HttpProxy => $"--proxy-server=\"http://{rule.Host}:{rule.Port}\"",
        ProxyRouteMode.Direct => "--no-proxy-server",
        _ => ""
    };

    /// <summary>Ilovani tanlangan SOCKS5/HTTP proksi parametrlari bilan 1 klikda ishga tushiradi.</summary>
    public static ProxyLaunchResult LaunchAppWithProxy(ProxyRouteRule rule, string? knownExePath = null)
    {
        if (rule.Mode == ProxyRouteMode.Block)
            return new ProxyLaunchResult(false, "Bloklangan ilovani proksi bilan ishga tushirib bo'lmaydi.");

        string? exe = ResolveAppExecutable(rule.App, knownExePath);
        if (string.IsNullOrEmpty(exe))
            return new ProxyLaunchResult(false, $"'{rule.App}' dasturi (.exe) kompyuterda topilmadi.");

        try
        {
            string arg = BuildLaunchArg(rule);
            var psi = new ProcessStartInfo(exe, arg)
            {
                UseShellExecute = false
            };

            if (rule.Mode is ProxyRouteMode.Socks5 or ProxyRouteMode.HttpProxy)
            {
                string scheme = rule.Mode == ProxyRouteMode.Socks5 ? "socks5" : "http";
                string proxyUri = $"{scheme}://{rule.Host}:{rule.Port}";
                psi.Environment["HTTP_PROXY"] = proxyUri;
                psi.Environment["HTTPS_PROXY"] = proxyUri;
                psi.Environment["ALL_PROXY"] = proxyUri;
                psi.Environment["NO_PROXY"] = "localhost,127.0.0.1,192.168.0.0/16,10.0.0.0/8";
            }

            Process.Start(psi);
            return new ProxyLaunchResult(true, $"✓ Ishga tushirildi: {Path.GetFileName(exe)} ({rule.EndpointLabel})", exe);
        }
        catch (Exception ex)
        {
            return new ProxyLaunchResult(false, "Ishga tushirish xatosi: " + ex.Message, exe);
        }
    }

    public static string? ResolveAppExecutable(string appName, string? knownExePath = null)
    {
        if (!string.IsNullOrWhiteSpace(knownExePath) && File.Exists(knownExePath))
            return knownExePath;

        string clean = (appName ?? "").Trim();
        if (string.IsNullOrEmpty(clean)) return null;
        if (File.Exists(clean)) return clean;

        string baseName = clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var knownPaths = baseName.ToLowerInvariant() switch
        {
            "chrome" => new[]
            {
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe")
            },
            "msedge" or "edge" => new[]
            {
                Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe")
            },
            "browser" or "yandex" => new[]
            {
                Path.Combine(local, "Yandex", "YandexBrowser", "Application", "browser.exe"),
                Path.Combine(pf86, "Yandex", "YandexBrowser", "Application", "browser.exe")
            },
            "brave" => new[]
            {
                Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe")
            },
            "telegram" => new[]
            {
                Path.Combine(roaming, "Telegram Desktop", "Telegram.exe"),
                Path.Combine(local, "Telegram Desktop", "Telegram.exe")
            },
            "firefox" => new[]
            {
                Path.Combine(pf, "Mozilla Firefox", "firefox.exe"),
                Path.Combine(pf86, "Mozilla Firefox", "firefox.exe")
            },
            _ => Array.Empty<string>()
        };

        foreach (string p in knownPaths)
            if (File.Exists(p)) return p;

        // Ishlab turgan jarayonlardan yo'lni izlab ko'rish
        try
        {
            foreach (var proc in Process.GetProcessesByName(baseName))
            {
                try
                {
                    string? path = proc.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        catch { }

        return null;
    }

    /// <summary>Lokal brauzerlar va tizim uchun RFC-standart proxy.pac skriptini yaratadi.</summary>
    public string BuildPacScript()
    {
        var active = Rules.Where(r => r.Enabled && r.Mode is ProxyRouteMode.Socks5 or ProxyRouteMode.HttpProxy).ToList();
        string fallbackDirective = "DIRECT";
        if (active.Count > 0)
        {
            var first = active[0];
            fallbackDirective = first.Mode == ProxyRouteMode.Socks5
                ? $"SOCKS5 {first.Host}:{first.Port}; SOCKS {first.Host}:{first.Port}; DIRECT"
                : $"PROXY {first.Host}:{first.Port}; DIRECT";
        }

        var sb = new StringBuilder();
        sb.AppendLine("// NetMeter 7.1 Auto-Generated PAC Script");
        sb.AppendLine("function FindProxyForURL(url, host) {");
        sb.AppendLine("  if (isPlainHostName(host) || shExpMatch(host, '*.local') ||");
        sb.AppendLine("      isInNet(host, '127.0.0.0', '255.0.0.0') ||");
        sb.AppendLine("      isInNet(host, '10.0.0.0', '255.0.0.0') ||");
        sb.AppendLine("      isInNet(host, '172.16.0.0', '255.240.0.0') ||");
        sb.AppendLine("      isInNet(host, '192.168.0.0', '255.255.0.0')) {");
        sb.AppendLine("    return 'DIRECT';");
        sb.AppendLine("  }");
        sb.AppendLine($"  return '{fallbackDirective}';");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public ProxyPacStatus GetPacStatus()
    {
        int activeCount = Rules.Count(r => r.Enabled && r.Mode != ProxyRouteMode.Direct);
        return new ProxyPacStatus(IsPacRunning, $"http://127.0.0.1:{_pacPort}/proxy.pac", activeCount, _pacError);
    }

    public ProxyPacStatus StartPacServer(int port = DefaultPacPort)
    {
        if (IsPacRunning) return GetPacStatus();
        _pacError = "";
        _pacPort = port is > 0 and <= 65535 ? port : DefaultPacPort;

        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add($"http://127.0.0.1:{_pacPort}/");
            listener.Start();
            _pacListener = listener;
            _pacCts = new CancellationTokenSource();
            _ = Task.Run(() => PacLoopAsync(listener, _pacCts.Token));
            return GetPacStatus();
        }
        catch (Exception ex)
        {
            _pacError = ex.Message;
            try { listener.Close(); } catch { }
            return GetPacStatus();
        }
    }

    public ProxyPacStatus StopPacServer()
    {
        try { _pacCts?.Cancel(); } catch { }
        try { _pacListener?.Stop(); _pacListener?.Close(); } catch { }
        _pacListener = null;
        return GetPacStatus();
    }

    private async Task PacLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        byte[] data = Encoding.UTF8.GetBytes(BuildPacScript());
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/x-ns-proxy-autoconfig; charset=utf-8";
                        ctx.Response.ContentLength64 = data.Length;
                        await ctx.Response.OutputStream.WriteAsync(data, ct).ConfigureAwait(false);
                    }
                    catch { }
                    finally { try { ctx.Response.Close(); } catch { } }
                }, ct);
            }
            catch { break; }
        }
    }

    public string ExportRulesText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# NetMeter 7.1 Per-App Split-Tunnel / Proxy Rules");
        foreach (var r in Rules.Where(x => x.Enabled))
            sb.AppendLine($"{r.App} = {r.EndpointLabel}");
        return sb.ToString();
    }

    public void Dispose()
    {
        StopPacServer();
        try { _pacCts?.Dispose(); } catch { }
    }
}
