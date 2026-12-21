using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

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
    List<string> Problems);

/// <summary>
/// Haqiqiy, tanqidiy Tarmoq Salomatligi baholovchisi (HomePage va Net.Doctor uchun):
/// Hech qachon yolg'on "90" bermaydi — faqat real o'lchangan internet ulanishi, ping,
/// jitter, paket yo'qotish, DNS tezligi va Kill Switch holatiga qarab baholaydi.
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

        // 1. Adapter borligini tekshirish
        bool anyUp = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        if (!anyUp)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Tarmoq uzilgan",
                -1, 0, 100, -1,
                new List<string> { "Faol Wi-Fi yoki Ethernet adapter topilmadi." });
        }

        // 2. Real Internet 4x ping (1.1.1.1 va 8.8.8.8 navbat bilan)
        string[] hosts = { "1.1.1.1", "8.8.8.8", "1.1.1.1", "8.8.8.8" };
        var samples = new List<int>(4);
        foreach (string h in hosts)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var p = new Ping();
                var rep = await p.SendPingAsync(h, 1200).ConfigureAwait(false);
                if (rep.Status == IPStatus.Success)
                    samples.Add(Math.Max(1, (int)rep.RoundtripTime));
            }
            catch { }
        }

        // 3. Real DNS resolve tezligi
        int dnsMs = -1;
        var swDns = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync("cloudflare.com", ct).WaitAsync(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false);
            swDns.Stop();
            if (addrs.Length > 0) dnsMs = Math.Max(1, (int)swDns.ElapsedMilliseconds);
        }
        catch { swDns.Stop(); }

        // Internet butunlay uzilgan bo'lsa (na ping, na DNS javob bermasa) -> 0 ball!
        if (samples.Count == 0 && dnsMs < 0)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Internet yo'q!",
                -1, 0, 100, -1,
                new List<string> { "Tashqi serverlarga (1.1.1.1 / 8.8.8.8) va DNS ga ulanish yo'q." });
        }

        int avgPing = samples.Count > 0 ? (int)Math.Round(samples.Average()) : -1;
        int jitter = samples.Count >= 2 ? samples.Max() - samples.Min() : 0;
        int lossPct = (int)Math.Round((hosts.Length - samples.Count) * 100.0 / hosts.Length);

        return EvaluateFromMetrics(
            isOnline: true,
            avgPingMs: avgPing,
            jitterMs: jitter,
            packetLossPercent: lossPct,
            dnsMs: dnsMs,
            todayUptimePercent: todayUptimePercent,
            activeCriticalAnomalies: activeCriticalAnomalies);
    }

    /// <summary>Sof deterministik, tanqidiy baholash formulasi (unit testlar va UI uchun yagona manba).</summary>
    public static NetworkHealthSnapshot EvaluateFromMetrics(
        bool isOnline,
        int avgPingMs,
        int jitterMs,
        int packetLossPercent,
        int dnsMs,
        double todayUptimePercent = 100,
        int activeCriticalAnomalies = 0)
    {
        if (!isOnline)
        {
            return new NetworkHealthSnapshot(
                DateTime.UtcNow, false, 0, "OFF", "Internet uzilgan",
                avgPingMs, jitterMs, 100, dnsMs,
                new List<string> { "Internet aloqasi mavjud emas." });
        }

        int score = 100;
        var problems = new List<string>();

        // 1) Ping jarimasi (tanqidiy real mezon)
        if (avgPingMs < 0)
        {
            score -= 35;
            problems.Add("ICMP Ping javob bermayapti (yoki paketlar to'silmoqda)");
        }
        else if (avgPingMs > 150)
        {
            score -= 38;
            problems.Add($"Juda yuqori ping ({avgPingMs} ms) — video-qo'ng'iroq va o'yinlarda sezilarli kechikish");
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

        // 2) Paket yo'qotish jarimasi (har qanday loss jiddiy muammo!)
        if (packetLossPercent >= 50)
        {
            score -= 45;
            problems.Add($"Og'ir paket yo'qotish ({packetLossPercent}%) — aloqa beqaror!");
        }
        else if (packetLossPercent >= 25)
        {
            score -= 28;
            problems.Add($"Paket yo'qotish kuzatilmoqda ({packetLossPercent}%)");
        }
        else if (packetLossPercent > 0)
        {
            score -= 15;
            problems.Add($"Qisman paket yo'qotish ({packetLossPercent}%)");
        }

        // 3) Jitter (barqarorsizlik)
        if (jitterMs > 40)
        {
            score -= 16;
            problems.Add($"Yuqori jitter ({jitterMs} ms) — ping qattiq tebranmoqda");
        }
        else if (jitterMs > 18)
        {
            score -= 8;
            problems.Add($"Ping tebranishi (Jitter: {jitterMs} ms)");
        }

        // 4) DNS tezligi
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
        else if (dnsMs > 75)
        {
            score -= 6;
            problems.Add($"DNS biroz sekin ({dnsMs} ms)");
        }

        // 5) Kunlik uzilishlar va xavfsizlik
        if (todayUptimePercent < 98.0)
        {
            score -= (int)Math.Clamp((100.0 - todayUptimePercent) * 2.0, 5, 20);
            problems.Add($"Bugun internet uzilishlari bo'lgan (Uptime: {todayUptimePercent:0.0}%)");
        }
        if (activeCriticalAnomalies > 0)
        {
            score -= Math.Min(15, activeCriticalAnomalies * 5);
            problems.Add($"Night Watch {activeCriticalAnomalies} ta shubhali faollik aniqladi");
        }

        score = Math.Clamp(score, 0, 100);
        string grade = score >= 95 ? "A+" : score >= 85 ? "A" : score >= 70 ? "B" : score >= 55 ? "C" : score >= 35 ? "D" : "F";
        string label = score >= 85 ? "A'lo aloqa" : score >= 70 ? "Yaxshi" : score >= 55 ? "O'rtacha (muammolar bor)" : score >= 35 ? "Past sifat" : "Jiddiy muammo";

        return new NetworkHealthSnapshot(DateTime.UtcNow, true, score, grade, label, avgPingMs, jitterMs, packetLossPercent, dnsMs, problems);
    }
}
