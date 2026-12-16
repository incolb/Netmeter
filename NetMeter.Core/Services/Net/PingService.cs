using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrafficMonitor.Services.Net;

/// <param name="Ok">Kamida bitta javob olindi.</param>
/// <param name="Hops">Marshrutdagi tugunlar soni (faqat ICMP ishlasa).</param>
/// <param name="Method">"icmp" yoki "tcp" (ICMP bloklangan bo'lsa, 443-portga ulanish vaqti o'lchanadi).</param>
public sealed record PingResult(bool Ok, double? Avg, double? Min, double? Max, double LossPercent, int? Hops, string? Ip, string Method);

public static class PingMath
{
    /// <summary>Javob vaqtlari (null = javob yo'q) bo'yicha o'rtacha, eng kichik, eng katta va yo'qotilgan paketlar foizi.</summary>
    public static (double? Avg, double? Min, double? Max, double Loss) Summarize(IReadOnlyList<double?> rtts)
    {
        if (rtts.Count == 0) return (null, null, null, 100);
        var ok = rtts.Where(r => r.HasValue).Select(r => r!.Value).ToList();
        double loss = 100.0 * (rtts.Count - ok.Count) / rtts.Count;
        if (ok.Count == 0) return (null, null, null, loss);
        return (ok.Average(), ok.Min(), ok.Max(), loss);
    }

    /// <summary>Marshrut uzunligi: javob (Success) olingan eng kichik TTL. Hech biri bo'lmasa null.</summary>
    public static int? HopCount(IEnumerable<(int Ttl, IPStatus Status)> probes)
    {
        var hit = probes.Where(p => p.Status == IPStatus.Success).Select(p => (int?)p.Ttl).OrderBy(t => t).FirstOrDefault();
        return hit;
    }

    /// <summary>Manzil bo'yicha rang: yaxshi / o'rtacha / yomon / noma'lum (indikator nuqtasi uchun).</summary>
    public static string QualityColor(double? avgMs) => avgMs switch
    {
        null => "#8A8F98",
        < 60 => "#34D399",
        < 150 => "#FACC15",
        _ => "#F87171"
    };
}

/// <summary>Berilgan manzilga ping, marshrut uzunligi (hop) va IP aniqlash. Hamma narsa fon oqimida bajariladi.</summary>
public static class PingService
{
    private static readonly byte[] Payload = new byte[32];

    public static async Task<PingResult> ProbeAsync(string host, int count, bool withHops, CancellationToken ct)
    {
        IPAddress? ip;
        try
        {
            ip = IPAddress.TryParse(host, out var parsed)
                ? parsed
                : (await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false))
                    .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).FirstOrDefault();
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return new PingResult(false, null, null, null, 100, null, null, "icmp");
        }
        if (ip == null) return new PingResult(false, null, null, null, 100, null, null, "icmp");

        var rtts = new List<double?>();
        string method = "icmp";
        using (var ping = new Ping())
        {
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var r = await ping.SendPingAsync(ip, 1500, Payload, new PingOptions(64, true)).ConfigureAwait(false);
                    rtts.Add(r.Status == IPStatus.Success ? r.RoundtripTime : null);
                }
                catch (Exception ex) when (ex is PingException or InvalidOperationException)
                {
                    rtts.Add(null);
                }
                await Task.Delay(120, ct).ConfigureAwait(false);
            }
        }

        // Ko'p saytlar ICMP ni bloklaydi: shunda 443-portga ulanish vaqti taxminiy ping sifatida olinadi
        if (rtts.All(r => r == null))
        {
            method = "tcp";
            rtts.Clear();
            for (int i = 0; i < Math.Min(count, 4); i++)
            {
                ct.ThrowIfCancellationRequested();
                rtts.Add(await TcpConnectMsAsync(ip, 443, ct).ConfigureAwait(false));
            }
        }

        var (avg, min, max, loss) = PingMath.Summarize(rtts);
        int? hops = null;
        if (withHops && method == "icmp" && avg != null) hops = await HopCountAsync(ip, ct).ConfigureAwait(false);
        return new PingResult(avg != null, avg, min, max, loss, hops, ip.ToString(), method);
    }

    private static async Task<double?> TcpConnectMsAsync(IPAddress ip, int port, CancellationToken ct)
    {
        using var client = new TcpClient(ip.AddressFamily);
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            await client.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
            return sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>TTL 1..30 bilan bir vaqtda ping: javob (Success) keladigan eng kichik TTL = hop soni.</summary>
    private static async Task<int?> HopCountAsync(IPAddress ip, CancellationToken ct)
    {
        var tasks = Enumerable.Range(1, 30).Select(async ttl =>
        {
            try
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(ip, 1500, Payload, new PingOptions(ttl, true)).ConfigureAwait(false);
                return (Ttl: ttl, Status: r.Status);
            }
            catch (Exception ex) when (ex is PingException or InvalidOperationException)
            {
                return (Ttl: ttl, Status: IPStatus.Unknown);
            }
        }).ToList();

        var results = await Task.WhenAll(tasks).WaitAsync(ct).ConfigureAwait(false);
        return PingMath.HopCount(results);
    }
}
