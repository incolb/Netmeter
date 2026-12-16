namespace TrafficMonitor.Services;

public enum FontSource
{
    /// <summary>Dastur ichiga o'rnatilgan (Fonts/ papkasi, OFL litsenziyasi).</summary>
    Bundled,
    /// <summary>Windows bilan birga keladigan tizim shrifti.</summary>
    SystemAlways,
    /// <summary>Faqat foydalanuvchi kompyuterida o'rnatilgan bo'lsa ishlaydi.</summary>
    SystemOptional
}

/// <param name="Id">Sozlamalarda saqlanadigan barqaror kalit.</param>
/// <param name="Display">Tanlash ro'yxatida ko'rsatiladigan nom.</param>
/// <param name="Family">Shriftning ichki oila nomi (name jadvalidagi ID 1).</param>
/// <param name="Heavy">Qalin (Heavy) variant talab qilinadi.</param>
public sealed record FontInfo(string Id, string Display, string Family, FontSource Source, bool Heavy = false);

public static class FontCatalog
{
    public const string DefaultWidgetId = "inter";
    public const string DefaultUiId = "sans";

    /// <summary>Trafik yozuvi uchun shriftlar.</summary>
    public static readonly FontInfo[] Widget =
    {
        new("inter", "Inter", "Inter", FontSource.Bundled),
        new("manrope", "Manrope", "Manrope", FontSource.Bundled),
        new("plex", "IBM Plex Sans", "IBM Plex Sans", FontSource.Bundled),
        new("sourcesans", "Source Sans 3", "Source Sans 3", FontSource.Bundled),
        new("barlow", "Barlow", "Barlow", FontSource.Bundled),
        new("roboto", "Roboto", "Roboto", FontSource.Bundled),
        new("worksans", "Work Sans", "Work Sans", FontSource.Bundled),
        new("notosans", "Noto Sans", "Noto Sans", FontSource.Bundled),
        new("jbmono", "JetBrains Mono", "JetBrains Mono", FontSource.Bundled),
        new("robotomono", "Roboto Mono", "Roboto Mono", FontSource.Bundled),
        new("artifakt", "Artifakt Element Heavy", "Artifakt Element", FontSource.SystemOptional, Heavy: true),
    };

    /// <summary>Dastur interfeysi uchun shriftlar.</summary>
    public static readonly FontInfo[] Interface =
    {
        new("geist", "Geist Sans", "Geist", FontSource.Bundled),
        new("manrope", "Manrope", "Manrope", FontSource.Bundled),
        new("satoshi", "Satoshi", "Satoshi", FontSource.SystemOptional),
        new("jakarta", "Plus Jakarta Sans", "Plus Jakarta Sans", FontSource.Bundled),
        new("grotesk", "Space Grotesk", "Space Grotesk", FontSource.Bundled),
        new("inter", "Inter", "Inter", FontSource.Bundled),
        new("sora", "Sora", "Sora", FontSource.Bundled),
        new("sans", "Sans Serif", "Segoe UI", FontSource.SystemAlways),
        new("serif", "Serif", "Georgia", FontSource.SystemAlways),
        new("mono", "Monospace", "Consolas", FontSource.SystemAlways),
        new("montserrat", "Montserrat", "Montserrat", FontSource.Bundled),
        new("poppins", "Poppins", "Poppins", FontSource.Bundled),
    };

    public static FontInfo Find(FontInfo[] list, string? id) =>
        list.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase)) ?? list[0];

    public static bool Exists(FontInfo[] list, string? id) =>
        list.Any(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
}
