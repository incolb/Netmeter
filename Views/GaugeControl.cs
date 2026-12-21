using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// 5 xil interaktiv katalog uslubiga ega GPU Tezlik Testi Spidometri:
/// 1) CyberNeon — neon gradient yoy, uchuvchi energiya zarralari va yorug'lik halqasi
/// 2) SportCockpit — superkar taxometri (qizil redline zona, metallik fon, aniq mil)
/// 3) LiquidGlass — shisha shar ichida tezlikka qarab ko'tariluvchi jonli suyuqlik to'lqini
/// 4) MinimalRing — Apple Watch uslubidagi toza qalin konsentrik halqa va mikro-grafik
/// 5) DigitalMatrix — 36 segmentli raqamli LED ekvalayzer yoyi va peak ushlagich.
/// Spidometrni bosib ham uslubni darhol almashtirish mumkin!
/// </summary>
public sealed class GaugeControl : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(GaugeControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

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

    public double Tier { get; private set; } = 1000;
    public string UnitPrefix { get; set; } = "";
    public bool ShowNumber { get; private set; } = true;

    private SpeedGaugeStyle _gaugeStyle = SpeedGaugeStyle.CyberNeon;
    public SpeedGaugeStyle GaugeStyle
    {
        get => _gaugeStyle;
        set { if (_gaugeStyle != value) { _gaugeStyle = value; InvalidateVisual(); EnsureLoop(); } }
    }

    public event Action<SpeedGaugeStyle>? StyleCycled;

    private const double StartAngle = 140, Sweep = 260;
    private const int Streaks = 40;

    private readonly double[] _ang = new double[Streaks];
    private readonly double[] _pos = new double[Streaks];
    private readonly double[] _spd = new double[Streaks];
    private readonly Queue<double> _trail = new();
    private double _peakFraction;
    private bool _hooked;
    private bool _running;
    private TimeSpan _lastFrame;
    private double _phase;

    public GaugeControl()
    {
        Cursor = Cursors.Hand;
        ToolTip = "Uslubni almashtirish uchun bosing (Cyber Neon / Sport / Liquid / Minimal / Matrix)";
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

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var all = Enum.GetValues<SpeedGaugeStyle>();
        int next = ((int)_gaugeStyle + 1) % all.Length;
        GaugeStyle = all[next];
        StyleCycled?.Invoke(GaugeStyle);
        base.OnMouseLeftButtonUp(e);
    }

    public void BeginPhase(string prefix)
    {
        UnitPrefix = prefix;
        ShowNumber = true;
        _peakFraction = 0;
        _trail.Clear();
        SetTier(1000, false);
        _running = true;
        EnsureLoop();
    }

    public void SetTarget(double mbps)
    {
        _running = true;
        ShowNumber = true;
        double tier = Math.Max(Tier, GaugeScale.Tier(mbps));
        if (tier != Tier) SetTier(tier, true);

        double frac = GaugeScale.Fraction(mbps, Tier);
        if (frac > _peakFraction) _peakFraction = frac;
        _trail.Enqueue(frac);
        while (_trail.Count > 28) _trail.Dequeue();

        Animate(ValueProperty, mbps, 300, EasingMode.EaseOut);
        Animate(FractionProperty, frac, 360, EasingMode.EaseOut);
        Animate(IntensityProperty, SpeedMath.Intensity(mbps), 480, EasingMode.EaseOut);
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

    public void Finish()
    {
        _running = false;
        ShowNumber = false;
        Animate(FractionProperty, 0, 1700, EasingMode.EaseInOut);
        Animate(ValueProperty, 0, 1700, EasingMode.EaseInOut);
        Animate(IntensityProperty, 0, 2200, EasingMode.EaseInOut);
        InvalidateVisual();
        EnsureLoop();
    }

    public void Reset()
    {
        _running = false;
        ShowNumber = true;
        UnitPrefix = "";
        _peakFraction = 0;
        _trail.Clear();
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

    private void EnsureLoop()
    {
        if (_hooked || !IsLoaded || !Motion.Enabled) return;
        if (Intensity < 0.01 && Value < 0.05 && !_running && _gaugeStyle != SpeedGaugeStyle.LiquidGlass) return;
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
        if (dt <= 0) return;

        _phase += dt;
        double speedK = 0.14 + 1.5 * Intensity;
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
        if (Intensity < 0.01 && Value < 0.05 && !_running && _gaugeStyle != SpeedGaugeStyle.LiquidGlass) Unhook();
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

    private FormattedText MakeText(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 60) return;

        bool dark = Application.Current is App a && a.Settings.Theme == AppTheme.Dark;
        double I = Math.Clamp(Intensity, 0, 1);
        double frac = Math.Clamp(Fraction, 0, 1);
        Color pc = (Color)ColorConverter.ConvertFromString(SpeedMath.ColorHex(I));

        double size = Math.Min(w, h) * 0.94;
        double thickness = Math.Max(10, size * 0.068);
        double radius = size / 2 - thickness - 12;
        var center = new Point(w / 2, h * 0.49);
        if (radius < 24) return;

        Brush track = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush textPrimary = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush textSecondary = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        switch (_gaugeStyle)
        {
            case SpeedGaugeStyle.SportCockpit:
                RenderSportCockpit(dc, center, radius, thickness, frac, I, dark, textPrimary, textSecondary);
                break;
            case SpeedGaugeStyle.LiquidGlass:
                RenderLiquidGlass(dc, center, radius, frac, I, pc, dark, textPrimary, textSecondary);
                break;
            case SpeedGaugeStyle.MinimalRing:
                RenderMinimalRing(dc, center, radius, thickness, frac, pc, track, textPrimary, textSecondary);
                break;
            case SpeedGaugeStyle.DigitalMatrix:
                RenderDigitalMatrix(dc, center, radius, thickness, frac, I, pc, dark, textPrimary, textSecondary);
                break;
            default:
                RenderCyberNeon(dc, w, h, center, radius, thickness, frac, I, pc, dark, track, textPrimary, textSecondary);
                break;
        }
    }

    // ---- 1. CYBER NEON ----
    private void RenderCyberNeon(DrawingContext dc, double w, double h, Point c, double radius, double thickness, double frac, double I, Color pc, bool dark, Brush track, Brush textPrimary, Brush textSecondary)
    {
        if (I > 0.02) DrawEnergyStreaks(dc, w, h, c, radius, I, pc);

        // Yumshoq tashqi halo halqa
        var halo = new RadialGradientBrush(Color.FromArgb((byte)(28 + 75 * I), pc.R, pc.G, pc.B), Color.FromArgb(0, pc.R, pc.G, pc.B));
        dc.DrawEllipse(halo, null, c, radius * 1.18, radius * 1.18);

        // Asosiy yo'lak va neon gradient yoy
        dc.DrawGeometry(null, new Pen(track, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, radius, StartAngle, Sweep));
        if (frac > 0.002)
        {
            var grad = new LinearGradientBrush(Color.FromRgb(0x38, 0xBD, 0xF8), pc, 0);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(65, pc.R, pc.G, pc.B)), thickness + 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, radius, StartAngle, Sweep * frac));
            dc.DrawGeometry(null, new Pen(grad, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(c, radius, StartAngle, Sweep * frac));
        }

        DrawScaleTicks(dc, c, radius - thickness / 2 - 5, textPrimary, textSecondary, false);

        // Mil + nurli uch
        double ang = StartAngle + Sweep * frac + (_running ? Math.Sin(_phase * 36) * 0.9 * I : 0);
        Point tip = At(c, radius * 0.68, ang);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(95, pc.R, pc.G, pc.B)), 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(c, 8, ang), tip);
        dc.DrawLine(new Pen(textPrimary, 2.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(c, 8, ang), tip);
        dc.DrawEllipse(new SolidColorBrush(pc), new Pen(textPrimary, 2), c, 7, 7);

        DrawCenterReadout(dc, c, radius, textPrimary, textSecondary, yOffset: radius * 0.44);
    }

    // ---- 2. SPORT COCKPIT (Superkar Taxometr) ----
    private void RenderSportCockpit(DrawingContext dc, Point c, double radius, double thickness, double frac, double I, bool dark, Brush textPrimary, Brush textSecondary)
    {
        // Qorong'i karbon/metallik siferblat
        var dialBg = new RadialGradientBrush(Color.FromRgb(0x1E, 0x24, 0x33), Color.FromRgb(0x0B, 0x0F, 0x19));
        var rimGrad = new LinearGradientBrush(Color.FromRgb(0x94, 0xA3, 0xB8), Color.FromRgb(0x33, 0x41, 0x55), 45);
        dc.DrawEllipse(dialBg, new Pen(rimGrad, 3.2), c, radius + thickness * 0.72, radius + thickness * 0.72);

        // Redline zona (oxirgi 22%)
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), thickness * 0.55), Arc(c, radius, StartAngle, Sweep * 0.78));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(190, 239, 68, 68)), thickness * 0.65), Arc(c, radius, StartAngle + Sweep * 0.78, Sweep * 0.22));

        if (frac > 0.002)
        {
            Color col = frac > 0.78 ? Color.FromRgb(0xEF, 0x44, 0x44) : Color.FromRgb(0xF5, 0x9E, 0x0B);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(col), thickness * 0.75) { EndLineCap = PenLineCap.Round }, Arc(c, radius, StartAngle, Sweep * frac));
        }

        DrawScaleTicks(dc, c, radius - thickness / 2 - 4, Brushes.White, new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), redline: true);

        // Qizil sport mil
        double ang = StartAngle + Sweep * frac + (_running ? Math.Sin(_phase * 42) * 1.1 * I : 0);
        var needlePen = new Pen(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawLine(needlePen, At(c, -radius * 0.14, ang), At(c, radius * 0.74, ang));
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)), new Pen(Brushes.Silver, 2), c, 10, 10);

        DrawCenterReadout(dc, c, radius, Brushes.White, new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), yOffset: radius * 0.42);
    }

    // ---- 3. LIQUID GLASS (Jonli Suyuqlik Shisha Sharchasi) ----
    private void RenderLiquidGlass(DrawingContext dc, Point c, double radius, double frac, double I, Color pc, bool dark, Brush textPrimary, Brush textSecondary)
    {
        double r = radius * 0.96;
        var orbClip = new EllipseGeometry(c, r, r);

        // Shisha fon
        var glassBg = new RadialGradientBrush(
            dark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(140, 255, 255, 255),
            dark ? Color.FromArgb(20, 56, 189, 248) : Color.FromArgb(40, 56, 189, 248));
        dc.DrawEllipse(glassBg, null, c, r, r);

        // Ichki jonli to'lqin (balandligi frac ga mos ko'tariladi)
        dc.PushClip(orbClip);
        double fillLevel = c.Y + r - (0.14 + frac * 0.78) * (2 * r);
        double amp = 5 + 9 * I;
        for (int layer = 0; layer < 2; layer++)
        {
            var wave = new StreamGeometry();
            using (var ctx = wave.Open())
            {
                double x0 = c.X - r - 4;
                ctx.BeginFigure(new Point(x0, c.Y + r + 4), true, true);
                for (int i = 0; i <= 40; i++)
                {
                    double x = x0 + (2 * r + 8) * i / 40.0;
                    double y = fillLevel + Math.Sin(i * 0.34 + _phase * (layer == 0 ? 3.2 : -2.3) + layer * 1.4) * (layer == 0 ? amp : amp * 0.65);
                    ctx.LineTo(new Point(x, y), true, false);
                }
                ctx.LineTo(new Point(c.X + r + 4, c.Y + r + 4), true, false);
            }
            wave.Freeze();
            var wBrush = new LinearGradientBrush(
                Color.FromArgb(layer == 0 ? (byte)165 : (byte)105, pc.R, pc.G, pc.B),
                Color.FromArgb(layer == 0 ? (byte)215 : (byte)140, 14, 165, 233), 90);
            dc.DrawGeometry(wBrush, null, wave);
        }
        // Shisha yuqori jilosi
        dc.DrawEllipse(new LinearGradientBrush(Color.FromArgb(dark ? (byte)70 : (byte)145, 255, 255, 255), Colors.Transparent, 90),
            null, new Point(c.X, c.Y - r * 0.42), r * 0.66, r * 0.36);
        dc.Pop();

        // Tashqi shisha hoshiya va nozik progress yoyi
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 2.0), c, r, r);
        if (frac > 0.002)
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(pc), 4.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Arc(c, r + 6, -90, 359.5 * frac));

        DrawCenterReadout(dc, c, radius, textPrimary, textSecondary, yOffset: -22);
    }

    // ---- 4. MINIMAL RING (Toza Konsentrik + Mikro-Grafik) ----
    private void RenderMinimalRing(DrawingContext dc, Point c, double radius, double thickness, double frac, Color pc, Brush track, Brush textPrimary, Brush textSecondary)
    {
        double r = radius * 0.94;
        dc.DrawEllipse(null, new Pen(track, thickness * 1.1), c, r, r);
        if (frac > 0.002)
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(pc), thickness * 1.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Arc(c, r, -90, Math.Min(359.5, 360 * frac)));

        // Ichki peak halqasi
        if (_peakFraction > 0.01)
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(110, pc.R, pc.G, pc.B)), 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                Arc(c, r - thickness - 6, -90, Math.Min(359.5, 360 * _peakFraction)));

        // Ichki jonli mikro-sparkline
        if (_trail.Count >= 2)
        {
            var pts = _trail.ToArray();
            double sw = r * 1.05, sh = 26;
            double sx0 = c.X - sw / 2, sy0 = c.Y + r * 0.34;
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                for (int i = 0; i < pts.Length; i++)
                {
                    double x = sx0 + sw * i / (pts.Length - 1);
                    double y = sy0 - pts[i] * sh;
                    if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                    else ctx.LineTo(new Point(x, y), true, false);
                }
            }
            sg.Freeze();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(pc), 2.0), sg);
        }

        DrawCenterReadout(dc, c, radius, textPrimary, textSecondary, yOffset: -28);
    }

    // ---- 5. DIGITAL MATRIX (36 Segmentli LED Ekvalayzer) ----
    private void RenderDigitalMatrix(DrawingContext dc, Point c, double radius, double thickness, double frac, double I, Color pc, bool dark, Brush textPrimary, Brush textSecondary)
    {
        const int segs = 36;
        int lit = (int)Math.Round(frac * segs);
        int peakSeg = (int)Math.Round(_peakFraction * segs);

        for (int i = 0; i < segs; i++)
        {
            double ang = StartAngle + Sweep * i / (segs - 1);
            double t = i / (double)(segs - 1);
            Color segCol = t < 0.5 ? Color.FromRgb(0x10, 0xB9, 0x81) : t < 0.8 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0xF4, 0x3F, 0x5E);
            bool active = i < lit;
            bool isPeak = i == peakSeg && peakSeg > 0;
            Brush b = active || isPeak
                ? new SolidColorBrush(isPeak && !active ? Color.FromRgb(0xFB, 0xBF, 0x24) : segCol)
                : new SolidColorBrush(dark ? Color.FromArgb(42, 148, 163, 184) : Color.FromArgb(52, 100, 116, 139));
            double rIn = radius - thickness * 0.8;
            double rOut = active ? radius + thickness * 0.55 : radius + thickness * 0.25;
            dc.DrawLine(new Pen(b, active ? 5.2 : 3.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                At(c, rIn, ang), At(c, rOut, ang));
        }

        // Markazda raqamli HUD panel
        var hudRect = new Rect(c.X - radius * 0.62, c.Y - 34, radius * 1.24, 72);
        dc.DrawRoundedRectangle(new SolidColorBrush(dark ? Color.FromArgb(145, 15, 23, 42) : Color.FromArgb(20, 15, 23, 42)),
            new Pen(new SolidColorBrush(Color.FromArgb(110, pc.R, pc.G, pc.B)), 1.2), hudRect, 12, 12);

        DrawCenterReadout(dc, c, radius, textPrimary, textSecondary, yOffset: -26);
    }

    private void DrawScaleTicks(DrawingContext dc, Point c, double rOuter, Brush prim, Brush sec, bool redline)
    {
        var labels = GaugeScale.Labels(Tier);
        var tickPen = new Pen(sec, 1.2);
        var minorPen = new Pen(sec, 0.7);
        dc.PushOpacity(Math.Clamp(LabelOpacity, 0, 1));
        for (int i = 0; i < labels.Length; i++)
        {
            double ang = StartAngle + Sweep * i / (labels.Length - 1);
            bool isRed = redline && i >= labels.Length - 2;
            dc.DrawLine(isRed ? new Pen(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)), 1.6) : tickPen,
                At(c, rOuter, ang), At(c, rOuter - 9, ang));

            var label = MakeText(GaugeScale.LabelText(labels[i], Tier), 10.5, isRed ? new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)) : prim, bold: true);
            Point p = At(c, rOuter - 22, ang);
            dc.DrawText(label, new Point(p.X - label.Width / 2, p.Y - label.Height / 2));

            if (i < labels.Length - 1)
                for (int m = 1; m <= 3; m++)
                {
                    double ma = ang + Sweep / (labels.Length - 1) * m / 4.0;
                    dc.DrawLine(minorPen, At(c, rOuter, ma), At(c, rOuter - 4.5, ma));
                }
        }
        dc.Pop();
    }

    private void DrawCenterReadout(DrawingContext dc, Point c, double radius, Brush prim, Brush sec, double yOffset)
    {
        if (!ShowNumber) return;
        bool gbit = GaugeScale.UseGbit(Tier);
        double shown = gbit ? Value / 1000.0 : Value;
        string num = shown.ToString(shown < 1000 ? "0.00" : "0.0", CultureInfo.InvariantCulture);
        double fontSize = Math.Clamp(radius * 0.28, 22, 34);
        var value = MakeText(num, fontSize, prim, true);
        dc.DrawText(value, new Point(c.X - value.Width / 2, c.Y + yOffset));
        var unit = MakeText(UnitPrefix + (gbit ? "Gbit/s" : "Mbit/s"), 12.5, sec);
        dc.DrawText(unit, new Point(c.X - unit.Width / 2, c.Y + yOffset + value.Height - 2));
    }

    private void DrawEnergyStreaks(DrawingContext dc, double w, double h, Point c, double radius, double I, Color pc)
    {
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        double rMax = Math.Sqrt(w * w + h * h) / 2 + 10;
        double r0 = radius * 1.1;
        var brush = new SolidColorBrush(pc);
        double len0 = 8 + 75 * I;
        for (int i = 0; i < Streaks; i++)
        {
            double p = _pos[i];
            double rr = r0 + (rMax - r0) * p;
            double len = len0 * (0.35 + p);
            double alpha = I * Math.Sin(Math.PI * p) * 0.78;
            if (alpha < 0.02) continue;

            Point a = At(c, rr, _ang[i]), b = At(c, rr + len, _ang[i]);
            dc.PushOpacity(alpha);
            dc.DrawLine(new Pen(brush, 0.8 + 2.2 * I) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, a, b);
            dc.Pop();
        }
        dc.Pop();
    }
}
