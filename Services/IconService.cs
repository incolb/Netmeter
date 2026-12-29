using System.Collections.Concurrent;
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

/// <summary>Ilovaning tushunarli nomi (fayl tavsifidan) va ikonkasi (exe faylidan + jonli jarayon izlash). Natijalar xotirada saqlanadi.</summary>
public sealed class AppInfoCache
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint count, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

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
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException) { return null; }
        finally { if (handles[0] != IntPtr.Zero) DestroyIcon(handles[0]); }
    }

    public static AppInfoCache Instance { get; } = new();

    private readonly ConcurrentDictionary<string, string> _display = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ImageSource> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string?> _livePaths = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxMemCache = 400;

    public string Display(string app, string? path)
    {
        if (_display.TryGetValue(app, out var cached)) return cached;
        path ??= TryFindRunningExePath(app);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return app;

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

    public string? TryFindRunningExePath(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        string clean = app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app.Trim();
        if (_livePaths.TryGetValue(clean, out var found)) return found;
        try
        {
            foreach (var p in Process.GetProcessesByName(clean))
            {
                try
                {
                    string? fn = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(fn) && File.Exists(fn))
                    {
                        _livePaths[clean] = fn;
                        return fn;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return null;
    }

    public ImageSource? Icon(string app, string? path)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        if (_icons.TryGetValue(app, out var cached)) return cached;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            path = TryFindRunningExePath(app);
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

        var large = ExtractLarge(path);
        if (large != null) { if (_icons.Count > MaxMemCache) _icons.Clear(); _icons[app] = large; return large; }

        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            if (_icons.Count > MaxMemCache) _icons.Clear();
            _icons[app] = src;
            return src;
        }
        catch { return null; }
    }
}

/// <summary>
/// Universal Sayt, Platforma, Xost va Ilova Ikonkalari xizmati:
/// Avval mahalliy disk keshidan, topilmasa internetdan (Google S2 64px / DuckDuckGo / favicon) avtomatik yuklab saqlaydi.
/// </summary>
public sealed class SiteIconService
{
    public static SiteIconService Instance { get; } = new();

    private const int MaxBytes = 256 * 1024;
    private const int MaxMemIcons = 450;
    private const int MaxDiskIconFiles = 500;
    private static readonly TimeSpan FailTtl = TimeSpan.FromHours(6);
    private int _diskWriteCounter;

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly SemaphoreSlim _gate = new(6);
    private readonly ConcurrentDictionary<string, ImageSource?> _mem = new(StringComparer.OrdinalIgnoreCase);

    private static string Dir => Path.Combine(AppPaths.DataDir, "icons", "v3");

    /// <summary>Diskdagi ikonka keshini 500 ta eng yangi fayl chegarasida ushlab turadi.</summary>
    public static int PruneDiskCache()
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(Dir)) return 0;
            var files = new DirectoryInfo(Dir).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            if (files.Count <= MaxDiskIconFiles) return 0;
            foreach (var f in files.Skip(MaxDiskIconFiles))
            {
                try { f.Delete(); removed++; } catch { }
            }
        }
        catch { }
        return removed;
    }

    private SiteIconService() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 NetMeter/6.3");

    internal static ImageSource? Decode(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frames = dec.Frames;
            if (frames.Count == 0) return null;
            var best = frames.Where(f => f.PixelWidth <= 128).OrderByDescending(f => f.PixelWidth).FirstOrDefault()
                       ?? frames.OrderBy(f => f.PixelWidth).First();
            best.Freeze();
            return best;
        }
        catch { return null; }
    }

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
        catch { }
        return null;
    }

    public async Task<ImageSource?> GetAsync(string? domain, bool allowNetwork = true)
    {
        var cached = TryGet(domain);
        if (cached != null || !allowNetwork || !IconRules.IsFetchable(domain)) return cached;

        string failMarker = Path.Combine(Dir, IconRules.CacheFileName(domain!) + ".fail");
        try
        {
            if (File.Exists(failMarker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(failMarker) < FailTtl) return null;
        }
        catch { }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var recheck = TryGet(domain);
            if (recheck != null) return recheck;

            bool useService = true;
            try { if (Application.Current is App a) useService = a.Settings.UseIconService; } catch { }

            byte[]? bestBytes = null;
            BitmapSource? best = null;

            foreach (string url in IconRules.Candidates(domain!, useService))
            {
                byte[]? bytes = await Download(url).ConfigureAwait(false);
                if (bytes == null || !IconRules.LooksLikeImage(bytes)) continue;
                var img = Decode(bytes) as BitmapSource;
                if (img == null) continue;

                if (best == null || img.PixelWidth > best.PixelWidth)
                {
                    best = img;
                    bestBytes = bytes;
                }
                if (best.PixelWidth >= IconRules.GoodIconWidth) break;
            }

            if (best != null && bestBytes != null)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    File.WriteAllBytes(Path.Combine(Dir, IconRules.CacheFileName(domain!)), bestBytes);
                    if (Interlocked.Increment(ref _diskWriteCounter) % 40 == 0)
                        _ = Task.Run(PruneDiskCache);
                }
                catch { }
                if (_mem.Count > MaxMemIcons) _mem.Clear();
                _mem[domain!] = best;
                return best;
            }

            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(failMarker, DateTime.UtcNow.ToString("O"));
            }
            catch { }
            return null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Universal ikonka oluvchi: ilova (EXE -> online domen), platforma, sayt yoki xost uchun aniq ikonka topadi.</summary>
    public async Task<ImageSource?> ResolveAnyAsync(string? nameOrHost, string? exePath = null, bool allowNetwork = true)
    {
        if (string.IsNullOrWhiteSpace(nameOrHost)) return null;
        // 1. Mahalliy Windows EXE ikonkasi (eng sifatli)
        var exeIcon = AppInfoCache.Instance.Icon(nameOrHost, exePath);
        if (exeIcon != null) return exeIcon;

        // 2. Domen/platforma/tashkilot -> online favicon
        string? dom = IconRules.ResolveDomainForEntity(nameOrHost);
        if (!string.IsNullOrEmpty(dom))
            return await GetAsync(dom, allowNetwork).ConfigureAwait(false);
        return null;
    }

    private async Task<byte[]?> Download(string url)
    {
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength is long len && len > MaxBytes) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buf = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
            {
                buf.Write(chunk, 0, n);
                if (buf.Length > MaxBytes) return null;
            }
            return buf.ToArray();
        }
        catch { return null; }
    }
}

/// <summary>
/// Yagona vizual uslubdagi Davlat Bayroqlari xizmati (235+ ISO-A2 davlatlar):
/// flagcdn.com/w40/{code}.png dan yagona o'lcham va uslubdagi bayroqlarni yuklab diskda keshlaydi.
/// </summary>
public sealed class CountryFlagService
{
    public static CountryFlagService Instance { get; } = new();

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly SemaphoreSlim _gate = new(6);
    private readonly ConcurrentDictionary<string, ImageSource?> _mem = new(StringComparer.OrdinalIgnoreCase);

    private static string Dir => Path.Combine(AppPaths.DataDir, "icons", "flags");

    private CountryFlagService() => _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 NetMeter/6.3");

    public ImageSource? TryGet(string? iso2)
    {
        if (string.IsNullOrWhiteSpace(iso2) || iso2.Length != 2) return null;
        string code = iso2.ToLowerInvariant();
        if (_mem.TryGetValue(code, out var m)) return m;

        string file = Path.Combine(Dir, $"{code}.png");
        try
        {
            if (File.Exists(file))
            {
                var img = SiteIconService.Decode(File.ReadAllBytes(file));
                if (img != null) { _mem[code] = img; return img; }
            }
        }
        catch { }
        return null;
    }

    public async Task<ImageSource?> GetAsync(string? iso2)
    {
        if (string.IsNullOrWhiteSpace(iso2) || iso2.Length != 2) return null;
        string code = iso2.ToLowerInvariant();
        var cached = TryGet(code);
        if (cached != null) return cached;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            cached = TryGet(code);
            if (cached != null) return cached;

            using var resp = await _http.GetAsync($"https://flagcdn.com/w40/{code}.png").ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (!IconRules.LooksLikeImage(bytes)) return null;
            var img = SiteIconService.Decode(bytes);
            if (img == null) return null;

            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllBytes(Path.Combine(Dir, $"{code}.png"), bytes);
            }
            catch { }
            _mem[code] = img;
            return img;
        }
        catch { return null; }
        finally { _gate.Release(); }
    }
}
