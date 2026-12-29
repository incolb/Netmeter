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
    string Summary,
    bool IsElevated = false,
    bool HeuristicsDisabled = false,
    string ActiveQosApp = "");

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

public sealed record QuickBenchSample(double DownMbps, int PingMs, DateTime TakenUtc);

public sealed record BoostComparisonResult(
    double BeforeMbps, double AfterMbps, double SpeedDeltaPct,
    int BeforePingMs, int AfterPingMs, int PingDeltaMs,
    string Summary);

public sealed record IspThrottleTargetResult(
    string Platform,
    string Host,
    double SpeedMbps,
    int TtfbMs,
    bool Throttled,
    string StatusText);

public sealed record IspThrottleReport(
    double BaselineMbps,
    List<IspThrottleTargetResult> Targets,
    bool AnyThrottlingDetected,
    string Verdict);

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
        string heurOut = RunNetsh("int tcp show heuristics");

        string autoTune = ExtractValue(tcpOut, @"Receive Window Auto-Tuning Level\s*:\s*(\S+)", "normal");
        bool rss = !tcpOut.Contains("Receive-Side Scaling State", StringComparison.OrdinalIgnoreCase)
                   || ExtractValue(tcpOut, @"Receive-Side Scaling State\s*:\s*(\S+)", "enabled").Equals("enabled", StringComparison.OrdinalIgnoreCase);
        bool rsc = ExtractValue(tcpOut, @"Receive Segment Coalescing State\s*:\s*(\S+)", "enabled").Equals("enabled", StringComparison.OrdinalIgnoreCase);
        string cong = ExtractValue(suppOut, @"Congestion Control Provider\s*:\s*(\S+)", "cubic");
        int portCount = int.TryParse(ExtractValue(portOut, @"Number of Ports\s*:\s*(\d+)", "16384"), out int pc) ? pc : 16384;
        bool heurOff = heurOut.Contains("disabled", StringComparison.OrdinalIgnoreCase);

        var pingBoost = PingBoosterService.Inspect();
        bool throttlingOff = pingBoost.Optimized;
        bool nagleOff = pingBoost.Optimized;
        bool elevated = EtwNetworkMonitor.IsElevated;

        int score = 15;
        if (autoTune.Equals("normal", StringComparison.OrdinalIgnoreCase) || autoTune.Equals("experimental", StringComparison.OrdinalIgnoreCase)) score += 18;
        if (rss) score += 8;
        if (rsc) score += 7;
        if (cong.Equals("bbr2", StringComparison.OrdinalIgnoreCase)) score += 18;
        else if (cong.Equals("cubic", StringComparison.OrdinalIgnoreCase) || cong.Equals("ctcp", StringComparison.OrdinalIgnoreCase)) score += 12;
        if (heurOff) score += 10;
        if (throttlingOff) score += 12;
        if (nagleOff) score += 7;
        if (portCount >= 40000) score += 5;

        string summary = !elevated
            ? "⚠ Administrator huquqi yo'q — TCP/BBRv2/QoS ni o'zgartirish uchun Admin sifatida oching"
            : score >= 88 ? $"Maksimal Turbo faol ({cong.ToUpperInvariant()} · Heuristics OFF · 55k port)"
            : score >= 62 ? "Qisman optimallashtirilgan — 'Maksimal Turbo' upload barqarorligini oshiradi"
            : "Standart cheklangan Windows TCP/NIC sozlamalari";

        return new NetBoosterStackStatus(autoTune, rss, rsc, cong, throttlingOff, nagleOff, portCount, Math.Clamp(score, 0, 100), summary,
            elevated, heurOff, _activeQosApp);
    }

    private static string _activeQosApp = "";

    public static (bool Ok, string Message) ApplyMaxTurbo()
    {
        if (!EtwNetworkMonitor.IsElevated)
            return (false, "⚠ Administrator huquqi talab qilinadi! Yuqoridagi 'Admin sifatida ochish' ni bosing — aks holda Windows TCP/BBRv2 va NIC sozlamalari o'zgarmaydi.");

        try
        {
            // 1. Windows TCP oynasini uzoq upload/yuklashda qisqartirmaslik (Heuristics OFF + Auto-Tuning normal + RSS + ECN OFF)
            RunNetsh("int tcp set heuristics disabled");
            RunNetsh("int tcp set global autotuninglevel=normal");
            RunNetsh("int tcp set global rss=enabled");
            RunNetsh("int tcp set global initialRto=2000");
            RunNetsh("int tcp set global nonsackrttresiliency=disabled");
            RunNetsh("int tcp set global ecncapability=disabled");

            // 2. BBRv2 (Win11 22H2+: uzoq upload va loss da tezlik tushishini to'xtatadi!) -> aks holda CUBIC
            RunNetsh("int tcp set supplemental template=internet congestionprovider=bbr2");
            string checkSupp = RunNetsh("int tcp show supplemental");
            string activeCong = ExtractValue(checkSupp, @"Congestion Control Provider\s*:\s*(\S+)", "");
            if (!activeCong.Equals("bbr2", StringComparison.OrdinalIgnoreCase))
            {
                RunNetsh("int tcp set supplemental template=internet congestionprovider=cubic");
                activeCong = "CUBIC";
            }
            else activeCong = "BBRv2";

            // 3. Dinamik portlar kengaytirilishi (55,535 ta parallel ulanish uchun)
            RunNetsh("int ipv4 set dynamicport tcp start=10000 num=55535");

            // 4. NetworkThrottlingIndex=0xFFFFFFFF, SystemResponsiveness=0, Nagle=OFF
            var pb = PingBoosterService.ApplyBoost(true);

            // 5. NIC uzoq upload qotishini tuzatish (EEE Energy-Efficient Ethernet OFF + LSOv2 IPv4 OFF — Realtek/Intel upload stall fix!)
            RunPowerShell("Get-NetAdapter | Where-Object {$_.Status -eq 'Up'} | ForEach-Object { " +
                          "Disable-NetAdapterPowerManagement -Name $_.Name -ErrorAction SilentlyContinue; " +
                          "Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword '*EEE' -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue; " +
                          "Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword '*LsoV2IPv4' -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue }");

            DiagnosticsService.RepairNetworkQuick();
            return (pb.Ok, $"✓ Haqiqiy Turbo qo'llandi: {activeCong}, TCP Heuristics=OFF, Auto-Tuning=normal, 55k port, NetworkThrottling=OFF, Nagle=OFF, NIC EEE/LSOv2 Upload-Stall Fix.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Windows TCPIP.sys + Router WMM darajasida tanlangan ilovaga DSCP 46 (Eng yuqori ustuvorlik) belgilaydi.</summary>
    public static (bool Ok, string Message) ApplyAppDscpPriority(string appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return (false, "Ilova tanlanmagan.");
        if (!EtwNetworkMonitor.IsElevated) return (false, "DSCP QoS uchun Administrator huquqi kerak.");
        string exe = appName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? appName : appName + ".exe";
        string safeExe = exe.Replace("'", "");
        string ps = $"Remove-NetQosPolicy -Name 'NetMeterFocus' -Confirm:$false -ErrorAction SilentlyContinue; " +
                    $"New-NetQosPolicy -Name 'NetMeterFocus' -AppPathNameMatchCondition '{safeExe}' -DSCPAction 46 -NetworkProfile All -ErrorAction Stop | Out-Null; 'OK'";
        string outp = RunPowerShell(ps);
        bool ok = outp.Contains("OK", StringComparison.OrdinalIgnoreCase);
        if (ok) _activeQosApp = exe;
        return (ok, ok ? $"✓ Windows QoS DSCP-46 (Eng yuqori ustuvorlik) yoqildi → {exe}" : $"⚠ QoS DSCP qo'llanmadi ({exe})");
    }

    public static void ClearAppDscpPriority()
    {
        _activeQosApp = "";
        if (!EtwNetworkMonitor.IsElevated) return;
        RunPowerShell("Remove-NetQosPolicy -Name 'NetMeterFocus' -Confirm:$false -ErrorAction SilentlyContinue");
    }

    public static (bool Ok, string Message) RestoreDefaults()
    {
        try
        {
            RunNetsh("int tcp set heuristics default");
            RunNetsh("int tcp set global autotuninglevel=normal");
            RunNetsh("int tcp set supplemental template=internet congestionprovider=cubic");
            RunNetsh("int ipv4 set dynamicport tcp start=49152 num=16384");
            ClearAppDscpPriority();
            var pb = PingBoosterService.ApplyBoost(false);
            return (pb.Ok, "✓ Windows TCP/IP, QoS va NIC sozlamalari standart holatga qaytarildi.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static string RunPowerShell(string script)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -ExecutionPolicy Bypass -Command \"{script.Replace("\"", "\\\"")}\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (p == null) return "";
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(6000);
            return s;
        }
        catch { return ""; }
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

    private static readonly HttpClient BenchHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        AutomaticDecompression = System.Net.DecompressionMethods.None
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static NetBoosterService()
    {
        BenchHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NetMeter-Booster/6.6");
    }

    /// <summary>Oldin/Keyin (Before/After) taqqoslash uchun 2 soniyalik tez Cloudflare yuklab olish + Ping o'lchovi.</summary>
    public static async Task<QuickBenchSample> CaptureQuickBenchmarkAsync(CancellationToken ct = default)
    {
        int pingMs = 0;
        try
        {
            using var p = new System.Net.NetworkInformation.Ping();
            var r = await p.SendPingAsync("1.1.1.1", 1200).ConfigureAwait(false);
            if (r.Status == System.Net.NetworkInformation.IPStatus.Success)
                pingMs = (int)Math.Max(1, r.RoundtripTime);
        }
        catch { }

        var (mbps, ttfb) = await MeasureHttpDownloadAsync("https://speed.cloudflare.com/__down?bytes=3000000", 2_500, ct).ConfigureAwait(false);
        if (pingMs == 0 && ttfb > 0) pingMs = ttfb;
        return new QuickBenchSample(Math.Round(mbps, 1), pingMs, DateTime.UtcNow);
    }

    public static BoostComparisonResult ComputeBeforeAfter(QuickBenchSample before, QuickBenchSample after)
    {
        double pct = before.DownMbps > 0.2
            ? Math.Round((after.DownMbps - before.DownMbps) * 100.0 / before.DownMbps, 1)
            : 0;
        int pingDiff = after.PingMs - before.PingMs;
        string spdPart = pct >= 1 ? $"+{pct:0.#}% tezroq" : pct <= -1 ? $"{pct:0.#}% o'zgarish" : "tezlik barqaror";
        string pingPart = pingDiff < 0 ? $"{pingDiff} ms pastroq ping" : pingDiff > 0 ? $"+{pingDiff} ms ping" : "ping barqaror";
        string summary = $"Oldin: {before.DownMbps:0.#} Mbps ({before.PingMs} ms) → Keyin: {after.DownMbps:0.#} Mbps ({after.PingMs} ms) · {spdPart}, {pingPart}";
        return new BoostComparisonResult(before.DownMbps, after.DownMbps, pct, before.PingMs, after.PingMs, pingDiff, summary);
    }

    /// <summary>
    /// ISP Throttling Detektori: Cloudflare bazaviy tezligini YouTube, Telegram va GitHub bilan taqqoslab,
    /// provayder aynan biror platformani sun'iy sekinlatayotganini aniqlaydi.
    /// </summary>
    public static async Task<IspThrottleReport> RunIspThrottlingTestAsync(CancellationToken ct = default)
    {
        var probes = new (string Name, string Host, string Url, int MaxMs)[]
        {
            ("Cloudflare (Bazaviy)", "speed.cloudflare.com", "https://speed.cloudflare.com/__down?bytes=4000000", 2600),
            ("YouTube CDN", "i.ytimg.com", "https://i.ytimg.com/vi/aqz-KE-bpKQ/maxresdefault.jpg", 2500),
            ("Telegram CDN", "telegram.org", "https://telegram.org/img/t_logo_2x.png", 2500),
            ("GitHub CDN", "raw.githubusercontent.com", "https://raw.githubusercontent.com/incolb/Netmeter/main/README.md", 2500)
        };

        var raw = new List<(string Name, string Host, double Mbps, int Ttfb)>();
        foreach (var pr in probes)
        {
            var (mbps, ttfb) = await MeasureHttpDownloadAsync(pr.Url, pr.MaxMs, ct).ConfigureAwait(false);
            raw.Add((pr.Name, pr.Host, mbps, ttfb));
        }

        return EvaluateThrottleReport(raw);
    }

    public static IspThrottleReport EvaluateThrottleReport(List<(string Name, string Host, double Mbps, int Ttfb)> samples)
    {
        double baseline = samples.Count > 0 ? samples[0].Mbps : 0;
        var results = new List<IspThrottleTargetResult>(samples.Count);
        int throttledCount = 0;

        for (int i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            bool unreachable = s.Ttfb <= 0 && s.Mbps <= 0;
            bool slowLatency = i > 0 && s.Ttfb >= 650;
            bool slowSpeed = i > 0 && baseline >= 10 && s.Mbps > 0 && s.Mbps < baseline * 0.25 && s.Ttfb >= 220;
            bool throttled = i > 0 && (unreachable || slowLatency || slowSpeed);
            if (throttled) throttledCount++;

            string status = unreachable
                ? "✕ Ulanmadi (Blok yoki kuchli cheklov)"
                : i == 0
                    ? $"✓ Bazaviy kanal ({s.Mbps:0.#} Mbps · {s.Ttfb} ms)"
                    : throttled
                        ? $"⚠ Sekinlatish ehtimoli ({s.Ttfb} ms · {s.Mbps:0.#} Mbps)"
                        : $"✓ Toza ({s.Ttfb} ms · {s.Mbps:0.#} Mbps)";

            results.Add(new IspThrottleTargetResult(s.Name, s.Host, Math.Round(s.Mbps, 1), s.Ttfb, throttled, status));
        }

        string verdict = baseline <= 0
            ? "⚠ Bazaviy sinov o'tmadi — internet ulanishini tekshiring."
            : throttledCount == 0
                ? $"✓ Provayder cheklovi (ISP throttling) aniqlanmadi — barcha platformalar barqaror (Bazaviy: {baseline:0.#} Mbps)."
                : $"⚠ {throttledCount} ta platformada sekinlashish/cheklov kuzatildi — 'Eng Tez DNS' yoki VPN bilan solishtirib ko'ring.";

        return new IspThrottleReport(Math.Round(baseline, 1), results, throttledCount > 0, verdict);
    }

    private static async Task<(double Mbps, int TtfbMs)> MeasureHttpDownloadAsync(string url, int maxMs, CancellationToken ct)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(Math.Max(1500, maxMs + 2500));
            var sw = Stopwatch.StartNew();
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await BenchHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            int ttfb = (int)Math.Max(1, sw.ElapsedMilliseconds);
            if (!resp.IsSuccessStatusCode) return (0, ttfb);

            await using var stream = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            byte[] buf = new byte[65536];
            long totalBytes = 0;
            var dlSw = Stopwatch.StartNew();
            while (dlSw.ElapsedMilliseconds < maxMs)
            {
                int n = await stream.ReadAsync(buf, linked.Token).ConfigureAwait(false);
                if (n <= 0) break;
                totalBytes += n;
            }
            dlSw.Stop();
            double sec = Math.Max(0.02, dlSw.Elapsed.TotalSeconds);
            double mbps = totalBytes > 0 ? (totalBytes * 8.0) / (sec * 1_000_000.0) : 0;
            return (mbps, ttfb);
        }
        catch
        {
            return (0, 0);
        }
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
