using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// Animatsiyali nurli halqa (Network Health Score 0-100 va Pomodoro Focus Taymer uchun).
/// </summary>
public sealed class HealthRingControl : FrameworkElement
{
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private double _displayVal;
    private double _targetVal = 95;
    private double _glowPhase;

    public string MainText { get; set; } = "95";
    public string SubText { get; set; } = "HEALTH";
    public Color RingStart { get; set; } = Color.FromRgb(0x10, 0xB9, 0x81);
    public Color RingEnd { get; set; } = Color.FromRgb(0x38, 0xBD, 0xF8);

    public HealthRingControl()
    {
        _anim.Tick += (_, _) =>
        {
            _glowPhase = (_glowPhase + 0.04) % (Math.PI * 2);
            _displayVal += (_targetVal - _displayVal) * 0.16;
            InvalidateVisual();
        };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start(); else _anim.Stop(); };
    }

    public void SetState(double percent0To100, string mainText, string subText, Color start, Color end)
    {
        _targetVal = Math.Clamp(percent0To100, 0, 100);
        if (!Motion.Enabled) _displayVal = _targetVal;
        MainText = mainText;
        SubText = subText;
        RingStart = start;
        RingEnd = end;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;

        double size = Math.Min(w, h);
        var c = new Point(w / 2, h / 2);
        double r = size * 0.42;
        double thick = Math.Max(6, size * 0.085);

        byte auraAlpha = (byte)(32 + (Motion.Enabled ? 16 * Math.Sin(_glowPhase) : 0));
        var aura = new RadialGradientBrush(Color.FromArgb(auraAlpha, RingStart.R, RingStart.G, RingStart.B), Colors.Transparent);
        dc.DrawEllipse(aura, null, c, r * 1.22, r * 1.22);

        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(40, RingStart.R, RingStart.G, RingStart.B)), thick), c, r, r);

        double sweep = Math.Clamp(_displayVal / 100.0 * 359.5, 4, 359.5);
        double a1 = -Math.PI / 2;
        double a2 = a1 + sweep * Math.PI / 180.0;
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var p2 = new Point(c.X + r * Math.Cos(a2), c.Y + r * Math.Sin(a2));

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(p1, false, false);
            g.ArcTo(p2, new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();

        var pen = new Pen(new LinearGradientBrush(RingStart, RingEnd, 45), thick)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, pen, geo);

        // Markaziy matn
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Brush prim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush sec = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        var ftMain = new FormattedText(MainText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            size * 0.22, prim, dpi);
        var ftSub = new FormattedText(SubText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            size * 0.095, sec, dpi);

        dc.DrawText(ftMain, new Point(c.X - ftMain.Width / 2, c.Y - ftMain.Height * 0.62));
        dc.DrawText(ftSub, new Point(c.X - ftSub.Width / 2, c.Y + ftMain.Height * 0.26));
    }
}
