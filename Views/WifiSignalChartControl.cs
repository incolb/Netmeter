using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.0 — 24 soatlik Wi-Fi Signal % va Uzilishlar Tarixi grafigi.
/// </summary>
public sealed class WifiSignalChartControl : FrameworkElement
{
    private List<WifiSignalPoint> _points = new();

    public void SetPoints(List<WifiSignalPoint> points)
    {
        _points = points ?? new();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 24) return;

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(0x28, 0x94, 0xA3, 0xB8)), 0.7);
        for (int p = 25; p <= 100; p += 25)
        {
            double gy = h - 14 - (h - 22) * (p / 100.0);
            dc.DrawLine(gridPen, new Point(28, gy), new Point(w - 6, gy));
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tf = new Typeface("Segoe UI");
        if (_points.Count < 2)
        {
            var ft = new FormattedText("Signal tarixi yig'ilmoqda...", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                tf, 11, new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), dpi);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        double x0 = 30, x1 = w - 8, y0 = 8, y1 = h - 14;
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var lc = line.Open())
        using (var fc = fill.Open())
        {
            for (int i = 0; i < _points.Count; i++)
            {
                double t = i / (double)Math.Max(1, _points.Count - 1);
                double x = x0 + (x1 - x0) * t;
                double y = y1 - (y1 - y0) * (_points[i].SignalPercent / 100.0);
                if (i == 0)
                {
                    lc.BeginFigure(new Point(x, y), false, false);
                    fc.BeginFigure(new Point(x, y1), true, true);
                    fc.LineTo(new Point(x, y), false, true);
                }
                else
                {
                    lc.LineTo(new Point(x, y), true, true);
                    fc.LineTo(new Point(x, y), true, true);
                }
                if (i == _points.Count - 1)
                    fc.LineTo(new Point(x, y1), false, true);
            }
        }

        var fillBrush = new LinearGradientBrush(Color.FromArgb(0x55, 0x10, 0xB9, 0x81), Color.FromArgb(0x05, 0x10, 0xB9, 0x81), 90);
        dc.DrawGeometry(fillBrush, null, fill);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)), 1.8), line);

        // Uzilish nuqtalari
        var errBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        for (int i = 0; i < _points.Count; i++)
        {
            if (!_points[i].Connected)
            {
                double t = i / (double)Math.Max(1, _points.Count - 1);
                double x = x0 + (x1 - x0) * t;
                dc.DrawEllipse(errBrush, null, new Point(x, y1), 3.2, 3.2);
            }
        }

        var lblBrush = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        dc.DrawText(new FormattedText("100%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 9, lblBrush, dpi), new Point(0, y0 - 4));
        dc.DrawText(new FormattedText("0%", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 9, lblBrush, dpi), new Point(8, y1 - 6));
    }
}
