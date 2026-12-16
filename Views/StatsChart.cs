using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TrafficMonitor.Views;

public sealed record ChartPoint(string Label, double Value);

/// <summary>
/// Statistika chizig'i: har bir nuqta bitta kun, hafta yoki oy. Nuqta ustiga olib borilsa yoki bosilsa, yonidagi panel uning ma'lumotini ko'rsatadi.
/// Nuqtalardan pastga nuqtali yo'naltiruvchi chiziqlar tushadi; chiziq silliq yoki burchakli (sozlamadan).
/// </summary>
public sealed class StatsChart : FrameworkElement
{
    private List<ChartPoint> _pts = new();
    private int _hover = -1;

    public int SelectedIndex { get; private set; } = -1;
    public bool Smooth { get; set; } = true;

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

    private const double PadL = 18, PadR = 18, PadT = 16, PadB = 28;

    private double X(int i, double w) => _pts.Count == 1 ? w / 2 : PadL + (w - PadL - PadR) * i / (_pts.Count - 1.0);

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

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Background, null, new Rect(0, 0, w, h)); // butun maydon sichqonchaga javob bersin
        if (w < 60 || h < 60 || _pts.Count == 0) return;

        Brush accent = TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue;
        Brush rowLine = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush text2 = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush card = TryFindResource("Card") as Brush ?? Brushes.Black;

        double top = PadT, baseY = h - PadB;
        double max = Math.Max(1, _pts.Max(p => p.Value)) * 1.12;
        double Y(double v) => baseY - (v / max) * (baseY - top);

        // Gorizontal yengil to'r
        var gridPen = new Pen(rowLine, 1);
        for (int i = 0; i <= 3; i++)
        {
            double y = baseY - (baseY - top) * i / 3.0;
            dc.DrawLine(gridPen, new Point(PadL - 6, y), new Point(w - PadR + 6, y));
        }

        var pts = new Point[_pts.Count];
        for (int i = 0; i < pts.Length; i++) pts[i] = new Point(X(i, w), Y(_pts[i].Value));

        // Soya (to'ldirish) va chiziq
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
            dc.PushOpacity(0.16);
            dc.DrawGeometry(accent, null, area);
            dc.Pop();

            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(pts[0], false, false);
                CurveDrawing.Append(ctx, pts, Smooth, top, baseY, true);
            }
            line.Freeze();
            dc.DrawGeometry(null, new Pen(accent, 2.6) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, line);
        }

        // Nuqtalardan pastga nuqtali yo'naltiruvchi chiziqlar
        var guide = new Pen(accent, 1.2) { DashStyle = DashStyles.Dot };
        int active = ActiveIndex;
        for (int i = 0; i < pts.Length; i++)
        {
            dc.PushOpacity(i == active ? 0.9 : 0.4);
            dc.DrawLine(guide, new Point(pts[i].X, pts[i].Y + 6), new Point(pts[i].X, baseY));
            dc.Pop();
        }

        // Nuqtalar: faol nuqta kattaroq va halqali
        for (int i = 0; i < pts.Length; i++)
        {
            bool on = i == active;
            if (on)
            {
                dc.PushOpacity(0.25);
                dc.DrawEllipse(accent, null, pts[i], 11, 11);
                dc.Pop();
            }
            dc.DrawEllipse(accent, on ? new Pen(card, 2) : null, pts[i], on ? 6.5 : 4.5, on ? 6.5 : 4.5);
        }

        // Pastki yozuvlar: nuqtalar zich bo'lsa, ba'zilari tashlab ketiladi
        double pxPerPoint = pts.Length > 1 ? (w - PadL - PadR) / (pts.Length - 1) : w;
        int step = Math.Max(1, (int)Math.Ceiling(48 / Math.Max(1, pxPerPoint)));
        double pd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = pts.Length - 1; i >= 0; i -= step)
        {
            var t = new FormattedText(_pts[i].Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, i == active ? accent : text2, pd);
            double x = Math.Clamp(pts[i].X - t.Width / 2, 0, w - t.Width);
            dc.DrawText(t, new Point(x, baseY + 8));
        }
    }
}
