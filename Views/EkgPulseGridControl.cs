using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record EkgPulseCard(string Name, string SpeedText, string ExtraText, IReadOnlyList<double> Samples, bool Active);

/// <summary>#44 EKG "Jonli Puls" kartochkalari (Top 6 faol ilova uchun yurak urishi to'lqin kengashi).</summary>
public sealed class EkgPulseGridControl : FrameworkElement
{
    private List<EkgPulseCard> _cards = new();

    private static readonly Color[] Colors6 =
    {
        Color.FromRgb(16, 185, 129), Color.FromRgb(56, 189, 248), Color.FromRgb(251, 146, 60),
        Color.FromRgb(168, 85, 247), Color.FromRgb(244, 63, 94), Color.FromRgb(234, 179, 8)
    };

    public EkgPulseGridControl() => ClipToBounds = true;

    public void SetCards(List<EkgPulseCard> cards)
    {
        _cards = cards.Take(6).ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 160 || h < 80) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var cardBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        var border = TryFindResource("CardBorder") as Brush ?? Brushes.Gray;

        if (_cards.Count == 0)
        {
            var ft = MakeText("Faol ilovalar EKG pulsi kutilmoqda...", 12.5, muted, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        int cols = 3, rows = 2;
        double gap = 10;
        double cw = (w - gap * (cols - 1)) / cols;
        double ch = (h - gap * (rows - 1)) / rows;

        for (int i = 0; i < _cards.Count; i++)
        {
            var c = _cards[i];
            int r = i / cols, col = i % cols;
            double x = col * (cw + gap), y = r * (ch + gap);
            dc.DrawRoundedRectangle(cardBg, new Pen(border, 1), new Rect(x, y, cw, ch), 11, 11);

            Color acc = mono ? Color.FromRgb(235, 235, 235) : Colors6[i % Colors6.Length];
            var accBrush = new SolidColorBrush(acc);

            dc.DrawText(MakeText(c.Name, 12, textBrush, true, cw - 95), new Point(x + 11, y + 8));
            var spdFt = MakeText(c.SpeedText, 12, accBrush, true);
            dc.DrawText(spdFt, new Point(x + cw - spdFt.Width - 11, y + 8));
            if (!string.IsNullOrEmpty(c.ExtraText))
                dc.DrawText(MakeText(c.ExtraText, 9.5, muted, false, cw - 22), new Point(x + 11, y + 25));

            // EKG grid lines
            double gy = y + 40, gh = Math.Max(22, ch - 48);
            var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(24, 148, 163, 184)), 0.7);
            dc.DrawLine(gridPen, new Point(x + 10, gy + gh * 0.5), new Point(x + cw - 10, gy + gh * 0.5));

            if (c.Samples != null && c.Samples.Count >= 2)
            {
                double maxV = Math.Max(1024, c.Samples.Max() * 1.15);
                var g = new StreamGeometry();
                Point lastPt = new(x + 10, gy + gh);
                using (var ctx = g.Open())
                {
                    for (int k = 0; k < c.Samples.Count; k++)
                    {
                        double px = x + 10 + (cw - 20) * k / Math.Max(1, c.Samples.Count - 1);
                        double py = gy + gh - Math.Clamp(c.Samples[k] / maxV, 0, 1) * gh;
                        lastPt = new Point(px, py);
                        if (k == 0) ctx.BeginFigure(lastPt, false, false);
                        else ctx.LineTo(lastPt, true, false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(70, acc.R, acc.G, acc.B)), 5), g);
                dc.DrawGeometry(null, new Pen(accBrush, 1.9), g);
                if (c.Active) dc.DrawEllipse(Brushes.White, new Pen(accBrush, 2), lastPt, 3.2, 3.2);
            }
        }
    }

    private FormattedText MakeText(string s, double size, Brush b, bool bold, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxW > 8) { ft.MaxTextWidth = maxW; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxLineCount = 1; }
        return ft;
    }
}
