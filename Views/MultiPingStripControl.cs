using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>#27 Ko'p nuqtali jonli Ping, Jitter va Packet Loss mini-to'lqinlar lentasi.</summary>
public sealed class MultiPingStripControl : FrameworkElement
{
    private List<MultiPingSample> _samples = new();

    public MultiPingStripControl() => ClipToBounds = true;

    public void SetSamples(List<MultiPingSample> samples)
    {
        _samples = samples ?? new();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 50) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var cardBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        var border = TryFindResource("CardBorder") as Brush ?? Brushes.Gray;

        if (_samples.Count == 0)
        {
            var ft = MakeText("Jonli multi-ping o'lchanmoqda...", 11.5, muted, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        int n = _samples.Count;
        double gap = 8;
        double cw = (w - gap * (n - 1)) / n;

        for (int i = 0; i < n; i++)
        {
            var s = _samples[i];
            double x = i * (cw + gap);
            dc.DrawRoundedRectangle(cardBg, new Pen(border, 1), new Rect(x, 0, cw, h), 10, 10);

            Color accent = mono ? Color.FromRgb(230, 230, 230)
                : s.LossPercent >= 5 || s.LastMs >= 120 ? Color.FromRgb(244, 63, 94)
                : s.LastMs >= 50 ? Color.FromRgb(251, 146, 60)
                : Color.FromRgb(16, 185, 129);

            dc.DrawText(MakeText($"{s.Label} ({s.Host})", 10.5, muted, true, cw - 16), new Point(x + 9, 6));
            string msText = s.LastMs > 0 ? $"{s.LastMs:0} ms" : "Timeout";
            dc.DrawText(MakeText(msText, 15, new SolidColorBrush(accent), true), new Point(x + 9, 21));
            dc.DrawText(MakeText($"J:{s.JitterMs:0.#}ms · L:{s.LossPercent:0.#}%", 9.5, muted, false), new Point(x + 9, 41));

            // Mini waveform
            if (s.HistoryMs.Count >= 2 && h >= 72)
            {
                double maxM = Math.Max(30, s.HistoryMs.Max() * 1.15);
                double gy = 56, gh = h - gy - 6;
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    for (int k = 0; k < s.HistoryMs.Count; k++)
                    {
                        double px = x + 8 + (cw - 16) * k / Math.Max(1, s.HistoryMs.Count - 1);
                        double py = gy + gh - Math.Clamp(s.HistoryMs[k] / maxM, 0, 1) * gh;
                        if (k == 0) ctx.BeginFigure(new Point(px, py), false, false);
                        else ctx.LineTo(new Point(px, py), true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), 1.6), g);
            }
        }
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
