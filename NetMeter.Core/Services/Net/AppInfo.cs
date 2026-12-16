using System.Globalization;
using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>Ilova nomi va ikonka olish qoidalari (WPFga bog'liq emas).</summary>
public static class AppInfo
{
    /// <summary>
    /// Fayl tavsifi (FileDescription) odatda "Yandex", "Google Chrome" kabi tushunarli nom beradi; jarayon nomi esa "browser", "msedge".
    /// Tavsif bo'sh, juda uzun yoki shunchaki jarayon nomi bo'lsa, mahsulot nomi, u ham bo'lmasa jarayon nomi ishlatiladi.
    /// </summary>
    public static string PickDisplayName(string processName, string? description, string? product)
    {
        static bool Usable(string? s, string proc) =>
            !string.IsNullOrWhiteSpace(s) && s!.Trim().Length <= 40 &&
            !string.Equals(s.Trim(), proc, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(s.Trim(), proc + ".exe", StringComparison.OrdinalIgnoreCase);

        if (Usable(description, processName)) return description!.Trim();
        if (Usable(product, processName)) return product!.Trim();
        return processName;
    }
}

/// <summary>Sayt ikonkasi (favicon) olish qoidalari.</summary>
public static class IconRules
{
    /// <summary>Faqat oddiy ochiq domenlar uchun ikonka olinadi (IP, mahalliy va noto'g'ri nomlar uchun emas).</summary>
    public static bool IsFetchable(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253) return false;
        if (IPAddress.TryParse(domain, out _)) return false;
        if (!domain.Contains('.')) return false;
        if (domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || domain.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)) return false;
        return domain.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') && !domain.StartsWith('.') && !domain.StartsWith('-');
    }

    /// <summary>Yuklangan baytlar haqiqatan rasmga o'xshaydimi (HTML xato sahifasi emasmi): ICO, PNG, GIF, JPEG, BMP, WebP.</summary>
    public static bool LooksLikeImage(byte[] b)
    {
        if (b.Length < 8) return false;
        return (b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0)                      // ICO
            || (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)           // PNG
            || (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46)                           // GIF
            || (b[0] == 0xFF && b[1] == 0xD8)                                           // JPEG
            || (b[0] == 0x42 && b[1] == 0x4D)                                           // BMP
            || (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46);          // RIFF (WebP)
    }

    /// <summary>
    /// Ikonka manzillari. Avval saytning o'zidagi katta ikonka (apple-touch-icon, 180 px), keyin favicon.ico;
    /// <paramref name="useService"/> yoqilgan bo'lsa, oxirgi zaxira sifatida yuqori aniqlikdagi ikonka xizmati (domen nomi yuboriladi).
    /// </summary>
    public static IEnumerable<string> Candidates(string domain, bool useService = false)
    {
        domain = domain.Trim().ToLowerInvariant();
        bool www = domain.StartsWith("www.", StringComparison.Ordinal);
        yield return $"https://{domain}/apple-touch-icon.png";
        yield return $"https://{domain}/favicon.ico";
        if (!www)
        {
            yield return $"https://www.{domain}/apple-touch-icon.png";
            yield return $"https://www.{domain}/favicon.ico";
        }
        if (useService) yield return $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(domain)}&sz=128";
    }

    /// <summary>Shu kenglikdan (piksel) katta ikonka yetarli: qidiruv to'xtatiladi.</summary>
    public const int GoodIconWidth = 96;

    /// <summary>Diskdagi kesh fayl nomi (domen nomidan xavfsiz).</summary>
    public static string CacheFileName(string domain) =>
        new string(domain.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray()) + ".ico";
}

/// <summary>Ikonkasi bo'lmagan ilova/saytlar uchun nomga qarab barqaror rang (harfli avatar).</summary>
public static class AvatarPalette
{
    public static string ColorFor(string name)
    {
        unchecked
        {
            int h = 17;
            foreach (char c in name.ToLowerInvariant()) h = h * 31 + c;
            double hue = (uint)h % 360;
            return Hsl(hue, 0.55, 0.42);
        }
    }

    private static string Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x)
        };
        return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}",
            (int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
    }
}
