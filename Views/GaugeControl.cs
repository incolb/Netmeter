using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Tezlik testi spidometri. Tezlik oshgani sari: rang sokin ko'kdan olov rangigacha o'zgaradi, halqa va nurlar kuchayadi,
/// markazdan chetga chiziqlar uchadi, chetlarda xira "motion blur" paydo bo'ladi, mil biroz titraydi.
/// Yakunda mil sekin nolga qaytadi, natija esa markazda kattaroq harflarda qoladi.
/// </summary>
public sealed class GaugeControl : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Mil va yoy holati (0..1). Pog'ona almashganda ham silliq siljiydi.</summary>
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Shkala belgilarining ko'rinishi (pog'ona almashganda yangi raqamlar yumshoq paydo bo'ladi).</summary>
    public static readonly DependencyProperty LabelOpacityProperty = DependencyProperty.Register(
        nameof(LabelOpacity), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IntensityProperty = DependencyProperty.Register(
        nameof(Intensity), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((GaugeControl)d).EnsureLoop()));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public double LabelOpacity { get => (double)GetValue(LabelOpacityProperty); set => SetValue(LabelOpacityProperty, value); }
    public double Intensity { get => (double)GetValue(IntensityProperty); set => SetValue(IntensityProperty, value); }

    /// <summary>Joriy shkala pog'onasi (Mbit/s): 1000, 10000, 20000 ... Test davomida faqat kattalashadi.</summary>
    public double Tier { get; private set; } = 1000;

    /// <summary>Birlik oldidagi belgi: "▼ " yoki "▲ ".</summary>
    public string UnitPrefix { get; set; } = "";

    /// <summary>Test tugagach raqam spidometrda ko'rsatilmaydi (e'tibor natija kartochkalariga qaratiladi).</summary>
    public bool ShowNumber { get; private set; } = true;

    private const double StartAngle = 135, Sweep = 270;
    private const int Streaks = 44;

    private readonly double[] _ang = new double[Streaks];
    private readonly double[] _pos = new double[Streaks];
    private readonly double[] _spd = new double[Streaks];
    private bool _hooked;
    private bool _running;
    private TimeSpan _lastFrame;
    private double _phase;

    public GaugeControl()
    {
        var rng = new Random(11);
        for (int i = 0; i < Streaks; i++)
        {
            _ang[i] = rng.NextDouble() * 360;
            _pos[i] = rng.NextDouble();
            _spd[i] = 0.6 + rng.NextDouble() * 0.9;
        }
        Unloaded += (_, _) => Unhook();
        Loaded += (_, _) => EnsureLoop();
    }

    // ---------- boshqaruv ----------

    /// <summary>Yangi bosqich (yuklab olish / yuborish): shkala asosiy pog'onadan boshlanadi.</summary>
    public void BeginPhase(string prefix)
    {
        UnitPrefix = prefix;
        ShowNumber = true;
        SetTier(1000, false);
        _running = true;
        EnsureLoop();
    }

    /// <summary>Test davomida joriy tezlik; shkala pog'onasi faqat kerak bo'lganda (1G, 10G, 20G...) kattalashadi.</summary>
    public void SetTarget(double mbps)
    {
        _running = true;
        ShowNumber = true;
        double tier = Math.Max(Tier, GaugeScale.Tier(mbps));
        if (tier != Tier) SetTier(tier, true);

        Animate(ValueProperty, mbps, 320, EasingMode.EaseOut);
        Animate(FractionProperty, GaugeScale.Fraction(mbps, Tier), 380, EasingMode.EaseOut);
        Animate(IntensityProperty, SpeedMath.Intensity(mbps), 500, EasingMode.EaseOut);
        EnsureLoop();
    }

    private void SetTier(double tier, bool fade)
    {
        Tier = tier;
        if (fade && Motion.Enabled)
            BeginAnimation(LabelOpacityProperty, new DoubleAnimation(0.15, 1, TimeSpan.FromMilliseconds(450)));
        else
        {
            BeginAnimation(LabelOpacityProperty, null);
            LabelOpacity = 1;
        }
        InvalidateVisual();
    }

    /// <summary>Test tugadi: mil sekin nolga qaytadi, raqam ko'rsatilmaydi.</summary>
    public void Finish()
    {
        _running = false;
        ShowNumber = false;
        Animate(FractionProperty, 0, 1900, EasingMode.EaseInOut);
        Animate(ValueProperty, 0, 1900, EasingMode.EaseInOut);
        Animate(IntensityProperty, 0, 2600, EasingMode.EaseInOut);
        InvalidateVisual();
        EnsureLoop();
    }

    public void Reset()
    {
        _running = false;
        ShowNumber = true;
        UnitPrefix = "";
        SetTier(1000, false);
        Animate(ValueProperty, 0, 300, EasingMode.EaseOut);
        Animate(FractionProperty, 0, 300, EasingMode.EaseOut);
        Animate(IntensityProperty, 0, 400, EasingMode.EaseOut);
    }

    private void Animate(DependencyProperty p, double to, int ms, EasingMode mode)
    {
        if (!Motion.Enabled)
        {
            BeginAnimation(p, null);
            SetValue(p, to);
            return;
        }
        BeginAnimation(p, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = mode } });
    }

    // ---------- kadrlar sikli (faqat kerak bo'lganda) ----------

    private void EnsureLoop()
    {
        if (_hooked || !IsLoaded || !Motion.Enabled) return;
        if (Intensity < 0.01 && Value < 0.05 && !_running) return;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnFrame;
        _hooked = true;
    }

    private void Unhook()
    {
        if (!_hooked) return;
        CompositionTarget.Rendering -= OnFrame;
        _hooked = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var args = (RenderingEventArgs)e;
        double dt = _lastFrame == TimeSpan.Zero ? 0.016 : Math.Min(0.05, (args.RenderingTime - _lastFrame).TotalSeconds);
        _lastFrame = args.RenderingTime;
        if (dt <= 0) return; // bir kadrda ikki marta chaqirilishi mumkin

        _phase += dt;
        double speedK = 0.12 + 1.5 * Intensity;
        var rng = Random.Shared;
        for (int i = 0; i < Streaks; i++)
        {
            _pos[i] += dt * _spd[i] * speedK;
            if (_pos[i] > 1)
            {
                _pos[i] = 0;
                _ang[i] = rng.NextDouble() * 360;
                _spd[i] = 0.6 + rng.NextDouble() * 0.9;
            }
        }
        InvalidateVisual();

        if (Intensity < 0.01 && Value < 0.05 && !_running) Unhook();
    }

    // ---------- chizish ----------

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

    private FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;

        double I = Math.Clamp(Intensity, 0, 1);
        Color pc = (Color)ColorConverter.ConvertFromString(SpeedMath.ColorHex(I));
        var accent = new SolidColorBrush(pc);

        double size = Math.Min(w, h * 1.12) * (1 + 0.05 * I); // tezlik oshgani sari spidometr biroz kattalashadi
        double thickness = Math.Max(10, size * 0.07);
        double radius = size / 2 - thickness - 18;
        var center = new Point(w / 2, Math.Min(h - radius * 0.35 - 8, size / 2 + 6));
        if (radius < 20) return;

        Brush track = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush textPrimary = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush textSecondary = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        // 1) Orqa fon effektlari: nur (halo), uchuvchi chiziqlar, chetlardagi xiralik
        if (I > 0.02) DrawEffects(dc, w, h, center, radius, I, pc);

        // 2) Spidometr
        double frac = Math.Clamp(Fraction, 0, 1);

        dc.DrawGeometry(null, new Pen(track, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            Arc(center, radius, StartAngle, Sweep));
        if (frac > 0.002)
            dc.DrawGeometry(null, new Pen(accent, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Arc(center, radius, StartAngle, Sweep * frac));

        // Shkala: 9 ta belgi yoy bo'ylab teng masofada (0 5 10 50 100 250 500 750 1000), oraliqlarda mayda chiziqlar.
        // Raqamlar faqat pog'ona almashganda o'zgaradi, tezlik o'zgarganda emas.
        var labels = GaugeScale.Labels(Tier);
        var tickPen = new Pen(textSecondary, 1.2);
        var minorPen = new Pen(textSecondary, 0.8);
        dc.PushOpacity(Math.Clamp(LabelOpacity, 0, 1));
        for (int i = 0; i < labels.Length; i++)
        {
            double ang = StartAngle + Sweep * i / (labels.Length - 1);
            double r1 = radius - thickness / 2 - 6;
            dc.DrawLine(tickPen, At(center, r1, ang), At(center, r1 - 10, ang));

            var label = Text(GaugeScale.LabelText(labels[i], Tier), 12, textPrimary, bold: true);
            Point p = At(center, r1 - 24, ang);
            dc.DrawText(label, new Point(p.X - label.Width / 2, p.Y - label.Height / 2));

            if (i < labels.Length - 1)
                for (int m = 1; m <= 3; m++)
                {
                    double ma = ang + Sweep / (labels.Length - 1) * m / 4.0;
                    dc.DrawLine(minorPen, At(center, r1, ma), At(center, r1 - 5, ma));
                }
        }
        dc.Pop();

        // Mil: ishlayotganda tezlik bilan mutanosib ravishda titraydi
        double needleAngle = StartAngle + Sweep * frac + (_running ? Math.Sin(_phase * 38) * 1.1 * I : 0);
        var needlePen = new Pen(textPrimary, 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(needlePen, At(center, radius * 0.12, needleAngle), At(center, radius * 0.66, needleAngle));
        dc.DrawEllipse(textPrimary, null, center, 7, 7);

        // 3) Markaz: joriy tezlik. Test tugagach ko'rsatilmaydi.
        if (ShowNumber)
        {
            bool gbit = GaugeScale.UseGbit(Tier);
            double shown = gbit ? Value / 1000.0 : Value;
            string num = shown.ToString(shown < 1000 ? "0.00" : "0.0", CultureInfo.InvariantCulture);
            var value = Text(num, Math.Max(24, size * 0.14), textPrimary, true);
            dc.DrawText(value, new Point(center.X - value.Width / 2, center.Y + radius * 0.26));
            var unit = Text(UnitPrefix + (gbit ? "Gbit/s" : "Mbit/s"), 13, textSecondary);
            dc.DrawText(unit, new Point(center.X - unit.Width / 2, center.Y + radius * 0.26 + value.Height));
        }
    }

    private void DrawEffects(DrawingContext dc, double w, double h, Point c, double radius, double I, Color pc)
    {
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));

        // Nur: tezlik oshgani sari kuchayadi va kengayadi
        var halo = new RadialGradientBrush(Color.FromArgb((byte)(25 + 120 * I), pc.R, pc.G, pc.B), Color.FromArgb(0, pc.R, pc.G, pc.B));
        double hr = radius * (1.25 + 0.7 * I);
        dc.DrawEllipse(halo, null, c, hr, hr);

        // Markazdan chetga uchuvchi chiziqlar va chetlardagi keng xira izlar
        double rMax = Math.Sqrt(w * w + h * h) / 2 + 10;
        double r0 = radius * 1.12;
        var brush = new SolidColorBrush(pc);
        double len0 = 8 + 90 * I;
        for (int i = 0; i < Streaks; i++)
        {
            double p = _pos[i];
            double rr = r0 + (rMax - r0) * p;
            double len = len0 * (0.35 + p);
            double alpha = I * Math.Sin(Math.PI * p) * 0.85;
            if (alpha < 0.02) continue;

            Point a = At(c, rr, _ang[i]), b = At(c, rr + len, _ang[i]);
            dc.PushOpacity(alpha);
            dc.DrawLine(new Pen(brush, 0.8 + 2.4 * I) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
            dc.Pop();

            if (i % 3 == 0) // "motion blur": chetga yaqin keng, juda xira iz
            {
                dc.PushOpacity(alpha * 0.22);
                dc.DrawLine(new Pen(brush, 8 + 14 * I) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                    At(c, rr + len * 0.4, _ang[i]), At(c, rr + len * 1.6, _ang[i]));
                dc.Pop();
            }
        }
        dc.Pop();
    }

}
