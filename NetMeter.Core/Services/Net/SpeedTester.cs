using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace TrafficMonitor.Services.Net;

public enum SpeedPhase { Idle, Ping, Download, Upload, Done }

/// <param name="Mbps">Joriy tezlik (megabit/soniya), spidometr uchun.</param>
/// <param name="Fraction">Joriy bosqichning bajarilganlik ulushi, 0..1.</param>
public sealed record SpeedProgress(SpeedPhase Phase, double Mbps, double Fraction, double? PingMs = null);

public sealed record SpeedResult(double PingMs, double JitterMs, double DownMbps, double UpMbps);

/// <summary>Tezlik hisobi va spidometr shkalasi (sof funksiyalar).</summary>
public static class SpeedMath
{
    public static double Mbps(long bytes, double seconds) => seconds <= 0 ? 0 : bytes * 8.0 / 1_000_000.0 / seconds;

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var s = values.OrderBy(v => v).ToList();
        int m = s.Count / 2;
        return s.Count % 2 == 1 ? s[m] : (s[m - 1] + s[m]) / 2.0;
    }

    public static double Jitter(IReadOnlyList<double> rtts)
    {
        if (rtts.Count < 2) return 0;
        double sum = 0;
        for (int i = 1; i < rtts.Count; i++) sum += Math.Abs(rtts[i] - rtts[i - 1]);
        return sum / (rtts.Count - 1);
    }

    /// <summary>Tezlik "hayajoni" 0..1: logarifmik; 1 Mbit/s ~ 0.1, 100 Mbit/s ~ 0.67, 1 Gbit/s ~ 1.</summary>
    public static double Intensity(double mbps) =>
        mbps <= 0 ? 0 : Math.Clamp(Math.Log10(1 + mbps) / Math.Log10(1001), 0, 1);

    private static readonly (double At, int R, int G, int B)[] PaletteStops =
    {
        (0.00, 0x4F, 0xA8, 0xFF),   // sokin ko'k
        (0.35, 0x7C, 0x6C, 0xFF),   // indigo
        (0.65, 0xC8, 0x4B, 0xFF),   // binafsha
        (0.85, 0xFF, 0x4B, 0x9A),   // qizg'ish
        (1.00, 0xFF, 0x7A, 0x3D),   // olov-to'q sariq
    };

    /// <summary>Intensivlikka mos rang: sekin = sokin ko'k, tez = qizg'ish-to'q sariq. Stoplar orasida silliq o'tadi.</summary>
    public static string ColorHex(double intensity)
    {
        double t = Math.Clamp(intensity, 0, 1);
        for (int i = 1; i < PaletteStops.Length; i++)
        {
            var (a, b) = (PaletteStops[i - 1], PaletteStops[i]);
            if (t <= b.At)
            {
                double k = (t - a.At) / (b.At - a.At);
                int r = (int)Math.Round(a.R + (b.R - a.R) * k), g = (int)Math.Round(a.G + (b.G - a.G) * k), bl = (int)Math.Round(a.B + (b.B - a.B) * k);
                return $"#{r:X2}{g:X2}{bl:X2}";
            }
        }
        var last = PaletteStops[^1];
        return $"#{last.R:X2}{last.G:X2}{last.B:X2}";
    }

    /// <summary>
    /// Real vaqt indikatori (mini spidometr) uchun 0..1 ulush: logarifmik shkala, shuning uchun 50 KB/s ham, 50 MB/s ham ko'rinadi.
    /// 0 B/s -> 0, ~1 MB/s -> 0.5, ~1 GB/s -> 1.
    /// </summary>
    public static double LiveFraction(double bytesPerSec) =>
        bytesPerSec <= 0 ? 0 : Math.Clamp(Math.Log10(1 + bytesPerSec / 1024.0) / 6.0, 0, 1);

    private static readonly double[] Scales = { 10, 25, 50, 100, 250, 500, 1000, 2500, 5000 };

    /// <summary>Spidometr shkalasining yuqori chegarasi: joriy qiymatdan biroz katta eng yaqin pog'ona.</summary>
    public static double GaugeMax(double mbps)
    {
        foreach (double s in Scales)
            if (mbps * 1.05 <= s) return s;
        return Scales[^1];
    }
}

/// <summary>Cloudflare ochiq tezlik-test uchlari (speed.cloudflare.com) orqali ping, yuklab olish va yuborish tezligini o'lchaydi.</summary>
public sealed class SpeedTester
{
    private const string DownUrl = "https://speed.cloudflare.com/__down?bytes=";
    private const string UpUrl = "https://speed.cloudflare.com/__up";

    public const int PhaseSeconds = 8;
    private const double WarmupSeconds = 1.0;

    private readonly HttpClient _http;

    public SpeedTester(HttpClient http) => _http = http;

    public async Task<SpeedResult> RunAsync(IProgress<SpeedProgress> progress, CancellationToken ct)
    {
        progress.Report(new SpeedProgress(SpeedPhase.Ping, 0, 0));
        var (ping, jitter) = await MeasurePingAsync(progress, ct).ConfigureAwait(false);

        double down = await MeasureAsync(SpeedPhase.Download, progress, ping, ct).ConfigureAwait(false);
        double up = await MeasureAsync(SpeedPhase.Upload, progress, ping, ct).ConfigureAwait(false);

        progress.Report(new SpeedProgress(SpeedPhase.Done, 0, 1, ping));
        return new SpeedResult(ping, jitter, down, up);
    }

    private async Task<(double Ping, double Jitter)> MeasurePingAsync(IProgress<SpeedProgress> progress, CancellationToken ct)
    {
        var rtts = new List<double>();
        for (int i = 0; i < 7; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using var resp = await _http.GetAsync(DownUrl + "0", HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            sw.Stop();
            if (i > 0) rtts.Add(sw.Elapsed.TotalMilliseconds); // birinchisi TLS ulanishini o'z ichiga oladi
            progress.Report(new SpeedProgress(SpeedPhase.Ping, 0, (i + 1) / 7.0));
        }
        return (SpeedMath.Median(rtts), SpeedMath.Jitter(rtts));
    }

    private async Task<double> MeasureAsync(SpeedPhase phase, IProgress<SpeedProgress> progress, double ping, CancellationToken ct)
    {
        long total = 0;
        var clock = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(PhaseSeconds));

        int workers = phase == SpeedPhase.Download ? 4 : 3;
        var tasks = Enumerable.Range(0, workers).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    if (phase == SpeedPhase.Download)
                        await DownloadOnceAsync(b => Interlocked.Add(ref total, b), cts.Token).ConfigureAwait(false);
                    else
                        await UploadOnceAsync(b => Interlocked.Add(ref total, b), cts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException) { }
        }, CancellationToken.None)).ToArray();

        // Namuna olish: har 200 ms da oxirgi ~1 soniyadagi tezlik (spidometr), bosqich oxirida isinish davridan keyingi o'rtacha
        long bytesAtWarmup = -1;
        double warmupAt = 0;
        long lastBytes = 0;
        double lastT = 0;
        double current = 0;
        while (!cts.IsCancellationRequested)
        {
            try { await Task.Delay(200, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }

            double t = clock.Elapsed.TotalSeconds;
            long now = Interlocked.Read(ref total);
            if (bytesAtWarmup < 0 && t >= WarmupSeconds) { bytesAtWarmup = now; warmupAt = t; }

            double instant = SpeedMath.Mbps(now - lastBytes, t - lastT);
            current = current == 0 ? instant : current * 0.6 + instant * 0.4; // silliq o'zgarish
            lastBytes = now;
            lastT = t;
            progress.Report(new SpeedProgress(phase, current, Math.Min(1, t / PhaseSeconds), ping));
        }

        cts.Cancel();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        double elapsed = clock.Elapsed.TotalSeconds;
        long all = Interlocked.Read(ref total);
        if (bytesAtWarmup >= 0 && elapsed - warmupAt > 1)
            return SpeedMath.Mbps(all - bytesAtWarmup, elapsed - warmupAt);
        return SpeedMath.Mbps(all, elapsed);
    }

    private async Task DownloadOnceAsync(Action<long> count, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(DownUrl + "25000000", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buf = new byte[64 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) count(n);
    }

    private async Task UploadOnceAsync(Action<long> count, CancellationToken ct)
    {
        using var content = new CountingContent(4 * 1024 * 1024, count);
        using var resp = await _http.PostAsync(UpUrl, content, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>Yuborilgan baytlarni real vaqtda sanaydigan tana (bir tekis grafik uchun).</summary>
    private sealed class CountingContent : HttpContent
    {
        private readonly long _length;
        private readonly Action<long> _count;

        public CountingContent(long length, Action<long> count)
        {
            _length = length;
            _count = count;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var chunk = new byte[64 * 1024];
            long left = _length;
            while (left > 0)
            {
                int n = (int)Math.Min(chunk.Length, left);
                await stream.WriteAsync(chunk.AsMemory(0, n)).ConfigureAwait(false);
                _count(n);
                left -= n;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
