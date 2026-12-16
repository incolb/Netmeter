using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Visual Multi-Hop Traceroute zanjiri: PC -> Router -> ISP -> Server
/// Har bir tugunning kechikishini rangli (yashil/sariq/qizil) nishoncha bilan ko'rsatadi.
/// </summary>
public sealed class TracerouteControl : FrameworkElement
{
    private List<TracerouteHop> _hops = new();

    public void SetHops(List<TracerouteHop> hops)
    {
        _hops = hops;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 100 || h < 50) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Brush prim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush sec = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush bg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));

        if (_hops.Count == 0)
        {
            var ft = new FormattedText("Traceroute: 1.1.1.1", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, sec, dpi);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        int n = Math.Min(_hops.Count, 12);
        double cy = h * 0.45;
        double pad = 34;
        double step = n > 1 ? (w - pad * 2) / (n - 1) : 0;

        for (int i = 0; i < n; i++)
        {
            var hop = _hops[i];
            double x = n == 1 ? w / 2 : pad + i * step;

            Color col = hop.TimedOut ? Color.FromRgb(0x64, 0x74, 0x8B)
                      : hop.PingMs < 35 ? Color.FromRgb(0x10, 0xB9, 0x81)
                      : hop.PingMs < 95 ? Color.FromRgb(0xFB, 0xBF, 0x24)
                      : Color.FromRgb(0xF4, 0x3F, 0x5E);

            if (i + 1 < n)
            {
                double nx = pad + (i + 1) * step;
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(130, col.R, col.G, col.B)), 2.2), new Point(x + 14, cy), new Point(nx - 14, cy));
            }

            dc.DrawEllipse(bg, new Pen(new SolidColorBrush(col), 2.2), new Point(x, cy), 14, 14);
            var numFt = new FormattedText(hop.Hop.ToString(), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 10.5, prim, dpi);
            dc.DrawText(numFt, new Point(x - numFt.Width / 2, cy - numFt.Height / 2));

            string msTxt = hop.TimedOut ? "*" : $"{hop.PingMs}ms";
            var msFt = new FormattedText(msTxt, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 10, new SolidColorBrush(col), dpi);
            dc.DrawText(msFt, new Point(x - msFt.Width / 2, cy - 30));

            string ipShort = hop.Ip.Length > 13 ? hop.Ip[..12] + "…" : hop.Ip;
            var ipFt = new FormattedText(ipShort, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 9.2, sec, dpi);
            dc.DrawText(ipFt, new Point(x - ipFt.Width / 2, cy + 18));
        }
    }
}
