using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>Ilovaning tushunarli nomi (fayl tavsifidan) va ikonkasi (exe faylidan). Natijalar xotirada saqlanadi.</summary>
public sealed class AppInfoCache
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint count, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Exe ichidagi eng kattaga yaqin ikonkani oladi (128 px gacha): oddiy 32 px ikonkalar kattalashganda xira ko'rinadi.</summary>
    private static BitmapSource? ExtractLarge(string path)
    {
        var handles = new IntPtr[1];
        var ids = new int[1];
        try
        {
            uint n = PrivateExtractIcons(path, 0, 128, 128, handles, ids, 1, 0);
            if (n == 0 || handles[0] == IntPtr.Zero) return null;
            BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(handles[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]);
        }
    }

    public static AppInfoCache Instance { get; } = new();

    private readonly Dictionary<string, string> _display = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);

    public string Display(string app, string? path)
    {
        if (_display.TryGetValue(app, out var cached)) return cached;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return app; // yo'l hali noma'lum: keyin urinib ko'riladi

        string name = app;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            name = AppInfo.PickDisplayName(app, vi.FileDescription, vi.ProductName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        _display[app] = name;
        return name;
    }

    public ImageSource? Icon(string app, string? path)
    {
        if (_icons.TryGetValue(app, out var cached)) return cached;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

        var large = ExtractLarge(path);
        if (large != null)
        {
            _icons[app] = large;
            return large;
        }

        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            _icons[app] = src;
            return src;
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// Sayt ikonkalari (favicon): avval disk keshidan, so'ng saytning o'zidan (https://domen/favicon.ico) olinadi.
/// Faqat sozlamalarda yoqilgan bo'lsa tarmoqqa chiqadi; muvaffaqiyatsiz urinishlar 7 kun eslab qolinadi.
/// </summary>
public sealed class SiteIconService
{
    public static SiteIconService Instance { get; } = new();

    private const int MaxBytes = 256 * 1024;
    private static readonly TimeSpan FailTtl = TimeSpan.FromDays(7);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private readonly SemaphoreSlim _gate = new(3);
    private readonly Dictionary<string, ImageSource?> _mem = new(StringComparer.OrdinalIgnoreCase);

    // "v2": eski, past sifatli ikonkalar keshi ishlatilmaydi
    private static string Dir => Path.Combine(AppPaths.DataDir, "icons", "v2");

    private SiteIconService() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("NetMeter/1.4");

    private static ImageSource? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frames = dec.Frames;
            if (frames.Count == 0) return null;
            // .ico ichida bir nechta o'lcham bo'ladi: 128 pikseldan oshmaydigan eng kattasi
            var best = frames.Where(f => f.PixelWidth <= 128).OrderByDescending(f => f.PixelWidth).FirstOrDefault()
                       ?? frames.OrderBy(f => f.PixelWidth).First();
            best.Freeze();
            return best;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or IOException)
        {
            return null; // buzuq yoki qo'llab-quvvatlanmaydigan format
        }
    }

    /// <summary>Faqat xotira va disk: tarmoqqa chiqmaydi.</summary>
    public ImageSource? TryGet(string? domain)
    {
        if (!IconRules.IsFetchable(domain)) return null;
        if (_mem.TryGetValue(domain!, out var m)) return m;

        string file = Path.Combine(Dir, IconRules.CacheFileName(domain!));
        try
        {
            if (File.Exists(file))
            {
                var img = Decode(File.ReadAllBytes(file));
                if (img != null) { _mem[domain!] = img; return img; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    public async Task<ImageSource?> GetAsync(string? domain, bool allowNetwork)
    {
        var cached = TryGet(domain);
        if (cached != null || !allowNetwork || !IconRules.IsFetchable(domain)) return cached;

        string failMarker = Path.Combine(Dir, IconRules.CacheFileName(domain!) + ".fail");
        try
        {
            if (File.Exists(failMarker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(failMarker) < FailTtl) return null;
        }
        catch (IOException) { }

        await _gate.WaitAsync().ConfigureAwait(true);
        try
        {
            bool useService = ((App)Application.Current).Settings.UseIconService;
            byte[]? bestBytes = null;
            BitmapSource? best = null;

            foreach (string url in IconRules.Candidates(domain!, useService))
            {
                byte[]? bytes = await Download(url).ConfigureAwait(true);
                if (bytes == null || !IconRules.LooksLikeImage(bytes)) continue;
                var img = Decode(bytes) as BitmapSource;
                if (img == null) continue;

                if (best == null || img.PixelWidth > best.PixelWidth)
                {
                    best = img;
                    bestBytes = bytes;
                }
                if (best.PixelWidth >= IconRules.GoodIconWidth) break; // yetarlicha aniq
            }

            if (best != null && bestBytes != null)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    File.WriteAllBytes(Path.Combine(Dir, IconRules.CacheFileName(domain!)), bestBytes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                _mem[domain!] = best;
                return best;
            }

            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(failMarker, DateTime.UtcNow.ToString("O"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<byte[]?> Download(string url)
    {
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(true);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength is long len && len > MaxBytes) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(true);
            using var buf = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(chunk).ConfigureAwait(true)) > 0)
            {
                buf.Write(chunk, 0, n);
                if (buf.Length > MaxBytes) return null;
            }
            return buf.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
