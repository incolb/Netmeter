using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.1 — Interaktiv 3D Kiber-Globus v2:
/// - Natural Earth 50m (world_countries_110m.json) 235+ haqiqiy davlat 3D qit'a konturlari
/// - Haqiqiy Great-Circle (Slerp) 3D geodezik yoylar (±180° uzunlikda ham to'g'ri egri!)
/// - Freeze() qilingan GPU cho'tka/qalamlar (0-allocation 22 FPS)
/// - Drag-to-Rotate, Wheel Zoom, Double-Click Reset, Dinamik Home GeoIP va Hover Glass Tooltip.
/// </summary>
public sealed class CyberGlobe3DControl : FrameworkElement
{
    private readonly record struct Vec3(double X, double Y, double Z);

    private sealed class GlobeCountry
    {
        public string Code { get; init; } = "";
        public List<Vec3[]> Rings { get; init; } = new();
    }

    private static readonly Lazy<List<GlobeCountry>> WorldCache = new(LoadWorld3D);

    // ---- Freeze qilingan statik GPU resurslar (har freymda GC bosimisiz) ----
    private static readonly Brush SpaceBgBrush = Freeze(new RadialGradientBrush(Color.FromRgb(0x0E, 0x1A, 0x2F), Color.FromRgb(0x04, 0x08, 0x12)));
    private static readonly Brush HaloBrush = BuildHaloBrush();
    private static readonly Brush SphereFillBrush = BuildSphereFillBrush();
    private static readonly Pen SphereRimPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0x38, 0xBD, 0xF8))), 1.25));
    private static readonly Pen WireFrontPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8))), 0.7));
    private static readonly Pen WireBackPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x0D, 0x64, 0x74, 0x8B))), 0.55));
    private static readonly Brush LandFillBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x2C, 0x4A)));
    private static readonly Brush LandActiveBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0x0D, 0x4F, 0x5C)));
    private static readonly Brush LandBlockedBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0x5B, 0x1B, 0x24)));
    private static readonly Pen LandStrokePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x78, 0x38, 0xBD, 0xF8))), 0.65));
    private static readonly Pen LandBlockedStrokePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xB8, 0xF8, 0x71, 0x71))), 0.85));
    private static readonly Pen ArcActiveFrontPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xB8, 0x38, 0xBD, 0xF8))), 1.3));
    private static readonly Pen ArcActiveBackPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x2C, 0x38, 0xBD, 0xF8))), 0.9));
    private static readonly Pen ArcBlockedFrontPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0xF8, 0x71, 0x71))), 1.55));
    private static readonly Pen ArcBlockedBackPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xF8, 0x71, 0x71))), 1.0));
    private static readonly Brush PulseActiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)));
    private static readonly Brush PulseBlockedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
    private static readonly Brush DotActiveBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    private static readonly Brush DotBlockedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
    private static readonly Brush DotIdleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)));
    private static readonly Brush GlowActiveBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x45, 0x34, 0xD3, 0x99)));
    private static readonly Brush GlowBlockedBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x45, 0xEF, 0x44, 0x44)));
    private static readonly Brush PillBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0x0B, 0x12, 0x20)));
    private static readonly Pen PillActivePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0x34, 0xD3, 0x99))), 0.85));
    private static readonly Pen PillBlockedPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x98, 0xEF, 0x44, 0x44))), 0.85));
    private static readonly Pen DotWhitePen = Freeze(new Pen(Brushes.White, 0.7));
    private static readonly Pen DotHoverPen = Freeze(new Pen(Brushes.White, 1.35));
    private static readonly Brush TooltipBgBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xEE, 0x0A, 0x11, 0x1E)));
    private static readonly Pen TooltipBorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0xAA, 0x38, 0xBD, 0xF8))), 1.1));
    private static readonly Brush HintBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xA8, 0x94, 0xA3, 0xB8)));
    private static readonly Brush SubTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)));
    private static readonly Typeface BoldFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface RegFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

    private static Brush BuildHaloBrush()
    {
        var h = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.5),
            Center = new Point(0.5, 0.5),
            RadiusX = 0.55,
            RadiusY = 0.55
        };
        h.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 0.72));
        h.GradientStops.Add(new GradientStop(Color.FromArgb(0x45, 0x38, 0xBD, 0xF8), 0.90));
        h.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x38, 0xBD, 0xF8), 1.0));
        return Freeze(h);
    }

    private static Brush BuildSphereFillBrush()
    {
        var s = new RadialGradientBrush(Color.FromArgb(0xD8, 0x0C, 0x1E, 0x38), Color.FromArgb(0xF8, 0x05, 0x0A, 0x14))
        {
            GradientOrigin = new Point(0.35, 0.3),
            Center = new Point(0.45, 0.42),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        return Freeze(s);
    }

    private static Vec3 LatLonToUnit(double latDeg, double lonDeg)
    {
        double lat = latDeg * Math.PI / 180.0;
        double lon = lonDeg * Math.PI / 180.0;
        double cl = Math.Cos(lat);
        return new Vec3(cl * Math.Sin(lon), Math.Sin(lat), cl * Math.Cos(lon));
    }

    private static List<GlobeCountry> LoadWorld3D()
    {
        var list = new List<GlobeCountry>();
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/world_countries_110m.json", UriKind.Absolute);
            var sri = Application.GetResourceStream(uri);
            if (sri == null) return list;
            using var sr = new StreamReader(sri.Stream);
            using var doc = JsonDocument.Parse(sr.ReadToEnd());

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                string code = el.GetProperty("c").GetString() ?? "";
                var rings = new List<Vec3[]>();
                foreach (var ring in el.GetProperty("p").EnumerateArray())
                {
                    var pts = new List<Vec3>();
                    Vec3? prev = null;
                    foreach (var pt in ring.EnumerateArray())
                    {
                        double lon = pt[0].GetDouble();
                        double lat = pt[1].GetDouble();
                        var v = LatLonToUnit(lat, lon);
                        if (prev == null || DistSq(prev.Value, v) >= 0.00032)
                        {
                            pts.Add(v);
                            prev = v;
                        }
                    }
                    if (pts.Count >= 3) rings.Add(pts.ToArray());
                }
                if (rings.Count > 0)
                    list.Add(new GlobeCountry { Code = code, Rings = rings });
            }
        }
        catch { }
        return list;
    }

    private static double DistSq(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    private static Vec3 Slerp(Vec3 a, Vec3 b, double t)
    {
        double dot = Math.Clamp(a.X * b.X + a.Y * b.Y + a.Z * b.Z, -1.0, 1.0);
        double omega = Math.Acos(dot);
        if (omega < 1e-4)
            return new Vec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
        double sinO = Math.Sin(omega);
        double w1 = Math.Sin((1.0 - t) * omega) / sinO;
        double w2 = Math.Sin(t * omega) / sinO;
        return new Vec3(a.X * w1 + b.X * w2, a.Y * w1 + b.Y * w2, a.Z * w1 + b.Z * w2);
    }

    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private List<GeoCountryPoint> _points = new();
    private double _homeLat = 41.3;
    private double _homeLon = 69.2;
    private string _homeCode = "UZ";
    private double _yaw = -1.21;   // ~69°E (uy nuqtasi oldinga qarab turadi)
    private double _pitch = 0.42;
    private double _zoom = 1.0;
    private double _phase;
    private bool _dragging;
    private Point _lastMouse;
    private Point _mousePos;
    private readonly List<(Point Pos, GeoCountryPoint Pt)> _hitTargets = new();
    private GeoCountryPoint? _hoverPoint;

    public event Action<GeoCountryPoint>? CountryClicked;

    public CyberGlobe3DControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            _phase = (_phase + 0.022) % 1.0;
            if (!_dragging && _hoverPoint == null) _yaw += 0.0035;
            InvalidateVisual();
        };
        Loaded += (_, _) => { if (IsVisible && Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start();
            else _anim.Stop();
        };
    }

    public void SetHomeCoordinates(double lat, double lon, string? countryCode = null)
    {
        if (double.IsNaN(lat) || double.IsNaN(lon)) return;
        _homeLat = Math.Clamp(lat, -85, 85);
        _homeLon = Math.Clamp(lon, -180, 180);
        if (!string.IsNullOrWhiteSpace(countryCode)) _homeCode = countryCode.Trim().ToUpperInvariant();
        _yaw = -_homeLon * Math.PI / 180.0;
        _pitch = Math.Clamp(_homeLat * Math.PI / 180.0 * 0.65, -1.1, 1.1);
        InvalidateVisual();
    }

    public void SetPoints(List<GeoCountryPoint> points)
    {
        _points = points ?? new();
        InvalidateVisual();
    }

    public void ResetView()
    {
        _yaw = -_homeLon * Math.PI / 180.0;
        _pitch = Math.Clamp(_homeLat * Math.PI / 180.0 * 0.65, -1.1, 1.1);
        _zoom = 1.0;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
        var p = e.GetPosition(this);
        foreach (var (pos, pt) in _hitTargets)
        {
            if ((p - pos).Length <= 15)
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
        _mousePos = p;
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

        GeoCountryPoint? hit = null;
        foreach (var (pos, pt) in _hitTargets)
            if ((p - pos).Length <= 15) { hit = pt; break; }
        if (hit?.Code != _hoverPoint?.Code)
        {
            _hoverPoint = hit;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverPoint != null) { _hoverPoint = null; InvalidateVisual(); }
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
        _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.12 : -0.12), 0.72, 2.2);
        InvalidateVisual();
        e.Handled = true;
    }

    private (double X, double Y, double Z) ProjectVec(Vec3 v, double r, double cx, double cy, double cyaw, double syaw, double cp, double sp)
    {
        // Y-axis rotation by _yaw
        double rx = v.X * cyaw + v.Z * syaw;
        double rz0 = -v.X * syaw + v.Z * cyaw;
        // X-axis rotation by _pitch
        double ry = v.Y * cp - rz0 * sp;
        double rz = v.Y * sp + rz0 * cp;
        return (cx + rx * r, cy - ry * r, rz);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;

        dc.DrawRectangle(SpaceBgBrush, null, new Rect(0, 0, w, h));

        double cx = w / 2.0, cy = h / 2.0;
        double r = Math.Min(w, h) * 0.41 * _zoom;
        double cyaw = Math.Cos(_yaw), syaw = Math.Sin(_yaw);
        double cp = Math.Cos(_pitch), sp = Math.Sin(_pitch);

        // Atmosfera halosi va sfera
        dc.DrawEllipse(HaloBrush, null, new Point(cx, cy), r * 1.18, r * 1.18);
        dc.DrawEllipse(SphereFillBrush, SphereRimPen, new Point(cx, cy), r, r);

        // Wireframe kenglik va uzunlik to'ri
        for (int lat = -60; lat <= 60; lat += 30)
        {
            var prev = ProjectVec(LatLonToUnit(lat, -180), r, cx, cy, cyaw, syaw, cp, sp);
            for (int lon = -168; lon <= 180; lon += 12)
            {
                var cur = ProjectVec(LatLonToUnit(lat, lon), r, cx, cy, cyaw, syaw, cp, sp);
                dc.DrawLine((prev.Z + cur.Z) > 0 ? WireFrontPen : WireBackPen, new Point(prev.X, prev.Y), new Point(cur.X, cur.Y));
                prev = cur;
            }
        }
        for (int lon = -180; lon < 180; lon += 30)
        {
            var prev = ProjectVec(LatLonToUnit(-84, lon), r, cx, cy, cyaw, syaw, cp, sp);
            for (int lat = -72; lat <= 84; lat += 12)
            {
                var cur = ProjectVec(LatLonToUnit(lat, lon), r, cx, cy, cyaw, syaw, cp, sp);
                dc.DrawLine((prev.Z + cur.Z) > 0 ? WireFrontPen : WireBackPen, new Point(prev.X, prev.Y), new Point(cur.X, cur.Y));
                prev = cur;
            }
        }

        // Haqiqiy 235+ davlat 3D qit'a konturlari (sfera ichida kesilgan)
        var byCode = new Dictionary<string, GeoCountryPoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var pt in _points) byCode[pt.Code] = pt;

        var sphereClip = new EllipseGeometry(new Point(cx, cy), r, r);
        dc.PushClip(sphereClip);
        foreach (var country in WorldCache.Value)
        {
            byCode.TryGetValue(country.Code, out var info);
            bool blocked = info?.Blocked == true;
            bool active = (info?.ConnectionCount ?? 0) > 0;
            Brush fill = blocked ? LandBlockedBrush : active ? LandActiveBrush : LandFillBrush;
            Pen stroke = blocked ? LandBlockedStrokePen : LandStrokePen;

            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            bool hasFront = false;
            using (var sgc = sg.Open())
            {
                foreach (var ring in country.Rings)
                {
                    // Ring markaziy nuqtalaridan kamida bittasi old yarimsharda bo'lsa chizamiz
                    int frontCnt = 0;
                    for (int i = 0; i < ring.Length; i += Math.Max(1, ring.Length / 8))
                    {
                        var pr = ProjectVec(ring[i], r, cx, cy, cyaw, syaw, cp, sp);
                        if (pr.Z > -0.05) { frontCnt++; break; }
                    }
                    if (frontCnt == 0) continue;

                    bool started = false;
                    for (int i = 0; i < ring.Length; i++)
                    {
                        var pr = ProjectVec(ring[i], r, cx, cy, cyaw, syaw, cp, sp);
                        // Orqa tomonga o'tgan nuqtalarni sfera chegarasiga proyeksiyalaymiz
                        double px = pr.X, py = pr.Y;
                        if (pr.Z < 0)
                        {
                            double dx = px - cx, dy = py - cy;
                            double d = Math.Sqrt(dx * dx + dy * dy);
                            if (d > 1e-3) { px = cx + dx / d * r; py = cy + dy / d * r; }
                        }
                        if (!started) { sgc.BeginFigure(new Point(px, py), true, true); started = true; hasFront = true; }
                        else sgc.LineTo(new Point(px, py), true, false);
                    }
                }
            }
            if (hasFront) dc.DrawGeometry(fill, stroke, sg);
        }
        dc.Pop();

        // Uy nuqtasi (Haqiqiy GeoIP yoki UZ)
        var homeUnit = LatLonToUnit(_homeLat, _homeLon);
        var homeProj = ProjectVec(homeUnit, r, cx, cy, cyaw, syaw, cp, sp);

        // Haqiqiy Slerp 3D Geodezik yoylar va nuqtalar
        _hitTargets.Clear();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var pt in _points)
        {
            var ptUnit = LatLonToUnit(pt.Lat, pt.Lon);
            var pr = ProjectVec(ptUnit, r, cx, cy, cyaw, syaw, cp, sp);
            bool active = pt.ConnectionCount > 0;
            bool front = pr.Z >= -0.04;

            if (active && !string.Equals(pt.Code, _homeCode, StringComparison.OrdinalIgnoreCase))
            {
                double dot = Math.Clamp(homeUnit.X * ptUnit.X + homeUnit.Y * ptUnit.Y + homeUnit.Z * ptUnit.Z, -1.0, 1.0);
                double arcHeight = 0.14 + 0.16 * (Math.Acos(dot) / Math.PI);
                var sg = new StreamGeometry();
                using (var sgc = sg.Open())
                {
                    const int segs = 24;
                    for (int i = 0; i <= segs; i++)
                    {
                        double t = i / (double)segs;
                        var sv = Slerp(homeUnit, ptUnit, t);
                        double lift = 1.0 + Math.Sin(t * Math.PI) * arcHeight;
                        var sp2 = ProjectVec(sv, r * lift, cx, cy, cyaw, syaw, cp, sp);
                        if (i == 0) sgc.BeginFigure(new Point(sp2.X, sp2.Y), false, false);
                        else sgc.LineTo(new Point(sp2.X, sp2.Y), true, true);
                    }
                }
                Pen arcPen = pt.Blocked
                    ? (front ? ArcBlockedFrontPen : ArcBlockedBackPen)
                    : (front ? ArcActiveFrontPen : ArcActiveBackPen);
                dc.DrawGeometry(null, arcPen, sg);

                if (front)
                {
                    double ptT = (_phase + (pt.Code.GetHashCode() & 0xFF) / 255.0) % 1.0;
                    var pv = Slerp(homeUnit, ptUnit, ptT);
                    var pp = ProjectVec(pv, r * (1.0 + Math.Sin(ptT * Math.PI) * arcHeight), cx, cy, cyaw, syaw, cp, sp);
                    if (pp.Z >= -0.1)
                        dc.DrawEllipse(pt.Blocked ? PulseBlockedBrush : PulseActiveBrush, null, new Point(pp.X, pp.Y), 3.2, 3.2);
                }
            }

            if (!front) continue;
            _hitTargets.Add((new Point(pr.X, pr.Y), pt));

            bool isHover = _hoverPoint != null && string.Equals(_hoverPoint.Code, pt.Code, StringComparison.OrdinalIgnoreCase);
            Brush dotBrush = pt.Blocked ? DotBlockedBrush : active ? DotActiveBrush : DotIdleBrush;
            double rad = isHover ? 6.5 : active ? 4.8 : 3.0;

            if (active || pt.Blocked || isHover)
                dc.DrawEllipse(pt.Blocked ? GlowBlockedBrush : GlowActiveBrush, null, new Point(pr.X, pr.Y), rad * 2.1, rad * 2.1);
            dc.DrawEllipse(dotBrush, isHover ? DotHoverPen : DotWhitePen, new Point(pr.X, pr.Y), rad, rad);

            if (active || pt.Blocked || isHover)
            {
                string label = active ? $"{pt.Code} · {pt.ConnectionCount}" : pt.Code;
                var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, BoldFace, isHover ? 11 : 9.5, Brushes.White, dpi);
                dc.DrawRoundedRectangle(PillBgBrush, pt.Blocked ? PillBlockedPen : PillActivePen,
                    new Rect(pr.X + 8, pr.Y - ft.Height / 2 - 2, ft.Width + 8, ft.Height + 4), 5, 5);
                dc.DrawText(ft, new Point(pr.X + 12, pr.Y - ft.Height / 2));
            }
        }

        if (homeProj.Z > 0)
            dc.DrawEllipse(Brushes.Cyan, DotHoverPen, new Point(homeProj.X, homeProj.Y), 5.5, 5.5);

        // Hover Glass Tooltip kartasi
        if (_hoverPoint != null)
            DrawHoverTooltip(dc, _hoverPoint, w, h, dpi);

        var hint = new FormattedText("Drag: Rotate  ·  Scroll: Zoom  ·  2×Click: Reset  ·  Click: Inspect", CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, RegFace, 10, HintBrush, dpi);
        dc.DrawText(hint, new Point(w - hint.Width - 12, h - hint.Height - 8));
    }

    private void DrawHoverTooltip(DrawingContext dc, GeoCountryPoint pt, double w, double h, double dpi)
    {
        string title = $"{pt.Name} ({pt.Code})" + (pt.Blocked ? "  ⛔ BLOCKED" : "");
        var lines = new List<string> { $"Active connections: {pt.ConnectionCount}" };
        if (pt.Flows != null && pt.Flows.Count > 0)
        {
            foreach (var f in pt.Flows.Take(4))
                lines.Add($"• {f.App} → {(string.IsNullOrEmpty(f.Site) ? f.RemoteIp : f.Site)} :{f.Port}");
        }
        else if (pt.Apps != null && pt.Apps.Count > 0)
        {
            lines.Add("Apps: " + string.Join(", ", pt.Apps.Take(5)));
        }

        var titleFt = new FormattedText(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, BoldFace, 11.5, Brushes.White, dpi);
        var bodyFts = lines.Select(l => new FormattedText(l, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, RegFace, 10.5, SubTextBrush, dpi)).ToList();

        double boxW = Math.Max(titleFt.Width, bodyFts.Count > 0 ? bodyFts.Max(x => x.Width) : 0) + 22;
        double boxH = titleFt.Height + bodyFts.Sum(x => x.Height + 2) + 18;
        double tx = Math.Clamp(_mousePos.X + 16, 10, Math.Max(10, w - boxW - 10));
        double ty = Math.Clamp(_mousePos.Y - boxH / 2, 10, Math.Max(10, h - boxH - 28));

        dc.DrawRoundedRectangle(TooltipBgBrush, TooltipBorderPen, new Rect(tx, ty, boxW, boxH), 10, 10);
        dc.DrawText(titleFt, new Point(tx + 11, ty + 8));
        double curY = ty + 8 + titleFt.Height + 4;
        foreach (var bft in bodyFts)
        {
            dc.DrawText(bft, new Point(tx + 11, curY));
            curY += bft.Height + 2;
        }
    }
}
