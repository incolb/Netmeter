using System.Text.RegularExpressions;

namespace TrafficMonitor.Services;

/// <summary>Bitta uslub + mavzu uchun ranglar va shakl o'lchamlari. Ranglar #RRGGBB yoki #AARRGGBB.</summary>
public sealed record StyleTokens(
    string Bg1, string? BgMid, string Bg2, int GradientAngle,
    string Sidebar, string Card, string CardBorder,
    string TextPrimary, string TextSecondary, string Accent,
    string Hover, string RowLine, string SegBg, string SegSelected, string SegSelectedText,
    string ToggleOff, string ScrollThumb, string WidgetBg,
    double CardRadius, double CtlRadius, double CtlInnerRadius, double BorderThickness,
    double ShadowBlur, double ShadowDepth, double ShadowOpacity, string ShadowColor,
    string? HighlightColor = null,
    string? AccentText = null,
    double ShadowDirection = 270,
    bool IsNeumorphic = false,
    bool IsMonochrome = false,
    bool IsGlass = false,
    bool IsLiquidGlass = false)
{
    public bool HasGradient => Bg1 != Bg2 || BgMid != null;
    public bool HasShadow => ShadowOpacity > 0 && ShadowBlur > 0;
}

public static class StyleCatalog
{
    public static readonly Regex HexRx = new("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.Compiled);

    public static bool IsOpaque(string hex) => hex.Length == 7 || hex.StartsWith("#FF", StringComparison.OrdinalIgnoreCase);

    /// <summary>#AARRGGBB -> #RRGGBB (alfa kanalsiz).</summary>
    public static string Solid(string hex) => hex.Length == 9 ? "#" + hex.Substring(3) : hex;

    /// <summary>Menyu, maslahat oynasi va matn maydonlari uchun shaffof bo'lmagan sirt rangi.</summary>
    public static string Surface(StyleTokens t) => IsOpaque(t.Card) ? Solid(t.Card) : Solid(t.Bg1);

    /// <summary>Shaffof <paramref name="top"/> rangni shaffof bo'lmagan <paramref name="bottom"/> ustiga qo'yganda hosil bo'ladigan rang.</summary>
    public static string BlendOver(string top, string bottom)
    {
        static int H(string s, int i) => Convert.ToInt32(s.Substring(i, 2), 16);
        double a = top.Length == 9 ? H(top, 1) / 255.0 : 1.0;
        int o = top.Length == 9 ? 3 : 1;
        int[] r = new int[3];
        for (int k = 0; k < 3; k++)
            r[k] = (int)Math.Round(H(top, o + 2 * k) * a + H(bottom, 1 + 2 * k) * (1 - a));
        return $"#{r[0]:X2}{r[1]:X2}{r[2]:X2}";
    }

    public static string DisplayName(UiStyle s) => s switch
    {
        UiStyle.Notion => "Notion",
        UiStyle.Figma => "Minimalism (Figma)",
        UiStyle.Spotify => "Spotify",
        UiStyle.Windows11 => "Windows 11",
        UiStyle.Glass => "Glassmorphism",
        UiStyle.LiquidGlass => "Liquid Glass",
        UiStyle.Soft => "Organic / Soft UI",
        UiStyle.Neumorphism => "Neumorphism",
        UiStyle.Monochrome => "Monochrome UI",
        UiStyle.Retro => "Retro / Vintage",
        UiStyle.Aurora => "Aurora UI",
        UiStyle.Material => "Material Design",
        _ => s.ToString()
    };

    // c: Bg1, BgMid, Bg2, Sidebar, Card, CardBorder, Text, Text2, Accent, Hover, RowLine, SegBg, SegSel, SegSelText, ToggleOff, Scroll, WidgetBg
    private static StyleTokens Mk(string[] c, double cardR, double ctlR, double inR, double border,
        double blur = 0, double depth = 0, double shadowOp = 0, string shadowColor = "#000000", int angle = 135,
        string? highlight = null, string? accentText = null, double shadowDir = 270,
        bool neu = false, bool mono = false, bool glass = false, bool liquid = false) =>
        new(c[0], c[1].Length == 0 ? null : c[1], c[2], angle,
            c[3], c[4], c[5], c[6], c[7], c[8], c[9], c[10], c[11], c[12], c[13], c[14], c[15], c[16],
            cardR, ctlR, inR, border, blur, depth, shadowOp, shadowColor,
            highlight, accentText, shadowDir, neu, mono, glass, liquid);

    public static StyleTokens Get(UiStyle style, AppTheme theme)
    {
        bool d = theme == AppTheme.Dark;
        switch (style)
        {
            case UiStyle.Notion:
                return d
                    ? Mk(new[] { "#191919", "", "#191919", "#202020", "#1F1F1F", "#2F2F2F", "#EBEBEA", "#9B9A97", "#529CCA", "#2B2B2B", "#2A2A2A", "#252525", "#373737", "#FFFFFF", "#454545", "#454545", "#E6252525" }, 6, 4, 3, 1)
                    : Mk(new[] { "#FFFFFF", "", "#FFFFFF", "#F7F6F3", "#FFFFFF", "#E9E9E7", "#37352F", "#787774", "#2383E2", "#EFEFED", "#EDEDEB", "#F1F1EF", "#FFFFFF", "#37352F", "#D3D1CB", "#D3D1CB", "#F2F7F6F3" }, 6, 4, 3, 1);

            case UiStyle.Figma:
                return d
                    ? Mk(new[] { "#1E1E1E", "", "#1E1E1E", "#2C2C2C", "#2C2C2C", "#3D3D3D", "#FFFFFF", "#A3A3A3", "#0D99FF", "#383838", "#383838", "#252525", "#444444", "#FFFFFF", "#4A4A4A", "#4A4A4A", "#E62C2C2C" }, 8, 6, 5, 1)
                    : Mk(new[] { "#F5F5F5", "", "#F5F5F5", "#FFFFFF", "#FFFFFF", "#E6E6E6", "#1E1E1E", "#8C8C8C", "#0D99FF", "#F0F0F0", "#EEEEEE", "#EDEDED", "#FFFFFF", "#1E1E1E", "#CFCFCF", "#CFCFCF", "#F2FFFFFF" }, 8, 6, 5, 1);

            case UiStyle.Spotify:
                return d
                    ? Mk(new[] { "#121212", "", "#121212", "#000000", "#181818", "#282828", "#FFFFFF", "#B3B3B3", "#1DB954", "#2A2A2A", "#242424", "#1A1A1A", "#333333", "#FFFFFF", "#535353", "#535353", "#E6121212" }, 12, 20, 16, 1)
                    : Mk(new[] { "#F6F6F6", "", "#F6F6F6", "#FFFFFF", "#FFFFFF", "#E5E5E5", "#121212", "#6A6A6A", "#1DB954", "#EEEEEE", "#EEEEEE", "#EBEBEB", "#FFFFFF", "#121212", "#BDBDBD", "#BDBDBD", "#F2FFFFFF" }, 12, 20, 16, 1);

            case UiStyle.Glass:
                return d
                    ? Mk(new[] { "#1C1042", "#0D2B4F", "#09182E", "#22FFFFFF", "#2BFFFFFF", "#58FFFFFF", "#FFFFFF", "#C8D3ED", "#7DD3FC", "#38FFFFFF", "#28FFFFFF", "#33071022", "#4CFFFFFF", "#FFFFFF", "#55FFFFFF", "#66FFFFFF", "#AA17203A" },
                        20, 14, 11, 1.25, blur: 28, depth: 8, shadowOp: 0.42, shadowColor: "#040814", angle: 135,
                        highlight: "#99FFFFFF", accentText: "#09182E", glass: true)
                    : Mk(new[] { "#C4E2FF", "#EAD7FF", "#D2F0FF", "#78FFFFFF", "#98FFFFFF", "#D8FFFFFF", "#151F38", "#485575", "#4F6EF7", "#7AFFFFFF", "#5CFFFFFF", "#66FFFFFF", "#DDFFFFFF", "#151F38", "#88A2AEC8", "#887A8BA8", "#D8FFFFFF" },
                        20, 14, 11, 1.25, blur: 28, depth: 8, shadowOp: 0.22, shadowColor: "#4E6294", angle: 135,
                        highlight: "#F5FFFFFF", accentText: "#FFFFFF", glass: true);

            case UiStyle.LiquidGlass:
                return d
                    ? Mk(new[] { "#0B0E16", "#161B29", "#0D111A", "#26FFFFFF", "#24FFFFFF", "#66FFFFFF", "#FAFAFA", "#B8C0D0", "#F4F6FA", "#34FFFFFF", "#26FFFFFF", "#400A0D14", "#F4F6FA", "#0B0E16", "#45FFFFFF", "#66FFFFFF", "#B8121622" },
                        22, 16, 12, 1.35, blur: 32, depth: 10, shadowOp: 0.50, shadowColor: "#000000", angle: 140,
                        highlight: "#CCFFFFFF", accentText: "#0B0E16", glass: true, liquid: true)
                    : Mk(new[] { "#D6DAE2", "#E8EBF0", "#BCC3CF", "#CCFFFFFF", "#A8FFFFFF", "#EBFFFFFF", "#111318", "#505766", "#14161C", "#88FFFFFF", "#66FFFFFF", "#70FFFFFF", "#14161C", "#FFFFFF", "#8896A0B0", "#88768090", "#E0F2F4F8" },
                        22, 16, 12, 1.35, blur: 30, depth: 8, shadowOp: 0.22, shadowColor: "#545E70", angle: 140,
                        highlight: "#FFFFFFFF", accentText: "#FFFFFF", glass: true, liquid: true);

            case UiStyle.Soft:
                return d
                    ? Mk(new[] { "#2A2E37", "", "#2A2E37", "#2A2E37", "#2A2E37", "#1AFFFFFF", "#E6E9EF", "#8F98A8", "#8AA4FF", "#323743", "#353A46", "#252931", "#343A47", "#FFFFFF", "#3E4553", "#444B5A", "#F22A2E37" }, 22, 14, 12, 1, 22, 8, 0.5)
                    : Mk(new[] { "#E6EBF2", "", "#E6EBF2", "#E6EBF2", "#E6EBF2", "#F0FFFFFF", "#3D4A5C", "#7B8798", "#6C8EF5", "#DCE2EC", "#D7DDE8", "#DDE3EC", "#EEF2F8", "#3D4A5C", "#C5CCD8", "#BFC7D4", "#F2E6EBF2" }, 22, 14, 12, 1, 22, 8, 0.25, "#A3B1C6");

            case UiStyle.Neumorphism:
                return d
                    ? Mk(new[] { "#242933", "", "#242933", "#242933", "#242933", "#353C4B", "#EEF2F7", "#96A1B5", "#7C98FF", "#2B313E", "#303746", "#1D212A", "#2C3240", "#FFFFFF", "#1C2029", "#3E4657", "#F2242933" },
                        20, 14, 11, 1.5, blur: 22, depth: 7, shadowOp: 0.65, shadowColor: "#12151B",
                        highlight: "#384050", accentText: "#FFFFFF", shadowDir: 315, neu: true)
                    : Mk(new[] { "#E8EEF5", "", "#E8EEF5", "#E8EEF5", "#E8EEF5", "#FFFFFF", "#243044", "#5F6E85", "#4C6EF5", "#DFE7F1", "#D1DBE8", "#DCE4EF", "#EFF4FA", "#243044", "#D5DFEC", "#B8C5D6", "#F2E8EEF5" },
                        20, 14, 11, 1.5, blur: 22, depth: 7, shadowOp: 0.42, shadowColor: "#B5C2D4",
                        highlight: "#FFFFFF", accentText: "#FFFFFF", shadowDir: 315, neu: true);

            case UiStyle.Monochrome:
                return d
                    ? Mk(new[] { "#09090B", "", "#09090B", "#0C0C0E", "#121215", "#27272A", "#FAFAFA", "#A1A1AA", "#FAFAFA", "#1C1C20", "#222226", "#18181B", "#FAFAFA", "#09090B", "#27272A", "#3F3F46", "#F20C0C0E" },
                        12, 8, 6, 1, blur: 0, depth: 0, shadowOp: 0, shadowColor: "#000000",
                        accentText: "#09090B", mono: true)
                    : Mk(new[] { "#F4F4F5", "", "#F4F4F5", "#FAFAFA", "#FFFFFF", "#E4E4E7", "#09090B", "#71717A", "#18181B", "#EDEDEF", "#E4E4E7", "#ECECEE", "#18181B", "#FFFFFF", "#D4D4D8", "#A1A1AA", "#F5FFFFFF" },
                        12, 8, 6, 1, blur: 12, depth: 2, shadowOp: 0.06, shadowColor: "#000000",
                        accentText: "#FFFFFF", mono: true);

            case UiStyle.Retro:
                return d
                    ? Mk(new[] { "#2B2118", "", "#2B2118", "#231A12", "#36291D", "#8C6B3F", "#F1E4C3", "#B59A6B", "#E07A5F", "#402F20", "#4A3926", "#261C14", "#4A3926", "#F1E4C3", "#5A4630", "#6B5238", "#F22B2118" }, 2, 2, 2, 2)
                    : Mk(new[] { "#F1E7D0", "", "#F1E7D0", "#E8DAB8", "#FAF3E0", "#3B2A1A", "#3B2A1A", "#7A6246", "#C0392B", "#EAD9B5", "#D8C8A3", "#EBDDBB", "#FAF3E0", "#3B2A1A", "#B9A47C", "#A58F63", "#F2F1E7D0" }, 2, 2, 2, 2);

            case UiStyle.Aurora:
                return d
                    ? Mk(new[] { "#06141B", "#123B3F", "#2A1B5E", "#33000000", "#1FFFFFFF", "#33FFFFFF", "#F3F7FB", "#A9B8D0", "#5EEAD4", "#26FFFFFF", "#1FFFFFFF", "#33000000", "#33FFFFFF", "#FFFFFF", "#4DFFFFFF", "#55FFFFFF", "#CC0B1F2A" }, 16, 12, 10, 1, 20, 4, 0.3, "#000000", 120)
                    : Mk(new[] { "#DDF7F0", "#EDE7FF", "#D9EAFF", "#66FFFFFF", "#B3FFFFFF", "#99FFFFFF", "#0F2A3A", "#4C6475", "#0D9488", "#66FFFFFF", "#55FFFFFF", "#66FFFFFF", "#CCFFFFFF", "#0F2A3A", "#80A0B8C0", "#80869AA8", "#E6FFFFFF" }, 16, 12, 10, 1, 20, 4, 0.15, "#3B6A8A", 120);

            case UiStyle.Material:
                return d
                    ? Mk(new[] { "#141218", "", "#141218", "#1D1B20", "#211F26", "#49454F", "#E6E0E9", "#CAC4D0", "#D0BCFF", "#2B2930", "#36343B", "#2B2930", "#4A4458", "#E8DEF8", "#938F99", "#49454F", "#F21D1B20" }, 16, 20, 16, 1, 8, 1, 0.35)
                    : Mk(new[] { "#FEF7FF", "", "#FEF7FF", "#F3EDF7", "#F7F2FA", "#CAC4D0", "#1D1B20", "#49454F", "#6750A4", "#ECE6F0", "#E7E0EC", "#ECE6F0", "#E8DEF8", "#1D192B", "#79747E", "#CAC4D0", "#F2F3EDF7" }, 16, 20, 16, 1, 8, 1, 0.18);

            default: // Windows11
                return d
                    ? Mk(new[] { "#202020", "", "#202020", "#1C1C1C", "#2B2B2B", "#3A3A3A", "#FFFFFF", "#A0A0A0", "#60CDFF", "#333333", "#343434", "#272727", "#3A3A3A", "#FFFFFF", "#5A5A5A", "#6B6B6B", "#E62B2B2B" }, 8, 4, 4, 1)
                    : Mk(new[] { "#F3F3F3", "", "#F3F3F3", "#EEEEEE", "#FBFBFB", "#E5E5E5", "#1B1B1B", "#605E5C", "#0067C0", "#F0F0F0", "#EBEBEB", "#E9E9E9", "#FFFFFF", "#1B1B1B", "#9C9C9C", "#A0A0A0", "#F2F3F3F3" }, 8, 4, 4, 1);
        }
    }
}
