using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TrafficMonitor.Views;

public sealed record ChartPoint(string Label, double Value);

public enum StatsChartMode { Line, Bars }

/// <summary>
/// Infografik statistika grafigi:
/// - Line rejimi: silliq to'lqinli chiziq, vertikal gradient to'ldirish va faol nuqta ustida uchib turuvchi qiymat nishonchasi (callout pill).
/// - Bars rejimi: shtrixli fon yo'lakli yumaloq ustunlar (2- va 6-skreenshot uslubida) va faol ustun ajratilishi.
/// </summary>
public sealed class StatsChart : FrameworkElement
{
    private List<ChartPoint> _pts = new();
    private List<double> _compare = new();
    private int _hover = -1;

    public int SelectedIndex { get; private set; } = -1;
    public bool Smooth { get; set; } = true;
    public StatsChartMode Mode { get; set; } = StatsChartMode.Line;
    public Func<double, string>? ValueFormatter { get; set; }

    /// <summary>Panel ko'rsatishi kerak bo'lgan nuqta o'zgardi (sichqoncha ustida, yoki bosilgan nuqta).</summary>
    public event Action<int>? ActiveChanged;

    public int ActiveIndex => _hover >= 0 ? _hover : SelectedIndex;

    public StatsChart()
    {
        Cursor = Cursors.Hand;
        MouseMove += (_, e) => SetHover(Nearest(e.GetPosition(this).X));
        MouseLeave += (_, _) => SetHover(-1);
        MouseLeftButtonDown += (_, e) =>
        {
            int i = Nearest(e.GetPosition(this).X);
            if (i >= 0) { SelectedIndex = i; Raise(); InvalidateVisual(); }
        };
        Background = Brushes.Transparent;
    }

    public Brush Background { get; set; }

    public void SetData(IReadOnlyList<ChartPoint> points, int? select = null)
    {
        _pts = points.ToList();
        SelectedIndex = select ?? (_pts.Count > 0 ? _pts.Count - 1 : -1);
        if (SelectedIndex >= _pts.Count) SelectedIndex = _pts.Count - 1;
        _hover = -1;
        InvalidateVisual();
        Raise();
    }

    /// <summary>#10 Oldingi davr bilan taqqoslash uchun ustma-ust shaffof chiziq.</summary>
    public void SetCompareData(IReadOnlyList<double>? values)
    {
        _compare = values?.ToList() ?? new();
        InvalidateVisual();
    }

    private const double PadL = 22, PadR = 22, PadT = 28, PadB = 28;

    private double X(int i, double w)
    {
        if (_pts.Count == 1) return w / 2;
        if (Mode == StatsChartMode.Bars)
        {
            double slot = (w - PadL - PadR) / _pts.Count;
            return PadL + slot * (i + 0.5);
        }
        return PadL + (w - PadL - PadR) * i / (_pts.Count - 1.0);
    }

    private int Nearest(double x)
    {
        if (_pts.Count == 0) return -1;
        int best = 0;
        double bd = double.MaxValue;
        for (int i = 0; i < _pts.Count; i++)
        {
            double d = Math.Abs(X(i, ActualWidth) - x);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    private void SetHover(int i)
    {
        if (_hover == i) return;
        _hover = i;
        Raise();
        InvalidateVisual();
    }

    private void Raise() => ActiveChanged?.Invoke(ActiveIndex);

    private static DrawingBrush CreateHatchBrush(Brush strokeBrush)
    {
        var g = new GeometryGroup();
        g.Children.Add(new LineGeometry(new Point(0, 8), new Point(8, 0)));
        g.Children.Add(new LineGeometry(new Point(-4, 4), new Point(4, -4)));
        g.Children.Add(new LineGeometry(new Point(4, 12), new Point(12, 4)));
        var pen = new Pen(strokeBrush, 1.2);
        var drawing = new GeometryDrawing(null, pen, g);
        drawing.Freeze();
        var brush = new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));
        if (w < 60 || h < 60 || _pts.Count == 0) return;

        Brush accent = TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue;
        Brush accentText = TryFindResource("AccentText") as Brush ?? Brushes.White;
        Brush rowLine = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush segBg = TryFindResource("SegBg") as Brush ?? Brushes.DarkGray;
        Brush text2 = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush card = TryFindResource("Card") as Brush ?? Brushes.Black;

        double top = PadT, baseY = h - PadB;
        double maxMain = _pts.Max(p => p.Value);
        double maxCmp = _compare.Count > 0 ? _compare.Max() : 0;
        double max = Math.Max(1, Math.Max(maxMain, maxCmp)) * 1.12;
        double Y(double v) => baseY - (v / max) * (baseY - top);

        // Gorizontal yengil to'r
        var gridPen = new Pen(rowLine, 1);
        for (int i = 0; i <= 3; i++)
        {
            double y = baseY - (baseY - top) * i / 3.0;
            dc.PushOpacity(0.6);
            dc.DrawLine(gridPen, new Point(PadL - 6, y), new Point(w - PadR + 6, y));
            dc.Pop();
        }

        int active = ActiveIndex;
        double pd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Point activeAnchor = default;

        if (Mode == StatsChartMode.Bars)
        {
            double slot = (w - PadL - PadR) / Math.Max(1, _pts.Count);
            double barW = Math.Clamp(slot * 0.62, 10, 44);
            double r = Math.Min(8, barW / 3.2);
            double trackH = Math.Max(10, baseY - top);
            var hatch = CreateHatchBrush(rowLine);

            for (int i = 0; i < _pts.Count; i++)
            {
                double cx = X(i, w);
                double left = cx - barW / 2;
                bool on = i == active;

                // Shtrixli fon yo'lagi (6-skreenshot "Tasks progress" + 2-skreenshot "Orders")
                var trackRect = new Rect(left, top, barW, trackH);
                dc.PushOpacity(on ? 0.85 : 0.45);
                dc.DrawRoundedRectangle(segBg, null, trackRect, r, r);
                dc.DrawRoundedRectangle(hatch, null, trackRect, r, r);
                dc.Pop();

                double yVal = Y(_pts[i].Value);
                double valH = Math.Max(0, baseY - yVal);
                if (valH > 1)
                {
                    double clampedH = Math.Max(r * 1.4, valH);
                    double barTop = Math.Max(top, baseY - clampedH);
                    var barRect = new Rect(left, barTop, barW, baseY - barTop);
                    double ratio = _pts[i].Value / max;
                    dc.PushOpacity(on ? 1.0 : 0.36 + 0.42 * ratio);
                    dc.DrawRoundedRectangle(accent, null, barRect, r, r);
                    dc.Pop();
                    if (on) activeAnchor = new Point(cx, barTop);
                }
                else if (on)
                {
                    activeAnchor = new Point(cx, baseY - 6);
                }
            }
        }
        else
        {
            var pts = new Point[_pts.Count];
            for (int i = 0; i < pts.Length; i++) pts[i] = new Point(X(i, w), Y(_pts[i].Value));

            if (pts.Length > 1)
            {
                var area = new StreamGeometry();
                using (var ctx = area.Open())
                {
                    ctx.BeginFigure(new Point(pts[0].X, baseY), true, true);
                    ctx.LineTo(pts[0], false, false);
                    CurveDrawing.Append(ctx, pts, Smooth, top, baseY, false);
                    ctx.LineTo(new Point(pts[^1].X, baseY), false, false);
                }
                area.Freeze();

                // Silliq vertikal gradient to'ldirish (2- va 6-skreenshot uslubida)
                Color acColor = accent is SolidColorBrush sb ? sb.Color : Colors.DeepSkyBlue;
                var fillGrad = new LinearGradientBrush(
                    Color.FromArgb(66, acColor.R, acColor.G, acColor.B),
                    Color.FromArgb(4, acColor.R, acColor.G, acColor.B),
                    90);
                fillGrad.Freeze();
                dc.DrawGeometry(fillGrad, null, area);

                var line = new StreamGeometry();
                using (var ctx = line.Open())
                {
                    ctx.BeginFigure(pts[0], false, false);
                    CurveDrawing.Append(ctx, pts, Smooth, top, baseY, true);
                }
                line.Freeze();
                dc.DrawGeometry(null, new Pen(accent, 2.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
            }

            // #10 Taqqoslash (oldingi davr) nuqtali shaffof chizig'i
            if (_compare.Count >= 2)
            {
                int cn = Math.Min(_compare.Count, _pts.Count);
                var cpts = new Point[cn];
                for (int i = 0; i < cn; i++) cpts[i] = new Point(X(i, w), Y(_compare[i]));
                var cline = new StreamGeometry();
                using (var ctx = cline.Open())
                {
                    ctx.BeginFigure(cpts[0], false, false);
                    CurveDrawing.Append(ctx, cpts, Smooth, top, baseY, true);
                }
                cline.Freeze();
                var cpen = new Pen(new SolidColorBrush(Color.FromArgb(145, 251, 146, 60)), 1.8) { DashStyle = DashStyles.Dash };
                dc.DrawGeometry(null, cpen, cline);
            }

            // Nuqtalardan pastga nuqtali yo'naltiruvchi chiziqlar
            var guide = new Pen(accent, 1.2) { DashStyle = DashStyles.Dot };
            for (int i = 0; i < pts.Length; i++)
            {
                dc.PushOpacity(i == active ? 0.85 : 0.28);
                dc.DrawLine(guide, new Point(pts[i].X, pts[i].Y + 6), new Point(pts[i].X, baseY));
                dc.Pop();
            }

            // Nuqtalar: faol nuqta halqali va nurli
            for (int i = 0; i < pts.Length; i++)
            {
                bool on = i == active;
                if (on)
                {
                    dc.PushOpacity(0.24);
                    dc.DrawEllipse(accent, null, pts[i], 11, 11);
                    dc.Pop();
                    dc.DrawEllipse(card, new Pen(accent, 2.8), pts[i], 5.8, 5.8);
                    activeAnchor = pts[i];
                }
                else
                {
                    dc.DrawEllipse(accent, null, pts[i], 3.8, 3.8);
                }
            }
        }

        // Faol nuqta / ustun ustida uchib turuvchi qiymat nishonchasi (6-skreenshot "16th Nov" callout pill)
        if (active >= 0 && active < _pts.Count)
        {
            string badgeStr = ValueFormatter != null
                ? $"{_pts[active].Label} · {ValueFormatter(_pts[active].Value)}"
                : _pts[active].Label;
            var badgeText = new FormattedText(badgeStr, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                11, accentText, pd);
            double bw = badgeText.Width + 16;
            double bh = badgeText.Height + 6;
            double bx = Math.Clamp(activeAnchor.X - bw / 2, 4, Math.Max(4, w - bw - 4));
            double by = Math.Max(2, activeAnchor.Y - bh - 10);
            dc.DrawRoundedRectangle(accent, null, new Rect(bx, by, bw, bh), bh / 2, bh / 2);
            dc.DrawText(badgeText, new Point(bx + 8, by + 3));
        }

        // Pastki yozuvlar
        double pxPerPoint = _pts.Count > 1 ? (w - PadL - PadR) / (_pts.Count - 1) : w;
        int step = Math.Max(1, (int)Math.Ceiling(48 / Math.Max(1, pxPerPoint)));
        for (int i = _pts.Count - 1; i >= 0; i -= step)
        {
            bool on = i == active;
            var t = new FormattedText(_pts[i].Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, on ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                11, on ? accent : text2, pd);
            double x = Math.Clamp(X(i, w) - t.Width / 2, 0, w - t.Width);
            dc.DrawText(t, new Point(x, baseY + 8));
        }
    }
}
