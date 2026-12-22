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
/// HD Vektorli Global Jonli Kiber-Xarita (Natural Earth 50m — 235+ davlat chegaralari):
/// - Har bir davlat alohida vektor poligoni va aniq chegaralar (zoom da ham o'tkir)
/// - Har bir jonli oqim yoyida ilova + sayt/platforma nishonchasi va suzuvchi tafsilot kartasi
/// - Chap bosish: davlat oqimlarini batafsil ko'rish; O'ng bosish: GeoFirewall bloklash/ruxsat
/// </summary>
public sealed class WorldMapControl : FrameworkElement
{
    private const double MapW = 1000.0;
    private const double MapH = 490.0;
    private const double MinLat = -56.0;
    private const double MaxLat = 78.0;

    private sealed class CountryFeature
    {
        public string Code { get; init; } = "";
        public string Name { get; init; } = "";
        public Point MapCenter { get; init; }
        public StreamGeometry Geometry { get; init; } = null!;
        public Rect Bounds { get; init; }
    }

    private sealed record PinHit(GeoCountryPoint Point, Point ScreenPos, Point ArcMid);

    private static readonly Lazy<List<CountryFeature>> CountriesCache = new(LoadCountries);
    private static readonly Lazy<Dictionary<string, CountryFeature>> CountryByCode = new(() =>
    {
        var dict = new Dictionary<string, CountryFeature>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CountriesCache.Value)
            if (!dict.ContainsKey(c.Code)) dict[c.Code] = c;
        return dict;
    });

    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _phase;
    private List<GeoCountryPoint> _points = new();
    private List<PinHit> _hits = new();
    private string? _hoverCode;
    private string? _hoverPolygonCode;
    private string? _selectedCode;
    private Point _mousePos;
    private bool _mouseInside;

    private double _zoom = 1.0;
    private double _panX, _panY;
    private bool _dragging;
    private Point _dragStart;
    private double _panStartX, _panStartY;

    // Har chizilganda hisoblanadigan ekran <-> xarita transformatsiya parametrlari
    private double _lastScale = 1.0, _lastOffX, _lastOffY;

    public event Action<GeoCountryPoint>? CountrySelected;
    public event Action<GeoCountryPoint>? CountryClicked;
    public event Action<GeoCountryPoint>? CountryInspected;
    public event Action<string, string>? AnyCountryPolygonClicked;

    public WorldMapControl()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) => { _phase = (_phase + 0.014) % 1.0; InvalidateVisual(); };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start(); else _anim.Stop(); };
    }

    public void ResetZoom() { _zoom = 1.0; _panX = 0; _panY = 0; InvalidateVisual(); }
    public void ZoomBy(double factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 1.0, 5.5);
        if (_zoom <= 1.01) { _panX = 0; _panY = 0; }
        InvalidateVisual();
    }

    public void SetSelectedCountry(string? code)
    {
        _selectedCode = code;
        InvalidateVisual();
    }

    public void SetPoints(List<GeoCountryPoint> pts)
    {
        _points = pts ?? new();
        InvalidateVisual();
    }

    // ---------- Proyeksiya (Miller Cylindrical — mutanosib qit'alar va Yevropa/Osiyo) ----------

    private static readonly double YMaxMiller = MillerRaw(MaxLat);
    private static readonly double YMinMiller = MillerRaw(MinLat);

    private static double MillerRaw(double latDeg)
    {
        double rad = Math.Clamp(latDeg, -82.0, 82.0) * Math.PI / 180.0;
        return 1.25 * Math.Log(Math.Tan(Math.PI / 4.0 + 0.4 * rad));
    }

    private static Point LonLatToMap(double lon, double lat)
    {
        double x = (Math.Clamp(lon, -180.0, 180.0) + 180.0) / 360.0 * MapW;
        double my = MillerRaw(Math.Clamp(lat, MinLat, MaxLat));
        double y = (YMaxMiller - my) / (YMaxMiller - YMinMiller) * MapH;
        return new Point(x, y);
    }

    private Point MapToScreen(Point mp) => new(mp.X * _lastScale + _lastOffX, mp.Y * _lastScale + _lastOffY);
    private Point ScreenToMap(Point sp) => new((sp.X - _lastOffX) / Math.Max(0.001, _lastScale), (sp.Y - _lastOffY) / Math.Max(0.001, _lastScale));

    private static List<CountryFeature> LoadCountries()
    {
        var list = new List<CountryFeature>();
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
                string name = el.GetProperty("n").GetString() ?? code;
                double cx = el.GetProperty("x").GetDouble();
                double cy = el.GetProperty("y").GetDouble();

                var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var ctx = geo.Open())
                {
                    foreach (var ring in el.GetProperty("p").EnumerateArray())
                    {
                        bool first = true;
                        foreach (var pt in ring.EnumerateArray())
                        {
                            double lon = pt[0].GetDouble();
                            double lat = pt[1].GetDouble();
                            Point mp = LonLatToMap(lon, lat);
                            if (first) { ctx.BeginFigure(mp, true, true); first = false; }
                            else ctx.LineTo(mp, true, false);
                        }
                    }
                }
                geo.Freeze();
                list.Add(new CountryFeature
                {
                    Code = code,
                    Name = name,
                    MapCenter = LonLatToMap(cx, cy),
                    Geometry = geo,
                    Bounds = geo.Bounds
                });
            }
        }
        catch { }
        return list;
    }

    // ---------- Sichqoncha bilan Zoom, Pan, Hover va Klik ----------

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        double factor = e.Delta > 0 ? 1.24 : 0.80;
        double oldZoom = _zoom;
        double next = Math.Clamp(_zoom * factor, 1.0, 5.5);
        if (Math.Abs(next - oldZoom) > 0.01)
        {
            // Sichqoncha turgan nuqtaga qarab yaqinlashtirish
            double cx = ActualWidth / 2.0, cy = ActualHeight / 2.0;
            double relX = (p.X - cx - _panX) / oldZoom;
            double relY = (p.Y - cy - _panY) / oldZoom;
            _zoom = next;
            if (_zoom <= 1.01) { _panX = 0; _panY = 0; }
            else
            {
                _panX = p.X - cx - relX * _zoom;
                _panY = p.Y - cy - relY * _zoom;
                ClampPan();
            }
            InvalidateVisual();
        }
        e.Handled = true;
        base.OnMouseWheel(e);
    }

    private void ClampPan()
    {
        double maxX = ActualWidth * (_zoom - 1) * 0.65;
        double maxY = ActualHeight * (_zoom - 1) * 0.65;
        _panX = Math.Clamp(_panX, -maxX, maxX);
        _panY = Math.Clamp(_panY, -maxY, maxY);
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
        _mousePos = p;
        _mouseInside = true;

        if (_dragging && _zoom > 1.01)
        {
            var d = p - _dragStart;
            _panX = _panStartX + d.X;
            _panY = _panStartY + d.Y;
            ClampPan();
            InvalidateVisual();
            return;
        }

        string? hitPin = FindPinAt(p);
        string? hitPoly = hitPin ?? FindCountryPolygonAt(p);
        if (hitPin != _hoverCode || hitPoly != _hoverPolygonCode)
        {
            _hoverCode = hitPin;
            _hoverPolygonCode = hitPoly;
            InvalidateVisual();
        }
        else if (hitPoly != null)
        {
            InvalidateVisual(); // tooltip sichqoncha bilan silliq siljisin
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouseInside = false;
        _hoverCode = null;
        _hoverPolygonCode = null;
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        bool moved = _dragging && (p - _dragStart).Length > 6;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!moved)
        {
            string? code = FindPinAt(p) ?? FindCountryPolygonAt(p);
            if (!string.IsNullOrEmpty(code))
            {
                _selectedCode = code;
                var pt = _points.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
                if (pt != null)
                {
                    CountrySelected?.Invoke(pt);
                    CountryInspected?.Invoke(pt);
                }
                else if (CountryByCode.Value.TryGetValue(code, out var feat))
                {
                    AnyCountryPolygonClicked?.Invoke(feat.Code, feat.Name);
                }
                InvalidateVisual();
            }
        }
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        string? code = FindPinAt(p) ?? FindCountryPolygonAt(p);
        if (!string.IsNullOrEmpty(code))
        {
            var pt = _points.FirstOrDefault(x => x.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (pt != null)
            {
                CountryClicked?.Invoke(pt);
            }
            else if (CountryByCode.Value.TryGetValue(code, out var feat))
            {
                CountryClicked?.Invoke(new GeoCountryPoint(feat.Code, feat.Name, 0, 0, 0, false, new()));
            }
        }
        base.OnMouseRightButtonUp(e);
    }

    private string? FindPinAt(Point screenPt)
    {
        foreach (var h in _hits)
            if ((screenPt - h.ScreenPos).Length <= 16) return h.Point.Code;
        return null;
    }

    private string? FindCountryPolygonAt(Point screenPt)
    {
        Point mp = ScreenToMap(screenPt);
        foreach (var c in CountriesCache.Value)
        {
            if (c.Bounds.Contains(mp) && c.Geometry.FillContains(mp))
                return c.Code;
        }
        return null;
    }

    // ---------- HD Render ----------

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 180 || h < 120) return;

        bool dark = Application.Current is App a && a.Settings.Theme == AppTheme.Dark;
        bool mono = ThemeManager.IsMonochrome;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 1. Chuqur NOC Okean foni (Kunduzgi va Tungi mavzularda yuqori kontrastli kartografiya)
        Brush oceanBg = dark
            ? new RadialGradientBrush(Color.FromRgb(0x10, 0x1E, 0x36), Color.FromRgb(0x05, 0x0A, 0x14))
            : mono
                ? new RadialGradientBrush(Color.FromRgb(0xF1, 0xF3, 0xF7), Color.FromRgb(0xE0, 0xE5, 0xEE))
                : new RadialGradientBrush(Color.FromRgb(0xEA, 0xF3, 0xFC), Color.FromRgb(0xD0, 0xE2, 0xF5));
        var framePen = new Pen(new SolidColorBrush(dark ? Color.FromArgb(80, 56, 189, 248) : Color.FromArgb(95, 100, 116, 139)), 1.2);
        dc.DrawRoundedRectangle(oceanBg, framePen, new Rect(0, 0, w, h), 12, 12);

        // Xarita o'lchov transformatsiyasi
        double pad = 10;
        double baseScale = Math.Min((w - pad * 2) / MapW, (h - pad * 2) / MapH);
        _lastScale = baseScale * _zoom;
        _lastOffX = (w - MapW * _lastScale) / 2.0 + _panX;
        _lastOffY = (h - MapH * _lastScale) / 2.0 + _panY;

        // 2. Kenglik va uzunlik to'ri (Graticule)
        var gridPen = new Pen(new SolidColorBrush(dark ? Color.FromArgb(24, 148, 163, 184) : Color.FromArgb(36, 71, 85, 105)), 0.7);
        var eqPen = new Pen(new SolidColorBrush(dark ? Color.FromArgb(46, 56, 189, 248) : Color.FromArgb(52, 51, 65, 85)), 0.8) { DashStyle = DashStyles.Dash };
        for (int lon = -150; lon <= 150; lon += 30)
        {
            Point p1 = MapToScreen(LonLatToMap(lon, MaxLat));
            Point p2 = MapToScreen(LonLatToMap(lon, MinLat));
            dc.DrawLine(gridPen, p1, p2);
        }
        for (int lat = -30; lat <= 60; lat += 30)
        {
            Point p1 = MapToScreen(LonLatToMap(-180, lat));
            Point p2 = MapToScreen(LonLatToMap(180, lat));
            dc.DrawLine(lat == 0 ? eqPen : gridPen, p1, p2);
        }

        // Faol va bloklangan davlatlar lug'ati
        var activeByCode = new Dictionary<string, GeoCountryPoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var pt in _points) activeByCode[pt.Code] = pt;

        // 3. Barcha 235+ davlatlar chegaralari va poligonlari (bitta GPU Transform ichida)
        var mat = new Matrix(_lastScale, 0, 0, _lastScale, _lastOffX, _lastOffY);
        var xform = new MatrixTransform(mat);
        xform.Freeze();

        Brush landDefault = new SolidColorBrush(dark
            ? (mono ? Color.FromRgb(0x1B, 0x1D, 0x22) : Color.FromRgb(0x18, 0x24, 0x3A))
            : (mono ? Color.FromRgb(0xFC, 0xFC, 0xFD) : Color.FromRgb(0xF8, 0xFA, 0xFC)));
        Brush landHover = new SolidColorBrush(dark
            ? (mono ? Color.FromRgb(0x2A, 0x2D, 0x35) : Color.FromRgb(0x23, 0x35, 0x54))
            : (mono ? Color.FromRgb(0xDC, 0xE0, 0xE8) : Color.FromRgb(0xE0, 0xF2, 0xFE)));
        Brush landActive = new SolidColorBrush(dark
            ? (mono ? Color.FromArgb(140, 220, 220, 220) : Color.FromArgb(110, 14, 165, 233))
            : (mono ? Color.FromArgb(95, 24, 24, 27) : Color.FromArgb(92, 2, 132, 199)));
        Brush landBlocked = new SolidColorBrush(dark
            ? Color.FromArgb(125, 225, 29, 72)
            : Color.FromArgb(92, 220, 38, 38));

        double invScale = 1.0 / Math.Max(0.4, _lastScale);
        Pen borderDefault = new(new SolidColorBrush(dark
            ? (mono ? Color.FromArgb(130, 140, 145, 155) : Color.FromArgb(150, 71, 102, 145))
            : (mono ? Color.FromArgb(185, 100, 105, 115) : Color.FromArgb(200, 120, 144, 172))), 0.85 * invScale)
        { LineJoin = PenLineJoin.Round };
        Pen borderActive = new(new SolidColorBrush(mono
            ? (dark ? Color.FromRgb(0xFA, 0xFA, 0xFA) : Color.FromRgb(0x18, 0x18, 0x1B))
            : (dark ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x02, 0x84, 0xC7))), 1.45 * invScale)
        { LineJoin = PenLineJoin.Round };
        Pen borderBlocked = new(new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E)), 1.55 * invScale)
        { LineJoin = PenLineJoin.Round };
        Pen borderSelected = new(new SolidColorBrush(dark ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0xD9, 0x77, 0x06)), 2.0 * invScale)
        { LineJoin = PenLineJoin.Round };

        dc.PushTransform(xform);
        CountryFeature? hoveredFeat = null;
        foreach (var c in CountriesCache.Value)
        {
            bool isActive = activeByCode.TryGetValue(c.Code, out var ap);
            bool isBlocked = isActive && ap!.Blocked;
            bool isSel = string.Equals(c.Code, _selectedCode, StringComparison.OrdinalIgnoreCase);
            bool isHov = string.Equals(c.Code, _hoverPolygonCode, StringComparison.OrdinalIgnoreCase);
            if (isHov) hoveredFeat = c;

            Brush fill = isBlocked ? landBlocked
                : isActive ? landActive
                : isHov ? landHover
                : landDefault;
            Pen pen = isSel ? borderSelected
                : isBlocked ? borderBlocked
                : isActive ? borderActive
                : borderDefault;

            dc.DrawGeometry(fill, pen, c.Geometry);
        }
        if (hoveredFeat != null && !string.Equals(hoveredFeat.Code, _selectedCode, StringComparison.OrdinalIgnoreCase))
        {
            Pen hovPen = new(new SolidColorBrush(dark ? Color.FromRgb(0xF8, 0xFA, 0xFC) : Color.FromRgb(0x0F, 0x17, 0x2A)), 1.6 * invScale);
            dc.DrawGeometry(null, hovPen, hoveredFeat.Geometry);
        }
        dc.Pop();

        // Zoom qilinganda barcha yirik davlatlarning ISO/nom yozuvlari ko'rinsin
        if (_zoom >= 1.55)
        {
            Brush subtleLbl = new SolidColorBrush(dark ? Color.FromArgb(140, 203, 213, 225) : Color.FromArgb(165, 51, 65, 85));
            foreach (var c in CountriesCache.Value)
            {
                if (activeByCode.ContainsKey(c.Code)) continue;
                if (c.Bounds.Width * _lastScale < 28) continue;
                Point sp = MapToScreen(c.MapCenter);
                if (sp.X < 10 || sp.X > w - 10 || sp.Y < 10 || sp.Y > h - 10) continue;
                var cft = MakeText(_zoom >= 2.4 ? c.Name : c.Code, 9.0, subtleLbl, false, dpi);
                dc.DrawText(cft, new Point(sp.X - cft.Width / 2, sp.Y - cft.Height / 2));
            }
        }

        // 4. Boshlang'ich nuqta (Lokal markaz — O'zbekiston / Toshkent)
        Point origin = MapToScreen(LonLatToMap(69.24, 41.30));
        Color origCol = mono ? (dark ? Color.FromRgb(0xFA, 0xFA, 0xFA) : Color.FromRgb(0x18, 0x18, 0x1B)) : Color.FromRgb(0x10, 0xB9, 0x81);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, origCol.R, origCol.G, origCol.B)), null, origin, 12, 12);
        dc.DrawEllipse(new SolidColorBrush(origCol), new Pen(Brushes.White, 1.8), origin, 5.2, 5.2);

        // 5. Har bir davlatga jonli oqim yoylari, zarrachalar va Ilova/Sayt yorliqlari
        _hits = new List<PinHit>(_points.Count);
        var placedLabels = new List<Rect>();

        for (int i = 0; i < _points.Count; i++)
        {
            var cp = _points[i];
            Point dst = CountryByCode.Value.TryGetValue(cp.Code, out var cf) && cp.Lat == 0 && cp.Lon == 0
                ? MapToScreen(cf.MapCenter)
                : MapToScreen(LonLatToMap(cp.Lon, cp.Lat));

            bool isHov = string.Equals(cp.Code, _hoverCode, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(cp.Code, _hoverPolygonCode, StringComparison.OrdinalIgnoreCase);
            bool isSel = string.Equals(cp.Code, _selectedCode, StringComparison.OrdinalIgnoreCase);

            double dist = (dst - origin).Length;
            double lift = Math.Clamp(dist * 0.22, 18, 120);
            Point mid = new((origin.X + dst.X) / 2.0, Math.Min(origin.Y, dst.Y) - lift);
            _hits.Add(new PinHit(cp, dst, mid));

            Color col = cp.Blocked
                ? Color.FromRgb(0xEF, 0x44, 0x44)
                : mono
                    ? (dark ? Color.FromRgb(0xE4, 0xE4, 0xE7) : Color.FromRgb(0x18, 0x18, 0x1B))
                    : (dark ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0x02, 0x84, 0xC7));

            if (dist > 6)
            {
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(origin, false, false);
                    g.QuadraticBezierTo(mid, dst, true, false);
                }
                arc.Freeze();

                double baseThick = Math.Clamp(1.3 + Math.Log2(Math.Max(1, cp.ConnectionCount)) * 0.55, 1.3, 3.6);
                if (isHov || isSel) baseThick += 1.0;

                // Yumshoq glow ostki chiziq
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(isHov || isSel ? 90 : 40), col.R, col.G, col.B)), baseThick + 4.0), arc);

                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(isHov || isSel ? 245 : 175), col.R, col.G, col.B)), baseThick)
                { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                if (cp.Blocked) pen.DashStyle = DashStyles.Dash;
                dc.DrawGeometry(null, pen, arc);

                // Harakatlanuvchi yorug'lik paketlari (2 ta ketma-ket zarracha)
                if (!cp.Blocked && Motion.Enabled)
                {
                    for (int k = 0; k < 2; k++)
                    {
                        double t = (_phase + i * 0.17 + k * 0.5) % 1.0;
                        double u = 1 - t;
                        var pt = new Point(
                            u * u * origin.X + 2 * u * t * mid.X + t * t * dst.X,
                            u * u * origin.Y + 2 * u * t * mid.Y + t * t * dst.Y);
                        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(115, col.R, col.G, col.B)), null, pt, 5.2, 5.2);
                        dc.DrawEllipse(Brushes.White, null, pt, 2.2, 2.2);
                    }
                }
            }

            // Davlat tuguni (Pin)
            double r = (isHov || isSel) ? 7.5 : 5.6;
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(65, col.R, col.G, col.B)), null, dst, r + 5, r + 5);
            dc.DrawEllipse(new SolidColorBrush(col), new Pen(Brushes.White, 1.5), dst, r, r);

            // Ixcham, ustma-ust tushmaydigan kapsula (zoom < 2.2x da qisqa "NL · 3", zoom >= 2.2x da "NL · 3 · YouTube")
            string flowTag = _zoom >= 2.2 ? BuildShortFlowLabel(cp) : "";
            string badgeTxt = cp.Blocked
                ? $"⛔ {cp.Code}" + (string.IsNullOrEmpty(flowTag) ? "" : $" · {flowTag}")
                : $"{cp.Code} · {cp.ConnectionCount}" + (string.IsNullOrEmpty(flowTag) ? "" : $" · {flowTag}");

            var bft = MakeText(badgeTxt, 9.8, Brushes.White, true, dpi);
            double bw = bft.Width + 10, bh = bft.Height + 4;
            Point labelPos = PlaceWithoutOverlapRadial(dst, bw, bh, w, h, placedLabels);
            var pillRect = new Rect(labelPos.X, labelPos.Y, bw, bh);
            placedLabels.Add(pillRect);

            // Agar yorliq pindan uzoqroqqa siljigan bo'lsa, ingichka yo'naltiruvchi chiziq (leader line) chizamiz
            Point pillCenter = new(pillRect.X + bw / 2, pillRect.Y + bh / 2);
            if ((pillCenter - dst).Length > bw * 0.55 + 14)
            {
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(145, col.R, col.G, col.B)), 1.0) { DashStyle = DashStyles.Dot }, dst, pillCenter);
            }

            Brush pillBg = new SolidColorBrush(cp.Blocked
                ? Color.FromArgb(232, 185, 28, 28)
                : (isHov || isSel)
                    ? Color.FromArgb(245, 15, 23, 42)
                    : Color.FromArgb(218, 15, 23, 42));
            Pen pillPen = new(new SolidColorBrush(isSel ? Color.FromRgb(0xFB, 0xBF, 0x24) : col), isSel ? 1.6 : 1.0);
            dc.DrawRoundedRectangle(pillBg, pillPen, pillRect, 6, 6);
            dc.DrawText(bft, new Point(pillRect.X + 5, pillRect.Y + 2));
        }

        // 6. Sichqoncha ustida turgan davlat uchun batafsil suzuvchi glass Tooltip (Ilova -> Sayt ro'yxati)
        if (_mouseInside && !string.IsNullOrEmpty(_hoverPolygonCode))
        {
            DrawHoverTooltip(dc, w, h, dpi, activeByCode);
        }

        // 7. Pastki o'ng burchakda Zoom / Boshqaruv yordamchisi
        string zHint = _zoom > 1.02
            ? $"Zoom {_zoom:0.0}x · 2x klik: 1x · Chap klik: O'ng panel · O'ng klik: Blok"
            : "G'ildirak: Zoom · Sudrash: Pan · Chap klik: O'ng panel · O'ng klik: Blok";
        var zft = MakeText(zHint, 9.5, new SolidColorBrush(dark ? Color.FromArgb(185, 203, 213, 225) : Color.FromArgb(190, 51, 65, 85)), false, dpi);
        var hintBg = new SolidColorBrush(dark ? Color.FromArgb(160, 15, 23, 42) : Color.FromArgb(185, 255, 255, 255));
        dc.DrawRoundedRectangle(hintBg, null, new Rect(w - zft.Width - 20, h - zft.Height - 10, zft.Width + 12, zft.Height + 4), 5, 5);
        dc.DrawText(zft, new Point(w - zft.Width - 14, h - zft.Height - 8));
    }

    private static string CleanAppLabel(string app) =>
        string.IsNullOrWhiteSpace(app) || app.Equals("System Idle", StringComparison.OrdinalIgnoreCase) || app.Equals("Idle", StringComparison.OrdinalIgnoreCase)
            ? "Tizim" : app;

    private static string BuildShortFlowLabel(GeoCountryPoint cp)
    {
        if (cp.Flows is { Count: > 0 })
        {
            var top = cp.Flows[0];
            string target = !string.IsNullOrWhiteSpace(top.Platform) ? top.Platform : top.Site;
            if (target.Length > 14) target = target[..13] + "…";
            return $"{CleanAppLabel(top.App)} → {target}";
        }
        if (cp.Sites is { Count: > 0 }) return cp.Sites[0];
        if (cp.Apps is { Count: > 0 }) return CleanAppLabel(cp.Apps[0]);
        return "";
    }

    private static Point PlaceWithoutOverlapRadial(Point anchor, double bw, double bh, double w, double h, List<Rect> placed)
    {
        // 3 ta halqada 12 ta burchak bo'yicha to'qnashuvsiz joy qidiradi (Yevropa zich joylashganda ham 0 ustma-ust!)
        double[] radii = { 16, 36, 58, 82, 108 };
        double[] anglesDeg = { -20, -55, 20, -145, 55, 145, -90, 90, 0, 180, -120, 120 };
        foreach (double r in radii)
        {
            foreach (double deg in anglesDeg)
            {
                double rad = deg * Math.PI / 180.0;
                double cx = anchor.X + Math.Cos(rad) * (r + bw * 0.35);
                double cy = anchor.Y + Math.Sin(rad) * (r + bh * 0.45);
                double x = Math.Clamp(cx - bw / 2, 6, Math.Max(6, w - bw - 6));
                double y = Math.Clamp(cy - bh / 2, 6, Math.Max(6, h - bh - 26));
                var rect = new Rect(x, y, bw, bh);
                var padded = new Rect(x - 3, y - 3, bw + 6, bh + 6);
                if (!placed.Any(p => p.IntersectsWith(padded)))
                    return new Point(x, y);
            }
        }
        return new Point(Math.Clamp(anchor.X + 10, 6, Math.Max(6, w - bw - 6)), Math.Clamp(anchor.Y - bh / 2, 6, Math.Max(6, h - bh - 26)));
    }

    private void DrawHoverTooltip(DrawingContext dc, double w, double h, double dpi, Dictionary<string, GeoCountryPoint> activeByCode)
    {
        string code = _hoverPolygonCode!;
        bool hasActive = activeByCode.TryGetValue(code, out var cp);
        string title = hasActive
            ? $"{cp!.Name} ({cp.Code})"
            : (CountryByCode.Value.TryGetValue(code, out var feat) ? $"{feat.Name} ({feat.Code})" : code);

        var lines = new List<(string Text, Brush Color, bool Bold)>();
        lines.Add((title, Brushes.White, true));

        if (hasActive && cp != null)
        {
            string st = cp.Blocked ? "⛔ GeoFirewall da BLOKLANGAN" : $"● {cp.ConnectionCount} ta faol ulanish";
            lines.Add((st, cp.Blocked ? new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85)) : new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)), true));

            if (cp.Flows is { Count: > 0 })
            {
                foreach (var f in cp.Flows.Take(5))
                {
                    string target = !string.IsNullOrWhiteSpace(f.Platform) && !f.Platform.Equals(f.Site, StringComparison.OrdinalIgnoreCase)
                        ? $"{f.Platform} ({f.Site})" : f.Site;
                    lines.Add(($"  • {f.App} → {target} :{f.Port} [{f.Protocol}]", new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)), false));
                }
                if (cp.Flows.Count > 5)
                    lines.Add(($"  + yana {cp.Flows.Count - 5} ta oqim (bosing)", new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), false));
            }
            else if (cp.Apps.Count > 0)
            {
                lines.Add(($"  Ilovalar: {string.Join(", ", cp.Apps)}", new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)), false));
            }
        }
        else
        {
            lines.Add(("Faol aloqa yo'q · O'ng klik: bloklash", new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), false));
        }

        var fts = lines.Select(l => MakeText(l.Text, l.Bold ? 11.0 : 10.2, l.Color, l.Bold, dpi)).ToList();
        var flagImg = CountryFlagService.Instance.TryGet(code);
        double flagW = flagImg != null ? 24 : 0;
        double tw = Math.Min(360, fts.Max(f => f.Width) + 22 + flagW);
        double th = fts.Sum(f => f.Height + 2) + 14;

        double tx = _mousePos.X + 16;
        double ty = _mousePos.Y + 14;
        if (tx + tw > w - 8) tx = Math.Max(8, _mousePos.X - tw - 14);
        if (ty + th > h - 8) ty = Math.Max(8, _mousePos.Y - th - 14);

        dc.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(244, 10, 16, 28)),
            new Pen(new SolidColorBrush(Color.FromArgb(190, 56, 189, 248)), 1.2),
            new Rect(tx, ty, tw, th), 10, 10);

        double cy = ty + 7;
        for (int i = 0; i < fts.Count; i++)
        {
            double xOff = tx + 11;
            if (i == 0 && flagImg != null)
            {
                dc.DrawImage(flagImg, new Rect(tx + 11, cy + 1, 19, 13));
                xOff = tx + 36;
            }
            dc.DrawText(fts[i], new Point(xOff, cy));
            cy += fts[i].Height + 2;
        }
    }

    private static FormattedText MakeText(string s, double size, Brush b, bool bold, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, b, dpi);
}
