using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace TrafficMonitor.Services.Net;

// ==================== #42 DNS Latency & Cache Stats ====================

public sealed record DnsLatencySnapshot(double AvgMs, double LastMs, double CacheHitPct, List<double> RecentMs);

public sealed class DnsLatencyTracker
{
    private readonly Queue<double> _recent = new();
    private long _hits, _total;
    private readonly object _lock = new();

    public async Task<DnsLatencySnapshot> ProbeAsync(string host = "cloudflare.com")
    {
        var sw = Stopwatch.StartNew();
        bool ok = false;
        try
        {
            await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            ok = true;
        }
        catch { }
        sw.Stop();
        double ms = ok ? Math.Max(0.2, sw.Elapsed.TotalMilliseconds) : 0;

        lock (_lock)
        {
            _total++;
            if (ok && ms < 8.0) _hits++; // Windows DNS cache hitlar odatda < 8 ms
            if (ok)
            {
                _recent.Enqueue(Math.Round(ms, 1));
                while (_recent.Count > 36) _recent.Dequeue();
            }
            double avg = _recent.Count > 0 ? Math.Round(_recent.Average(), 1) : 0;
            double hitPct = _total > 0 ? Math.Round(_hits * 100.0 / _total, 1) : 0;
            return new DnsLatencySnapshot(avg, Math.Round(ms, 1), hitPct, _recent.ToList());
        }
    }
}

// ==================== #43 TCP Retransmission & Handshake Quality ====================

public sealed record TcpQualitySnapshot(double RetransmitPct, long SegmentsResentDelta, double HandshakeMs, string Verdict);

public sealed class TcpQualityService
{
    private long _lastSent = -1, _lastResent = -1;

    public async Task<TcpQualitySnapshot> SampleAsync(string probeHost = "1.1.1.1", int port = 443)
    {
        double retxPct = 0;
        long resentDelta = 0;
        try
        {
            var stats = IPGlobalProperties.GetIPGlobalProperties().GetTcpIPv4Statistics();
            long sent = stats.SegmentsSent;
            long resent = stats.SegmentsResent;
            if (_lastSent >= 0 && sent > _lastSent)
            {
                long ds = sent - _lastSent;
                resentDelta = Math.Max(0, resent - _lastResent);
                retxPct = Math.Round(Math.Clamp(resentDelta * 100.0 / Math.Max(1, ds), 0, 100), 2);
            }
            _lastSent = sent;
            _lastResent = resent;
        }
        catch { }

        double hsMs = 0;
        try
        {
            using var tcp = new TcpClient();
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(1500);
            await tcp.ConnectAsync(probeHost, port, cts.Token).ConfigureAwait(false);
            sw.Stop();
            hsMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
        }
        catch { }

        string verdict = retxPct >= 3.0 ? "Yuqori paket yo'qotish (ISP/Wi-Fi muammosi)"
            : retxPct >= 1.0 ? "O'rtacha qayta yuborish"
            : hsMs > 120 ? "Server javobi sekin"
            : "A'lo sifat — kanal toza";
        return new TcpQualitySnapshot(retxPct, resentDelta, hsMs, verdict);
    }
}

// ==================== #45 Protocol Mix Analyzer ====================

public sealed record ProtocolSlice(string Protocol, int Count, double Percent, string ColorHex);

public static class ProtocolMixAnalyzer
{
    public static List<ProtocolSlice> Analyze(IEnumerable<ActiveConnection> conns)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int total = 0;
        foreach (var c in conns)
        {
            if (c.RemotePort <= 0) continue;
            total++;
            string p = (c.Protocol.ToUpperInvariant(), c.RemotePort) switch
            {
                ("UDP", 443) => "QUIC/HTTP3",
                ("TCP", 443) or ("TCP", 8443) => "HTTPS/TLS",
                (_, 53) or (_, 853) => "DNS/DoT",
                ("TCP", 80) or ("TCP", 8080) => "HTTP",
                ("TCP", 22) or ("TCP", 3389) => "SSH/RDP",
                ("UDP", >= 3478 and <= 3497) or ("UDP", >= 16384 and <= 32768) => "Video/RTP",
                _ => "Boshqa"
            };
            counts[p] = counts.GetValueOrDefault(p) + 1;
        }
        if (total == 0) return new();

        static string ColorOf(string k) => k switch
        {
            "HTTPS/TLS" => "#38BDF8",
            "QUIC/HTTP3" => "#10B981",
            "DNS/DoT" => "#A855F7",
            "HTTP" => "#FB923C",
            "Video/RTP" => "#F43F5E",
            "SSH/RDP" => "#EAB308",
            _ => "#94A3B8"
        };

        return counts.OrderByDescending(kv => kv.Value)
            .Select(kv => new ProtocolSlice(kv.Key, kv.Value, Math.Round(kv.Value * 100.0 / total, 1), ColorOf(kv.Key)))
            .ToList();
    }
}

// ==================== #47 Windows Hosts File Visual Editor ====================

public sealed record HostsEntry(string Ip, string Host, string Comment, bool Enabled);

public static class HostsFileService
{
    public static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    public static List<HostsEntry> ReadEntries(string? pathOverride = null)
    {
        string path = pathOverride ?? HostsPath;
        var list = new List<HostsEntry>();
        if (!File.Exists(path)) return list;

        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            bool enabled = true;
            if (line.StartsWith("#!NM ", StringComparison.Ordinal))
            {
                enabled = false;
                line = line[5..].Trim();
            }
            else if (line.StartsWith('#')) continue;

            string comment = "";
            int hash = line.IndexOf('#');
            if (hash >= 0) { comment = line[(hash + 1)..].Trim(); line = line[..hash].Trim(); }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && IPAddress.TryParse(parts[0], out _))
            {
                for (int i = 1; i < parts.Length; i++)
                    list.Add(new HostsEntry(parts[0], parts[i], comment, enabled));
            }
        }
        return list;
    }

    public static (bool Ok, string Message) AddEntry(string ip, string host, string comment = "NetMeter", string? pathOverride = null)
    {
        if (!IPAddress.TryParse(ip?.Trim(), out _)) return (false, "IP manzil noto'g'ri.");
        if (string.IsNullOrWhiteSpace(host) || host.Any(char.IsWhiteSpace)) return (false, "Domen nomi noto'g'ri.");
        string path = pathOverride ?? HostsPath;
        try
        {
            if (File.Exists(path)) File.Copy(path, path + ".netmeter.bak", overwrite: true);
            File.AppendAllText(path, $"{Environment.NewLine}{ip.Trim()}\t{host.Trim()} # {comment}{Environment.NewLine}", Encoding.UTF8);
            return (true, $"Qo'shildi: {ip.Trim()} -> {host.Trim()}");
        }
        catch (Exception ex) { return (false, "Administrator huquqi kerak: " + ex.Message); }
    }

    public static (bool Ok, string Message) RemoveEntry(string host, string? pathOverride = null)
    {
        string path = pathOverride ?? HostsPath;
        if (!File.Exists(path)) return (false, "Hosts fayli topilmadi.");
        try
        {
            File.Copy(path, path + ".netmeter.bak", overwrite: true);
            var lines = File.ReadAllLines(path).Where(l => !l.Contains(host, StringComparison.OrdinalIgnoreCase)).ToList();
            File.WriteAllLines(path, lines, Encoding.UTF8);
            return (true, $"O'chirildi: {host}");
        }
        catch (Exception ex) { return (false, "Administrator huquqi kerak: " + ex.Message); }
    }
}

// ==================== #49 Crypto-Miner & C2 Beacon Detector ====================

public sealed record MinerThreatAlert(string App, string Remote, int Port, string Kind, string Detail);

public static class MinerBeaconDetector
{
    private static readonly HashSet<int> StratumPorts = new() { 3333, 4444, 5555, 7777, 14433, 14444, 45700 };
    private static readonly string[] PoolTokens = { "xmrig", "minexmr", "nanopool", "f2pool", "nicehash", "2miners", "ethermine", "pool.hashvault", "supportxmr", "stratum" };

    public static List<MinerThreatAlert> Scan(IEnumerable<ActiveConnection> conns, IEnumerable<string>? recentDomains = null)
    {
        var list = new List<MinerThreatAlert>();
        foreach (var c in conns)
        {
            if (StratumPorts.Contains(c.RemotePort))
                list.Add(new MinerThreatAlert(c.ProcessName, $"{c.RemoteAddress}:{c.RemotePort}", c.RemotePort, "Crypto-Miner", $"Stratum mining porti ({c.RemotePort}) aniqlandi"));
            else if (c.ProcessName.Contains("xmrig", StringComparison.OrdinalIgnoreCase) || c.ProcessName.Contains("miner", StringComparison.OrdinalIgnoreCase))
                list.Add(new MinerThreatAlert(c.ProcessName, $"{c.RemoteAddress}:{c.RemotePort}", c.RemotePort, "Crypto-Miner", "Shubhali mayner jarayon nomi"));
        }
        if (recentDomains != null)
        {
            foreach (string dom in recentDomains)
            {
                if (PoolTokens.Any(t => dom.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new MinerThreatAlert("DNS", dom, 53, "Mining Pool", $"Kripto-pool domeni aniqlandi: {dom}"));
            }
        }
        return list.DistinctBy(x => (x.App, x.Remote, x.Kind)).ToList();
    }
}

// ==================== #50 Authenticode Digital Signature Verifier ====================

public sealed record SignatureInfo(bool Signed, string Publisher, string BadgeText);

public static class SignatureAuditService
{
    private static readonly ConcurrentDictionary<string, SignatureInfo> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static SignatureInfo Verify(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new SignatureInfo(false, "Noma'lum", "—");

        return Cache.GetOrAdd(exePath, p =>
        {
            try
            {
                #pragma warning disable SYSLIB0057
                using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(p));
                #pragma warning restore SYSLIB0057
                string cn = cert.GetNameInfo(X509NameType.SimpleName, false) ?? cert.Subject;
                return new SignatureInfo(true, cn, $"✓ {cn}");
            }
            catch
            {
                return new SignatureInfo(false, "Imzosiz", "⚠ Imzosiz");
            }
        });
    }
}

// ==================== #51 IP / Domain Quick Whois + Abuse Intel ====================

public sealed record IpIntelResult(string Query, string Ip, string Country, string City, string Isp, string Org, string Asn, string RiskLevel, string Note);

public static class IpIntelService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static async Task<IpIntelResult> LookupAsync(string target)
    {
        string q = (target ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q)) return new IpIntelResult("", "", "", "", "", "", "", "—", "IP yoki domen kiriting");
        try
        {
            string url = $"http://ip-api.com/json/{Uri.EscapeDataString(q)}?fields=status,message,country,city,isp,org,as,proxy,hosting,query";
            string json = await Http.GetStringAsync(url).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("status", out var st) && st.GetString() != "success")
                return new IpIntelResult(q, "", "", "", "", "", "", "Noma'lum", r.TryGetProperty("message", out var m) ? m.GetString() ?? "Topilmadi" : "Topilmadi");

            string ip = r.TryGetProperty("query", out var qi) ? qi.GetString() ?? q : q;
            string cc = r.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
            string city = r.TryGetProperty("city", out var ci) ? ci.GetString() ?? "" : "";
            string isp = r.TryGetProperty("isp", out var isv) ? isv.GetString() ?? "" : "";
            string org = r.TryGetProperty("org", out var o) ? o.GetString() ?? "" : "";
            string asn = r.TryGetProperty("as", out var a) ? a.GetString() ?? "" : "";
            bool proxy = r.TryGetProperty("proxy", out var pr) && pr.GetBoolean();
            bool hosting = r.TryGetProperty("hosting", out var ho) && ho.GetBoolean();
            string risk = proxy ? "Yuqori (Proxy/VPN)" : hosting ? "O'rtacha (Server/Cloud)" : "Past (Oddiy ISP)";
            return new IpIntelResult(q, ip, cc, city, isp, org, asn, risk, proxy ? "Proxy/Exit node aniqlandi" : "Standart marshrut");
        }
        catch (Exception ex) { return new IpIntelResult(q, "", "", "", "", "", "", "Xato", ex.Message); }
    }
}

// ==================== #53 App Groups & #54 Per-Domain Throttle ====================

public sealed record AppGroupRule(string Name, string AppsCsv, long CapBps, bool Enabled)
{
    public List<string> Apps => (AppsCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

public sealed record DomainThrottleRule(string Domain, long CapBps, bool Enabled);

public sealed class AppGroupStore
{
    private readonly NetMeterDb _db;
    public AppGroupStore(NetMeterDb db) => _db = db;

    public List<AppGroupRule> GetAll()
    {
        var list = new List<AppGroupRule>();
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name, apps_csv, cap_bps, enabled FROM app_groups ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new AppGroupRule(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt32(3) != 0));
        }
        catch { }
        return list;
    }

    public void Upsert(AppGroupRule g)
    {
        if (string.IsNullOrWhiteSpace(g.Name)) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_groups(name, apps_csv, cap_bps, enabled) VALUES($n,$a,$c,$e)
            ON CONFLICT(name) DO UPDATE SET apps_csv=excluded.apps_csv, cap_bps=excluded.cap_bps, enabled=excluded.enabled;
            """;
        cmd.Parameters.AddWithValue("$n", g.Name.Trim());
        cmd.Parameters.AddWithValue("$a", g.AppsCsv ?? "");
        cmd.Parameters.AddWithValue("$c", Math.Max(0, g.CapBps));
        cmd.Parameters.AddWithValue("$e", g.Enabled ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public void Remove(string name)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM app_groups WHERE LOWER(name)=LOWER($n);";
        cmd.Parameters.AddWithValue("$n", name);
        cmd.ExecuteNonQuery();
    }
}

public sealed class DomainThrottleStore
{
    private readonly NetMeterDb _db;
    public DomainThrottleStore(NetMeterDb db) => _db = db;

    public List<DomainThrottleRule> GetAll()
    {
        var list = new List<DomainThrottleRule>();
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT domain, cap_bps, enabled FROM domain_throttles ORDER BY domain;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new DomainThrottleRule(r.GetString(0), r.GetInt64(1), r.GetInt32(2) != 0));
        }
        catch { }
        return list;
    }

    public void Upsert(DomainThrottleRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Domain)) return;
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO domain_throttles(domain, cap_bps, enabled) VALUES($d,$c,$e)
            ON CONFLICT(domain) DO UPDATE SET cap_bps=excluded.cap_bps, enabled=excluded.enabled;
            """;
        cmd.Parameters.AddWithValue("$d", rule.Domain.Trim().ToLowerInvariant());
        cmd.Parameters.AddWithValue("$c", Math.Max(0, rule.CapBps));
        cmd.Parameters.AddWithValue("$e", rule.Enabled ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public void Remove(string domain)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM domain_throttles WHERE LOWER(domain)=LOWER($d);";
        cmd.Parameters.AddWithValue("$d", domain);
        cmd.ExecuteNonQuery();
    }
}

// ==================== #55 1-Klik Ping Booster (TCP/NIC Optimizer) ====================

public static class PingBoosterService
{
    private const string MmcssPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    public static (bool Optimized, string StatusText) Inspect()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(MmcssPath);
            int? thr = k?.GetValue("NetworkThrottlingIndex") as int?;
            int? resp = k?.GetValue("SystemResponsiveness") as int?;
            bool opt = thr == -1 || unchecked((uint)(thr ?? 0)) == 0xFFFFFFFF;
            return (opt, opt
                ? "✓ Ping Booster faol (NetworkThrottling o'chirilgan)"
                : $"Standart Windows rejimi (Throttling={thr ?? 10}, Resp={resp ?? 20}%)");
        }
        catch { return (false, "Status o'qilmadi"); }
    }

    public static (bool Ok, string Message) ApplyBoost(bool enable)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(MmcssPath, writable: true);
            if (k == null) return (false, "Registry kaliti topilmadi.");
            if (enable)
            {
                k.SetValue("NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                k.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord);
            }
            else
            {
                k.SetValue("NetworkThrottlingIndex", 10, RegistryValueKind.DWord);
                k.SetValue("SystemResponsiveness", 20, RegistryValueKind.DWord);
            }
            try { Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(1500); } catch { }
            return (true, enable ? "✓ Ping Booster qo'llandi va DNS kesh tozalandi!" : "Standart Windows sozlamalari tiklandi.");
        }
        catch (Exception ex) { return (false, "Administrator huquqi kerak: " + ex.Message); }
    }
}

// ==================== #56 Multi-NIC Adapter Dual View ====================

public sealed record NicLiveSample(string Name, string Kind, string Ip, long LinkMbps, double DownBps, double UpBps, bool IsUp);

public sealed class MultiNicSampler
{
    private readonly Dictionary<string, (long Rx, long Tx, DateTime At)> _prev = new(StringComparer.OrdinalIgnoreCase);

    public List<NicLiveSample> Sample()
    {
        var now = DateTime.UtcNow;
        var list = new List<NicLiveSample>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool up = ni.OperationalStatus == OperationalStatus.Up;
                if (!up) continue;
                var st = ni.GetIPv4Statistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                double dBps = 0, uBps = 0;
                if (_prev.TryGetValue(ni.Id, out var p))
                {
                    double dt = Math.Max(0.2, (now - p.At).TotalSeconds);
                    dBps = Math.Max(0, (rx - p.Rx) / dt);
                    uBps = Math.Max(0, (tx - p.Tx) / dt);
                }
                _prev[ni.Id] = (rx, tx, now);

                string ip = ni.GetIPProperties().UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
                string kind = ni.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ethernet => "Ethernet",
                    NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel => "VPN/Tunnel",
                    _ => ni.NetworkInterfaceType.ToString()
                };
                list.Add(new NicLiveSample(ni.Name, kind, ip, Math.Max(0, ni.Speed / 1_000_000), dBps, uBps, up));
            }
        }
        catch { }
        return list.OrderByDescending(x => x.DownBps + x.UpBps).ThenBy(x => x.Name).ToList();
    }
}

// ==================== #57 Listening Ports Radar ====================

public sealed record ListeningPortInfo(string Protocol, string LocalAddress, int Port, string Exposure, string App);

public static class ListeningPortsService
{
    public static List<ListeningPortInfo> GetListeningPorts(IEnumerable<ActiveConnection>? activeConns = null)
    {
        var byPort = (activeConns ?? ActiveConnectionsService.GetActiveConnections())
            .GroupBy(c => c.LocalPort)
            .ToDictionary(g => g.Key, g => g.First().ProcessName);

        var list = new List<ListeningPortInfo>();
        try
        {
            var props = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var ep in props.GetActiveTcpListeners())
            {
                string addr = ep.Address.ToString();
                bool pub = addr is "0.0.0.0" or "::";
                string app = byPort.TryGetValue(ep.Port, out var a) ? a : "System/Service";
                list.Add(new ListeningPortInfo("TCP", addr, ep.Port, pub ? "Tashqi (0.0.0.0)" : "Lokal (127.0.0.1)", app));
            }
            foreach (var ep in props.GetActiveUdpListeners().Take(40))
            {
                string addr = ep.Address.ToString();
                bool pub = addr is "0.0.0.0" or "::";
                string app = byPort.TryGetValue(ep.Port, out var a) ? a : "System/Service";
                list.Add(new ListeningPortInfo("UDP", addr, ep.Port, pub ? "Tashqi (0.0.0.0)" : "Lokal", app));
            }
        }
        catch { }
        return list.DistinctBy(x => (x.Protocol, x.LocalAddress, x.Port)).OrderBy(x => x.Port).Take(60).ToList();
    }
}

// ==================== #58 Auto-Reconnect Watchdog ====================

public static class AutoReconnectService
{
    public static (bool Attempted, string Message) TryReconnectWifi(string? ssid)
    {
        if (string.IsNullOrWhiteSpace(ssid)) return (false, "Oxirgi Wi-Fi SSID topilmadi.");
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", $"wlan connect name=\"{ssid}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            });
            string outS = p?.StandardOutput.ReadToEnd()?.Trim() ?? "";
            p?.WaitForExit(3000);
            return (true, $"Wi-Fi '{ssid}' qayta ulanmoqda: {outS}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}

// ==================== #59 Daily Allowance, #60 Weekly Trend, #61 Best Speed Hour ====================

public sealed record DailyBudgetInfo(long RemainingBytes, int RemainingDays, long DailyAllowanceBytes, long UsedTodayBytes, string Summary);
public sealed record BestTimeAdvice(string BestWindow, double AvgMbpsInWindow, string Detail);

public static class ProAnalyticsExtras
{
    public static DailyBudgetInfo ComputeDailyBudget(AppSettings settings, UsageStore usage, DateTime now)
    {
        var (bf, bt) = settings.BillingPeriodRange(now);
        var (bd, bu) = usage.Range(bf, bt);
        var (td, tu) = usage.Range(now.Date, now.Date);
        long usedToday = td + tu;
        long usedMonth = bd + bu;
        int remDays = Math.Max(1, (bt.Date - now.Date).Days + 1);
        long remBytes = Math.Max(0, settings.PlanLimitBytes - usedMonth);
        long dailyAllow = remBytes / remDays;
        string summary = !settings.DataPlanEnabled || settings.PlanLimitBytes <= 0
            ? "Tarif limiti belgilanmagan"
            : remBytes == 0
                ? "⚠ Oylik tarif limiti tugadi!"
                : $"Kunlik byudjet: {Format.Volume(dailyAllow, StatsUnit.GB)}/kun ({remDays} kun qoldi)";
        return new DailyBudgetInfo(remBytes, remDays, dailyAllow, usedToday, summary);
    }

    public static Dictionary<string, double> ComputeWeeklyTrends(AppUsageStore appUsage, DateTime today)
    {
        var cur = appUsage.Range(today.AddDays(-6), today).Apps.ToDictionary(a => a.Name, a => a.Total, StringComparer.OrdinalIgnoreCase);
        var prev = appUsage.Range(today.AddDays(-13), today.AddDays(-7)).Apps.ToDictionary(a => a.Name, a => a.Total, StringComparer.OrdinalIgnoreCase);
        var trends = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, val) in cur)
        {
            if (prev.TryGetValue(name, out long pv) && pv > 1024 * 1024)
                trends[name] = Math.Round((val - pv) * 100.0 / pv, 0);
            else if (val > 5 * 1024 * 1024)
                trends[name] = 100;
        }
        return trends;
    }

    public static BestTimeAdvice RecommendBestSpeedWindow(List<SpeedTestRecord> tests, UsageStore usage)
    {
        if (tests.Count >= 3)
        {
            var byBlock = tests.GroupBy(t => (t.TestedUtc.ToLocalTime().Hour / 4) * 4)
                .Select(g => (StartHour: g.Key, Avg: g.Average(x => x.DownMbps)))
                .OrderByDescending(x => x.Avg).First();
            string win = $"{byBlock.StartHour:00}:00–{(byBlock.StartHour + 4) % 24:00}:00";
            return new BestTimeAdvice(win, Math.Round(byBlock.Avg, 1), $"Tezlik testlari bo'yicha eng yuqori o'rtacha tezlik ({byBlock.Avg:0.#} Mbps) {win} oralig'ida.");
        }

        // Tezlik testi kam bo'lsa 7x24 matritsadan eng bo'sh 4 soatlik oynani tavsiya qilamiz
        var mat = usage.WeeklyHourMatrix(14);
        long bestSum = long.MaxValue;
        int bestStart = 2;
        for (int start = 0; start < 24; start += 4)
        {
            long s = 0;
            for (int d = 0; d < 7; d++)
                for (int h = 0; h < 4; h++)
                    s += mat[d, (start + h) % 24];
            if (s < bestSum) { bestSum = s; bestStart = start; }
        }
        string w = $"{bestStart:00}:00–{(bestStart + 4) % 24:00}:00";
        return new BestTimeAdvice(w, 0, $"Tarmog'ingiz eng bo'sh va barqaror vaqt: {w} (katta fayllar yuklash uchun ideal).");
    }
}

// ==================== #62 Session Traffic Tagging ====================

public sealed record TrafficSessionRecord(long Id, string Name, DateTime StartedUtc, DateTime EndedUtc, long DownBytes, long UpBytes, string TopApps)
{
    public long Total => DownBytes + UpBytes;
}

public sealed class SessionTagStore
{
    private readonly NetMeterDb _db;
    public SessionTagStore(NetMeterDb db) => _db = db;

    public void Save(string name, DateTime startedUtc, DateTime endedUtc, long downBytes, long upBytes, string topApps)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO traffic_sessions(name, started_utc, ended_utc, down_bytes, up_bytes, top_apps) VALUES($n,$s,$e,$d,$u,$t);";
        cmd.Parameters.AddWithValue("$n", string.IsNullOrWhiteSpace(name) ? "Sessiya" : name.Trim());
        cmd.Parameters.AddWithValue("$s", startedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$e", endedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$d", Math.Max(0, downBytes));
        cmd.Parameters.AddWithValue("$u", Math.Max(0, upBytes));
        cmd.Parameters.AddWithValue("$t", topApps ?? "");
        cmd.ExecuteNonQuery();
    }

    public List<TrafficSessionRecord> Recent(int limit = 25)
    {
        var list = new List<TrafficSessionRecord>();
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, started_utc, ended_utc, down_bytes, up_bytes, top_apps FROM traffic_sessions ORDER BY id DESC LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime.TryParse(r.GetString(2), null, DateTimeStyles.RoundtripKind, out var s);
                DateTime.TryParse(r.GetString(3), null, DateTimeStyles.RoundtripKind, out var e);
                list.Add(new TrafficSessionRecord(r.GetInt64(0), r.GetString(1), s, e, r.GetInt64(4), r.GetInt64(5), r.GetString(6)));
            }
        }
        catch { }
        return list;
    }
}

// ==================== #63 Process CPU % & RAM MB Monitor ====================

public sealed record ProcResourceInfo(double CpuPercent, double RamMb);

public sealed class ProcessResourceMonitor
{
    private Dictionary<string, (TimeSpan Cpu, DateTime At)> _lastCpu = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ProcResourceInfo> _cached = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastScan = DateTime.MinValue;
    private readonly object _lock = new();

    public ProcResourceInfo Get(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return new ProcResourceInfo(0, 0);
        lock (_lock)
        {
            if ((DateTime.UtcNow - _lastScan).TotalSeconds >= 2.5) RefreshLocked();
            return _cached.TryGetValue(appName, out var info) ? info : new ProcResourceInfo(0, 0);
        }
    }

    private void RefreshLocked()
    {
        var now = DateTime.UtcNow;
        _lastScan = now;
        var nextCpu = new Dictionary<string, (TimeSpan Cpu, DateTime At)>(StringComparer.OrdinalIgnoreCase);
        var aggCpu = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        var aggRam = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName;
                    aggRam[n] = aggRam.GetValueOrDefault(n) + p.WorkingSet64;
                    aggCpu[n] = aggCpu.GetValueOrDefault(n) + p.TotalProcessorTime;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }

        int cores = Math.Max(1, Environment.ProcessorCount);
        var nextCache = new Dictionary<string, ProcResourceInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, ramBytes) in aggRam)
        {
            double cpuPct = 0;
            if (aggCpu.TryGetValue(name, out var cpu))
            {
                if (_lastCpu.TryGetValue(name, out var prev))
                {
                    double dtMs = Math.Max(100, (now - prev.At).TotalMilliseconds);
                    cpuPct = Math.Clamp((cpu - prev.Cpu).TotalMilliseconds / (dtMs * cores) * 100.0, 0, 100);
                }
                nextCpu[name] = (cpu, now);
            }
            nextCache[name] = new ProcResourceInfo(Math.Round(cpuPct, 1), Math.Round(ramBytes / (1024.0 * 1024.0), 0));
        }
        _lastCpu = nextCpu;
        _cached = nextCache;
    }
}

// ==================== #64 Auto Monthly Report Archiver ====================

public static class MonthlyReportArchiver
{
    public static string ArchiveDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NetMeter-Reports");

    public static string? EnsurePreviousMonthArchived(UsageStore usage, AppUsageStore appUsage, AppSettings settings, NetMeterDb db)
    {
        if (!settings.AutoMonthlyReportEnabled) return null;
        var prevMonth = DateTime.Today.AddMonths(-1);
        Directory.CreateDirectory(ArchiveDir);
        string file = Path.Combine(ArchiveDir, $"NetMeter-{prevMonth:yyyy-MM}.html");
        if (File.Exists(file)) return null;

        DateTime from = new(prevMonth.Year, prevMonth.Month, 1);
        DateTime to = from.AddMonths(1).AddDays(-1);
        var days = usage.Daily(400).Where(d => d.Start >= from && d.Start <= to).ToList();
        if (days.Count == 0) return null;
        var apps = appUsage.Range(from, to).Apps;
        var tests = new SpeedHistoryStore(db).Recent(30);
        var isp = AdvancedAnalyticsService.BuildIspPassport(settings.IspName, settings.IspPromisedDownMbps, settings.IspPromisedUpMbps, tests, 100, 0);
        string html = AdvancedAnalyticsService.GenerateHtmlReport(DateTime.Now, days, apps, 100, new(), new ShieldSavingsInfo(0, 0, 0), isp, settings);
        File.WriteAllText(file, html, new UTF8Encoding(false));
        return file;
    }
}

// ==================== #69 Telegram & Discord Webhook Notifier ====================

public static class WebhookNotifierService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static async Task<(bool Ok, string Message)> SendAsync(AppSettings settings, string title, string message, bool forceTest = false)
    {
        if (!forceTest && !settings.WebhookEnabled) return (false, "Webhook o'chiq");
        string full = $"⚡ NetMeter: {title}\n{message}";
        bool sent = false;
        string lastErr = "Token yoki Webhook URL kiritilmagan";

        if (!string.IsNullOrWhiteSpace(settings.TelegramBotToken) && !string.IsNullOrWhiteSpace(settings.TelegramChatId))
        {
            try
            {
                string url = $"https://api.telegram.org/bot{settings.TelegramBotToken.Trim()}/sendMessage";
                string payload = JsonSerializer.Serialize(new { chat_id = settings.TelegramChatId.Trim(), text = full });
                using var resp = await Http.PostAsync(url, new StringContent(payload, Encoding.UTF8, "application/json")).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode) sent = true;
                else lastErr = $"Telegram HTTP {(int)resp.StatusCode}";
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }

        if (!string.IsNullOrWhiteSpace(settings.WebhookUrl) && settings.WebhookUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                string payload = JsonSerializer.Serialize(new { content = full });
                using var resp = await Http.PostAsync(settings.WebhookUrl.Trim(), new StringContent(payload, Encoding.UTF8, "application/json")).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode) sent = true;
                else lastErr = $"Webhook HTTP {(int)resp.StatusCode}";
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }

        return sent ? (true, "✓ Xabar muvaffaqiyatli yuborildi!") : (false, lastErr);
    }
}

// ==================== #70 Multi-PC LAN Fleet Sync ====================

public sealed record LanFleetPeerStatus(string PeerUrl, bool Online, string Down, string Up, string Profile, long ShieldBlocked, string Error);

public static class LanFleetService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2.5) };

    public static async Task<List<LanFleetPeerStatus>> PollPeersAsync(string peersCsv)
    {
        var urls = (peersCsv ?? "").Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tasks = urls.Take(8).Select(async raw =>
        {
            try
            {
                string u = raw.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? raw : "http://" + raw;
                var uri = new Uri(u);
                string token = "";
                if (!string.IsNullOrEmpty(uri.Query))
                {
                    foreach (var p in uri.Query.TrimStart('?').Split('&'))
                    {
                        var kv = p.Split('=', 2);
                        if (kv.Length == 2 && kv[0] == "t") token = kv[1];
                    }
                }
                string api = $"{uri.Scheme}://{uri.Authority}/api/status?t={Uri.EscapeDataString(token)}";
                string json = await Http.GetStringAsync(api).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                return new LanFleetPeerStatus(
                    uri.Authority, true,
                    r.TryGetProperty("down", out var d) ? d.GetString() ?? "0" : "0",
                    r.TryGetProperty("up", out var up) ? up.GetString() ?? "0" : "0",
                    r.TryGetProperty("profile", out var pr) ? pr.GetString() ?? "Normal" : "Normal",
                    r.TryGetProperty("shieldBlocked", out var sb) ? sb.GetInt64() : 0,
                    "");
            }
            catch (Exception ex)
            {
                return new LanFleetPeerStatus(raw, false, "—", "—", "Offline", 0, ex.Message);
            }
        });
        return (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
    }
}
