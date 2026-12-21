using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

public sealed record NetBoosterStackStatus(
    string TcpAutoTuning,
    bool RssEnabled,
    bool RscEnabled,
    string CongestionProvider,
    bool ThrottlingDisabled,
    bool NagleDisabled,
    int DynamicPortCount,
    int OptimizationScore,
    string Summary);

public sealed record TurboUrlProbe(
    bool Ok,
    string FileName,
    long TotalBytes,
    bool SupportsMultiStream,
    string Message);

public sealed record TurboDownloadProgress(
    long DownloadedBytes,
    long TotalBytes,
    double LiveBytesPerSec,
    double PeakBytesPerSec,
    double[] StreamPercents,
    int ActiveStreams,
    string StatusText,
    bool Completed,
    string? SavedPath = null);

/// <summary>
/// Net.Booster — Real Windows TCP/IP + NIC Turbo Dvigateli va Ko'p Oqimli Yuklab Oluvchi (Multi-Stream):
/// - Windows TCP Receive Window Auto-Tuning, RSS, RSC, CUBIC/CTCP congestion control, Dynamic Port Range (55,535 port)
/// - NetworkThrottlingIndex = 0xFFFFFFFF, SystemResponsiveness = 0, Nagle Disable (TCPNoDelay=1, TcpAckFrequency=1)
/// - Haqiqiy 4 / 8 / 16 parallel HTTP Range oqimli yuklab olish (sekin 1-oqimli serverlarni maksimal bandwidth ga ko'taradi!).
/// </summary>
public static class NetBoosterService
{
    public static NetBoosterStackStatus InspectStack()
    {
        string tcpOut = RunNetsh("int tcp show global");
        string suppOut = RunNetsh("int tcp show supplemental");
        string portOut = RunNetsh("int ipv4 show dynamicport tcp");

        string autoTune = ExtractValue(tcpOut, @"Receive Window Auto-Tuning Level\s*:\s*(\S+)", "normal");
        bool rss = !tcpOut.Contains("Receive-Side Scaling State", StringComparison.OrdinalIgnoreCase)
                   || ExtractValue(tcpOut, @"Receive-Side Scaling State\s*:\s*(\S+)", "enabled").Equals("enabled", StringComparison.OrdinalIgnoreCase);
        bool rsc = ExtractValue(tcpOut, @"Receive Segment Coalescing State\s*:\s*(\S+)", "enabled").Equals("enabled", StringComparison.OrdinalIgnoreCase);
        string cong = ExtractValue(suppOut, @"Congestion Control Provider\s*:\s*(\S+)", "cubic");
        int portCount = int.TryParse(ExtractValue(portOut, @"Number of Ports\s*:\s*(\d+)", "16384"), out int pc) ? pc : 16384;

        var pingBoost = PingBoosterService.Inspect();
        bool throttlingOff = pingBoost.Optimized;
        bool nagleOff = pingBoost.Optimized;

        int score = 20;
        if (autoTune.Equals("normal", StringComparison.OrdinalIgnoreCase) || autoTune.Equals("experimental", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (rss) score += 10;
        if (rsc) score += 10;
        if (cong.Equals("cubic", StringComparison.OrdinalIgnoreCase) || cong.Equals("ctcp", StringComparison.OrdinalIgnoreCase)) score += 10;
        if (throttlingOff) score += 15;
        if (nagleOff) score += 10;
        if (portCount >= 40000) score += 5;

        string summary = score >= 90 ? "Maksimal Turbo faol — Windows TCP/NIC to'liq ochiq"
                       : score >= 65 ? "Qisman optimallashtirilgan — Turbo yoqish tavsiya etiladi"
                       : "Standart cheklangan Windows sozlamalari";

        return new NetBoosterStackStatus(autoTune, rss, rsc, cong, throttlingOff, nagleOff, portCount, Math.Clamp(score, 0, 100), summary);
    }

    public static (bool Ok, string Message) ApplyMaxTurbo()
    {
        try
        {
            RunNetsh("int tcp set global autotuninglevel=normal");
            RunNetsh("int tcp set global rss=enabled");
            RunNetsh("int tcp set global rsc=enabled");
            RunNetsh("int tcp set global initialRto=2000");
            RunNetsh("int tcp set global nonsackrttresiliency=disabled");
            RunNetsh("int tcp set supplemental template=internet congestionprovider=cubic");
            RunNetsh("int ipv4 set dynamicport tcp start=10000 num=55535");
            var pb = PingBoosterService.ApplyBoost(true);
            DiagnosticsService.RepairNetworkQuick();
            return (pb.Ok, pb.Ok
                ? "✓ Maksimal Turbo qo'llandi: TCP Auto-Tuning=normal, CUBIC, RSS/RSC, 55k port, NetworkThrottling=OFF, Nagle=OFF."
                : "⚠ Ba'zi sozlamalar uchun Administrator huquqi kerak: " + pb.Message);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool Ok, string Message) RestoreDefaults()
    {
        try
        {
            RunNetsh("int tcp set global autotuninglevel=normal");
            RunNetsh("int ipv4 set dynamicport tcp start=49152 num=16384");
            var pb = PingBoosterService.ApplyBoost(false);
            return (pb.Ok, "✓ Windows tarmoq sozlamalari standart holatga qaytarildi.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string RunNetsh(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (p == null) return "";
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3500);
            return s;
        }
        catch { return ""; }
    }

    private static string ExtractValue(string text, string pattern, string fallback)
    {
        var m = Regex.Match(text ?? "", pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : fallback;
    }
}

/// <summary>
/// Haqiqiy Ko'p Oqimli (4 / 8 / 16 parallel HTTP Range) Turbo Yuklab Oluvchi:
/// Sekin 1-oqimli serverlardan faylni bir nechta parallel ulanishga bo'lib maksimal tezlikda tortadi.
/// </summary>
public static class TurboDownloaderService
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        MaxConnectionsPerServer = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        AutomaticDecompression = System.Net.DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromMinutes(30)
    };

    static TurboDownloaderService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NetMeter-Turbo/6.2");
    }

    public static async Task<TurboUrlProbe> ProbeAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new TurboUrlProbe(false, "", 0, false, "To'g'ri HTTP/HTTPS havola kiriting.");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode && resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
                return new TurboUrlProbe(false, "", 0, false, $"Server xatosi: {(int)resp.StatusCode} {resp.ReasonPhrase}");

            bool supportsRange = resp.StatusCode == System.Net.HttpStatusCode.PartialContent
                || resp.Headers.AcceptRanges.Any(r => r.Equals("bytes", StringComparison.OrdinalIgnoreCase));
            long total = resp.Content.Headers.ContentRange?.Length ?? resp.Content.Headers.ContentLength ?? 0;

            string? dispName = resp.Content.Headers.ContentDisposition?.FileNameStar
                            ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"');
            string fileName = !string.IsNullOrWhiteSpace(dispName)
                ? dispName
                : Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
            if (string.IsNullOrWhiteSpace(fileName) || !fileName.Contains('.'))
                fileName = $"netmeter_download_{DateTime.Now:HHmmss}.bin";
            foreach (char bad in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(bad, '_');

            string msg = supportsRange && total > 0
                ? $"✓ Multi-Stream tayyor! Hajm: {Format.Volume(total, StatsUnit.MB)} (HTTP Range qo'llab-quvvatlanadi)"
                : $"⚠ Server 1-oqimli yuklashni qo'llaydi (Hajm: {(total > 0 ? Format.Volume(total, StatsUnit.MB) : "Noma'lum")})";
            return new TurboUrlProbe(true, fileName, total, supportsRange && total >= 262_144, msg);
        }
        catch (Exception ex)
        {
            return new TurboUrlProbe(false, "", 0, false, "Tekshirish xatosi: " + ex.Message);
        }
    }

    public static async Task<TurboDownloadProgress> DownloadAsync(
        string url,
        string destPath,
        int requestedStreams,
        Action<TurboDownloadProgress> onProgress,
        CancellationToken ct)
    {
        var probe = await ProbeAsync(url, ct).ConfigureAwait(false);
        if (!probe.Ok)
            return new TurboDownloadProgress(0, 0, 0, 0, Array.Empty<double>(), 0, probe.Message, false);

        int streams = probe.SupportsMultiStream ? Math.Clamp(requestedStreams, 1, 16) : 1;
        long total = probe.TotalBytes;
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

        long downloaded = 0;
        double peakBps = 0;
        var streamDone = new long[streams];
        var streamLen = new long[streams];
        var sw = Stopwatch.StartNew();
        long lastSampleBytes = 0;
        double lastSampleSec = 0;

        using var progCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reporter = Task.Run(async () =>
        {
            while (!progCts.IsCancellationRequested)
            {
                try { await Task.Delay(220, progCts.Token).ConfigureAwait(false); } catch { break; }
                long cur = Interlocked.Read(ref downloaded);
                double sec = sw.Elapsed.TotalSeconds;
                double dt = Math.Max(0.05, sec - lastSampleSec);
                double bps = Math.Max(0, (cur - lastSampleBytes) / dt);
                lastSampleBytes = cur;
                lastSampleSec = sec;
                if (bps > peakBps) peakBps = bps;

                var pcts = new double[streams];
                for (int i = 0; i < streams; i++)
                    pcts[i] = streamLen[i] > 0 ? Math.Clamp(Volatile.Read(ref streamDone[i]) * 100.0 / streamLen[i], 0, 100) : 0;

                onProgress(new TurboDownloadProgress(cur, total, bps, peakBps, pcts, streams,
                    $"{streams} ta parallel oqim faol · {Format.Speed(bps, SpeedUnit.MBps)}", false));
            }
        }, progCts.Token);

        try
        {
            if (streams == 1 || total <= 0)
            {
                streamLen[0] = Math.Max(1, total);
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                await using var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
                byte[] buf = new byte[131072];
                int n;
                while ((n = await net.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    Interlocked.Add(ref downloaded, n);
                    Interlocked.Add(ref streamDone[0], n);
                }
            }
            else
            {
                using (var pre = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                    pre.SetLength(total);

                using var handle = File.OpenHandle(destPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, FileOptions.Asynchronous);
                long chunk = total / streams;
                var workers = new Task[streams];
                for (int i = 0; i < streams; i++)
                {
                    int idx = i;
                    long start = idx * chunk;
                    long end = idx == streams - 1 ? total - 1 : (start + chunk - 1);
                    streamLen[idx] = end - start + 1;

                    workers[idx] = Task.Run(async () =>
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        req.Headers.Range = new RangeHeaderValue(start, end);
                        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        resp.EnsureSuccessStatusCode();
                        await using var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        byte[] buf = new byte[131072];
                        long offset = start;
                        int n;
                        while ((n = await net.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                        {
                            await RandomAccess.WriteAsync(handle, buf.AsMemory(0, n), offset, ct).ConfigureAwait(false);
                            offset += n;
                            Interlocked.Add(ref downloaded, n);
                            Interlocked.Add(ref streamDone[idx], n);
                        }
                    }, ct);
                }
                await Task.WhenAll(workers).ConfigureAwait(false);
            }

            progCts.Cancel();
            try { await reporter.ConfigureAwait(false); } catch { }
            sw.Stop();
            double avgBps = sw.Elapsed.TotalSeconds > 0 ? downloaded / sw.Elapsed.TotalSeconds : 0;
            var fullPcts = Enumerable.Repeat(100.0, streams).ToArray();
            var fin = new TurboDownloadProgress(downloaded, Math.Max(total, downloaded), avgBps, Math.Max(peakBps, avgBps), fullPcts, streams,
                $"✓ Yuklab olindi! O'rtacha: {Format.Speed(avgBps, SpeedUnit.MBps)} · Vaqt: {sw.Elapsed.TotalSeconds:0.1} s", true, destPath);
            onProgress(fin);
            return fin;
        }
        catch (OperationCanceledException)
        {
            progCts.Cancel();
            return new TurboDownloadProgress(downloaded, total, 0, peakBps, new double[streams], 0, "Yuklash bekor qilindi.", false);
        }
        catch (Exception ex)
        {
            progCts.Cancel();
            return new TurboDownloadProgress(downloaded, total, 0, peakBps, new double[streams], 0, "Xato: " + ex.Message, false);
        }
    }
}
