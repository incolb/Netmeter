using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// NetLimiter jadvalidagi har bir ilova qatori uchun ixcham GPU real-time trafik grafigi:
/// - Yuklab olish (Down) va Yuborish (Up) jonli egri chizig'i (so'nggi 45 soniya)
/// - Tezlik cheklovi qo'yilganda uning qiymatiga aynan proporsional balandlikda qizil gorizontal limiter chizig'i + qizil "shift" hududi + yorliq
/// - Boost faol bo'lganda yashil nurli chegara va "⚡ MAX" indikatori
/// - Bloklangan ilovada qizil ogohlantirish qoplamasi.
/// </summary>
public sealed class AppLimitGraphControl : FrameworkElement
{
    public static readonly DependencyProperty RowProperty =
        DependencyProperty.Register(nameof(Row), typeof(AppLiveRow), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TickProperty =
        DependencyProperty.Register(nameof(Tick), typeof(int), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownloadCapBpsProperty =
        DependencyProperty.Register(nameof(DownloadCapBps), typeof(double), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UploadCapBpsProperty =
        DependencyProperty.Register(nameof(UploadCapBps), typeof(double), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsBlockedProperty =
        DependencyProperty.Register(nameof(IsBlocked), typeof(bool), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsBoostedProperty =
        DependencyProperty.Register(nameof(IsBoosted), typeof(bool), typeof(AppLimitGraphControl),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public AppLiveRow? Row { get => (AppLiveRow?)GetValue(RowProperty); set => SetValue(RowProperty, value); }
    public int Tick { get => (int)GetValue(TickProperty); set => SetValue(TickProperty, value); }
    public double DownloadCapBps { get => (double)GetValue(DownloadCapBpsProperty); set => SetValue(DownloadCapBpsProperty, value); }
    public double UploadCapBps { get => (double)GetValue(UploadCapBpsProperty); set => SetValue(UploadCapBpsProperty, value); }
    public bool IsBlocked { get => (bool)GetValue(IsBlockedProperty); set => SetValue(IsBlockedProperty, value); }
    public bool IsBoosted { get => (bool)GetValue(IsBoostedProperty); set => SetValue(IsBoostedProperty, value); }

    private readonly double[] _downScratch = new double[AppLiveRow.HistoryCapacity];
    private readonly double[] _upScratch = new double[AppLiveRow.HistoryCapacity];

    private static readonly Color LimitRed = Color.FromRgb(0xF4, 0x3F, 0x5E);
    private static readonly Color BoostGreen = Color.FromRgb(0x10, 0xB9, 0x81);
    private static readonly Pen LimitGlowPen = CreatePen(Color.FromArgb(0x44, 0xF4, 0x3F, 0x5E), 4.2, null);
    private static readonly Pen LimitMainPen = CreatePen(LimitRed, 1.65, new[] { 4.5, 2.5 });
    private static readonly Pen LimitSubPen = CreatePen(Color.FromArgb(0xB8, 0xFB, 0x71, 0x85), 1.0, new[] { 2.5, 2.5 });
    private static readonly Brush LimitCeilFill = CreateSolid(Color.FromArgb(0x22, 0xF4, 0x3F, 0x5E));
    private static readonly Brush LimitBadgeBg = CreateSolid(Color.FromArgb(0xE0, 0xE1, 0x1D, 0x48));
    private static readonly Brush LimitDotBrush = CreateSolid(LimitRed);
    private static readonly Brush BlockedFill = CreateSolid(Color.FromArgb(0x28, 0xF4, 0x3F, 0x5E));
    private static readonly Pen BlockedBorderPen = CreatePen(Color.FromArgb(0x90, 0xF4, 0x3F, 0x5E), 1.0, null);
    private static readonly Pen CappedBorderPen = CreatePen(Color.FromArgb(0x66, 0xF4, 0x3F, 0x5E), 1.0, null);
    private static readonly Brush BoostGlowBg = CreateBoostGradient();
    private static readonly Pen BoostBorderPen = CreatePen(Color.FromArgb(0xAA, 0x10, 0xB9, 0x81), 1.2, null);
    private static readonly Brush BoostBadgeBg = CreateSolid(Color.FromArgb(0xD8, 0x05, 0x96, 0x69));
    private static readonly Pen MidGuidePen = CreatePen(Color.FromArgb(0x24, 0x94, 0xA3, 0xB8), 0.75, new[] { 2.0, 3.0 });
    private static readonly Typeface SemiBoldFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface BoldFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private static Pen CreatePen(Color c, double thickness, double[]? dash)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        var p = new Pen(b, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash != null) p.DashStyle = new DashStyle(dash, 0);
        p.Freeze();
        return p;
    }

    private static Brush CreateSolid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Brush CreateBoostGradient()
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x2E, 0x10, 0xB9, 0x81), 0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x0A, 0x10, 0xB9, 0x81), 1));
        g.Freeze();
        return g;
    }

    private Color ResolveColor(string key, Color fallback)
    {
        if (TryFindResource(key) is SolidColorBrush sb) return sb.Color;
        return fallback;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 24 || h < 12) return;

        var rect = new Rect(0.5, 0.5, w - 1, h - 1);
        Brush bg = TryFindResource("SegBg") as Brush ?? CreateSolid(Color.FromArgb(0x26, 0x0F, 0x17, 0x2A));
        Brush defaultBorder = TryFindResource("InsetBorder") as Brush ?? CreateSolid(Color.FromArgb(0x38, 0x94, 0xA3, 0xB8));

        double downCap = DownloadCapBps;
        double upCap = UploadCapBps;
        bool hasCap = !IsBlocked && (downCap > 0 || upCap > 0);
        Pen borderPen = IsBlocked ? BlockedBorderPen
                      : IsBoosted ? BoostBorderPen
                      : hasCap ? CappedBorderPen
                      : new Pen(defaultBorder, 0.9);

        // Kichik yumaloq shisha konteyner ichida chizamiz
        var clip = new RectangleGeometry(rect, 6, 6);
        clip.Freeze();
        dc.DrawRoundedRectangle(bg, null, rect, 6, 6);

        dc.PushClip(clip);
        try
        {
            if (IsBoosted)
                dc.DrawRectangle(BoostGlowBg, null, rect);
            else if (IsBlocked)
                dc.DrawRectangle(BlockedFill, null, rect);

            // O'rta yordamchi nuqtali chiziq
            dc.DrawLine(MidGuidePen, new Point(2, h * 0.5), new Point(w - 2, h * 0.5));

            var row = Row;
            int count = row?.CopyHistory(_downScratch, _upScratch) ?? 0;

            double seriesMax = 0;
            for (int i = 0; i < count; i++)
            {
                if (_downScratch[i] > seriesMax) seriesMax = _downScratch[i];
                if (_upScratch[i] > seriesMax) seriesMax = _upScratch[i];
            }

            double primaryCap = downCap > 0 ? downCap : upCap;
            double secondaryCap = downCap > 0 && upCap > 0 && Math.Abs(downCap - upCap) > Math.Max(downCap, upCap) * 0.08 ? upCap : 0;
            double scaleMax = LimiterGraphMath.ComputeGraphScale(seriesMax, hasCap ? primaryCap : 0, hasCap ? secondaryCap : 0);

            double topPad = 3.0;
            double bottomY = h - 2.5;

            Color downCol = IsBoosted ? BoostGreen : ResolveColor("DownBrush", Color.FromRgb(0x38, 0xBD, 0xF8));
            Color upCol = ResolveColor("UpBrush", Color.FromRgb(0xFB, 0x92, 0x3C));

            // Jonli Yuklab olish (Download) va Yuborish (Upload) seriyalari
            if (count >= 2 && !IsBlocked)
            {
                DrawMiniSeries(dc, _downScratch, count, scaleMax, w, topPad, bottomY, downCol, fillAlphaTop: 0x4C, strokeWidth: IsBoosted ? 1.7 : 1.4);
                DrawMiniSeries(dc, _upScratch, count, scaleMax, w, topPad, bottomY, upCol, fillAlphaTop: 0x26, strokeWidth: 1.05);
            }
            else if (!IsBlocked)
            {
                // Ilova endi qo'shilgan (1 nuqta): pastki tinch chiziq
                var idlePen = new Pen(new SolidColorBrush(Color.FromArgb(0x45, downCol.R, downCol.G, downCol.B)), 1.0);
                dc.DrawLine(idlePen, new Point(2, bottomY), new Point(w - 2, bottomY));
            }

            // ===== QIZIL GORIZONTAL LIMITER CHIZIG'I (qiymatga proporsional balandlikda!) =====
            if (hasCap && primaryCap > 0)
            {
                double limitY = LimiterGraphMath.ValueToY(primaryCap, scaleMax, topPad, bottomY);

                // Cheklovdan yuqoridagi taqiqlangan qizil hudud ("ceiling")
                if (limitY > 1)
                    dc.DrawRectangle(LimitCeilFill, null, new Rect(0, 0, w, limitY));

                // Ikkilamchi upload cheklov chizig'i (agar alohida belgilangan bo'lsa)
                if (secondaryCap > 0)
                {
                    double subY = LimiterGraphMath.ValueToY(secondaryCap, scaleMax, topPad, bottomY);
                    dc.DrawLine(LimitSubPen, new Point(2, subY), new Point(w - 2, subY));
                }

                // Asosiy nurli qizil gorizontal cheklov chizig'i
                dc.DrawLine(LimitGlowPen, new Point(2, limitY), new Point(w - 2, limitY));
                dc.DrawLine(LimitMainPen, new Point(2, limitY), new Point(w - 2, limitY));
                dc.DrawEllipse(LimitDotBrush, null, new Point(4.5, limitY), 2.3, 2.3);

                // O'ng chetda aniq qizil cheklov yorlig'i (masalan: "≤ 1 MB/s")
                string tag = LimiterGraphMath.FormatCapTag(downCap, upCap);
                if (!string.IsNullOrEmpty(tag) && w >= 78)
                {
                    double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    var ft = new FormattedText(tag, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        BoldFace, 9.2, Brushes.White, dpi);
                    double bw = ft.Width + 8, bh = ft.Height + 2;
                    double bx = Math.Max(4, w - bw - 3);
                    double by = Math.Clamp(limitY - bh / 2.0, 2, Math.Max(2, h - bh - 2));
                    dc.DrawRoundedRectangle(LimitBadgeBg, null, new Rect(bx, by, bw, bh), 4, 4);
                    dc.DrawText(ft, new Point(bx + 4, by + 1));
                }
            }

            // ===== BLOKLANGAN yoki BOOSTER NISHONCHASI =====
            if (IsBlocked)
            {
                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var ft = new FormattedText("⛔ BLOK", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    BoldFace, 9.5, new SolidColorBrush(LimitRed), dpi);
                dc.DrawText(ft, new Point(Math.Max(4, (w - ft.Width) / 2.0), Math.Max(2, (h - ft.Height) / 2.0)));
            }
            else if (IsBoosted && w >= 74)
            {
                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var ft = new FormattedText("⚡ MAX", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    BoldFace, 9.0, Brushes.White, dpi);
                double bw = ft.Width + 8, bh = ft.Height + 2;
                double bx = Math.Max(4, w - bw - 3);
                double by = 2.5;
                dc.DrawRoundedRectangle(BoostBadgeBg, null, new Rect(bx, by, bw, bh), 4, 4);
                dc.DrawText(ft, new Point(bx + 4, by + 1));
            }
        }
        finally
        {
            dc.Pop();
        }

        dc.DrawRoundedRectangle(null, borderPen, rect, 6, 6);
    }

    private static void DrawMiniSeries(
        DrawingContext dc,
        double[] values,
        int count,
        double scaleMax,
        double w,
        double topPad,
        double bottomY,
        Color color,
        byte fillAlphaTop,
        double strokeWidth)
    {
        bool anyNonZero = false;
        for (int i = 0; i < count; i++)
            if (values[i] > 1) { anyNonZero = true; break; }
        if (!anyNonZero) return;

        int capacity = AppLiveRow.HistoryCapacity;
        double usableW = Math.Max(4, w - 4);
        double step = usableW / (capacity - 1);
        var pts = new Point[count];

        for (int i = 0; i < count; i++)
        {
            double x = (w - 2) - (count - 1 - i) * step;
            double y = LimiterGraphMath.ValueToY(values[i], scaleMax, topPad, bottomY);
            pts[i] = new Point(x, y);
        }

        var fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(fillAlphaTop, color.R, color.G, color.B), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(0x06, color.R, color.G, color.B), 1));
        fill.Freeze();

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, bottomY), true, true);
            ctx.LineTo(pts[0], false, false);
            CurveDrawing.Append(ctx, pts, true, topPad, bottomY, false);
            ctx.LineTo(new Point(pts[count - 1].X, bottomY), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(fill, null, area);

        var strokeBrush = new SolidColorBrush(color);
        strokeBrush.Freeze();
        var pen = new Pen(strokeBrush, strokeWidth) { LineJoin = PenLineJoin.Round };
        pen.Freeze();

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            CurveDrawing.Append(ctx, pts, true, topPad, bottomY, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
