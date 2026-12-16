using System.Globalization;

namespace TrafficMonitor.Services;

/// <summary>WPFga bog'liq bo'lmagan rang hisoblari (kontrast, aralashtirish).</summary>
public static class ColorMath
{
    private static (int R, int G, int B) Rgb(string hex)
    {
        string h = StyleCatalog.Solid(hex).TrimStart('#');
        return (int.Parse(h.Substring(0, 2), NumberStyles.HexNumber),
                int.Parse(h.Substring(2, 2), NumberStyles.HexNumber),
                int.Parse(h.Substring(4, 2), NumberStyles.HexNumber));
    }

    private static string Hex(int r, int g, int b) => $"#{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";

    public static double Luminance(string hex)
    {
        var (r, g, b) = Rgb(hex);
        static double F(int c)
        {
            double s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * F(r) + 0.7152 * F(g) + 0.0722 * F(b);
    }

    public static double Contrast(string a, string b)
    {
        double l1 = Luminance(a), l2 = Luminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    /// <summary>
    /// Matn rangi fon ustida o'qilmay qolmasligi uchun kerak bo'lsa uni qoraytiradi yoki oqartiradi (rang turi saqlanadi).
    /// <paramref name="bg"/> shaffof bo'lsa, <paramref name="backdrop"/> (masalan, vazifalar paneli) ustiga qo'yib hisoblanadi.
    /// </summary>
    public static string EnsureContrast(string fg, string bg, string backdrop, double min = 3.0)
    {
        string solidBg = StyleCatalog.BlendOver(bg, StyleCatalog.Solid(backdrop));
        if (Contrast(fg, solidBg) >= min) return StyleCatalog.Solid(fg);

        var (r, g, b) = Rgb(fg);
        bool darken = Luminance(solidBg) > 0.4; // och fon: matnni to'qlashtiramiz
        for (int step = 1; step <= 20; step++)
        {
            double t = step * 0.05;
            string cand = darken
                ? Hex((int)(r * (1 - t)), (int)(g * (1 - t)), (int)(b * (1 - t)))
                : Hex((int)(r + (255 - r) * t), (int)(g + (255 - g) * t), (int)(b + (255 - b) * t));
            if (Contrast(cand, solidBg) >= min) return cand;
        }
        return darken ? "#000000" : "#FFFFFF";
    }
}
