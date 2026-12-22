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
    GatewayRouterInfo Gateway,
    List<string>? DetectedProblems = null,
    double MeasuredDownMbps = 0,
    int InternetPingMs = -1,
    int InternetJitterMs = 0,
    int InternetLossPct = 0,
    int BufferbloatDeltaMs = 0,
    double MeasuredUpMbps = 0,
    int PathMtuBytes = 1500);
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

    // ==================== Net.Doctor: Tanqidiy va Haqiqiy 6-Bosqichli Diagnostika ====================

    private static (int SignalPct, string RadioType, string Ssid) ReadWifiDetails()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            });
            if (p == null) return (-1, "", "");
            string outp = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1500);
            var mSig = System.Text.RegularExpressions.Regex.Match(outp, @"^\s*(?:Signal|Сигнал)\s*:\s*(\d+)%", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var mRad = System.Text.RegularExpressions.Regex.Match(outp, @"^\s*(?:Radio type|Тип радио)\s*:\s*(.+)$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var mSsid = System.Text.RegularExpressions.Regex.Match(outp, @"^\s*SSID\s*:\s*(.+)$", System.Text.RegularExpressions.RegexOptions.Multiline);
            int sig = mSig.Success && int.TryParse(mSig.Groups[1].Value, out int v) ? v : -1;
            return (sig, mRad.Success ? mRad.Groups[1].Value.Trim() : "", mSsid.Success ? mSsid.Groups[1].Value.Trim() : "");
        }
        catch { return (-1, "", ""); }
    }

    private static async Task<(double DownMbps, double UpMbps, int LoadedPingMs)> ProbeSpeedAndBufferbloatAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5.5));
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5.0) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NetMeter-Doctor/6.3");

            var loadedPings = new List<int>();
            var pingLoop = Task.Run(async () =>
            {
                for (int i = 0; i < 6 && !cts.IsCancellationRequested; i++)
                {
                    await Task.Delay(350, cts.Token).ConfigureAwait(false);
                    int ms = await PingOnceMsAsync("1.1.1.1", 1000).ConfigureAwait(false);
                    if (ms > 0) loadedPings.Add(ms);
                }
            }, cts.Token);

            // 1) Real Download (2.2s)
            var sw = Stopwatch.StartNew();
            long totalDown = 0;
            try
            {
                using var resp = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=12000000",
                    System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    byte[] buf = new byte[65536];
                    while (!cts.IsCancellationRequested && sw.Elapsed.TotalSeconds < 2.2)
                    {
                        int n = await stream.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                        if (n <= 0) break;
                        totalDown += n;
                    }
                }
            }
            catch { }
            sw.Stop();
            double downMbps = sw.Elapsed.TotalSeconds > 0.2 && totalDown > 0
                ? (totalDown * 8.0) / (sw.Elapsed.TotalSeconds * 1_000_000.0) : 0;

            // 2) Real Upload (2 MB Cloudflare __up — Telegram kabi upload muammolarini aniqlaydi!)
            double upMbps = 0;
            try
            {
                byte[] payload = new byte[2 * 1024 * 1024];
                Random.Shared.NextBytes(payload);
                var swUp = Stopwatch.StartNew();
                using var content = new System.Net.Http.ByteArrayContent(payload);
                using var upResp = await http.PostAsync("https://speed.cloudflare.com/__up", content, cts.Token).ConfigureAwait(false);
                swUp.Stop();
                if (upResp.IsSuccessStatusCode && swUp.Elapsed.TotalSeconds > 0.05)
                    upMbps = (payload.Length * 8.0) / (swUp.Elapsed.TotalSeconds * 1_000_000.0);
            }
            catch { }

            cts.Cancel();
            try { await pingLoop.ConfigureAwait(false); } catch { }
            int loadedAvg = loadedPings.Count > 0 ? (int)Math.Round(loadedPings.Average()) : -1;
            return (Math.Round(downMbps, 1), Math.Round(upMbps, 1), loadedAvg);
        }
        catch { return (0, 0, -1); }
    }

    /// <summary>Path MTU tekshiruvi (DontFragment=true): PPPoE/ISP fragmentatsiya muammolarini aniqlaydi.</summary>
    private static async Task<int> ProbePathMtuAsync(CancellationToken ct)
    {
        int[] payloads = { 1472, 1464, 1452, 1420, 1380, 1280 };
        foreach (int pSize in payloads)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var ping = new Ping();
                var opts = new PingOptions(64, dontFragment: true);
                var rep = await ping.SendPingAsync("1.1.1.1", 900, new byte[pSize], opts).ConfigureAwait(false);
                if (rep.Status == IPStatus.Success) return pSize + 28;
            }
            catch { }
        }
        return 1500;
    }

    public static async Task<FullDoctorReport> RunFullDoctorAsync(
        bool killSwitchActive,
        bool winDivertActive,
        List<ActiveConnection> liveConns,
        CancellationToken ct = default,
        Action<int, string>? onProgress = null)
    {
        var checks = new List<FullDoctorCheck>();
        var problems = new List<string>();
        int score = 100;
        onProgress?.Invoke(12, "1/7 Adapter, Ethernet link va Wi-Fi signali tekshirilmoqda...");

        // 1. Adapter, Link Speed & Wi-Fi Signal % (Tanqidiy fizik tekshiruv)
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                              && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        string localIp = up?.GetIPProperties().UnicastAddresses
            .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
        string? gw = up?.GetIPProperties().GatewayAddresses
            .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        bool isWifi = up?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        (int SignalPct, string RadioType, string Ssid) wifi = isWifi ? ReadWifiDetails() : (-1, "", "");

        if (up != null)
        {
            long mbps = Math.Max(0, up.Speed / 1_000_000);
            int pen = 0;
            string status = "Ok";
            string rec = "Fizik tarmoq liniyasi barqaror.";
            string fix = "";

            if (isWifi && wifi.SignalPct is >= 0 and < 45)
            {
                pen = 18; status = "Fail";
                rec = $"Wi-Fi signali juda zaif ({wifi.SignalPct}%) — routerga yaqinlashing yoki 5 GHz/kabelga o'ting.";
                problems.Add($"Zaif Wi-Fi signali: {wifi.SignalPct}% ({wifi.RadioType})");
            }
            else if (isWifi && wifi.SignalPct is >= 45 and < 70)
            {
                pen = 8; status = "Warn";
                rec = $"Wi-Fi signali o'rtacha ({wifi.SignalPct}%) — tezlik pasayishi va ping sakrashi mumkin.";
                problems.Add($"Wi-Fi signali o'rtacha ({wifi.SignalPct}%)");
            }
            else if (!isWifi && mbps > 0 && mbps <= 100)
            {
                pen = 10; status = "Warn";
                rec = $"Ethernet linki faqat {mbps} Mbps — Cat5e/Cat6 kabel yoki port 1 Gbps rejimda emas.";
                problems.Add($"Ethernet kabel tezligi {mbps} Mbps bilan cheklangan (1 Gbps emas)");
            }

            score -= pen;
            string extraWifi = isWifi && wifi.SignalPct >= 0 ? $" · Signal: {wifi.SignalPct}% ({wifi.RadioType})" : "";
            checks.Add(new FullDoctorCheck("adapter", "1. Adapter & Fizik Link", status, pen,
                $"{up.Name} · IP: {localIp} · Link: {(mbps > 0 ? $"{mbps} Mbps" : "Faol")}{extraWifi}", rec, fix));
        }
        else
        {
            score -= 50;
            problems.Add("Faol Wi-Fi yoki Ethernet adapteri topilmadi");
            checks.Add(new FullDoctorCheck("adapter", "1. Adapter & Fizik Link", "Fail", 50,
                "Faol Wi-Fi yoki Ethernet adapter topilmadi",
                "Wi-Fi yoqilganini yoki LAN kabel ulanganini tekshiring.", "reconnect_wifi"));
        }

        // 2. Router / Lokal LAN Barqarorligi (6x ping -> avg, jitter, loss)
        onProgress?.Invoke(26, "2/7 Lokal Router / Shlyuz 6x ping va barqarorlik sinovi...");
        int gwOkCount = 0, gwAvg = -1, gwJitter = 0;
        if (!string.IsNullOrEmpty(gw))
        {
            var gwSamples = new List<int>(6);
            for (int i = 0; i < 6 && !ct.IsCancellationRequested; i++)
            {
                int ms = await PingOnceMsAsync(gw, 700).ConfigureAwait(false);
                if (ms > 0) gwSamples.Add(ms);
            }
            gwOkCount = gwSamples.Count;
            if (gwSamples.Count > 0)
            {
                gwAvg = (int)Math.Round(gwSamples.Average());
                gwJitter = gwSamples.Count >= 2 ? gwSamples.Max() - gwSamples.Min() : 0;
            }
        }
        int gwLossPct = (int)Math.Round((6 - gwOkCount) * 100.0 / 6.0);
        if (string.IsNullOrEmpty(gw) || gwOkCount == 0)
        {
            score -= 35;
            problems.Add(string.IsNullOrEmpty(gw) ? "Routerdan shlyuz (Gateway) olinmagan" : $"Router ({gw}) pingga javob bermayapti");
            checks.Add(new FullDoctorCheck("router", "2. Router & Lokal LAN", "Fail", 35,
                string.IsNullOrEmpty(gw) ? "Shlyuz (Gateway) olinmagan" : $"Router ({gw}) javob bermayapti",
                "DHCP yangilang yoki routerni qayta yoqing.", "renew_dhcp"));
        }
        else if (gwLossPct > 0 || gwAvg > 15 || gwJitter > 10)
        {
            int pen = gwLossPct > 0 ? 18 : 10;
            score -= pen;
            problems.Add($"Lokal tarmoq/Router beqaror ({gw}: {gwAvg} ms, Jitter {gwJitter} ms, Yo'qotish {gwLossPct}%)");
            checks.Add(new FullDoctorCheck("router", "2. Router & Lokal LAN", gwLossPct > 0 ? "Fail" : "Warn", pen,
                $"{gw} · O'rt: {gwAvg} ms · Jitter: {gwJitter} ms · Yo'qotish: {gwLossPct}%",
                "Lokal tarmoqda shovqin yoki kabel muammosi bor — bo'shroq Wi-Fi kanal/kabel tekshiring.", "ping_boost"));
        }
        else
        {
            checks.Add(new FullDoctorCheck("router", "2. Router & Lokal LAN", "Ok", 0,
                $"{gw} · {gwAvg} ms (Jitter {gwJitter} ms · 0% yo'qotish)",
                "Lokal router bilan aloqa toza (ammo tashqi internet alohida baholanadi).", ""));
        }

        // 3. Multi-Domain Real DNS Benchmark
        onProgress?.Invoke(42, "3/7 DNS serverlar va 3 ta domen ochilish tezligi sinovi...");
        var dnsTargets = new[]
        {
            ("Cloudflare", "1.1.1.1"),
            ("Google DNS", "8.8.8.8"),
            ("AdGuard DNS", "94.140.14.14"),
            ("Quad9", "9.9.9.9")
        };
        var dnsBench = (await Task.WhenAll(dnsTargets.Select(async d =>
        {
            int ms = await PingOnceMsAsync(d.Item2, 1200).ConfigureAwait(false);
            return new DnsBenchmarkRow(d.Item1, d.Item2, ms, ms > 0);
        })).ConfigureAwait(false)).OrderBy(x => x.Ok ? x.LatencyMs : 9999).ToList();

        string[] probeDomains = { "cloudflare.com", "google.com", "github.com" };
        var dnsTimes = new List<long>();
        foreach (string dom in probeDomains)
        {
            var swD = Stopwatch.StartNew();
            try
            {
                var a = await Dns.GetHostAddressesAsync(dom, ct).WaitAsync(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false);
                swD.Stop();
                if (a.Length > 0) dnsTimes.Add(Math.Max(1, swD.ElapsedMilliseconds));
            }
            catch { swD.Stop(); }
        }
        int dnsAvgMs = dnsTimes.Count > 0 ? (int)Math.Round(dnsTimes.Average()) : -1;
        var fastestDns = dnsBench.FirstOrDefault(b => b.Ok);

        if (dnsTimes.Count == 0)
        {
            score -= 30;
            problems.Add("DNS tizimi domenlarni ocholmayapti (cloudflare.com / google.com / github.com)");
            checks.Add(new FullDoctorCheck("dns", "3. DNS Tezligi & Ochilishi", "Fail", 30,
                "3 ta sinov domendan birortasi ham ochilmadi",
                "DNS keshini tozalang yoki Cloudflare 1.1.1.1 ga o'ting.", "dns_cloudflare"));
        }
        else if (dnsAvgMs > 90 || dnsTimes.Count < 3)
        {
            int pen = dnsAvgMs > 160 ? 16 : 9;
            score -= pen;
            problems.Add($"DNS javobi sekin ({dnsAvgMs} ms) — saytlar kech yuklanadi");
            checks.Add(new FullDoctorCheck("dns", "3. DNS Tezligi & Ochilishi", "Warn", pen,
                $"O'rtacha resolve: {dnsAvgMs} ms ({dnsTimes.Count}/3 domen) · Eng tez server: {fastestDns?.Name ?? "1.1.1.1"} ({fastestDns?.LatencyMs ?? 0} ms)",
                "Tezroq DNS ga o'tish sahifalar ochilishini tezlashtiradi.", "dns_cloudflare"));
        }
        else
        {
            int pen = dnsAvgMs > 45 ? 4 : 0;
            score -= pen;
            checks.Add(new FullDoctorCheck("dns", "3. DNS Tezligi & Ochilishi", pen > 0 ? "Warn" : "Ok", pen,
                $"O'rtacha resolve: {dnsAvgMs} ms (3/3 domen) · Eng tez DNS: {fastestDns?.Name ?? "—"} ({fastestDns?.LatencyMs ?? 0} ms)",
                pen > 0 ? "DNS biroz sekinroq, Cloudflare 1.1.1.1 tezroq bo'lishi mumkin." : "DNS tizimi tezkor ishlamoqda.",
                pen > 0 ? "dns_cloudflare" : ""));
        }

        // 4. Haqiqiy Tashqi Internet: 8x Ping + Jitter + Packet Loss + TLS SYN + TCP Retransmit
        onProgress?.Invoke(56, "4/7 Tashqi Internet 8x Ping, Jitter, Loss va TLS/TCP sinovi...");
        var tcpSvc = new TcpQualityService();
        var tcpQual = await tcpSvc.SampleAsync("1.1.1.1", 443).ConfigureAwait(false);
        string[] extHosts = { "1.1.1.1", "8.8.8.8", "1.1.1.1", "8.8.8.8", "1.1.1.1", "8.8.8.8", "1.1.1.1", "8.8.8.8" };
        var extSamples = new List<int>(8);
        foreach (string h in extHosts)
        {
            if (ct.IsCancellationRequested) break;
            int ms = await PingOnceMsAsync(h, 1300).ConfigureAwait(false);
            if (ms > 0) extSamples.Add(ms);
        }
        int inetAvg = extSamples.Count > 0 ? (int)Math.Round(extSamples.Average()) : -1;
        int inetJitter = extSamples.Count >= 2 ? extSamples.Max() - extSamples.Min() : 0;
        int inetLoss = (int)Math.Round((extHosts.Length - extSamples.Count) * 100.0 / extHosts.Length);

        if (inetAvg <= 0 && tcpQual.HandshakeMs <= 0)
        {
            score -= 45;
            problems.Add("Tashqi internetga chiqish yo'q (100% paket yo'qotish)");
            checks.Add(new FullDoctorCheck("internet", "4. Tashqi Internet (Ping/Loss/TCP)", "Fail", 45,
                "Tashqi serverlarga (1.1.1.1 / 8.8.8.8) ulanish yo'q (100% yo'qotish)",
                killSwitchActive ? "NetMeter Kill Switch yoqiq — uni o'chiring!" : "Provayder liniyasi uzilgan yoki Firewall to'smoqda.",
                killSwitchActive ? "disable_killswitch" : "flush_dns"));
        }
        else
        {
            int pen = 0;
            if (inetAvg > 140) { pen += 32; problems.Add($"Juda yuqori tashqi ping: {inetAvg} ms (norma < 50 ms)"); }
            else if (inetAvg > 95) { pen += 22; problems.Add($"Yuqori tashqi ping: {inetAvg} ms — o'yin va jonli qo'ng'iroqlarda kechikish bor"); }
            else if (inetAvg > 65) { pen += 13; problems.Add($"O'rtacha-yuqori ping: {inetAvg} ms"); }
            else if (inetAvg > 35) { pen += 5; }

            if (inetLoss >= 25) { pen += 28; problems.Add($"Jiddiy paket yo'qotish: {inetLoss}% — aloqa uzilib-uzilib ishlayapti"); }
            else if (inetLoss > 0) { pen += 15; problems.Add($"Paket yo'qotish aniqlandi: {inetLoss}%"); }

            if (inetJitter > 35) { pen += 12; problems.Add($"Kuchli ping tebranishi (Jitter: {inetJitter} ms)"); }
            else if (inetJitter > 15) { pen += 6; problems.Add($"Ping tebranishi (Jitter: {inetJitter} ms)"); }

            if (tcpQual.RetransmitPct >= 2.5) { pen += 12; problems.Add($"TCP qayta yuborish (Retransmit) yuqori: {tcpQual.RetransmitPct:0.##}%"); }
            else if (tcpQual.RetransmitPct >= 0.8) { pen += 5; }

            pen = Math.Min(45, pen);
            score -= pen;
            string st = pen >= 22 ? "Fail" : pen >= 8 ? "Warn" : "Ok";
            string rec = st == "Ok"
                ? "Tashqi marshrut, ping va TCP sifati haqiqatan ham a'lo darajada."
                : "Kechikish/yo'qotish provayder marshruti yoki yuklamadan kelib chiqmoqda — Ping Booster / Net.Booster sinab ko'ring.";
            checks.Add(new FullDoctorCheck("internet", "4. Tashqi Internet (Ping/Loss/TCP)", st, pen,
                $"Ping: {(inetAvg > 0 ? $"{inetAvg} ms" : "—")} · Jitter: {inetJitter} ms · Loss: {inetLoss}% · TLS SYN: {tcpQual.HandshakeMs:0.#} ms · Retransmit: {tcpQual.RetransmitPct:0.##}%",
                rec, st == "Ok" ? "" : "ping_boost"));
        }

        // 5. Real Download + Upload Tezligi va Bufferbloat Sinovi
        onProgress?.Invoke(72, "5/7 Real Download + Upload tezligi va Bufferbloat o'lchanmoqda...");
        double downMbps = 0, upMbps = 0;
        int loadedPing = -1;
        int bloatDelta = 0;
        int pathMtu = 1500;
        if (inetAvg > 0 && !killSwitchActive)
        {
            (downMbps, upMbps, loadedPing) = await ProbeSpeedAndBufferbloatAsync(ct).ConfigureAwait(false);
            if (loadedPing > 0 && inetAvg > 0)
                bloatDelta = Math.Max(0, loadedPing - inetAvg);
            onProgress?.Invoke(86, "6/7 Path MTU fragmentatsiya va marshrut tekshirilmoqda...");
            pathMtu = await ProbePathMtuAsync(ct).ConfigureAwait(false);
        }

        if (killSwitchActive || inetAvg <= 0)
        {
            checks.Add(new FullDoctorCheck("throughput", "5. Tezlik (↓/↑) & Bufferbloat", "Fail", 0,
                "Internet uzilgani sababli tezlik o'lchanmadi",
                "Avval tashqi internet aloqasini tiklang.", ""));
        }
        else
        {
            int pen = 0;
            if (downMbps > 0 && downMbps < 15) { pen += 18; problems.Add($"Yuklab olish tezligi past: {downMbps:0.#} Mbit/s"); }
            else if (downMbps >= 15 && downMbps < 50) { pen += 9; problems.Add($"Yuklab olish tezligi o'rtacha: {downMbps:0.#} Mbit/s"); }
            else if (downMbps >= 50 && downMbps < 100) { pen += 3; }

            if (upMbps > 0 && upMbps < 8) { pen += 12; problems.Add($"Yuborish (Upload) tezligi past: {upMbps:0.#} Mbit/s — Telegram/bulutga yuklash sekin bo'ladi"); }
            else if (upMbps >= 8 && upMbps < 25) { pen += 5; problems.Add($"Yuborish (Upload) o'rtacha: {upMbps:0.#} Mbit/s"); }

            if (bloatDelta >= 90) { pen += 16; problems.Add($"Kuchli Bufferbloat: yuklama paytida ping +{bloatDelta} ms oshdi ({inetAvg} → {loadedPing} ms)"); }
            else if (bloatDelta >= 35) { pen += 8; problems.Add($"O'rtacha Bufferbloat: yuklama ostida ping +{bloatDelta} ms oshdi"); }

            if (pathMtu < 1460) { pen += 6; problems.Add($"Past Path MTU ({pathMtu} B) — paketlar bo'linib (fragmentatsiya) upload tezligini tushirmoqda"); }

            score -= pen;
            string st = pen >= 16 ? "Fail" : pen >= 7 ? "Warn" : "Ok";
            string spdStr = $"↓ {(downMbps > 0 ? $"{downMbps:0.#}" : "—")} / ↑ {(upMbps > 0 ? $"{upMbps:0.#}" : "—")} Mbit/s";
            string bloatStr = loadedPing > 0 ? $"+{bloatDelta} ms ({inetAvg}→{loadedPing} ms)" : "—";
            checks.Add(new FullDoctorCheck("throughput", "5. Tezlik (↓/↑), Bufferbloat & MTU", st, pen,
                $"{spdStr} · Bufferbloat: {bloatStr} · Path MTU: {pathMtu} B",
                bloatDelta >= 35 || upMbps < 20 ? "Upload/yuklama barqarorligi uchun Net.Booster da BBRv2 + Fokus Liniyasi + Anti-Bufferbloat ni yoqing."
                    : "Download/Upload tezligi, MTU va yuklama barqarorligi yuqori.",
                bloatDelta >= 35 || downMbps < 50 || upMbps < 20 ? "ping_boost" : ""));
        }

        // 6. Xavfsizlik, Windows Stack & Router UPnP
        onProgress?.Invoke(94, "7/7 Xavfsizlik, ARP, Windows TCP steki va Router UPnP...");
        var arp = new ArpGuardService().CheckNow();
        var encAudit = EncryptionAuditService.Evaluate(liveConns);
        var boost = PingBoosterService.Inspect();
        var gwInfo = await GatewayInfoService.QueryAsync(ct).ConfigureAwait(false);

        if (killSwitchActive)
        {
            score -= 25;
            problems.Add("NetMeter Kill Switch yoqiq — internet to'silgan");
            checks.Add(new FullDoctorCheck("security", "6. Xavfsizlik & Tizim Optimizatsiyasi", "Fail", 25,
                "Kill Switch YOQIQ — barcha trafik to'silgan",
                "Internetni qayta ochish uchun Kill Switch ni o'chiring.", "disable_killswitch"));
        }
        else if (!arp.Safe)
        {
            score -= 20;
            problems.Add("ARP Spoofing / Wi-Fi Evil Twin xavfi aniqlandi!");
            checks.Add(new FullDoctorCheck("security", "6. Xavfsizlik & Tizim Optimizatsiyasi", "Fail", 20,
                arp.AlertMessage,
                "Begona Wi-Fi dan uziling va Paranoia rejimini yoqing.", "enable_paranoia"));
        }
        else
        {
            int pen = 0;
            if (encAudit.PlaintextCount > 3) { pen += 5; problems.Add($"{encAudit.PlaintextCount} ta shifrlanmagan ochiq HTTP:80 ulanish faol"); }
            if (!boost.Optimized) { pen += 4; problems.Add("Windows TCP/NIC cheklovi (NetworkThrottling) o'chirilmagan"); }
            score -= pen;
            checks.Add(new FullDoctorCheck("security", "6. Xavfsizlik & Tizim Optimizatsiyasi", pen > 0 ? "Warn" : "Ok", pen,
                $"ARP toza · TLS: {encAudit.HygieneScore}% · {boost.StatusText} · Router: {(gwInfo.Found ? gwInfo.ModelName : "Standart")}",
                !boost.Optimized ? "Ping Booster yoki Net.Booster orqali Windows tarmoq cheklovini olib tashlang." : "Xavfsizlik va Windows tarmoq steki yaxshi sozlangan.",
                !boost.Optimized ? "ping_boost" : ""));
        }

        score = Math.Clamp(score, 0, 100);
        // Haqiqiy qattiq baholash (A+ faqat >=95: <35ms ping, 0% loss, >=100 Mbps, bufferbloat yo'q!)
        string grade = score >= 95 ? "A+" : score >= 85 ? "A" : score >= 70 ? "B" : score >= 55 ? "C" : score >= 35 ? "D" : "F";

        string rootTitle, rootDetail;
        if (killSwitchActive)
        {
            rootTitle = "Kill Switch internetni to'sib turibdi";
            rootDetail = "NetMeter Kill Switch yoqiq. Pastdagi 1-klik tugma bilan uni o'chirsangiz internet darhol qaytadi.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "adapter")?.Status == "Fail")
        {
            rootTitle = "Tarmoq adapteri / Wi-Fi muammosi";
            rootDetail = checks.First(c => c.Id == "adapter").Recommendation;
        }
        else if (checks.FirstOrDefault(c => c.Id == "router")?.Status == "Fail")
        {
            rootTitle = "Muammo lokal Router / Wi-Fi da";
            rootDetail = checks.First(c => c.Id == "router").Recommendation;
        }
        else if (checks.FirstOrDefault(c => c.Id == "dns")?.Status == "Fail" && checks.FirstOrDefault(c => c.Id == "internet")?.Status != "Fail")
        {
            rootTitle = "Internet bor, lekin DNS ishlamayapti";
            rootDetail = "IP darajasida aloqa mavjud, ammo domenlar ochilmayapti. 1 klikda Cloudflare 1.1.1.1 ga o'ting.";
        }
        else if (checks.FirstOrDefault(c => c.Id == "internet")?.Status == "Fail" && inetAvg <= 0)
        {
            rootTitle = "Muammo Provayder (ISP) tomonida";
            rootDetail = "Router bilan aloqa bor, lekin tashqi internetga chiqish yo'q (100% yo'qotish).";
        }
        else if (problems.Count > 0)
        {
            var topIssue = checks.OrderByDescending(c => c.ScorePenalty).First();
            rootTitle = $"Real muammolar aniqlandi ({problems.Count} ta) — Baho {grade}";
            rootDetail = $"Eng katta ta'sir: {topIssue.Title} (−{topIssue.ScorePenalty} ball). {problems[0]}";
        }
        else
        {
            rootTitle = "Tarmoq haqiqatan ham a'lo darajada!";
            rootDetail = $"Ping {inetAvg} ms, 0% yo'qotish, {downMbps:0.#} Mbit/s, bufferbloat minimal (Baho: {grade}, {score}/100).";
        }

        onProgress?.Invoke(100, "Tahlil yakunlandi.");
        return new FullDoctorReport(DateTime.UtcNow, score, grade, rootTitle, rootDetail, checks, dnsBench, tcpQual, arp, encAudit, gwInfo,
            problems, downMbps, inetAvg, inetJitter, inetLoss, bloatDelta, upMbps, pathMtu);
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
