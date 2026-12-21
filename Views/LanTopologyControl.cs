using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Interaktiv Ko'p Halqali LAN Radar Topologiyasi (24+ qurilma ustma-ust tushmasdan):
/// - Markazda Router + aylanuvchi radar nuri
/// - 2 konsentrik halqa (ichki halqa: PC/Ishonchli, tashqi halqa: Telefon/Boshqalar)
/// - Qurilma turi belgilari (PC, Tel, IoT, Router), jonli ping nishonchasi, to'qnashuvsiz yorliqlar
/// - Sichqoncha tutilganda to'liq shisha (glass) ma'lumot kartasi + Zoom/Pan qo'llab-quvvatlashi.
/// </summary>
public sealed class LanTopologyControl : FrameworkElement
{
    private sealed record NodeHit(LanDeviceInfo Device, Point Center, double Radius);

    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _phase;
    private List<LanDeviceInfo> _devices = new();
    private List<NodeHit> _hits = new();
    private string? _hoverIp;
    private string? _selectedIp;
    private Point _mousePos;
    private bool _mouseInside;
    private double _zoom = 1.0;

    public event Action<LanDeviceInfo>? DeviceSelected;

    public LanTopologyControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) => { _phase = (_phase + 0.022) % (Math.PI * 2); InvalidateVisual(); };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start(); else _anim.Stop(); };
    }

    public void SetDevices(List<LanDeviceInfo> devices)
    {
        _devices = devices ?? new();
        InvalidateVisual();
    }

    public void SetSelectedIp(string? ip)
    {
        _selectedIp = ip;
        InvalidateVisual();
    }

    public void ResetZoom() { _zoom = 1.0; InvalidateVisual(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.15 : 0.87), 0.85, 2.2);
        InvalidateVisual();
        e.Handled = true;
        base.OnMouseWheel(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        _mousePos = p;
        _mouseInside = true;
        string? found = null;
        foreach (var h in _hits)
        {
            if ((p - h.Center).Length <= h.Radius + 7) { found = h.Device.Ip; break; }
        }
        if (found != _hoverIp) { _hoverIp = found; InvalidateVisual(); }
        else if (found != null) InvalidateVisual();
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouseInside = false;
        _hoverIp = null;
        InvalidateVisual();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ResetZoom(); return; }
        Point p = e.GetPosition(this);
        foreach (var h in _hits)
        {
            if ((p - h.Center).Length <= h.Radius + 7)
            {
                _selectedIp = h.Device.Ip;
                DeviceSelected?.Invoke(h.Device);
                InvalidateVisual();
                return;
            }
        }
        base.OnMouseLeftButtonUp(e);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 140 || h < 140) return;

        bool dark = Application.Current is App app && app.Settings.Theme == AppTheme.Dark;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Fon: mayin radar panjarasi
        Brush bg = new RadialGradientBrush(
            dark ? Color.FromRgb(0x0E, 0x17, 0x2A) : Color.FromRgb(0xF1, 0xF5, 0xF9),
            dark ? Color.FromRgb(0x09, 0x0F, 0x1D) : Color.FromRgb(0xE2, 0xE8, 0xF0));
        dc.DrawRoundedRectangle(bg, new Pen(new SolidColorBrush(dark ? Color.FromArgb(55, 56, 189, 248) : Color.FromArgb(65, 100, 116, 139)), 1),
            new Rect(0, 0, w, h), 12, 12);

        var center = new Point(w / 2, h / 2);
        double maxR = Math.Min(w, h) * 0.41 * _zoom;

        Brush prim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush sec = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush nodeBg = new SolidColorBrush(dark ? Color.FromRgb(0x13, 0x1E, 0x33) : Color.FromRgb(0xFF, 0xFF, 0xFF));

        // 3 ta radar halqasi + o'qlar
        var ringPen = new Pen(new SolidColorBrush(dark ? Color.FromArgb(40, 56, 189, 248) : Color.FromArgb(48, 71, 85, 105)), 1) { DashStyle = DashStyles.Dash };
        dc.DrawEllipse(null, ringPen, center, maxR * 0.42, maxR * 0.42);
        dc.DrawEllipse(null, ringPen, center, maxR * 0.72, maxR * 0.72);
        dc.DrawEllipse(null, ringPen, center, maxR * 0.98, maxR * 0.98);
        var axisPen = new Pen(new SolidColorBrush(dark ? Color.FromArgb(24, 148, 163, 184) : Color.FromArgb(28, 71, 85, 105)), 0.8);
        dc.DrawLine(axisPen, new Point(center.X - maxR, center.Y), new Point(center.X + maxR, center.Y));
        dc.DrawLine(axisPen, new Point(center.X, center.Y - maxR), new Point(center.X, center.Y + maxR));

        // Aylanuvchi radar skaner chizig'i va to'lqini
        if (Motion.Enabled)
        {
            double t = _phase / (Math.PI * 2);
            double rPulse = 26 + (maxR - 26) * t;
            byte a = (byte)Math.Clamp((1 - t) * 75, 0, 75);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(a, 56, 189, 248)), 1.4), center, rPulse, rPulse);

            Point sweepEnd = new(center.X + maxR * Math.Cos(_phase), center.Y + maxR * Math.Sin(_phase));
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(65, 56, 189, 248)), 1.6), center, sweepEnd);
        }

        _hits = new List<NodeHit>();
        var gw = _devices.FirstOrDefault(d => d.IsGateway);
        var others = _devices.Where(d => !d.IsGateway).Take(24).ToList();

        // Ichki halqa (8 tagacha: o'z PC + Ishonchli + PC) va tashqi halqa (qolgan barchasi)
        var innerRing = others.Where(d => d.IsSelf || d.Trusted || d.DeviceType == "PC").Take(8).ToList();
        var innerSet = innerRing.Select(x => x.Ip).ToHashSet();
        var outerRing = others.Where(d => !innerSet.Contains(d.Ip)).ToList();

        var placedLabels = new List<Rect>
        {
            new(center.X - 36, center.Y - 36, 72, 72)
        };

        void DrawRing(List<LanDeviceInfo> ring, double radius, double phaseOffset)
        {
            for (int i = 0; i < ring.Count; i++)
            {
                var dev = ring[i];
                double angle = -Math.PI / 2 + phaseOffset + (2 * Math.PI * i / Math.Max(1, ring.Count));
                var pt = new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));

                Color col = dev.IsSelf ? Color.FromRgb(0x38, 0xBD, 0xF8)
                          : dev.Trusted ? Color.FromRgb(0x10, 0xB9, 0x81)
                          : Color.FromRgb(0xF4, 0x3F, 0x5E);

                bool hi = dev.Ip == _hoverIp || dev.Ip == _selectedIp;
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(hi ? 185 : 58), col.R, col.G, col.B)), hi ? 2.0 : 1.0), center, pt);

                if (!dev.Trusted && Motion.Enabled)
                {
                    double pr = 15 + 6 * (0.5 + 0.5 * Math.Sin(_phase * 2.2 + i));
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(34, col.R, col.G, col.B)), null, pt, pr, pr);
                }

                double nr = hi ? 16 : 13;
                dc.DrawEllipse(nodeBg, new Pen(new SolidColorBrush(col), hi ? 2.5 : 1.6), pt, nr, nr);

                // Qurilma turi qisqa belgisi
                string sym = dev.DeviceType switch
                {
                    "PC" => "PC",
                    "Telefon" => "M",
                    "IoT" => "IoT",
                    "TV" => "TV",
                    "Router" => "R",
                    _ => "•"
                };
                var symFt = MakeText(sym, sym.Length > 2 ? 7.5 : 8.5, new SolidColorBrush(col), true, dpi);
                dc.DrawText(symFt, new Point(pt.X - symFt.Width / 2, pt.Y - symFt.Height / 2));

                // Ixcham, ustma-ust tushmaydigan yorliq (tashqariga yo'naltirilgan)
                string shortName = MakeCompactLabel(dev);
                var lblFt = MakeText(shortName, 9.5, hi ? Brushes.White : prim, hi, dpi);
                double bw = lblFt.Width + 10, bh = lblFt.Height + 3;
                double lx = pt.X + Math.Cos(angle) * (nr + 8) - (Math.Cos(angle) < -0.15 ? bw : Math.Cos(angle) > 0.15 ? 0 : bw / 2);
                double ly = pt.Y + Math.Sin(angle) * (nr + 8) - bh / 2;
                var rect = PlaceNonOverlapping(new Rect(lx, ly, bw, bh), w, h, placedLabels);
                if (rect.HasValue)
                {
                    var r = rect.Value;
                    placedLabels.Add(r);
                    Brush pillBg = hi
                        ? new SolidColorBrush(col)
                        : new SolidColorBrush(dark ? Color.FromArgb(200, 15, 23, 42) : Color.FromArgb(228, 255, 255, 255));
                    dc.DrawRoundedRectangle(pillBg, new Pen(new SolidColorBrush(Color.FromArgb(hi ? (byte)255 : (byte)90, col.R, col.G, col.B)), 0.9), r, 5, 5);
                    dc.DrawText(lblFt, new Point(r.X + 5, r.Y + 1.5));
                }

                _hits.Add(new NodeHit(dev, pt, nr));
            }
        }

        DrawRing(innerRing, maxR * 0.48, 0.25);
        DrawRing(outerRing, maxR * 0.86, 0.0);

        // Markaziy Router tuguni
        var gwCol = Color.FromRgb(0x38, 0xBD, 0xF8);
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(72, gwCol.R, gwCol.G, gwCol.B), Colors.Transparent), null, center, 36, 36);
        dc.DrawEllipse(nodeBg, new Pen(new SolidColorBrush(gwCol), 2.4), center, 23, 23);
        var gwTxt = MakeText("Router", 10.5, prim, true, dpi);
        dc.DrawText(gwTxt, new Point(center.X - gwTxt.Width / 2, center.Y - gwTxt.Height / 2));
        if (gw != null)
        {
            var gwIp = MakeText(gw.Ip, 9.0, sec, false, dpi);
            dc.DrawText(gwIp, new Point(center.X - gwIp.Width / 2, center.Y + 25));
            _hits.Add(new NodeHit(gw, center, 25));
        }

        // Sichqoncha tutilgan qurilma uchun batafsil shisha Tooltip kartasi
        if (_mouseInside && !string.IsNullOrEmpty(_hoverIp))
        {
            var hit = _hits.FirstOrDefault(x => x.Device.Ip == _hoverIp);
            if (hit != null) DrawHoverCard(dc, hit.Device, w, h, dpi);
        }
    }

    private static string MakeCompactLabel(LanDeviceInfo dev)
    {
        string raw = !string.IsNullOrWhiteSpace(dev.CustomName) ? dev.CustomName
                   : !string.IsNullOrWhiteSpace(dev.Hostname) ? dev.Hostname
                   : (dev.Vendor != "Unknown" && !dev.Vendor.StartsWith("Shaxsiy") ? dev.Vendor : "." + dev.Ip.Split('.').LastOrDefault());
        if (raw.Length > 12) raw = raw[..11] + "…";
        return dev.PingMs >= 0 ? $"{raw} · {dev.PingMs}ms" : raw;
    }

    private static Rect? PlaceNonOverlapping(Rect ideal, double w, double h, List<Rect> placed)
    {
        double[] dx = { 0, 0, 0, 14, -14, 0, 26, -26 };
        double[] dy = { 0, -16, 16, 0, 0, -30, -16, 16 };
        for (int i = 0; i < dx.Length; i++)
        {
            double x = Math.Clamp(ideal.X + dx[i], 6, Math.Max(6, w - ideal.Width - 6));
            double y = Math.Clamp(ideal.Y + dy[i], 6, Math.Max(6, h - ideal.Height - 6));
            var r = new Rect(x, y, ideal.Width, ideal.Height);
            if (!placed.Any(p => p.IntersectsWith(r))) return r;
        }
        return null; // juda tiqilinch bo'lsa yorliqni yashiramiz (hover da to'liq chiqadi!)
    }

    private void DrawHoverCard(DrawingContext dc, LanDeviceInfo d, double w, double h, double dpi)
    {
        var lines = new List<(string Text, Brush Brush, bool Bold)>
        {
            ($"{d.DisplayName}  [{d.DeviceType}]", Brushes.White, true),
            (d.Trusted ? "✓ Ishonchli qurilma" : "⚠ Noma'lum / Tekshirilmagan qurilma",
                new SolidColorBrush(d.Trusted ? Color.FromRgb(0x34, 0xD3, 0x99) : Color.FromRgb(0xFB, 0x71, 0x85)), true),
            ($"IP: {d.Ip}   ·   Ping: {(d.PingMs >= 0 ? $"{d.PingMs} ms" : "—")}", new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)), false),
            ($"MAC: {d.Mac}", new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)), false),
            ($"Ishlab chiqaruvchi: {d.Vendor}", new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)), false),
        };
        if (!string.IsNullOrEmpty(d.OsGuess))
            lines.Add(($"Tizim taxmini: {d.OsGuess} (TTL {(d.Ttl > 0 ? d.Ttl.ToString() : "—")})", new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)), false));

        var fts = lines.Select(l => MakeText(l.Text, l.Bold ? 11 : 10.2, l.Brush, l.Bold, dpi)).ToList();
        double tw = fts.Max(f => f.Width) + 22;
        double th = fts.Sum(f => f.Height + 2) + 14;
        double tx = _mousePos.X + 14;
        double ty = _mousePos.Y + 14;
        if (tx + tw > w - 8) tx = Math.Max(8, _mousePos.X - tw - 14);
        if (ty + th > h - 8) ty = Math.Max(8, _mousePos.Y - th - 14);

        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(242, 11, 17, 30)),
            new Pen(new SolidColorBrush(Color.FromArgb(180, 56, 189, 248)), 1.2),
            new Rect(tx, ty, tw, th), 10, 10);
        double cy = ty + 7;
        foreach (var ft in fts)
        {
            dc.DrawText(ft, new Point(tx + 11, cy));
            cy += ft.Height + 2;
        }
    }

    private static FormattedText MakeText(string s, double size, Brush b, bool bold, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, b, dpi);
}
