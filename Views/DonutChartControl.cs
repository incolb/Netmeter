using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TrafficMonitor.Views;

public sealed record DonutSlice(string Label, double Value, Brush Brush);

/// <summary>
/// Top-5 ilova/platforma ulushi uchun interaktiv Donut (halqa) diagramma.
/// Sichqoncha ustiga olib borilganda bo'lak kengayadi va markazda nomi + foizi chiqadi.
/// </summary>
public sealed class DonutChartControl : FrameworkElement
{
    private List<DonutSlice> _slices = new();
    private int _hover = -1;

    public event Action<int>? SliceHovered;

    public DonutChartControl()
    {
        Cursor = Cursors.Hand;
        MouseMove += OnMove;
        MouseLeave += (_, _) => SetHover(-1);
    }

    public void SetData(IReadOnlyList<DonutSlice> slices)
    {
        _slices = slices.Where(s => s.Value > 0).ToList();
        if (_hover >= _slices.Count) _hover = -1;
        InvalidateVisual();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (_slices.Count == 0) return;
        Point p = e.GetPosition(this);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double dx = p.X - center.X, dy = p.Y - center.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double r = Math.Min(ActualWidth, ActualHeight) / 2;
        if (dist < r * 0.35 || dist > r) { SetHover(-1); return; }

        double angle = Math.Atan2(dy, dx) + Math.PI / 2;
        if (angle < 0) angle += 2 * Math.PI;
        double frac = angle / (2 * Math.PI);

        double total = _slices.Sum(s => s.Value);
        double acc = 0;
        for (int i = 0; i < _slices.Count; i++)
        {
            acc += _slices[i].Value / total;
            if (frac <= acc) { SetHover(i); return; }
        }
        SetHover(_slices.Count - 1);
    }

    private void SetHover(int idx)
    {
        if (_hover == idx) return;
        _hover = idx;
        SliceHovered?.Invoke(idx);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (w < 40 || h < 40) return;

        double size = Math.Min(w, h);
        var center = new Point(w / 2, h / 2);
        double stroke = Math.Clamp(size * 0.17, 9, 18);
        double r = size / 2 - stroke / 2 - 4;

        Brush track = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush text1 = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush text2 = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        dc.PushOpacity(0.45);
        dc.DrawEllipse(null, new Pen(track, stroke), center, r, r);
        dc.Pop();

        double total = _slices.Sum(s => s.Value);
        if (total <= 0) return;

        double startAngle = -Math.PI / 2;
        for (int i = 0; i < _slices.Count; i++)
        {
            double frac = _slices[i].Value / total;
            double sweep = frac * 2 * Math.PI;
            double gap = _slices.Count > 1 ? 0.04 : 0;
            double drawSweep = Math.Max(0.02, sweep - gap);
            bool active = i == _hover;

            var pen = new Pen(_slices[i].Brush, active ? stroke + 3 : stroke)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };

            if (_slices.Count == 1)
            {
                dc.DrawEllipse(null, pen, center, r, r);
            }
            else
            {
                double a0 = startAngle + gap / 2;
                double a1 = a0 + drawSweep;
                var p0 = new Point(center.X + r * Math.Cos(a0), center.Y + r * Math.Sin(a0));
                var p1 = new Point(center.X + r * Math.Cos(a1), center.Y + r * Math.Sin(a1));
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(p0, false, false);
                    ctx.ArcTo(p1, new Size(r, r), 0, drawSweep > Math.PI, SweepDirection.Clockwise, true, false);
                }
                geo.Freeze();
                dc.PushOpacity(_hover >= 0 && !active ? 0.45 : 1.0);
                dc.DrawGeometry(null, pen, geo);
                dc.Pop();
            }
            startAngle += sweep;
        }

        int focus = _hover >= 0 ? _hover : 0;
        double pct = _slices[focus].Value / total * 100.0;
        string lbl = _slices[focus].Label;
        if (lbl.Length > 10) lbl = lbl[..9] + "…";

        double pd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var pctText = new FormattedText($"{pct:0}%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Math.Clamp(size * 0.16, 12, 19), text1, pd);
        var nameText = new FormattedText(lbl, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), Math.Clamp(size * 0.095, 9, 11.5), text2, pd);

        double th = pctText.Height + nameText.Height - 2;
        dc.DrawText(pctText, new Point(center.X - pctText.Width / 2, center.Y - th / 2));
        dc.DrawText(nameText, new Point(center.X - nameText.Width / 2, center.Y - th / 2 + pctText.Height - 2));
    }
}
