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
    public static bool IsMonochrome =>
        Application.Current is App app && app.Settings?.Style == UiStyle.Monochrome;

    public static void Apply(AppSettings s)
    {
        var t = StyleCatalog.Get(s.Style, s.Theme);
        var r = Application.Current.Resources;
        bool dark = s.Theme == AppTheme.Dark;

        r["Bg"] = t.IsGlass ? BuildGlassCanvas(t, dark) : BuildBackground(t);
        r["Sidebar"] = t.IsGlass ? BuildGlassCard(t.Sidebar, dark, stronger: false) : Br(t.Sidebar);
        r["Card"] = t.IsGlass ? BuildGlassCard(t.Card, dark, stronger: t.IsLiquidGlass) : Br(t.Card);

        // Kuchsiz GPU / dasturiy render / eski Win10 noutbuklarda og'ir DropShadow blur ni avtomatik o'chirib silliq ishlashni ta'minlaymiz
        bool lowSpec = (RenderCapability.Tier >> 16) == 0 || Environment.ProcessorCount <= 2;

        if (t.IsNeumorphic && !string.IsNullOrEmpty(t.HighlightColor))
        {
            r["CardBorder"] = BuildBevel(t.HighlightColor!, t.ShadowColor, raised: true);
            r["InsetBorder"] = BuildBevel(t.ShadowColor, t.HighlightColor!, raised: false);
            r["RaisedEffect"] = lowSpec ? null : MakeRaisedShadow(t);
            r["CtlSurface"] = Br(t.Card);
            r["GlassSheen"] = Brushes.Transparent;
        }
        else if (t.IsGlass && !string.IsNullOrEmpty(t.HighlightColor))
        {
            r["CardBorder"] = BuildGlassRim(t.HighlightColor!, t.CardBorder);
            r["InsetBorder"] = Br(t.CardBorder);
            r["RaisedEffect"] = lowSpec ? null : MakeGlassButtonShadow(t, dark);
            r["CtlSurface"] = BuildGlassCard(t.SegBg, dark, stronger: false);
            r["GlassSheen"] = BuildGlassSheen(dark);
        }
        else
        {
            var borderBrush = Br(t.CardBorder);
            r["CardBorder"] = borderBrush;
            r["InsetBorder"] = borderBrush;
            r["RaisedEffect"] = null;
            r["CtlSurface"] = Br(t.SegBg);
            r["GlassSheen"] = Brushes.Transparent;
        }

        r["TextPrimary"] = Br(t.TextPrimary);
        r["TextSecondary"] = Br(t.TextSecondary);
        r["Accent"] = Br(t.Accent);
        string accentTextHex = t.AccentText ?? "#FFFFFF";
        r["AccentText"] = Br(accentTextHex);
        r["ToggleThumbOn"] = Br(accentTextHex);
        r["ToggleThumbOff"] = Br((t.IsMonochrome || t.IsLiquidGlass) && dark ? "#D4D4D8" : "#FFFFFF");

        // 4-skreenshot uslubidagi nur sochuvchi faol Toggle va taktil tugma hover effektlari (kuchsiz PC da yengillashtiriladi)
        r["ToggleGlowEffect"] = lowSpec ? null : MakeAccentGlow(t.Accent, blur: t.IsNeumorphic || t.IsGlass ? 16 : 11, opacity: dark ? 0.55 : 0.45);
        r["ThumbShadow"] = lowSpec ? null : MakeThumbShadow();
        r["ButtonHoverEffect"] = lowSpec ? null : (t.IsGlass
            ? MakeAccentGlow(t.HighlightColor ?? t.Accent, blur: 16, opacity: dark ? 0.35 : 0.55)
            : MakeAccentGlow(t.Accent, blur: 12, opacity: t.IsMonochrome ? 0.18 : 0.28));

        r["Hover"] = Br(t.Hover);
        r["RowLine"] = Br(t.RowLine);
        r["SegBg"] = Br(t.SegBg);
        r["SegSelected"] = Br(t.SegSelected);
        r["SegSelectedText"] = Br(t.SegSelectedText);
        // Jadval va ro'yxat qatorlari tanlanganda matn har doim aniq o'qilishi uchun xavfsiz shaffof fon + aksent hoshiya
        Color accSolid = (Color)ColorConverter.ConvertFromString(StyleCatalog.Solid(t.Accent));
        var rowSelBg = new SolidColorBrush(t.IsMonochrome
            ? (dark ? Color.FromArgb(40, 250, 250, 250) : Color.FromArgb(26, 24, 24, 27))
            : Color.FromArgb(dark ? (byte)46 : (byte)32, accSolid.R, accSolid.G, accSolid.B));
        rowSelBg.Freeze();
        r["RowSelected"] = rowSelBg;
        var rowSelBorder = new SolidColorBrush(t.IsMonochrome
            ? (dark ? Color.FromArgb(145, 250, 250, 250) : Color.FromArgb(140, 24, 24, 27))
            : Color.FromArgb(165, accSolid.R, accSolid.G, accSolid.B));
        rowSelBorder.Freeze();
        r["RowSelectedBorder"] = rowSelBorder;
        r["PopupBg"] = Br(dark ? "#161B26" : "#FFFFFF");
        r["ToggleOff"] = Br(t.ToggleOff);
        r["ScrollThumb"] = Br(t.ScrollThumb);
        r["WidgetBg"] = Br(t.WidgetBg);

        r["CardRadius"] = new CornerRadius(t.CardRadius);
        r["CtlRadius"] = new CornerRadius(t.CtlRadius);
        r["CtlInnerRadius"] = new CornerRadius(t.CtlInnerRadius);
        r["CardBorderThickness"] = new Thickness(t.BorderThickness);
        r["CardEffect"] = (!lowSpec && t.HasShadow) ? MakeShadow(t) : null;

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

        // #66 Maxsus Mavzu Studiyasi (Custom Theme Studio) ustuvor qo'llanishi
        if (s.CustomThemeEnabled)
        {
            r["Bg"] = Br(s.CustomBgHex);
            r["Sidebar"] = Br(s.CustomCardHex);
            r["Card"] = Br(s.CustomCardHex);
            r["Accent"] = Br(s.CustomAccentHex);
            r["CardRadius"] = new CornerRadius(s.CustomRadius);
            r["CtlRadius"] = new CornerRadius(Math.Max(6, s.CustomRadius - 4));
        }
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

        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(raised ? (byte)230 : (byte)165, tl.R, tl.G, tl.B), 0.0));
        g.GradientStops.Add(new GradientStop(mid, 0.5));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(raised ? (byte)115 : (byte)215, br.R, br.G, br.B), 1.0));
        g.Freeze();
        return g;
    }

    /// <summary>Liquid Glass va Glassmorphism kartochkalari uchun yuqori-chap yaltiroq shisha qirrasi.</summary>
    private static LinearGradientBrush BuildGlassRim(string highlightHex, string edgeHex)
    {
        Color hi = (Color)ColorConverter.ConvertFromString(highlightHex);
        Color ed = (Color)ColorConverter.ConvertFromString(edgeHex);
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(hi, 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(ed.A * 0.45), ed.R, ed.G, ed.B), 0.48));
        g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Min(255, ed.A * 1.15), hi.R, hi.G, hi.B), 1.0));
        g.Freeze();
        return g;
    }

    /// <summary>Shisha kartochka ichidagi yumshoq diagonal yorug'lik jilosi.</summary>
    private static LinearGradientBrush BuildGlassCard(string baseHex, bool dark, bool stronger)
    {
        Color c = (Color)ColorConverter.ConvertFromString(baseHex);
        byte topA = (byte)Math.Min(255, c.A + (stronger ? (dark ? 28 : 42) : (dark ? 16 : 24)));
        byte midA = (byte)Math.Max(14, c.A - (dark ? 6 : 12));
        byte botA = (byte)Math.Min(255, c.A + (stronger ? 14 : 6));
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(topA, c.R, c.G, c.B), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(midA, c.R, c.G, c.B), 0.52));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(botA, c.R, c.G, c.B), 1.0));
        g.Freeze();
        return g;
    }

    /// <summary>Tugmalar tepasida yengil shisha aks-sadosi (Glass / LiquidGlass).</summary>
    private static LinearGradientBrush BuildGlassSheen(bool dark)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)46 : (byte)115, 255, 255, 255), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)10 : (byte)25, 255, 255, 255), 0.48));
        g.GradientStops.Add(new GradientStop(Colors.Transparent, 0.52));
        g.Freeze();
        return g;
    }

    /// <summary>Liquid Glass va Glassmorphism uchun chuqurlik va yorug'lik sinishi beruvchi organik fon (GPU DrawingBrush).</summary>
    private static DrawingBrush BuildGlassCanvas(StyleTokens t, bool dark)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(BuildBackground(t), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));

        static RadialGradientBrush Orb(string centerHex, Point center, double rx, double ry)
        {
            Color c = (Color)ColorConverter.ConvertFromString(centerHex);
            var rb = new RadialGradientBrush
            {
                Center = center,
                GradientOrigin = center,
                RadiusX = rx,
                RadiusY = ry
            };
            rb.GradientStops.Add(new GradientStop(c, 0.0));
            rb.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(c.A / 3), c.R, c.G, c.B), 0.55));
            rb.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0));
            rb.Freeze();
            return rb;
        }

        if (t.IsLiquidGlass)
        {
            // 1-skreenshot (Pryme X) uslubidagi kumush-marvarid / chuqur shisha yorug'lik to'lqinlari
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#42FFFFFF" : "#D8FFFFFF", new Point(0.18, 0.16), 0.42, 0.45), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#357DD3FC" : "#B0E2E8F0", new Point(0.82, 0.28), 0.46, 0.48), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#2E94A3B8" : "#C8FFFFFF", new Point(0.62, 0.86), 0.50, 0.42), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#22000000" : "#5594A3B8", new Point(0.32, 0.78), 0.40, 0.36), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
        }
        else
        {
            // Glassmorphism: chuqur rangli bokeh yorug'lik nuqtalari
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#556366F1" : "#88A5B4FC", new Point(0.16, 0.20), 0.45, 0.48), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#4D38BDF8" : "#807DD3FC", new Point(0.84, 0.76), 0.48, 0.46), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
            group.Children.Add(new GeometryDrawing(
                Orb(dark ? "#38C084FC" : "#70F0ABFC", new Point(0.75, 0.18), 0.36, 0.40), null, new RectangleGeometry(new Rect(0, 0, 1000, 700))));
        }

        group.Freeze();
        var db = new DrawingBrush(group) { Stretch = Stretch.Fill };
        db.Freeze();
        return db;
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

    private static DropShadowEffect MakeGlassButtonShadow(StyleTokens t, bool dark)
    {
        var e = new DropShadowEffect
        {
            BlurRadius = 14,
            ShadowDepth = 3,
            Direction = 270,
            Opacity = dark ? 0.32 : 0.14,
            Color = (Color)ColorConverter.ConvertFromString(t.ShadowColor)
        };
        e.Freeze();
        return e;
    }

    private static DropShadowEffect MakeAccentGlow(string colorHex, double blur, double opacity)
    {
        var e = new DropShadowEffect
        {
            BlurRadius = blur,
            ShadowDepth = 0,
            Opacity = opacity,
            Color = (Color)ColorConverter.ConvertFromString(StyleCatalog.Solid(colorHex))
        };
        e.Freeze();
        return e;
    }

    private static DropShadowEffect MakeThumbShadow()
    {
        var e = new DropShadowEffect
        {
            BlurRadius = 5,
            ShadowDepth = 1.5,
            Direction = 270,
            Opacity = 0.28,
            Color = Colors.Black
        };
        e.Freeze();
        return e;
    }

    /// <summary>Sarlavha satrini tungi/kunduzgi qiladi (Windows 10 20H1+ va Windows 11).</summary>
    public static void ApplyTitleBar(Window window, AppTheme theme)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            int value = theme == AppTheme.Dark ? 1 : 0;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE; eski Windows 10 buildlarida 19
            if (Native.DwmSetWindowAttribute(hwnd, 20, ref value, sizeof(int)) != 0)
                Native.DwmSetWindowAttribute(hwnd, 19, ref value, sizeof(int));
        }
        catch { }
    }

    /// <summary>Windows 11 Mica / Acrylic oyna fonini qo'llaydi (DWMWA_SYSTEMBACKDROP_TYPE = 38).</summary>
    public static void ApplyBackdrop(Window window, WindowBackdrop backdrop)
    {
        if (Environment.OSVersion.Version.Build < 22621) return;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            int val = backdrop switch
            {
                WindowBackdrop.Mica => 2,
                WindowBackdrop.Acrylic => 3,
                _ => 0
            };
            Native.DwmSetWindowAttribute(hwnd, 38, ref val, sizeof(int));
        }
        catch { }
    }
}
