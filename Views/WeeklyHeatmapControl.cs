using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>#9 7x24 Haftalik (Kun x Soat) interaktiv issiqlik matritsasi.</summary>
public sealed class WeeklyHeatmapControl : FrameworkElement
{
    private long[,] _matrix = new long[7, 24];
    private StatsUnit _unit = StatsUnit.MB;
    private (int Day, int Hour)? _hover;
    private static readonly string[] DayLabels = { "Du", "Se", "Ch", "Pa", "Ju", "Sh", "Ya" };

    public WeeklyHeatmapControl() => ClipToBounds = true;

    public void SetData(long[,] matrix, StatsUnit unit)
    {
        _matrix = matrix ?? new long[7, 24];
        _unit = unit;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double leftPad = 32, topPad = 20;
        double cw = (ActualWidth - leftPad - 8) / 24.0;
        double ch = (ActualHeight - topPad - 8) / 7.0;
        var p = e.GetPosition(this);
        int hr = (int)((p.X - leftPad) / Math.Max(1, cw));
        int dy = (int)((p.Y - topPad) / Math.Max(1, ch));
        var next = (dy >= 0 && dy < 7 && hr >= 0 && hr < 24) ? (dy, hr) : ((int, int)?)null;
        if (next != _hover) { _hover = next; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 80) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var cardBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

        double leftPad = 32, topPad = 20;
        double cw = (w - leftPad - 8) / 24.0;
        double ch = (h - topPad - 8) / 7.0;

        long maxVal = 1;
        for (int d = 0; d < 7; d++)
            for (int hr = 0; hr < 24; hr++)
                if (_matrix[d, hr] > maxVal) maxVal = _matrix[d, hr];

        // Hour header labels
        for (int hr = 0; hr < 24; hr += 3)
        {
            var ft = MakeText($"{hr:00}", 9.5, muted);
            dc.DrawText(ft, new Point(leftPad + hr * cw + 2, 3));
        }

        // Cells
        for (int d = 0; d < 7; d++)
        {
            var dft = MakeText(DayLabels[d], 10.5, muted);
            dc.DrawText(dft, new Point(4, topPad + d * ch + (ch - dft.Height) / 2));

            for (int hr = 0; hr < 24; hr++)
            {
                long v = _matrix[d, hr];
                double norm = v > 0 ? Math.Pow((double)v / maxVal, 0.55) : 0;
                var rect = new Rect(leftPad + hr * cw + 1.5, topPad + d * ch + 1.5, Math.Max(3, cw - 3), Math.Max(3, ch - 3));
                Brush fill = v <= 0
                    ? cardBg
                    : mono
                        ? new SolidColorBrush(Color.FromArgb((byte)(45 + norm * 200), 235, 235, 235))
                        : new SolidColorBrush(Color.FromArgb((byte)(55 + norm * 195),
                            (byte)(14 + norm * 230), (byte)(165 - norm * 60), (byte)(233 - norm * 130)));
                bool hov = _hover == (d, hr);
                dc.DrawRoundedRectangle(fill, hov ? new Pen(textBrush, 1.5) : null, rect, 4, 4);
            }
        }

        // Hover tooltip pill
        if (_hover is { } hv)
        {
            long val = _matrix[hv.Day, hv.Hour];
            string txt = $"{DayLabels[hv.Day]} {hv.Hour:00}:00–{hv.Hour:00}:59 · {Format.Volume(val, _unit)}";
            var ft = MakeText(txt, 11, Brushes.White);
            double tx = Math.Clamp(leftPad + hv.Hour * cw, 8, w - ft.Width - 20);
            double ty = Math.Max(2, topPad + hv.Day * ch - 26);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(230, 15, 23, 42)), new Pen(Brushes.Gray, 1),
                new Rect(tx, ty, ft.Width + 14, ft.Height + 8), 6, 6);
            dc.DrawText(ft, new Point(tx + 7, ty + 4));
        }
    }

    private FormattedText MakeText(string s, double size, Brush b) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
