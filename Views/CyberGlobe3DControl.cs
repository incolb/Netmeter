using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.0 — Interaktiv 3D Wireframe Kiber-Globus (Drag-to-Rotate + Wheel Zoom + 3D Geodesic Arcs).
/// Hech qanday tashqi 3D kutubxonasiz sof WPF GPU DrawingContext bilan chiziladi.
/// </summary>
public sealed class CyberGlobe3DControl : FrameworkElement
{
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private List<GeoCountryPoint> _points = new();
    private double _yaw = -1.15;    // ~66°E (Markaziy Osiyo oldinga qarab turadi)
    private double _pitch = 0.42;   // ~24°N
    private double _zoom = 1.0;
    private double _phase;
    private bool _dragging;
    private Point _lastMouse;
    private readonly List<(Point Pos, GeoCountryPoint Pt)> _hitTargets = new();
    private string? _hoverCode;

    public event Action<GeoCountryPoint>? CountryClicked;

    public CyberGlobe3DControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            _phase = (_phase + 0.024) % 1.0;
            if (!_dragging) _yaw += 0.004; // ohista avto-aylanish
            InvalidateVisual();
        };
        Loaded += (_, _) => { if (IsVisible) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _anim.Start();
            else _anim.Stop();
        };
    }

    public void SetPoints(List<GeoCountryPoint> points)
    {
        _points = points ?? new();
        InvalidateVisual();
    }

    public void ResetView()
    {
        _yaw = -1.15;
        _pitch = 0.42;
        _zoom = 1.0;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        foreach (var (pos, pt) in _hitTargets)
        {
            if ((p - pos).Length <= 14)
            {
                CountryClicked?.Invoke(pt);
                e.Handled = true;
                return;
            }
        }
        _dragging = true;
        _lastMouse = p;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_dragging)
        {
            double dx = p.X - _lastMouse.X;
            double dy = p.Y - _lastMouse.Y;
            _yaw += dx * 0.008;
            _pitch = Math.Clamp(_pitch + dy * 0.008, -1.25, 1.25);
            _lastMouse = p;
            InvalidateVisual();
            return;
        }

        string? hit = null;
        foreach (var (pos, pt) in _hitTargets)
            if ((p - pos).Length <= 14) { hit = pt.Code; break; }
        if (hit != _hoverCode)
        {
            _hoverCode = hit;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.12 : -0.12), 0.72, 1.85);
        InvalidateVisual();
        e.Handled = true;
    }

    private (double X, double Y, double Z) Project(double latDeg, double lonDeg, double r, double cx, double cy)
    {
        double lat = latDeg * Math.PI / 180.0;
        double lon = lonDeg * Math.PI / 180.0 + _yaw;
        double x0 = Math.Cos(lat) * Math.Sin(lon);
        double y0 = Math.Sin(lat);
        double z0 = Math.Cos(lat) * Math.Cos(lon);

        double cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);
        double y1 = y0 * cp - z0 * sp;
        double z1 = y0 * sp + z0 * cp;

        return (cx + x0 * r, cy - y1 * r, z1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;

        // Kosmik qora-ko'k NOC fon
        var bg = new RadialGradientBrush(Color.FromRgb(0x0E, 0x1A, 0x2F), Color.FromRgb(0x05, 0x09, 0x12));
        dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

        double cx = w / 2.0, cy = h / 2.0;
        double r = Math.Min(w, h) * 0.41 * _zoom;

        // Atmosfera halosi
        var halo = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.55,
            RadiusY = 0.55
        };
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 0.72));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0x45, 0x38, 0xBD, 0xF8), 0.90));
        halo.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 1.0));
        dc.DrawEllipse(halo, null, new Point(cx, cy), r * 1.18, r * 1.18);

        // Sfera asosiy qatlam
        var sphereFill = new RadialGradientBrush(Color.FromArgb(0xCC, 0x0F, 0x23, 0x42), Color.FromArgb(0xF5, 0x06, 0x0C, 0x18))
        {
            GradientOrigin = new Point(0.35, 0.3),
            Center = new Point(0.45, 0.42),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        dc.DrawEllipse(sphereFill, new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8)), 1.2), new Point(cx, cy), r, r);

        // Wireframe kenglik va uzunlik chiziqlari
        var wirePenFront = new Pen(new SolidColorBrush(Color.FromArgb(0x36, 0x38, 0xBD, 0xF8)), 0.8);
        var wirePenBack = new Pen(new SolidColorBrush(Color.FromArgb(0x11, 0x64, 0x74, 0x8B)), 0.6);

        for (int lat = -60; lat <= 60; lat += 30)
        {
            var prev = Project(lat, -180, r, cx, cy);
            for (int lon = -170; lon <= 180; lon += 10)
            {
                var cur = Project(lat, lon, r, cx, cy);
                dc.DrawLine((prev.Z + cur.Z) > 0 ? wirePenFront : wirePenBack, new Point(prev.X, prev.Y), new Point(cur.X, cur.Y));
                prev = cur;
            }
        }
        for (int lon = -180; lon < 180; lon += 30)
        {
            var prev = Project(-85, lon, r, cx, cy);
            for (int lat = -75; lat <= 85; lat += 10)
            {
                var cur = Project(lat, lon, r, cx, cy);
                dc.DrawLine((prev.Z + cur.Z) > 0 ? wirePenFront : wirePenBack, new Point(prev.X, prev.Y), new Point(cur.X, cur.Y));
                prev = cur;
            }
        }

        // Boshlang'ich tugun (Toshkent / UZ)
        var homePt = _points.FirstOrDefault(p => string.Equals(p.Code, "UZ", StringComparison.OrdinalIgnoreCase));
        double hLat = homePt?.Lat ?? 41.3;
        double hLon = homePt?.Lon ?? 69.2;
        var homeProj = Project(hLat, hLon, r, cx, cy);

        // 3D Geodezik yoylar
        _hitTargets.Clear();
        var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var pt in _points)
        {
            var pr = Project(pt.Lat, pt.Lon, r, cx, cy);
            bool active = pt.ConnectionCount > 0;
            bool front = pr.Z >= -0.05;

            if (active && !string.Equals(pt.Code, "UZ", StringComparison.OrdinalIgnoreCase))
            {
                Color arcColor = pt.Blocked ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0x38, 0xBD, 0xF8);
                var arcPen = new Pen(new SolidColorBrush(Color.FromArgb(front ? (byte)0xB0 : (byte)0x30, arcColor.R, arcColor.G, arcColor.B)), pt.Blocked ? 1.5 : 1.2);
                var geom = new StreamGeometry();
                Point pulsePos = default;
                using (var sgc = geom.Open())
                {
                    const int segs = 22;
                    for (int i = 0; i <= segs; i++)
                    {
                        double t = i / (double)segs;
                        double lat = hLat + (pt.Lat - hLat) * t;
                        double lon = hLon + (pt.Lon - hLon) * t;
                        double lift = 1.0 + Math.Sin(t * Math.PI) * 0.24;
                        var sp = Project(lat, lon, r * lift, cx, cy);
                        if (i == 0) sgc.BeginFigure(new Point(sp.X, sp.Y), false, false);
                        else sgc.LineTo(new Point(sp.X, sp.Y), true, true);
                    }
                }
                dc.DrawGeometry(null, arcPen, geom);

                if (front)
                {
                    double ptT = (_phase + (pt.Code.GetHashCode() & 0xFF) / 255.0) % 1.0;
                    double pLat = hLat + (pt.Lat - hLat) * ptT;
                    double pLon = hLon + (pt.Lon - hLon) * ptT;
                    var pp = Project(pLat, pLon, r * (1.0 + Math.Sin(ptT * Math.PI) * 0.24), cx, cy);
                    pulsePos = new Point(pp.X, pp.Y);
                    dc.DrawEllipse(new SolidColorBrush(arcColor), null, pulsePos, 3.2, 3.2);
                }
            }

            if (!front) continue;
            _hitTargets.Add((new Point(pr.X, pr.Y), pt));

            bool isHover = string.Equals(_hoverCode, pt.Code, StringComparison.OrdinalIgnoreCase);
            Color dotColor = pt.Blocked ? Color.FromRgb(0xEF, 0x44, 0x44)
                : active ? Color.FromRgb(0x34, 0xD3, 0x99)
                : Color.FromRgb(0x64, 0x74, 0x8B);
            double rad = isHover ? 6.5 : active ? 4.8 : 3.2;

            if (active || pt.Blocked || isHover)
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0x45, dotColor.R, dotColor.G, dotColor.B)), null, new Point(pr.X, pr.Y), rad * 2.1, rad * 2.1);
            dc.DrawEllipse(new SolidColorBrush(dotColor), new Pen(Brushes.White, isHover ? 1.2 : 0.6), new Point(pr.X, pr.Y), rad, rad);

            if (active || pt.Blocked || isHover)
            {
                string label = active ? $"{pt.Code} · {pt.ConnectionCount}" : pt.Code;
                var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, isHover ? 11 : 9.5, Brushes.White, dpi);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xBB, 0x0B, 0x12, 0x20)),
                    new Pen(new SolidColorBrush(Color.FromArgb(0x80, dotColor.R, dotColor.G, dotColor.B)), 0.8),
                    new Rect(pr.X + 8, pr.Y - ft.Height / 2 - 2, ft.Width + 8, ft.Height + 4), 5, 5);
                dc.DrawText(ft, new Point(pr.X + 12, pr.Y - ft.Height / 2));
            }
        }

        if (homeProj.Z > 0)
            dc.DrawEllipse(Brushes.Cyan, new Pen(Brushes.White, 1.4), new Point(homeProj.X, homeProj.Y), 5.5, 5.5);

        // Pastki o'ng burchak ko'rsatma
        var hint = new FormattedText("Drag: Rotate  ·  Scroll: Zoom  ·  Click: Inspect", CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, new SolidColorBrush(Color.FromArgb(0xA0, 0x94, 0xA3, 0xB8)), dpi);
        dc.DrawText(hint, new Point(w - hint.Width - 12, h - hint.Height - 8));
    }
}
