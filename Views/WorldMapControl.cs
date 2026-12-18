using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Kiber-Dunyo Xaritasi (GeoFirewall & Global Aloqa Yoylari):
/// Vektorli qit'alar + joylashuvingizdan dunyo bo'ylab harakatlanuvchi yorug'lik yoylari + bosib davlatni bloklash!
/// </summary>
public sealed class WorldMapControl : FrameworkElement
{
    private sealed record CountryHit(GeoCountryPoint Point, Point Pos);

    // Soddalashtirilgan zamonaviy vektor qit'a konturlari (Lon, Lat)
    private static readonly (double Lon, double Lat)[][] Continents =
    {
        // Shimoliy Amerika
        new[] { (-165.0,65.0), (-140.0,68.0), (-110.0,70.0), (-80.0,62.0), (-60.0,48.0), (-75.0,35.0), (-82.0,25.0), (-97.0,20.0), (-105.0,20.0), (-118.0,33.0), (-125.0,49.0), (-150.0,60.0) },
        // Janubiy Amerika
        new[] { (-78.0,10.0), (-62.0,10.0), (-50.0,0.0), (-35.0,-8.0), (-42.0,-23.0), (-58.0,-38.0), (-70.0,-54.0), (-75.0,-42.0), (-72.0,-18.0), (-81.0,-5.0) },
        // Yevropa
        new[] { (-10.0,36.0), (-5.0,44.0), (2.0,51.0), (10.0,55.0), (18.0,68.0), (32.0,69.0), (42.0,60.0), (38.0,46.0), (28.0,41.0), (18.0,40.0), (8.0,44.0), (0.0,39.0) },
        // Afrika
        new[] { (-17.0,15.0), (-6.0,35.0), (11.0,37.0), (33.0,31.0), (43.0,12.0), (51.0,11.0), (40.0,-10.0), (34.0,-26.0), (20.0,-35.0), (14.0,-20.0), (9.0,4.0), (-8.0,5.0) },
        // Osiyo
        new[] { (35.0,42.0), (42.0,60.0), (70.0,70.0), (130.0,70.0), (168.0,64.0), (142.0,45.0), (128.0,35.0), (120.0,22.0), (105.0,10.0), (98.0,18.0), (80.0,8.0), (68.0,24.0), (52.0,26.0), (40.0,36.0) },
        // Avstraliya
        new[] { (114.0,-22.0), (130.0,-12.0), (145.0,-15.0), (153.0,-28.0), (146.0,-38.0), (132.0,-33.0), (115.0,-34.0) }
    };

    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _phase;
    private List<GeoCountryPoint> _points = new();
    private List<CountryHit> _hits = new();
    private string? _hoverCode;
    private double _zoom = 1.0;
    private double _panX, _panY;
    private bool _dragging;
    private Point _dragStart;
    private double _panStartX, _panStartY;

    public event Action<GeoCountryPoint>? CountryClicked;
    public event Action<GeoCountryPoint>? CountryInspected;

    public WorldMapControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) => { _phase = (_phase + 0.015) % 1.0; InvalidateVisual(); };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start(); else _anim.Stop(); };
    }

    public void ResetZoom() { _zoom = 1.0; _panX = 0; _panY = 0; InvalidateVisual(); }

    public void SetPoints(List<GeoCountryPoint> pts)
    {
        _points = pts;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        double factor = e.Delta > 0 ? 1.2 : 0.84;
        double next = Math.Clamp(_zoom * factor, 1.0, 4.5);
        if (Math.Abs(next - _zoom) > 0.01)
        {
            _zoom = next;
            if (_zoom <= 1.01) { _panX = 0; _panY = 0; }
            InvalidateVisual();
        }
        e.Handled = true;
        base.OnMouseWheel(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ResetZoom(); return; }
        _dragging = true;
        _dragStart = e.GetPosition(this);
        _panStartX = _panX;
        _panStartY = _panY;
        CaptureMouse();
        base.OnMouseLeftButtonDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        if (_dragging && _zoom > 1.01)
        {
            var d = p - _dragStart;
            _panX = Math.Clamp(_panStartX + d.X, -ActualWidth * (_zoom - 1) * 0.6, ActualWidth * (_zoom - 1) * 0.6);
            _panY = Math.Clamp(_panStartY + d.Y, -ActualHeight * (_zoom - 1) * 0.6, ActualHeight * (_zoom - 1) * 0.6);
            InvalidateVisual();
            return;
        }
        string? found = null;
        foreach (var h in _hits)
            if ((p - h.Pos).Length <= 15) { found = h.Point.Code; break; }
        if (found != _hoverCode) { _hoverCode = found; InvalidateVisual(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _hoverCode = null; InvalidateVisual(); base.OnMouseLeave(e); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        bool moved = _dragging && (p - _dragStart).Length > 6;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!moved)
        {
            foreach (var h in _hits)
                if ((p - h.Pos).Length <= 15)
                {
                    CountryInspected?.Invoke(h.Point);
                    CountryClicked?.Invoke(h.Point);
                    return;
                }
        }
        base.OnMouseLeftButtonUp(e);
    }

    private Point Project(double lon, double lat, double w, double h)
    {
        double bx = (lon + 180.0) / 360.0 * (w - 24) + 12;
        double by = (82.0 - lat) / 145.0 * (h - 24) + 12;
        double x = (bx - w / 2) * _zoom + w / 2 + _panX;
        double y = (by - h / 2) * _zoom + h / 2 + _panY;
        return new Point(x, y);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 160 || h < 100) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Kiber to'r chiziqlari
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(20, 148, 163, 184)), 1);
        for (int i = 1; i < 6; i++) dc.DrawLine(gridPen, new Point(0, h * i / 6), new Point(w, h * i / 6));
        for (int i = 1; i < 10; i++) dc.DrawLine(gridPen, new Point(w * i / 10, 0), new Point(w * i / 10, h));

        // Vektorli qit'alar
        var landFill = new SolidColorBrush(Color.FromArgb(42, 56, 189, 248));
        var landStroke = new Pen(new SolidColorBrush(Color.FromArgb(75, 56, 189, 248)), 1.0);
        foreach (var poly in Continents)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(Project(poly[0].Lon, poly[0].Lat, w, h), true, true);
                for (int i = 1; i < poly.Length; i++)
                    g.LineTo(Project(poly[i].Lon, poly[i].Lat, w, h), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(landFill, landStroke, geo);
        }

        // Boshlang'ich nuqta (Toshkent / Lokal markaz)
        Point origin = Project(69.2, 41.3, w, h);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 16, 185, 129)), null, origin, 10, 10);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)), new Pen(Brushes.White, 1.4), origin, 4.5, 4.5);

        Brush prim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        _hits = new List<CountryHit>();

        for (int i = 0; i < _points.Count; i++)
        {
            var cp = _points[i];
            Point dst = Project(cp.Lon, cp.Lat, w, h);
            _hits.Add(new CountryHit(cp, dst));

            Color col = cp.Blocked ? Color.FromRgb(0xF4, 0x3F, 0x5E) : Color.FromRgb(0x38, 0xBD, 0xF8);
            bool hi = cp.Code == _hoverCode;

            // Egri yorug'lik yoyi (Quadratic Bezier)
            Point mid = new((origin.X + dst.X) / 2, Math.Min(origin.Y, dst.Y) - Math.Max(22, Math.Abs(dst.X - origin.X) * 0.18));
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                g.BeginFigure(origin, false, false);
                g.QuadraticBezierTo(mid, dst, true, false);
            }
            arc.Freeze();

            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(hi ? 210 : 105), col.R, col.G, col.B)), hi ? 2.2 : 1.3);
            if (cp.Blocked) pen.DashStyle = DashStyles.Dash;
            dc.DrawGeometry(null, pen, arc);

            // Harakatlanuvchi nur zarrachasi
            if (!cp.Blocked && Motion.Enabled)
            {
                double t = (_phase + i * 0.19) % 1.0;
                double u = 1 - t;
                var pt = new Point(u * u * origin.X + 2 * u * t * mid.X + t * t * dst.X,
                                   u * u * origin.Y + 2 * u * t * mid.Y + t * t * dst.Y);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, col.R, col.G, col.B)), null, pt, 5, 5);
                dc.DrawEllipse(Brushes.White, null, pt, 2, 2);
            }

            double r = hi ? 7.5 : 5.5;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(60, col.R, col.G, col.B)), null, dst, r + 4, r + 4);
            dc.DrawEllipse(new SolidColorBrush(col), new Pen(Brushes.White, 1), dst, r, r);

            string tag = cp.Blocked ? $"{cp.Code} ⛔" : $"{cp.Code} ({cp.ConnectionCount})";
            var ft = new FormattedText(tag, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                10, prim, dpi);
            dc.DrawText(ft, new Point(dst.X + 8, dst.Y - ft.Height / 2));
        }

        // #18 Zoom/Pan holat nishonchasi
        string zHint = _zoom > 1.02 ? $"Zoom {_zoom:0.0}x · 2x klik: tiklash" : "G'ildirak: Zoom · Sudrash: Pan";
        var zft = new FormattedText(zHint, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 9.5, new SolidColorBrush(Color.FromArgb(165, 148, 163, 184)), dpi);
        dc.DrawText(zft, new Point(w - zft.Width - 10, h - zft.Height - 6));
    }
}
