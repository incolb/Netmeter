using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Indikator uchun kichik spidometr: 270 gradusli yoy, mil va markazda qiymat. Ulush silliq harakatlanadi.</summary>
public sealed class MiniGauge : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(MiniGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public Brush ArcBrush { get; set; } = Brushes.DeepSkyBlue;
    public string Glyph { get; set; } = "";
    public string Text { get; set; } = "";
    public FontFamily Font { get; set; } = new("Segoe UI");
    public FontWeight Weight { get; set; } = FontWeights.SemiBold;
    public Effect? GlowEffect { get => Effect; set => Effect = value; }

    public void SetTarget(double fraction, string text)
    {
        Text = text;
        if (!Motion.Enabled)
        {
            BeginAnimation(FractionProperty, null);
            Fraction = fraction;
            InvalidateVisual();
            return;
        }
        BeginAnimation(FractionProperty, new DoubleAnimation(fraction, TimeSpan.FromMilliseconds(700))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        InvalidateVisual(); // matn o'zgarishi uchun ham
    }

    private static Point At(Point c, double r, double deg)
    {
        double a = deg * Math.PI / 180.0;
        return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
    }

    private static Geometry Arc(Point c, double r, double from, double sweep)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(At(c, r, from), false, false);
            ctx.ArcTo(At(c, r, from + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    private FormattedText Txt(string s, double size, Brush b) => new(s, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, new Typeface(Font, FontStyles.Normal, Weight, FontStretches.Normal), size, b,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 12) return;

        double thick = Math.Max(2.5, size * 0.11);
        double radius = size / 2 - thick / 2 - 1;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double frac = Math.Clamp(Fraction, 0, 1);

        dc.PushOpacity(0.22);
        dc.DrawGeometry(null, new Pen(ArcBrush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Arc(c, radius, 135, 270));
        dc.Pop();
        if (frac > 0.004)
            dc.DrawGeometry(null, new Pen(ArcBrush, thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Arc(c, radius, 135, 270 * frac));

        double ang = 135 + 270 * frac;
        dc.DrawLine(new Pen(ArcBrush, Math.Max(1.2, size * 0.045)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            At(c, radius * 0.12, ang), At(c, radius * 0.62, ang));
        dc.DrawEllipse(ArcBrush, null, c, Math.Max(1.8, size * 0.05), Math.Max(1.8, size * 0.05));

        if (Glyph.Length > 0)
        {
            var g = Txt(Glyph, size * 0.17, ArcBrush);
            dc.DrawText(g, new Point(c.X - g.Width / 2, c.Y - radius * 0.62 - g.Height / 2 + radius * 0.2));
        }
        if (Text.Length > 0)
        {
            var t = Txt(Text, size * 0.25, ArcBrush);
            dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y + radius * 0.2));
        }
    }
}
