using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// Interaktiv animatsiyali DNS Qalqon radari:
/// faol holatda pulsatsiyali radar to'lqini, himoya foizi halqasi va bosilganda yoqib/o'chirish.
/// </summary>
public sealed class ShieldRadarControl : FrameworkElement
{
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _phase;
    private bool _hovered;

    public bool IsActive { get; set; } = true;
    public double BlockRatio { get; set; } // 0..1

    public event Action? Clicked;

    public ShieldRadarControl()
    {
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            _phase = (_phase + 0.035) % (Math.PI * 2);
            InvalidateVisual();
        };
        Loaded += (_, _) => UpdateAnimState();
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => UpdateAnimState();
    }

    public void UpdateState(bool active, double blockRatio)
    {
        IsActive = active;
        BlockRatio = Math.Clamp(blockRatio, 0, 1);
        UpdateAnimState();
        InvalidateVisual();
    }

    private void UpdateAnimState()
    {
        if (IsLoaded && IsVisible && IsActive && Motion.Enabled)
        {
            if (!_anim.IsEnabled) _anim.Start();
        }
        else
        {
            _anim.Stop();
        }
    }

    protected override void OnMouseEnter(MouseEventArgs e) { _hovered = true; InvalidateVisual(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hovered = false; InvalidateVisual(); base.OnMouseLeave(e); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { Clicked?.Invoke(); base.OnMouseLeftButtonUp(e); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;
        double size = Math.Min(w, h);
        var center = new Point(w / 2, h / 2);
        double rOuter = size * 0.46;
        double rMid = size * 0.35;

        Color primary = IsActive ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x64, 0x74, 0x8B);
        Color accent = IsActive ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x94, 0xA3, 0xB8);

        // Yumshoq radial nur
        var aura = new RadialGradientBrush(
            Color.FromArgb((byte)(IsActive ? (_hovered ? 70 : 48) : 24), primary.R, primary.G, primary.B),
            Color.FromArgb(0, primary.R, primary.G, primary.B));
        dc.DrawEllipse(aura, null, center, rOuter * 1.08, rOuter * 1.08);

        // Pulsatsiyali tashqi to'lqin (faqat faol holatda)
        if (IsActive && Motion.Enabled)
        {
            double t = (_phase / (Math.PI * 2));
            double rPulse = rMid + (rOuter * 1.04 - rMid) * t;
            byte alpha = (byte)Math.Clamp((1 - t) * 120, 0, 120);
            var pulsePen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, primary.R, primary.G, primary.B)), 1.6);
            dc.DrawEllipse(null, pulsePen, center, rPulse, rPulse);
        }

        // Fon halqasi
        var trackPen = new Pen(new SolidColorBrush(Color.FromArgb(45, primary.R, primary.G, primary.B)), 3.2);
        dc.DrawEllipse(null, trackPen, center, rOuter * 0.92, rOuter * 0.92);

        // Bloklash ulushi / aylanuvchi radar yoyi
        double arcR = rOuter * 0.92;
        if (IsActive)
        {
            double sweepDeg = Math.Max(45, Math.Min(330, BlockRatio * 360));
            double startDeg = -90 + (Motion.Enabled ? _phase * 180 / Math.PI : 0);
            DrawArc(dc, center, arcR, startDeg, sweepDeg,
                new LinearGradientBrush(primary, accent, 45), 3.6);
        }

        // Ichki qalqon medalyoni
        var innerFill = new LinearGradientBrush(
            Color.FromArgb((byte)(IsActive ? 52 : 26), primary.R, primary.G, primary.B),
            Color.FromArgb((byte)(IsActive ? 22 : 12), accent.R, accent.G, accent.B), 90);
        var innerBorder = new Pen(new SolidColorBrush(Color.FromArgb((byte)(_hovered ? 210 : 140), primary.R, primary.G, primary.B)), 1.5);
        dc.DrawEllipse(innerFill, innerBorder, center, rMid, rMid);

        // Markaziy vektor qalqon konturi
        double s = size * 0.21;
        var shieldGeo = new StreamGeometry();
        using (var g = shieldGeo.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - s), true, true);
            g.LineTo(new Point(center.X + s * 0.82, center.Y - s * 0.62), true, true);
            g.LineTo(new Point(center.X + s * 0.74, center.Y + s * 0.12), true, true);
            g.QuadraticBezierTo(new Point(center.X + s * 0.56, center.Y + s * 0.76), new Point(center.X, center.Y + s * 1.04), true, true);
            g.QuadraticBezierTo(new Point(center.X - s * 0.56, center.Y + s * 0.76), new Point(center.X - s * 0.74, center.Y + s * 0.12), true, true);
            g.LineTo(new Point(center.X - s * 0.82, center.Y - s * 0.62), true, true);
        }
        shieldGeo.Freeze();

        var shieldBrush = new LinearGradientBrush(
            Color.FromArgb((byte)(IsActive ? 230 : 120), primary.R, primary.G, primary.B),
            Color.FromArgb((byte)(IsActive ? 190 : 90), accent.R, accent.G, accent.B), 60);
        dc.DrawGeometry(shieldBrush, new Pen(Brushes.White, 1.0) { Brush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)) }, shieldGeo);

        // Qalqon ichidagi belgi (tasdiq yoki chiziq)
        var markPen = new Pen(Brushes.White, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (IsActive)
        {
            var ck = new StreamGeometry();
            using (var g = ck.Open())
            {
                g.BeginFigure(new Point(center.X - s * 0.34, center.Y + s * 0.02), false, false);
                g.LineTo(new Point(center.X - s * 0.08, center.Y + s * 0.28), true, true);
                g.LineTo(new Point(center.X + s * 0.38, center.Y - s * 0.24), true, true);
            }
            ck.Freeze();
            dc.DrawGeometry(null, markPen, ck);
        }
        else
        {
            dc.DrawLine(markPen, new Point(center.X - s * 0.28, center.Y - s * 0.22), new Point(center.X + s * 0.28, center.Y + s * 0.28));
            dc.DrawLine(markPen, new Point(center.X + s * 0.28, center.Y - s * 0.22), new Point(center.X - s * 0.28, center.Y + s * 0.28));
        }
    }

    private static void DrawArc(DrawingContext dc, Point c, double r, double startDeg, double sweepDeg, Brush brush, double thickness)
    {
        double a1 = startDeg * Math.PI / 180;
        double a2 = (startDeg + sweepDeg) * Math.PI / 180;
        var p1 = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var p2 = new Point(c.X + r * Math.Cos(a2), c.Y + r * Math.Sin(a2));

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(p1, false, false);
            g.ArcTo(p2, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, geo);
    }
}
