using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>#11 2-halqali Sunburst diagrammasi (Ichki halqa: Toifalar, Tashqi halqa: Top ilovalar).</summary>
public sealed class SunburstChartControl : FrameworkElement
{
    private List<CategoryUsageSlice> _slices = new();
    private StatsUnit _unit = StatsUnit.MB;
    private string _hoverLabel = "";
    private string _hoverSub = "";

    private static readonly Color[] Palette =
    {
        Color.FromRgb(56, 189, 248), Color.FromRgb(16, 185, 129), Color.FromRgb(251, 146, 60),
        Color.FromRgb(168, 85, 247), Color.FromRgb(244, 63, 94), Color.FromRgb(234, 179, 8),
        Color.FromRgb(148, 163, 184)
    };

    private readonly List<(double StartDeg, double EndDeg, double R1, double R2, string Title, string Sub)> _hitArcs = new();

    public SunburstChartControl() => ClipToBounds = true;

    public void SetData(List<CategoryUsageSlice> slices, StatsUnit unit)
    {
        _slices = slices ?? new();
        _unit = unit;
        _hoverLabel = "";
        _hoverSub = "";
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double w = ActualWidth, h = ActualHeight;
        var center = new Point(Math.Min(w * 0.36, h * 0.52), h / 2);
        var v = e.GetPosition(this) - center;
        double dist = v.Length;
        double ang = (Math.Atan2(v.Y, v.X) * 180.0 / Math.PI + 450.0) % 360.0; // 0 = top

        string lbl = "", sub = "";
        foreach (var a in _hitArcs)
        {
            if (dist >= a.R1 && dist <= a.R2 && ang >= a.StartDeg && ang <= a.EndDeg)
            { lbl = a.Title; sub = a.Sub; break; }
        }
        if (lbl != _hoverLabel || sub != _hoverSub) { _hoverLabel = lbl; _hoverSub = sub; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 80) return;
        _hitArcs.Clear();

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        long total = _slices.Sum(s => s.Bytes);
        if (total <= 0)
        {
            var ft = MakeText("Sunburst uchun ma'lumot yo'q", 11.5, muted, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        double maxR = Math.Min(w * 0.32, h * 0.44);
        var center = new Point(maxR + 16, h / 2);
        double r0 = maxR * 0.36, r1 = maxR * 0.68, r2 = maxR;

        double curDeg = 0;
        for (int i = 0; i < _slices.Count; i++)
        {
            var sl = _slices[i];
            double sweep = (double)sl.Bytes / total * 360.0;
            Color col = mono ? Color.FromRgb((byte)Math.Clamp(230 - i * 26, 70, 230), (byte)Math.Clamp(230 - i * 26, 70, 230), (byte)Math.Clamp(230 - i * 26, 70, 230)) : Palette[i % Palette.Length];

            DrawRingSlice(dc, center, r0, r1 - 2, curDeg, Math.Max(0.8, sweep - 1), new SolidColorBrush(col));
            _hitArcs.Add((curDeg, curDeg + sweep, r0, r1, sl.Category, $"{Format.Volume(sl.Bytes, _unit)} ({sl.Bytes * 100.0 / total:0.#}%)"));

            double appDeg = curDeg;
            long appSum = Math.Max(1, sl.TopApps.Sum(a => a.Bytes));
            for (int j = 0; j < sl.TopApps.Count; j++)
            {
                var app = sl.TopApps[j];
                double asweep = (double)app.Bytes / appSum * sweep;
                byte alpha = (byte)Math.Clamp(205 - j * 24, 90, 205);
                DrawRingSlice(dc, center, r1 + 1, r2, appDeg, Math.Max(0.5, asweep - 0.8), new SolidColorBrush(Color.FromArgb(alpha, col.R, col.G, col.B)));
                _hitArcs.Add((appDeg, appDeg + asweep, r1, r2, app.App, $"{sl.Category} · {Format.Volume(app.Bytes, _unit)}"));
                appDeg += asweep;
            }
            curDeg += sweep;
        }

        // Center text
        string cTitle = string.IsNullOrEmpty(_hoverLabel) ? Format.Volume(total, _unit) : _hoverLabel;
        string cSub = string.IsNullOrEmpty(_hoverSub) ? "Toifalar" : _hoverSub;
        var ft1 = MakeText(cTitle, 11, textBrush, true, r0 * 1.9);
        var ft2 = MakeText(cSub, 9.5, muted, false, r0 * 1.9);
        dc.DrawText(ft1, new Point(center.X - ft1.Width / 2, center.Y - ft1.Height));
        dc.DrawText(ft2, new Point(center.X - ft2.Width / 2, center.Y + 2));

        // Right legend
        double lx = center.X + maxR + 22;
        double ly = Math.Max(10, (h - _slices.Count * 22) / 2);
        if (w - lx > 90)
        {
            for (int i = 0; i < Math.Min(7, _slices.Count); i++)
            {
                var sl = _slices[i];
                Color col = mono ? Color.FromRgb((byte)Math.Clamp(230 - i * 26, 70, 230), (byte)Math.Clamp(230 - i * 26, 70, 230), (byte)Math.Clamp(230 - i * 26, 70, 230)) : Palette[i % Palette.Length];
                dc.DrawEllipse(new SolidColorBrush(col), null, new Point(lx + 5, ly + 8), 4.5, 4.5);
                var lft = MakeText($"{sl.Category}  {sl.Bytes * 100.0 / total:0}%", 11, textBrush, false, w - lx - 18);
                dc.DrawText(lft, new Point(lx + 15, ly));
                ly += 22;
            }
        }
    }

    private static void DrawRingSlice(DrawingContext dc, Point c, double rInner, double rOuter, double startDeg, double sweepDeg, Brush fill)
    {
        if (sweepDeg >= 359.5) sweepDeg = 359.5;
        double a1 = (startDeg - 90) * Math.PI / 180.0;
        double a2 = (startDeg + sweepDeg - 90) * Math.PI / 180.0;
        bool large = sweepDeg > 180;

        Point p1 = new(c.X + Math.Cos(a1) * rOuter, c.Y + Math.Sin(a1) * rOuter);
        Point p2 = new(c.X + Math.Cos(a2) * rOuter, c.Y + Math.Sin(a2) * rOuter);
        Point p3 = new(c.X + Math.Cos(a2) * rInner, c.Y + Math.Sin(a2) * rInner);
        Point p4 = new(c.X + Math.Cos(a1) * rInner, c.Y + Math.Sin(a1) * rInner);

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p1, true, true);
            ctx.ArcTo(p2, new Size(rOuter, rOuter), 0, large, SweepDirection.Clockwise, true, false);
            ctx.LineTo(p3, true, false);
            ctx.ArcTo(p4, new Size(rInner, rInner), 0, large, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(fill, null, g);
    }

    private FormattedText MakeText(string s, double size, Brush b, bool bold, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxW > 8) { ft.MaxTextWidth = maxW; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxLineCount = 1; }
        return ft;
    }
}
