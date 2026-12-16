using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TrafficMonitor.Views;

public sealed record RadialRing(string Label, double Fraction, Brush? Brush = null);

/// <summary>
/// Konsentrik ko'p halqali infografika (2-skreenshot "Sum" va 1-skreenshot "Month Progress" uslubida).
/// Har bir halqa yumaloq uchlarga (Round cap) va yumshoq fon yo'lagiga ega; markazda asosiy ko'rsatkich chiqadi.
/// </summary>
public sealed class RadialRingsControl : FrameworkElement
{
    private List<RadialRing> _rings = new();
    private string _centerValue = "0%";
    private string _centerCaption = "";

    public void SetData(IReadOnlyList<RadialRing> rings, string centerValue, string centerCaption = "")
    {
        _rings = rings.ToList();
        _centerValue = centerValue;
        _centerCaption = centerCaption;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 36 || h < 36) return;

        double size = Math.Min(w, h);
        var center = new Point(w / 2, h / 2);

        Brush accent = TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue;
        Brush downBrush = TryFindResource("DownBrush") as Brush ?? accent;
        Brush upBrush = TryFindResource("UpBrush") as Brush ?? Brushes.Orange;
        Brush trackBrush = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush text1 = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush text2 = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        int count = Math.Max(1, _rings.Count);
        double stroke = Math.Clamp(size / (count * 3.8 + 4.5), 4.0, 9.5);
        double gap = stroke * 0.42;
        double outerR = size / 2 - stroke / 2 - 2;

        Brush[] fallbackBrushes = [downBrush, accent, upBrush];
        double[] fallbackOpacities = [1.0, 0.72, 0.48];

        for (int i = 0; i < _rings.Count; i++)
        {
            double r = outerR - i * (stroke + gap);
            if (r < stroke * 1.4) break;

            // Fon halqasi (track)
            dc.PushOpacity(0.55);
            dc.DrawEllipse(null, new Pen(trackBrush, stroke), center, r, r);
            dc.Pop();

            double frac = Math.Clamp(_rings[i].Fraction, 0, 1);
            if (frac <= 0.005) continue;

            Brush ringBrush = _rings[i].Brush ?? fallbackBrushes[i % fallbackBrushes.Length];
            double op = _rings[i].Brush != null ? 1.0 : fallbackOpacities[i % fallbackOpacities.Length];

            var pen = new Pen(ringBrush, stroke)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };

            dc.PushOpacity(op);
            if (frac >= 0.995)
            {
                dc.DrawEllipse(null, pen, center, r, r);
            }
            else
            {
                double startRad = -Math.PI / 2;
                double sweepRad = frac * 2 * Math.PI;
                double endRad = startRad + sweepRad;
                var p0 = new Point(center.X + r * Math.Cos(startRad), center.Y + r * Math.Sin(startRad));
                var p1 = new Point(center.X + r * Math.Cos(endRad), center.Y + r * Math.Sin(endRad));

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(p0, false, false);
                    ctx.ArcTo(p1, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
            dc.Pop();
        }

        // Markaziy foiz va kichik yozuv
        double pd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double valFont = Math.Clamp(size * 0.16, 11, 18);
        var valText = new FormattedText(_centerValue, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            valFont, text1, pd);

        if (string.IsNullOrEmpty(_centerCaption))
        {
            dc.DrawText(valText, new Point(center.X - valText.Width / 2, center.Y - valText.Height / 2));
        }
        else
        {
            var capText = new FormattedText(_centerCaption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), Math.Clamp(size * 0.095, 8.5, 11), text2, pd);
            double totalH = valText.Height + capText.Height - 2;
            dc.DrawText(valText, new Point(center.X - valText.Width / 2, center.Y - totalH / 2));
            dc.DrawText(capText, new Point(center.X - capText.Width / 2, center.Y - totalH / 2 + valText.Height - 2));
        }
    }
}
