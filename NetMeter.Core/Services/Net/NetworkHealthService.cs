using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

public sealed record NetworkHealthSnapshot(
    DateTime MeasuredUtc,
    bool IsOnline,
    int Score,
    string Grade,
    string StatusLabel,
    int AvgPingMs,
    int JitterMs,
    int PacketLossPercent,
    int DnsMs,
    List<string> Problems,
    int TlsConnectMs = -1,
    int WifiSignalPercent = -1,
    double TcpRetransmitPct = 0);

/// <summary>
/// Haqiqiy, ko'p qatlamli Tarmoq Salomatligi baholovchisi:
/// 1) Haqiqiy adapter & Wi-Fi signal %
/// 2) 4x Tashqi ICMP ping (1.1.1.1 / 8.8.8.8) -> Avg, Jitter, Loss %
/// 3) Real TCP:443 (HTTPS) ulanish tezligi (ICMP bloklangan yoki portal-tuzoq holatni tutadi!)
/// 4) Real DNS resolve tezligi
/// 5) Windows TCP Retransmission % + Kunlik uptime + Night Watch xavflari.
/// Hech qachon yolg'on 90 bermaydi!
/// </summary>
public static class NetworkHealthService
{
    public static async Task<NetworkHealthSnapshot> ProbeAsync(
        bool killSwitchActive,
        double todayUptimePercent,
        int activeCriticalAnomalies = 0,
        CancellationToken ct = default)
    {
        if (killSwitchActive)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 5, "OFF", "Kill Switch yoqiq",
                -1, 0, 100, -1,
                new List<string> { "NetMeter Kill Switch yoqiq — barcha internet trafiki to'silgan." });
        }

        // 1. Adapter va Wi-Fi Signal %
        var up = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        if (up == null)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Tarmoq uzilgan",
                -1, 0, 100, -1,
                new List<string> { "Faol Wi-Fi yoki Ethernet adapter topilmadi." });
        }

        int wifiSig = up.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? ReadWifiSignalPct() : -1;

        // 2. Real Internet 4x ping + parallel TCP:443 handshake + DNS resolve
        string[] hosts = { "1.1.1.1", "8.8.8.8", "1.1.1.1", "8.8.8.8" };
        var samples = new List<int>(4);
        var pingTask = Task.Run(async () =>
        {
            foreach (string h in hosts)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    using var p = new Ping();
                    var rep = await p.SendPingAsync(h, 1100).ConfigureAwait(false);
                    if (rep.Status == IPStatus.Success)
                        samples.Add(Math.Max(1, (int)rep.RoundtripTime));
                }
                catch { }
            }
        }, ct);

        var tlsTask = MeasureTcp443MsAsync("1.1.1.1", ct);
        var dnsTask = MeasureDnsMsAsync("cloudflare.com", ct);
        var tcpTask = new TcpQualityService().SampleAsync("1.1.1.1", 443);

        await Task.WhenAll(pingTask, tlsTask, dnsTask, tcpTask).ConfigureAwait(false);
        int tlsMs = tlsTask.Result;
        int dnsMs = dnsTask.Result;
        double retransmit = tcpTask.Result.RetransmitPct;

        // Internet butunlay uzilgan bo'lsa (na ping, na TCP:443, na DNS ishlamasa) -> 0 ball!
        if (samples.Count == 0 && tlsMs < 0 && dnsMs < 0)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Internet yo'q!",
                -1, 0, 100, -1,
                new List<string> { "Tashqi serverlarga (1.1.1.1 / 8.8.8.8), HTTPS:443 va DNS ga ulanish yo'q." },
                -1, wifiSig, retransmit);
        }

        // Agar ping javob bermasa, ammo TCP:443 ham uzilgan bo'lsa -> internet yo'q
        if (tlsMs < 0 && dnsMs < 0)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 8, "F", "Web / DNS uzilgan",
                samples.Count > 0 ? (int)Math.Round(samples.Average()) : -1, 0, 100, -1,
                new List<string> { "HTTPS (443) va DNS ishlamayapti — saytlar ochilmaydi (captive portal yoki provayder uzilishi)." },
                -1, wifiSig, retransmit);
        }

        int avgPing = samples.Count > 0 ? (int)Math.Round(samples.Average()) : tlsMs;
        int jitter = samples.Count >= 2 ? samples.Max() - samples.Min() : 0;
        int lossPct = samples.Count > 0
            ? (int)Math.Round((hosts.Length - samples.Count) * 100.0 / hosts.Length)
            : (tlsMs > 0 ? 0 : 100);

        return EvaluateFromMetrics(
            isOnline: true,
            avgPingMs: avgPing,
            jitterMs: jitter,
            packetLossPercent: lossPct,
            dnsMs: dnsMs,
            todayUptimePercent: todayUptimePercent,
            activeCriticalAnomalies: activeCriticalAnomalies,
            tlsConnectMs: tlsMs,
            wifiSignalPercent: wifiSig,
            tcpRetransmitPct: retransmit);
    }

    private static async Task<int> MeasureTcp443MsAsync(string host, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1800);
            await tcp.ConnectAsync(host, 443, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return Math.Max(1, (int)sw.ElapsedMilliseconds);
        }
        catch { return -1; }
    }

    private static async Task<int> MeasureDnsMsAsync(string host, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct).WaitAsync(TimeSpan.FromSeconds(2.2), ct).ConfigureAwait(false);
            sw.Stop();
            return addrs.Length > 0 ? Math.Max(1, (int)sw.ElapsedMilliseconds) : -1;
        }
        catch { return -1; }
    }

    private static int ReadWifiSignalPct()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            });
            if (p == null) return -1;
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(1200);
            var m = Regex.Match(s, @"^\s*(?:Signal|Сигнал)\s*:\s*(\d+)%", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : -1;
        }
        catch { return -1; }
    }

    /// <summary>Sof deterministik, qattiq va haqiqiy baholash formulasi.</summary>
    public static NetworkHealthSnapshot EvaluateFromMetrics(
        bool isOnline,
        int avgPingMs,
        int jitterMs,
        int packetLossPercent,
        int dnsMs,
        double todayUptimePercent = 100,
        int activeCriticalAnomalies = 0,
        int tlsConnectMs = -1,
        int wifiSignalPercent = -1,
        double tcpRetransmitPct = 0)
    {
        if (!isOnline)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Internet uzilgan",
                avgPingMs, jitterMs, 100, dnsMs,
                new List<string> { "Internet aloqasi mavjud emas." },
                tlsConnectMs, wifiSignalPercent, tcpRetransmitPct);
        }

        int score = 100;
        var problems = new List<string>();

        // 1) Real Ping
        if (avgPingMs < 0)
        {
            score -= 35;
            problems.Add("ICMP Ping javob bermayapti (yoki to'silgan)");
        }
        else if (avgPingMs > 150)
        {
            score -= 38;
            problems.Add($"Juda yuqori ping ({avgPingMs} ms) — qo'ng'iroq va o'yinlarda og'ir kechikish");
        }
        else if (avgPingMs > 100)
        {
            score -= 26;
            problems.Add($"Yuqori ping ({avgPingMs} ms) — provayder marshruti uzoq yoki yuklangan");
        }
        else if (avgPingMs > 65)
        {
            score -= 14;
            problems.Add($"O'rtacha-yuqori ping ({avgPingMs} ms)");
        }
        else if (avgPingMs > 35)
        {
            score -= 6;
        }

        // 2) Paket yo'qotish
        if (packetLossPercent >= 50)
        {
            score -= 45;
            problems.Add($"Og'ir paket yo'qotish ({packetLossPercent}%) — aloqa uzilib-uzilib ishlayapti!");
        }
        else if (packetLossPercent >= 25)
        {
            score -= 28;
            problems.Add($"Paket yo'qotish kuzatilmoqda ({packetLossPercent}%)");
        }
        else if (packetLossPercent > 0)
        {
            score -= 16;
            problems.Add($"Qisman paket yo'qotish ({packetLossPercent}%)");
        }

        // 3) Jitter
        if (jitterMs > 40)
        {
            score -= 16;
            problems.Add($"Yuqori jitter ({jitterMs} ms) — ping qattiq tebranmoqda");
        }
        else if (jitterMs > 15)
        {
            score -= 8;
            problems.Add($"Ping tebranishi (Jitter: {jitterMs} ms)");
        }

        // 4) HTTPS/TLS Handshake & TCP Retransmit
        if (tlsConnectMs > 180)
        {
            score -= 10;
            problems.Add($"HTTPS/TCP ulanish sekin ({tlsConnectMs} ms)");
        }
        if (tcpRetransmitPct >= 2.5)
        {
            score -= 14;
            problems.Add($"TCP qayta yuborish (Retransmit) yuqori: {tcpRetransmitPct:0.##}%");
        }
        else if (tcpRetransmitPct >= 0.8)
        {
            score -= 6;
            problems.Add($"TCP Retransmit: {tcpRetransmitPct:0.##}%");
        }

        // 5) Wi-Fi signal kuchi
        if (wifiSignalPercent is >= 0 and < 45)
        {
            score -= 18;
            problems.Add($"Wi-Fi signali juda zaif ({wifiSignalPercent}%)");
        }
        else if (wifiSignalPercent is >= 45 and < 68)
        {
            score -= 8;
            problems.Add($"Wi-Fi signali o'rtacha ({wifiSignalPercent}%)");
        }

        // 6) DNS tezligi
        if (dnsMs < 0)
        {
            score -= 25;
            problems.Add("DNS domenlarni ocholmayapti");
        }
        else if (dnsMs > 160)
        {
            score -= 14;
            problems.Add($"DNS juda sekin ({dnsMs} ms) — saytlar kech ochiladi");
        }
        else if (dnsMs > 70)
        {
            score -= 6;
            problems.Add($"DNS biroz sekin ({dnsMs} ms)");
        }

        // 7) Kunlik uzilishlar va xavfsizlik
        if (todayUptimePercent < 98.0)
        {
            score -= (int)Math.Clamp((100.0 - todayUptimePercent) * 2.0, 5, 20);
            problems.Add($"Bugun uzilishlar bo'lgan (Uptime: {todayUptimePercent:0.0}%)");
        }
        if (activeCriticalAnomalies > 0)
        {
            score -= Math.Min(15, activeCriticalAnomalies * 5);
            problems.Add($"Night Watch {activeCriticalAnomalies} ta shubhali faollik aniqladi");
        }

        score = Math.Clamp(score, 0, 100);
        string grade = score >= 95 ? "A+" : score >= 85 ? "A" : score >= 70 ? "B" : score >= 55 ? "C" : score >= 35 ? "D" : "F";
        string label = score >= 85 ? "A'lo aloqa" : score >= 70 ? "Yaxshi" : score >= 55 ? "O'rtacha (kamchiliklar bor)" : score >= 35 ? "Past sifat" : "Jiddiy muammo";

        return new NetworkHealthSnapshot(DateTime.UtcNow, true, score, grade, label, avgPingMs, jitterMs, packetLossPercent, dnsMs, problems,
            tlsConnectMs, wifiSignalPercent, tcpRetransmitPct);
    }
}
