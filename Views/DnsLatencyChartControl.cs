using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>#42 Jonli DNS javob kechikishi (ms) va DNS kesh (Cache Hit %) grafigi.</summary>
public sealed class DnsLatencyChartControl : FrameworkElement
{
    private DnsLatencySnapshot? _snap;

    public DnsLatencyChartControl() => ClipToBounds = true;

    public void Update(DnsLatencySnapshot snap)
    {
        _snap = snap;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 100 || h < 44) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        if (_snap == null || _snap.RecentMs.Count < 2)
        {
            dc.DrawText(MakeText("DNS javob vaqti o'lchanmoqda...", 11, muted, false), new Point(4, h / 2 - 8));
            return;
        }

        string hdr = $"DNS: {_snap.LastMs:0.#} ms (o'rt. {_snap.AvgMs:0.#} ms)  ·  Cache Hit: {_snap.CacheHitPct:0.#}%";
        dc.DrawText(MakeText(hdr, 11, textBrush, true), new Point(2, 0));

        double top = 20, gh = Math.Max(16, h - top - 4);
        double maxMs = Math.Max(20, _snap.RecentMs.Max() * 1.15);
        Color col = mono ? Color.FromRgb(230, 230, 230) : Color.FromRgb(16, 185, 129);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (int i = 0; i < _snap.RecentMs.Count; i++)
            {
                double x = 2 + (w - 4) * i / Math.Max(1, _snap.RecentMs.Count - 1);
                double y = top + gh - Math.Clamp(_snap.RecentMs[i] / maxMs, 0, 1) * gh;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, false);
            }
        }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(col), 2.0), g);
    }

    private FormattedText MakeText(string s, double size, Brush b, bool bold) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
