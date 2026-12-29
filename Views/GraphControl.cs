using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Download/upload tezligi grafigi:
/// - Vertikal gradient osti to'ldirish
/// - Interaktiv hover crosshair + aniq vaqt/tezlik tooltip kartasi + nurli nuqtalar
/// - Eng yuqori cho'qqi (Peak) nishonchasi + seriyalarni alohida yashirish/ko'rsatish
/// </summary>
public sealed class GraphControl : FrameworkElement
{
    private const double MinScale = 10 * 1024;

    private List<double> _down = new();
    private List<double> _up = new();

    private Color _downColor = Colors.White;
    private Color _upColor = Colors.Cyan;
    private Pen _downPen = MakePen(Colors.White, 1.8);
    private Pen _upPen = MakePen(Colors.Cyan, 1.8);
    private Brush _downFill = MakeGradientFill(Colors.White);
    private Brush _upFill = MakeGradientFill(Colors.Cyan);

    private Point? _hoverPos;

    public bool Smooth { get; set; } = true;
    public int Capacity { get; set; } = 60;
    public bool ShowGrid { get; set; }
    public bool Interactive { get; set; } = true;
    public bool ShowDown { get; set; } = true;
    public bool ShowUp { get; set; } = true;
    public int SpanSeconds { get; set; } = 60;
    public string[]? XLabels { get; set; }
    public Func<double, string>? Formatter { get; set; }

    /// <summary>NetLimiter qizil gorizontal cheklov chizig'i (bayt/soniya, 0 = o'chiq).</summary>
    public double LimitLineBps { get; set; }
    /// <summary>Ikkilamchi upload cheklov chizig'i (bayt/soniya, 0 = o'chiq).</summary>
    public double SecondaryLimitLineBps { get; set; }
    public string? LimitLabel { get; set; }
    public bool IsBlocked { get; set; }
    public bool IsBoosted { get; set; }

    public void SetLimiterOverlay(double primaryCapBps, double secondaryCapBps, string? label, bool blocked, bool boosted)
    {
        LimitLineBps = primaryCapBps;
        SecondaryLimitLineBps = secondaryCapBps;
        LimitLabel = label;
        IsBlocked = blocked;
        IsBoosted = boosted;
        InvalidateVisual();
    }

    public event Action<int>? ZoomDelta;

    public GraphControl()
    {
        ClipToBounds = true;
    }

    private static Pen MakePen(Color c, double width = 1.8)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Brush MakeGradientFill(Color c)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, c.R, c.G, c.B), 0.0));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, c.R, c.G, c.B), 0.65));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x04, c.R, c.G, c.B), 1.0));
        g.Freeze();
        return g;
    }

    public void SetColors(Color down, Color up)
    {
        _downColor = down;
        _upColor = up;
        _downPen = MakePen(down, ShowGrid ? 2.0 : 1.5);
        _upPen = MakePen(up, ShowGrid ? 2.0 : 1.5);
        _downFill = MakeGradientFill(down);
        _upFill = MakeGradientFill(up);
        InvalidateVisual();
    }

    public void Push(double downBps, double upBps)
    {
        _down.Add(downBps);
        _up.Add(upBps);
        int extra = _down.Count - Capacity;
        if (extra > 0)
        {
            _down.RemoveRange(0, extra);
            _up.RemoveRange(0, extra);
        }
        InvalidateVisual();
    }

    public void SetSeries(double[] down, double[] up, int window)
    {
        Capacity = Math.Max(2, window);
        _down = new List<double>(down);
        _up = new List<double>(up);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (ShowGrid && Interactive)
        {
            _hoverPos = e.GetPosition(this);
            InvalidateVisual();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hoverPos.HasValue)
        {
            _hoverPos = null;
            InvalidateVisual();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (ShowGrid && Interactive && ZoomDelta != null)
        {
            ZoomDelta.Invoke(e.Delta > 0 ? -1 : 1);
            e.Handled = true;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        // Sichqoncha hodisalari uchun shaffof hit-test qatlami
        if (ShowGrid && Interactive)
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        double max = MinScale;
        if (ShowDown) foreach (double v in _down) if (v > max) max = v;
        if (ShowUp) foreach (double v in _up) if (v > max) max = v;

        bool hasLimit = !IsBlocked && LimitLineBps > 0;
        bool labels = ShowGrid && XLabels is { Length: > 1 };
        double ph = labels ? h - 20 : h;
        if (hasLimit)
        {
            max = LimiterGraphMath.ComputeGraphScale(max, LimitLineBps, SecondaryLimitLineBps, MinScale);
        }
        else if (ShowGrid)
        {
            max *= 1.18;
        }

        double? limitYForGrid = hasLimit ? LimiterGraphMath.ValueToY(LimitLineBps, max, 3, ph - 1) : null;
        if (ShowGrid)
        {
            DrawGrid(dc, w, ph, max, limitYForGrid);
            if (labels) DrawXLabels(dc, w, h);
        }

        if (IsBoosted && !IsBlocked)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 0x10, 0xB9, 0x81), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x04, 0x10, 0xB9, 0x81), 1));
            g.Freeze();
            dc.DrawRectangle(g, null, new Rect(0, 0, w, ph));
        }

        Point[]? downPts = ShowDown ? DrawSeries(dc, _down, _downPen, _downFill, w, ph, max, Capacity, Smooth) : null;
        Point[]? upPts = ShowUp ? DrawSeries(dc, _up, _upPen, _upFill, w, ph, max, Capacity, Smooth) : null;

        if (hasLimit)
            DrawLimiterThreshold(dc, w, ph, max);
        else if (IsBlocked)
            DrawBlockedOverlay(dc, w, ph);
        else if (IsBoosted)
            DrawBoostBadge(dc, w);

        if (ShowGrid)
        {
            if (!hasLimit) DrawPeakBadge(dc, downPts, _down, _downColor, w, ph);
            if (_hoverPos.HasValue && Interactive)
                DrawHoverCrosshair(dc, _hoverPos.Value, downPts, upPts, w, ph);
        }
    }

    private void DrawLimiterThreshold(DrawingContext dc, double w, double ph, double max)
    {
        double limitY = LimiterGraphMath.ValueToY(LimitLineBps, max, 3, ph - 1);
        var red = Color.FromRgb(0xF4, 0x3F, 0x5E);

        // Cheklov chizig'idan tepada yengil qizil taqiqlangan hudud
        if (limitY > 1)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x22, red.R, red.G, red.B)), null, new Rect(0, 0, w, limitY));

        if (SecondaryLimitLineBps > 0 && Math.Abs(SecondaryLimitLineBps - LimitLineBps) > Math.Max(LimitLineBps, SecondaryLimitLineBps) * 0.08)
        {
            double subY = LimiterGraphMath.ValueToY(SecondaryLimitLineBps, max, 3, ph - 1);
            var subPen = new Pen(new SolidColorBrush(Color.FromArgb(0xB5, 0xFB, 0x71, 0x85)), 1.1)
            {
                DashStyle = new DashStyle(new[] { 3.0, 3.0 }, 0)
            };
            dc.DrawLine(subPen, new Point(0, subY), new Point(w, subY));
        }

        // Nurli qizil gorizontal limiter chizig'i
        var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(0x45, red.R, red.G, red.B)), 4.5);
        var mainPen = new Pen(new SolidColorBrush(red), 1.9) { DashStyle = new DashStyle(new[] { 6.0, 3.0 }, 0) };
        dc.DrawLine(glowPen, new Point(0, limitY), new Point(w, limitY));
        dc.DrawLine(mainPen, new Point(0, limitY), new Point(w, limitY));
        dc.DrawEllipse(new SolidColorBrush(red), new Pen(Brushes.White, 1), new Point(5, limitY), 3, 3);

        string txt = !string.IsNullOrWhiteSpace(LimitLabel)
            ? $"LIMIT {LimitLabel}"
            : $"LIMIT {LimiterGraphMath.CompactRate(LimitLineBps)}";
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText(txt, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            9.5, Brushes.White, dpi);
        double bw = ft.Width + 10, bh = ft.Height + 3;
        double bx = Math.Max(4, w - bw - 4);
        double by = Math.Clamp(limitY - bh / 2.0, 2, Math.Max(2, ph - bh - 2));
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xE8, 0xE1, 0x1D, 0x48)), null, new Rect(bx, by, bw, bh), 5, 5);
        dc.DrawText(ft, new Point(bx + 5, by + 1.5));
    }

    private void DrawBlockedOverlay(DrawingContext dc, double w, double ph)
    {
        var red = Color.FromRgb(0xF4, 0x3F, 0x5E);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x28, red.R, red.G, red.B)), null, new Rect(0, 0, w, ph));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText("⛔ BLOKLANGAN", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            11, new SolidColorBrush(red), dpi);
        dc.DrawText(ft, new Point((w - ft.Width) / 2.0, (ph - ft.Height) / 2.0));
    }

    private void DrawBoostBadge(DrawingContext dc, double w)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ft = new FormattedText("⚡ BOOST MAX", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            9.5, Brushes.White, dpi);
        double bw = ft.Width + 10, bh = ft.Height + 3;
        double bx = Math.Max(4, w - bw - 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xDC, 0x05, 0x96, 0x69)), null, new Rect(bx, 3, bw, bh), 5, 5);
        dc.DrawText(ft, new Point(bx + 5, 4.5));
    }

    private void DrawPeakBadge(DrawingContext dc, Point[]? pts, List<double> series, Color color, double w, double ph)
    {
        if (pts == null || pts.Length < 3 || Formatter == null) return;
        int bestIdx = -1;
        double bestVal = MinScale * 0.5;
        for (int i = 0; i < series.Count && i < pts.Length; i++)
        {
            if (series[i] > bestVal) { bestVal = series[i]; bestIdx = i; }
        }
        if (bestIdx < 0) return;

        Point pt = pts[bestIdx];
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string txt = "▲ " + Formatter(bestVal);
        var ft = new FormattedText(txt, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            10, new SolidColorBrush(color), dpi);

        double bw = ft.Width + 12, bh = ft.Height + 4;
        double bx = Math.Clamp(pt.X - bw / 2, 4, Math.Max(4, w - bw - 4));
        double by = Math.Max(4, pt.Y - bh - 7);

        var bg = new SolidColorBrush(Color.FromArgb(0x28, color.R, color.G, color.B));
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x70, color.R, color.G, color.B)), 1);
        dc.DrawRoundedRectangle(bg, pen, new Rect(bx, by, bw, bh), 6, 6);
        dc.DrawText(ft, new Point(bx + 6, by + 2));
        dc.DrawEllipse(new SolidColorBrush(color), null, pt, 3, 3);
    }

    private void DrawHoverCrosshair(DrawingContext dc, Point mouse, Point[]? downPts, Point[]? upPts, double w, double ph)
    {
        int n = Math.Max(_down.Count, _up.Count);
        if (n < 2) return;

        double step = w / (Capacity - 1);
        int idx = (int)Math.Round(n - 1 - (w - mouse.X) / step);
        idx = Math.Clamp(idx, 0, n - 1);

        double x = w - (n - 1 - idx) * step;
        if (x < 0 || x > w) return;

        Brush accent = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var dashPen = new Pen(accent, 1) { DashStyle = new DashStyle(new[] { 4.0, 4.0 }, 0) };
        dc.DrawLine(dashPen, new Point(x, 2), new Point(x, ph));

        if (downPts != null && idx < downPts.Length) DrawGlowDot(dc, downPts[idx], _downColor);
        if (upPts != null && idx < upPts.Length) DrawGlowDot(dc, upPts[idx], _upColor);

        // Vaqt va qiymat tooltip kartasi
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double secAgo = (n - 1 - idx) * (SpanSeconds / Math.Max(1.0, Capacity - 1));
        string timeStr = DateTime.Now.AddSeconds(-secAgo).ToString(SpanSeconds <= 900 ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture);

        double dVal = idx < _down.Count ? _down[idx] : 0;
        double uVal = idx < _up.Count ? _up[idx] : 0;
        string dStr = Formatter != null ? Formatter(dVal) : $"{dVal:0}";
        string uStr = Formatter != null ? Formatter(uVal) : $"{uVal:0}";

        Brush textPrim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush textSec = TryFindResource("TextSecondary") as Brush ?? Brushes.LightGray;
        Brush cardBg = TryFindResource("Card") as Brush ?? new SolidColorBrush(Color.FromArgb(230, 18, 22, 32));
        Brush cardBorder = TryFindResource("CardBorder") as Brush ?? Brushes.Gray;

        var tfBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var ftTime = new FormattedText(timeStr, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 10.5, textSec, dpi);
        var ftDown = new FormattedText($"↓ {dStr}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 11.5, new SolidColorBrush(_downColor), dpi);
        var ftUp = new FormattedText($"↑ {uStr}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 11.5, new SolidColorBrush(_upColor), dpi);

        double tw = Math.Max(ftTime.Width, Math.Max(ftDown.Width, ftUp.Width)) + 20;
        double th = ftTime.Height + (ShowDown ? ftDown.Height + 2 : 0) + (ShowUp ? ftUp.Height + 2 : 0) + 14;
        double tx = x + 12 + tw <= w ? x + 12 : Math.Max(4, x - tw - 12);
        double ty = Math.Clamp(mouse.Y - th / 2, 6, Math.Max(6, ph - th - 6));

        dc.DrawRoundedRectangle(cardBg, new Pen(cardBorder, 1), new Rect(tx, ty, tw, th), 8, 8);
        double cy = ty + 7;
        dc.DrawText(ftTime, new Point(tx + 10, cy));
        cy += ftTime.Height + 2;
        if (ShowDown) { dc.DrawText(ftDown, new Point(tx + 10, cy)); cy += ftDown.Height + 2; }
        if (ShowUp) { dc.DrawText(ftUp, new Point(tx + 10, cy)); }
    }

    private static void DrawGlowDot(DrawingContext dc, Point pt, Color color)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x45, color.R, color.G, color.B)), null, pt, 8, 8);
        dc.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.5), pt, 4, 4);
    }

    private void DrawXLabels(DrawingContext dc, double w, double h)
    {
        Brush textBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var labels = XLabels!;
        for (int i = 0; i < labels.Length; i++)
        {
            var t = new FormattedText(labels[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, textBrush, pixelsPerDip);
            double x = i == 0 ? 2 : i == labels.Length - 1 ? w - t.Width - 2 : w * i / (labels.Length - 1) - t.Width / 2;
            dc.DrawText(t, new Point(x, h - t.Height - 1));
        }
    }

    private void DrawGrid(DrawingContext dc, double w, double h, double max, double? avoidLabelY = null)
    {
        Brush lineBrush = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush textBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var pen = new Pen(lineBrush, 1);
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (int i = 0; i <= 4; i++)
        {
            double y = (h - 1) - (h - 4) * i / 4.0;
            dc.DrawLine(pen, new Point(0, y), new Point(w, y));

            if (i > 0 && Formatter != null)
            {
                var label = new FormattedText(Formatter(max * i / 4.0), CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, textBrush, pixelsPerDip);
                // Eng yuqori (i == 4) yorliq grafik chegarasidan tashqariga chiqib sarlavhani yopmasligi uchun ichkariga (y + 2) joylanadi
                double labelY = i == 4
                    ? y + 2
                    : Math.Clamp(y - label.Height - 1, 2, Math.Max(2, h - label.Height - 2));
                // Qizil limiter chizig'i va nuqtasi bilan to'qnashadigan kulrang yorliqni chizmaymiz
                if (avoidLabelY.HasValue && Math.Abs((labelY + label.Height / 2.0) - avoidLabelY.Value) < 13.5)
                    continue;
                dc.DrawText(label, new Point(4, labelY));
            }
        }
    }

    private static Point[]? DrawSeries(DrawingContext dc, List<double> series, Pen pen, Brush fill,
        double w, double h, double max, int capacity, bool smooth)
    {
        int n = series.Count;
        if (n < 2) return null;

        double step = w / (capacity - 1);
        var points = new Point[n];
        for (int i = 0; i < n; i++)
        {
            double x = w - (n - 1 - i) * step;
            double y = (h - 2) - (series[i] / max) * (h - 4) + 1;
            points[i] = new Point(x, y);
        }

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, h), true, true);
            ctx.LineTo(points[0], false, false);
            CurveDrawing.Append(ctx, points, smooth, 1, h - 1, false);
            ctx.LineTo(new Point(points[n - 1].X, h), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(fill, null, area);

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            CurveDrawing.Append(ctx, points, smooth, 1, h - 1, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, pen, line);
        return points;
    }
}
