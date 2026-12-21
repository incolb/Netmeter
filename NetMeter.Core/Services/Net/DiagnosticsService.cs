using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrafficMonitor.Services.Net;

public sealed record TracerouteHop(int Hop, string Ip, string Hostname, int PingMs, bool TimedOut);
public sealed record DoctorStepResult(string Step, bool Ok, string Detail, int LatencyMs = -1);
public sealed record DnsBenchmarkRow(string Name, string Ip, int LatencyMs, bool Ok);
public sealed record FullDoctorCheck(string Id, string Title, string Status, int ScorePenalty, string Detail, string Recommendation, string FixActionId);
public sealed record FullDoctorReport(
    DateTime CheckedUtc,
    int HealthScore,
    string Grade,
    string RootCauseTitle,
    string RootCauseDetail,
    List<FullDoctorCheck> Checks,
    List<DnsBenchmarkRow> DnsBenchmarks,
    TcpQualitySnapshot TcpQuality,
    ArpGuardStatus ArpStatus,
    EncryptionAuditReport EncryptionAudit,
    GatewayRouterInfo Gateway);
public sealed record GameServerPingResult(string Game, string Region, string Host, int PingMs, int JitterMs, int LossPercent, bool IsBest);
public sealed record VpnStatusInfo(bool IsConnected, string AdapterName, string VpnIp, bool IsMetered, string WifiSsid);

/// <summary>
/// Pro Tarmoq Diagnostikasi:
/// - Visual Multi-Hop Traceroute (TTL=1..18)
/// - 1-Klik Network Doctor (Adapter -> Gateway -> DNS -> Internet + DNS flush / IP renew)
/// - Game Server Ping Radar (CS2, Dota 2, Valorant, PUBG, Fortnite, Telegram — Best Server Finder)
/// - VPN & Hotspot (Metered SSID) detektori
/// </summary>
public static class DiagnosticsService
{
    public static async Task<List<TracerouteHop>> RunTracerouteAsync(string target, int maxHops = 16, CancellationToken ct = default)
    {
        var hops = new List<TracerouteHop>();
        IPAddress? destIp;
        try
        {
            if (!IPAddress.TryParse(target.Trim(), out destIp))
                destIp = (await Dns.GetHostAddressesAsync(target.Trim(), ct).ConfigureAwait(false))
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch { return hops; }
        if (destIp == null) return hops;

        byte[] buf = new byte[32];
        for (int ttl = 1; ttl <= maxHops && !ct.IsCancellationRequested; ttl++)
        {
            using var ping = new Ping();
            var opts = new PingOptions(ttl, dontFragment: true);
            try
            {
                var sw = Stopwatch.StartNew();
                var rep = await ping.SendPingAsync(destIp, 900, buf, opts).ConfigureAwait(false);
                sw.Stop();
                if (rep.Status is IPStatus.Success or IPStatus.TtlExpired)
                {
                    string ip = rep.Address?.ToString() ?? "*";
                    string host = "";
                    try
                    {
                        var he = await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(220), ct).ConfigureAwait(false);
                        if (he.HostName != ip) host = he.HostName;
                    }
                    catch { }
                    hops.Add(new TracerouteHop(ttl, ip, host, Math.Max(1, (int)sw.ElapsedMilliseconds), false));
                    if (rep.Status == IPStatus.Success || ip == destIp.ToString()) break;
                }
                else
                {
                    hops.Add(new TracerouteHop(ttl, "*", "", -1, true));
                }
            }
            catch
            {
                hops.Add(new TracerouteHop(ttl, "*", "", -1, true));
            }
        }
        return hops;
    }

    public static async Task<List<DoctorStepResult>> RunNetworkDoctorAsync(CancellationToken ct = default)
    {
        var steps = new List<DoctorStepResult>();

        // 1. Faol adapter
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                              && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        steps.Add(up != null
            ? new DoctorStepResult("Adapter", true, $"{up.Name} ({up.Speed / 1_000_000} Mbps)")
            : new DoctorStepResult("Adapter", false, "No active network adapter"));

        // 2. Router / Gateway
        string? gw = up?.GetIPProperties().GatewayAddresses
            .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        if (!string.IsNullOrEmpty(gw))
        {
            int gwMs = await PingOnceMsAsync(gw, 1000).ConfigureAwait(false);
            steps.Add(gwMs > 0
                ? new DoctorStepResult("Router", true, $"{gw} ({gwMs} ms)", gwMs)
                : new DoctorStepResult("Router", false, $"{gw} unreachable"));
        }
        else
        {
            steps.Add(new DoctorStepResult("Router", false, "No default gateway"));
        }

        // 3. DNS Resolution
        var swDns = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync("cloudflare.com", ct).WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            swDns.Stop();
            steps.Add(addrs.Length > 0
                ? new DoctorStepResult("DNS", true, $"OK ({swDns.ElapsedMilliseconds} ms)", (int)swDns.ElapsedMilliseconds)
                : new DoctorStepResult("DNS", false, "Empty DNS response"));
        }
        catch (Exception ex)
        {
            steps.Add(new DoctorStepResult("DNS", false, ex.Message));
        }

        // 4. Internet (1.1.1.1)
        int inetMs = await PingOnceMsAsync("1.1.1.1", 1500).ConfigureAwait(false);
        steps.Add(inetMs > 0
            ? new DoctorStepResult("Internet", true, $"1.1.1.1 ({inetMs} ms)", inetMs)
            : new DoctorStepResult("Internet", false, "1.1.1.1 unreachable"));

        return steps;
    }

    public static string RepairNetworkQuick()
    {
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(3000);
            return "DNS cache flushed";
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static readonly (string Game, string Region, string Host)[] GameServers =
    {
        ("CS2 / Steam", "Europe (Frankfurt)", "155.133.226.68"),
        ("CS2 / Steam", "Russia (Stockholm)", "155.133.252.66"),
        ("CS2 / Steam", "Dubai (UAE)", "185.25.183.1"),
        ("Dota 2", "Europe East (Vienna)", "146.66.155.1"),
        ("Dota 2", "Russia", "146.66.156.1"),
        ("Valorant", "Europe (Frankfurt)", "162.249.72.1"),
        ("Valorant", "Turkey (Istanbul)", "162.249.72.15"),
        ("PUBG", "Europe (Frankfurt)", "3.120.0.1"),
        ("PUBG", "Singapore", "13.228.0.1"),
        ("Telegram", "DC2 (Amsterdam)", "149.154.167.51"),
        ("Telegram", "DC4 (Europe)", "149.154.167.91"),
        ("Cloudflare", "Nearest Edge", "1.1.1.1"),
    };

    public static async Task<List<GameServerPingResult>> ScanGameServersAsync(CancellationToken ct = default)
    {
        var tasks = GameServers.Select(async s =>
        {
            var samples = new List<int>(3);
            for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
            {
                int ms = await PingOnceMsAsync(s.Host, 900).ConfigureAwait(false);
                if (ms > 0) samples.Add(ms);
            }
            int loss = (int)Math.Round((3 - samples.Count) * 100.0 / 3.0);
            int avg = samples.Count > 0 ? (int)Math.Round(samples.Average()) : -1;
            int jitter = samples.Count >= 2 ? samples.Max() - samples.Min() : 0;
            return new GameServerPingResult(s.Game, s.Region, s.Host, avg, jitter, loss, false);
        });

        var raw = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
        var bestPerGame = raw.Where(r => r.PingMs > 0)
            .GroupBy(r => r.Game)
            .ToDictionary(g => g.Key, g => g.MinBy(x => x.PingMs)!.Region);

        return raw.Select(r => r with
        {
            IsBest = bestPerGame.TryGetValue(r.Game, out var bestReg) && bestReg == r.Region && r.PingMs > 0
        }).ToList();
    }

    private static readonly string[] VpnKeywords =
    {
        "wireguard", "openvpn", "wintun", "tap-windows", "nordlynx", "proton", "mullvad",
        "amnezia", "tailscale", "zerotier", "expressvpn", "surfshark", "outline", "v2ray",
        "clash", "sing-box", "vpn", "fortinet", "anyconnect", "cisco", "ppp"
    };

    public static VpnStatusInfo DetectVpnAndNetwork()
    {
        bool vpn = false;
        string vpnName = "";
        string vpnIp = "";
        string ssid = "";
        bool metered = false;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                string combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                    VpnKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal)))
                {
                    var ip = ni.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                    if (!string.IsNullOrEmpty(ip))
                    {
                        vpn = true;
                        vpnName = ni.Name;
                        vpnIp = ip;
                        break;
                    }
                }
            }
        }
        catch { }

        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            if (p != null)
            {
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(1500);
                var m = System.Text.RegularExpressions.Regex.Match(outp, @"^\s*SSID\s*:\s*(.+)$", System.Text.RegularExpressions.RegexOptions.Multiline);
                if (m.Success) ssid = m.Groups[1].Value.Trim();
            }
            if (!string.IsNullOrEmpty(ssid))
            {
                string low = ssid.ToLowerInvariant();
                if (low.Contains("iphone") || low.Contains("android") || low.Contains("redmi") ||
                    low.Contains("galaxy") || low.Contains("hotspot") || low.Contains("poco") || low.Contains("pixel"))
                    metered = true;
            }
        }
        catch { }

        return new VpnStatusInfo(vpn, vpnName, vpnIp, metered, ssid);
    }

    private static async Task<int> PingOnceMsAsync(string host, int timeoutMs)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(host, timeoutMs).ConfigureAwait(false);
            return r.Status == IPStatus.Success ? Math.Max(1, (int)r.RoundtripTime) : -1;
        }
        catch { return -1; }
    }

    // ==================== Net.Doctor: To'liq Diagnostika & Davolash ====================

    public static async Task<FullDoctorReport> RunFullDoctorAsync(
        bool killSwitchActive,
        bool winDivertActive,
        List<ActiveConnection> liveConns,
        CancellationToken ct = default)
    {
        var checks = new List<FullDoctorCheck>();
        int score = 100;

        // 1. Adapter & Link
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                              && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        string localIp = up?.GetIPProperties().UnicastAddresses
            .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
        string? gw = up?.GetIPProperties().GatewayAddresses
            .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();

        if (up != null)
        {
            long mbps = Math.Max(0, up.Speed / 1_000_000);
            bool slowLink = mbps > 0 && mbps < 50;
            int pen = slowLink ? 8 : 0;
            score -= pen;
            checks.Add(new FullDoctorCheck("adapter", "Tarmoq Adapteri", slowLink ? "Warn" : "Ok", pen,
                $"{up.Name} · IP: {localIp} · Link: {(mbps > 0 ? $"{mbps} Mbps" : "Faol")}",
                slowLink ? "Wi-Fi signali past yoki kabel 100M/1G ga ulanmagan." : "Adapter sog'lom va faol.",
                slowLink ? "renew_dhcp" : ""));
        }
        else
        {
            score -= 45;
            checks.Add(new FullDoctorCheck("adapter", "Tarmoq Adapteri", "Fail", 45,
                "Faol Wi-Fi yoki Ethernet adapter topilmadi",
                "Wi-Fi yoqilganini yoki LAN kabel ulanganini tekshiring.",
                "reconnect_wifi"));
        }

        // 2. Router / Gateway (4x ping -> avg, jitter, packet loss)
        int gwOkCount = 0, gwAvg = -1, gwJitter = 0;
        if (!string.IsNullOrEmpty(gw))
        {
            var gwSamples = new List<int>(4);
            for (int i = 0; i < 4 && !ct.IsCancellationRequested; i++)
            {
                int ms = await PingOnceMsAsync(gw, 800).ConfigureAwait(false);
                if (ms > 0) gwSamples.Add(ms);
            }
            gwOkCount = gwSamples.Count;
            if (gwSamples.Count > 0)
            {
                gwAvg = (int)Math.Round(gwSamples.Average());
                gwJitter = gwSamples.Count >= 2 ? gwSamples.Max() - gwSamples.Min() : 0;
            }
        }
        if (string.IsNullOrEmpty(gw) || gwOkCount == 0)
        {
            score -= 35;
            checks.Add(new FullDoctorCheck("router", "Router / Shlyuz", "Fail", 35,
                string.IsNullOrEmpty(gw) ? "Shlyuz (Gateway) olinmagan" : $"Router ({gw}) javob bermayapti",
                "Routerdan IP olinmadi — DHCP yangilang yoki routerni qayta yoqing.",
                "renew_dhcp"));
        }
        else if (gwOkCount < 4 || gwAvg > 25 || gwJitter > 15)
        {
            score -= 15;
            checks.Add(new FullDoctorCheck("router", "Router / Shlyuz", "Warn", 15,
                $"{gw} · O'rt: {gwAvg} ms · Jitter: {gwJitter} ms · Yo'qotish: {(4 - gwOkCount) * 25}%",
                "Lokal Wi-Fi shovqini yuqori — 5 GHz yoki bo'shroq kanalga o'ting.",
                "ping_boost"));
        }
        else
        {
            checks.Add(new FullDoctorCheck("router", "Router / Shlyuz", "Ok", 0,
                $"{gw} · {gwAvg} ms (Jitter {gwJitter} ms · 0% yo'qotish)",
                "Router bilan aloqa a'lo darajada.", ""));
        }

        // 3. DNS Resolution & Benchmark (parallel)
        var dnsTargets = new[]
        {
            ("Cloudflare", "1.1.1.1"),
            ("Google DNS", "8.8.8.8"),
            ("AdGuard DNS", "94.140.14.14"),
            ("Quad9", "9.9.9.9")
        };
        var dnsBenchTasks = dnsTargets.Select(async d =>
        {
            int ms = await PingOnceMsAsync(d.Item2, 1200).ConfigureAwait(false);
            return new DnsBenchmarkRow(d.Item1, d.Item2, ms, ms > 0);
        });
        var dnsBench = (await Task.WhenAll(dnsBenchTasks).ConfigureAwait(false)).OrderBy(x => x.Ok ? x.LatencyMs : 9999).ToList();

        var swDns = Stopwatch.StartNew();
        bool dnsOk = false;
        string dnsErr = "";
        try
        {
            var addrs = await Dns.GetHostAddressesAsync("cloudflare.com", ct).WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            swDns.Stop();
            dnsOk = addrs.Length > 0;
        }
        catch (Exception ex) { swDns.Stop(); dnsErr = ex.Message; }

        if (!dnsOk)
        {
            score -= 25;
            checks.Add(new FullDoctorCheck("dns", "DNS Tizimi", "Fail", 25,
                $"Domen ochilmadi ({dnsErr})",
                "DNS keshini tozalang yoki Cloudflare 1.1.1.1 / AdGuard DNS ga o'ting.",
                "dns_cloudflare"));
        }
        else if (swDns.ElapsedMilliseconds > 150)
        {
            score -= 10;
            checks.Add(new FullDoctorCheck("dns", "DNS Tizimi", "Warn", 10,
                $"Sekin javob: {swDns.ElapsedMilliseconds} ms (eng tez: {dnsBench.FirstOrDefault(b => b.Ok)?.Name ?? "1.1.1.1"})",
                "Tezroq DNS serverga o'tish sahifalar ochilishini tezlashtiradi.",
                "dns_cloudflare"));
        }
        else
        {
            checks.Add(new FullDoctorCheck("dns", "DNS Tizimi", "Ok", 0,
                $"Tezkor javob: {swDns.ElapsedMilliseconds} ms",
                "DNS tizimi ravon ishlamoqda.", ""));
        }

        // 4. Internet, TLS Handshake & TCP Quality
        var tcpSvc = new TcpQualityService();
        var tcpQual = await tcpSvc.SampleAsync("1.1.1.1", 443).ConfigureAwait(false);
        int inetMs = await PingOnceMsAsync("1.1.1.1", 1400).ConfigureAwait(false);
        if (inetMs <= 0) inetMs = await PingOnceMsAsync("8.8.8.8", 1400).ConfigureAwait(false);

        if (inetMs <= 0 && tcpQual.HandshakeMs <= 0)
        {
            score -= 35;
            checks.Add(new FullDoctorCheck("internet", "Internet & TCP Sifat", "Fail", 35,
                "Tashqi serverlarga (1.1.1.1 / 8.8.8.8) chiqish yo'q",
                killSwitchActive ? "NetMeter Kill Switch yoqiq — uni o'chiring!" : "Provayder ulanishi uzilgan yoki Firewall to'smoqda.",
                killSwitchActive ? "disable_killswitch" : "flush_dns"));
        }
        else if (tcpQual.RetransmitPct >= 2.5 || inetMs > 120)
        {
            score -= 12;
            checks.Add(new FullDoctorCheck("internet", "Internet & TCP Sifat", "Warn", 12,
                $"Ping: {(inetMs > 0 ? $"{inetMs} ms" : "—")} · TLS SYN: {tcpQual.HandshakeMs:0.#} ms · Retransmit: {tcpQual.RetransmitPct:0.##}%",
                tcpQual.Verdict,
                "ping_boost"));
        }
        else
        {
            checks.Add(new FullDoctorCheck("internet", "Internet & TCP Sifat", "Ok", 0,
                $"Ping: {(inetMs > 0 ? $"{inetMs} ms" : "—")} · TLS SYN: {tcpQual.HandshakeMs:0.#} ms · Retransmit: {tcpQual.RetransmitPct:0.##}%",
                tcpQual.Verdict, ""));
        }

        // 5. Xavfsizlik & Himoya (Kill Switch, ARP/Evil Twin, HTTP:80)
        var arp = new ArpGuardService().CheckNow();
        var encAudit = EncryptionAuditService.Evaluate(liveConns);
        if (killSwitchActive)
        {
            score -= 20;
            checks.Add(new FullDoctorCheck("security", "Xavfsizlik & To'siqlar", "Warn", 20,
                "Kill Switch YOQIQ — barcha trafik to'silgan",
                "Internetni qayta ochish uchun Kill Switch ni o'chiring.",
                "disable_killswitch"));
        }
        else if (!arp.Safe)
        {
            score -= 20;
            checks.Add(new FullDoctorCheck("security", "Xavfsizlik & To'siqlar", "Fail", 20,
                arp.AlertMessage,
                "Begona Wi-Fi/routerdan uziling va Paranoia rejimini yoqing.",
                "enable_paranoia"));
        }
        else if (encAudit.PlaintextCount > 3)
        {
            score -= 6;
            checks.Add(new FullDoctorCheck("security", "Xavfsizlik & To'siqlar", "Warn", 6,
                $"ARP toza · {encAudit.PlaintextCount} ta shifrlanmagan HTTP:80 ulanish (Gigiyena: {encAudit.HygieneScore}%)",
                "Ochiq HTTP:80 ulanishlarni Security bo'limidan ko'ring.", ""));
        }
        else
        {
            checks.Add(new FullDoctorCheck("security", "Xavfsizlik & To'siqlar", "Ok", 0,
                $"ARP/Wi-Fi barqaror · TLS gigiyena: {encAudit.HygieneScore}% · WinDivert: {(winDivertActive ? "Faol" : "O'chiq")}",
                "Xavfsizlik va shifrlash darajasi yuqori.", ""));
        }

        // 6. Windows Optimizatsiya & Router UPnP
        var boost = PingBoosterService.Inspect();
        var gwInfo = await GatewayInfoService.QueryAsync(ct).ConfigureAwait(false);
        if (!boost.Optimized)
        {
            score -= 4;
            checks.Add(new FullDoctorCheck("optimize", "Windows & Router Optimizatsiya", "Warn", 4,
                $"{boost.StatusText} · Router: {(gwInfo.Found ? gwInfo.ModelName : "Standart")}",
                "O'yin va video-qo'ng'iroqlar uchun 1-klik Ping Booster ni yoqish mumkin.",
                "ping_boost"));
        }
        else
        {
            checks.Add(new FullDoctorCheck("optimize", "Windows & Router Optimizatsiya", "Ok", 0,
                $"{boost.StatusText} · Router: {(gwInfo.Found ? $"{gwInfo.ModelName} ({gwInfo.ExternalIp})" : "Standart")}",
                "Windows tarmoq steki past kechikishga sozlangan.", ""));
        }

        score = Math.Clamp(score, 0, 100);
        string grade = score >= 92 ? "A+" : score >= 82 ? "A" : score >= 68 ? "B" : score >= 50 ? "C" : "D";

        // Asosiy sabab (Root Cause) xulosasi
        string rootTitle, rootDetail;
        if (killSwitchActive)
        {
            rootTitle = "Kill Switch internetni to'sib turibdi";
            rootDetail = "NetMeter Kill Switch yoqiq. Pastdagi 1-klik tugma bilan uni o'chirsangiz internet darhol qaytadi.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "adapter")?.Status == "Fail")
        {
            rootTitle = "Tarmoq adapteri ulanmagan";
            rootDetail = "Kompyuter Wi-Fi yoki Ethernet tarmog'iga ulanmagan. Kabel yoki Wi-Fi adapterini tekshiring.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "router")?.Status == "Fail")
        {
            rootTitle = "Muammo lokal Router / Wi-Fi da";
            rootDetail = "Kompyuter routerga yetib bora olmayapti. Router qayta yoqish yoki IP/DHCP yangilash tavsiya etiladi.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "dns")?.Status == "Fail" && checks.FirstOrDefault(c => c.Id == "internet")?.Status != "Fail")
        {
            rootTitle = "Internet bor, lekin DNS ishlamayapti";
            rootDetail = "IP darajasida aloqa mavjud, ammo domenlar ochilmayapti. 1 klikda Cloudflare 1.1.1.1 yoki AdGuard DNS ga o'ting.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "internet")?.Status == "Fail")
        {
            rootTitle = "Muammo Provayder (ISP) tomonida";
            rootDetail = "Router bilan aloqa bor, lekin tashqi internetga chiqish yo'q. Provayder liniyasini tekshiring yoki hisobotni yuboring.";
        }
        else if (score < 85)
        {
            var topIssue = checks.OrderByDescending(c => c.ScorePenalty).First();
            rootTitle = $"Diqqat talab: {topIssue.Title}";
            rootDetail = topIssue.Recommendation;
        }
        else
        {
            rootTitle = "Tarmog'ingiz to'liq sog'lom!";
            rootDetail = $"Barcha asosiy tugunlar barqaror ishlamoqda (Baho: {grade}, {score}/100).";
        }

        return new FullDoctorReport(DateTime.UtcNow, score, grade, rootTitle, rootDetail, checks, dnsBench, tcpQual, arp, encAudit, gwInfo);
    }

    public static (bool Ok, string Message) RepairRenewDhcp()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ipconfig", "/renew")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            p?.WaitForExit(12000);
            return (p?.ExitCode == 0, p?.ExitCode == 0 ? "✓ IP / DHCP manzil muvaffaqiyatli yangilandi." : "DHCP yangilash yakunlandi (ba'zi adapterlar o'tkazib yuborildi).");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool Ok, string Message) RepairResetWinsock()
    {
        try
        {
            using var p1 = Process.Start(new ProcessStartInfo("netsh", "winsock reset") { UseShellExecute = false, CreateNoWindow = true });
            p1?.WaitForExit(5000);
            using var p2 = Process.Start(new ProcessStartInfo("netsh", "int ip reset") { UseShellExecute = false, CreateNoWindow = true });
            p2?.WaitForExit(5000);
            bool ok = (p1?.ExitCode ?? 1) == 0;
            return (ok, ok ? "✓ Winsock va TCP/IP tiklandi (to'liq kuchga kirishi uchun PC ni qayta yoqish tavsiya etiladi)." : "Administrator huquqi talab qilinadi.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static string BuildDoctorTextReport(FullDoctorReport r)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"=== NetMeter Net.Doctor Hisoboti ({r.CheckedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}) ===");
        sb.AppendLine($"Salomatlik balli: {r.HealthScore}/100 ({r.Grade})");
        sb.AppendLine($"Tashxis: {r.RootCauseTitle} — {r.RootCauseDetail}");
        sb.AppendLine();
        foreach (var c in r.Checks)
            sb.AppendLine($"[{c.Status.ToUpperInvariant()}] {c.Title}: {c.Detail} -> {c.Recommendation}");
        sb.AppendLine();
        sb.AppendLine("DNS Serverlar:");
        foreach (var d in r.DnsBenchmarks)
            sb.AppendLine($"  - {d.Name} ({d.Ip}): {(d.Ok ? $"{d.LatencyMs} ms" : "Timeout")}");
        sb.AppendLine($"TCP Retransmit: {r.TcpQuality.RetransmitPct:0.##}% | TLS Handshake: {r.TcpQuality.HandshakeMs:0.#} ms");
        sb.AppendLine($"Router UPnP: {r.Gateway.ModelName} | Gateway: {r.Gateway.GatewayIp} | External IP: {r.Gateway.ExternalIp}");
        return sb.ToString();
    }
}
