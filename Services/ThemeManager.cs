using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace TrafficMonitor.Services;

/// <summary>
/// Tanlangan uslub + mavzu (StyleCatalog) bo'yicha Application resurslarini yozadi.
/// Hamma oynalar DynamicResource ishlatadi, shuning uchun o'zgarish darhol ko'rinadi.
/// </summary>
public static class ThemeManager
{
    public static void Apply(AppSettings s)
    {
        var t = StyleCatalog.Get(s.Style, s.Theme);
        var r = Application.Current.Resources;

        r["Bg"] = BuildBackground(t);
        r["Sidebar"] = Br(t.Sidebar);
        r["Card"] = Br(t.Card);

        // Neumorphism: ikki yo'nalishli yorug'lik/soya (bo'rtma: yuqori-chap yorug', pastki-o'ng soya; ichkariga botirilgan: teskari)
        if (t.IsNeumorphic && !string.IsNullOrEmpty(t.HighlightColor))
        {
            r["CardBorder"] = BuildBevel(t.HighlightColor!, t.ShadowColor, raised: true);
            r["InsetBorder"] = BuildBevel(t.ShadowColor, t.HighlightColor!, raised: false);
            r["RaisedEffect"] = MakeRaisedShadow(t);
            r["CtlSurface"] = Br(t.Card);
        }
        else
        {
            var borderBrush = Br(t.CardBorder);
            r["CardBorder"] = borderBrush;
            r["InsetBorder"] = borderBrush;
            r["RaisedEffect"] = null;
            r["CtlSurface"] = Br(t.SegBg);
        }

        r["TextPrimary"] = Br(t.TextPrimary);
        r["TextSecondary"] = Br(t.TextSecondary);
        r["Accent"] = Br(t.Accent);
        string accentTextHex = t.AccentText ?? "#FFFFFF";
        r["AccentText"] = Br(accentTextHex);
        r["ToggleThumbOn"] = Br(accentTextHex);
        r["ToggleThumbOff"] = Br(t.IsMonochrome && s.Theme == AppTheme.Dark ? "#D4D4D8" : "#FFFFFF");

        r["Hover"] = Br(t.Hover);
        r["RowLine"] = Br(t.RowLine);
        r["SegBg"] = Br(t.SegBg);
        r["SegSelected"] = Br(t.SegSelected);
        r["SegSelectedText"] = Br(t.SegSelectedText);
        r["ToggleOff"] = Br(t.ToggleOff);
        r["ScrollThumb"] = Br(t.ScrollThumb);
        r["WidgetBg"] = Br(t.WidgetBg);

        r["CardRadius"] = new CornerRadius(t.CardRadius);
        r["CtlRadius"] = new CornerRadius(t.CtlRadius);
        r["CtlInnerRadius"] = new CornerRadius(t.CtlInnerRadius);
        r["CardBorderThickness"] = new Thickness(t.BorderThickness);
        r["CardEffect"] = t.HasShadow ? MakeShadow(t) : null;

        // Standart boshqaruv elementlari (menyu, maslahat, matn maydoni...) ham tungi rejimda oq, kunduzgida qora matn olsin
        var text = Br(StyleCatalog.Solid(t.TextPrimary));
        var surface = Br(StyleCatalog.Surface(t));
        var accent = Br(StyleCatalog.Solid(t.Accent));
        r[SystemColors.ControlTextBrushKey] = text;
        r[SystemColors.WindowTextBrushKey] = text;
        r[SystemColors.MenuTextBrushKey] = text;
        r[SystemColors.InfoTextBrushKey] = text;
        r[SystemColors.GrayTextBrushKey] = Br(StyleCatalog.BlendOver(t.TextSecondary, StyleCatalog.Surface(t)));
        r[SystemColors.ControlBrushKey] = surface;
        r[SystemColors.WindowBrushKey] = surface;
        r[SystemColors.MenuBrushKey] = surface;
        r[SystemColors.InfoBrushKey] = surface;
        r[SystemColors.HighlightBrushKey] = accent;
        r[SystemColors.HighlightTextBrushKey] = Br(accentTextHex);

        r["UiFontFamily"] = FontResolver.Get(FontCatalog.Find(FontCatalog.Interface, s.UiFontId));
    }

    /// <summary>
    /// Monochrome UI da barcha grafik va tezlik ko'rsatkichlari sof oq-qora-kulrang kontrastda chiqadi;
    /// boshqa uslublarda foydalanuvchi tanlagan ranglar saqlanadi.
    /// </summary>
    public static (string DownHex, string UpHex) EffectiveSpeedColors(AppSettings s)
    {
        if (s.Style == UiStyle.Monochrome)
            return s.Theme == AppTheme.Dark ? ("#FAFAFA", "#A1A1AA") : ("#09090B", "#71717A");
        return (s.DownloadColor, s.UploadColor);
    }

    /// <summary>Download/upload ranglari (foydalanuvchi tanlovi yoki Monochrome kontrast). Har safar yangilanadi.</summary>
    public static void ApplyColors(AppSettings s)
    {
        var r = Application.Current.Resources;
        var (down, up) = EffectiveSpeedColors(s);
        r["DownBrush"] = Br(down);
        r["UpBrush"] = Br(up);
    }

    private static SolidColorBrush Br(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush BuildBevel(string topLeftHex, string bottomRightHex, bool raised)
    {
        Color tl = (Color)ColorConverter.ConvertFromString(topLeftHex);
        Color br = (Color)ColorConverter.ConvertFromString(bottomRightHex);
        Color mid = Color.FromArgb(raised ? (byte)32 : (byte)24, br.R, br.G, br.B);

        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(raised ? (byte)230 : (byte)165, tl.R, tl.G, tl.B), 0.0));
        g.GradientStops.Add(new GradientStop(mid, 0.5));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(raised ? (byte)115 : (byte)215, br.R, br.G, br.B), 1.0));
        g.Freeze();
        return g;
    }

    private static Brush BuildBackground(StyleTokens t)
    {
        if (!t.HasGradient) return Br(t.Bg1);

        // CSS burchagi: 0 = pastdan yuqoriga, soat mili bo'yicha
        double rad = t.GradientAngle * Math.PI / 180.0;
        double dx = Math.Sin(rad), dy = -Math.Cos(rad);
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0.5 - dx / 2, 0.5 - dy / 2),
            EndPoint = new Point(0.5 + dx / 2, 0.5 + dy / 2)
        };
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(t.Bg1), 0));
        if (t.BgMid != null)
            g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(t.BgMid), 0.5));
        g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(t.Bg2), 1));
        g.Freeze();
        return g;
    }

    private static DropShadowEffect MakeShadow(StyleTokens t)
    {
        var e = new DropShadowEffect
        {
            BlurRadius = t.ShadowBlur,
            ShadowDepth = t.ShadowDepth,
            Direction = t.ShadowDirection,
            Opacity = t.ShadowOpacity,
            Color = (Color)ColorConverter.ConvertFromString(t.ShadowColor)
        };
        e.Freeze();
        return e;
    }

    private static DropShadowEffect MakeRaisedShadow(StyleTokens t)
    {
        var e = new DropShadowEffect
        {
            BlurRadius = Math.Max(8, t.ShadowBlur * 0.55),
            ShadowDepth = Math.Max(3, t.ShadowDepth * 0.55),
            Direction = t.ShadowDirection,
            Opacity = Math.Min(0.65, t.ShadowOpacity * 0.85),
            Color = (Color)ColorConverter.ConvertFromString(t.ShadowColor)
        };
        e.Freeze();
        return e;
    }

    /// <summary>Sarlavha satrini tungi/kunduzgi qiladi (Windows 10 20H1+ va Windows 11).</summary>
    public static void ApplyTitleBar(Window window, AppTheme theme)
    {
        IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
        int value = theme == AppTheme.Dark ? 1 : 0;
        // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE; eski Windows 10 buildlarida 19
        if (Native.DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
            Native.DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
    }

    /// <summary>Windows 11 Mica / Acrylic oyna fonini qo'llaydi (DWMWA_SYSTEMBACKDROP_TYPE = 38).</summary>
    public static void ApplyBackdrop(Window window, WindowBackdrop backdrop)
    {
        if (Environment.OSVersion.Version.Build < 22621) return;
        IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
        int val = backdrop switch
        {
            WindowBackdrop.Mica => 2,
            WindowBackdrop.Acrylic => 3,
            _ => 0
        };
        Native.DwmSetWindowAttribute(hwnd, 38, ref val, sizeof(int));
    }
}
