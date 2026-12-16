using System.Windows;
using System.Windows.Media;

namespace TrafficMonitor.Services;

/// <summary>FontCatalog yozuvini WPF FontFamily ga aylantiradi. O'rnatilgan shriftlar Fonts/ resurs papkasidan olinadi.</summary>
public static class FontResolver
{
    private const string Fallback = "Segoe UI";
    private static readonly Uri BundleBase = new("pack://application:,,,/Fonts/");
    private static HashSet<string>? _installed;

    public static FontFamily Get(FontInfo f) => f.Source switch
    {
        FontSource.Bundled => new FontFamily(BundleBase, "./#" + f.Family + ", " + Fallback),
        _ => new FontFamily(f.Family + ", " + Fallback)
    };

    public static FontWeight Weight(FontInfo f, FontWeight normal) => f.Heavy ? FontWeights.Heavy : normal;

    /// <summary>Tizim shrifti kompyuterda bormi (o'rnatilgan va Windows shriftlari doim mavjud hisoblanadi).</summary>
    public static bool IsAvailable(FontInfo f)
    {
        if (f.Source != FontSource.SystemOptional) return true;

        _installed ??= LoadInstalled();
        if (_installed.Contains(f.Family)) return true;
        // Masalan "Artifakt Element Heavy" alohida oila nomi bilan o'rnatilgan bo'lishi mumkin
        return _installed.Any(n => n.StartsWith(f.Family, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> LoadInstalled()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FontFamily ff in Fonts.SystemFontFamilies)
        {
            set.Add(ff.Source);
            foreach (string n in ff.FamilyNames.Values) set.Add(n);
        }
        return set;
    }
}
