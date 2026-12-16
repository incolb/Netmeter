using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Interaktiv Yulduzsimon LAN Radar Topologiyasi:
/// Markazda Router, atrofida pulsatsiyali orbitada barcha tarmoq qurilmalari.
/// Ishonchli = zumrad, o'z PC = ko'k, begona qurilma = pulsatsiyali qizil!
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

    public event Action<LanDeviceInfo>? DeviceSelected;

    public LanTopologyControl()
    {
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) => { _phase = (_phase + 0.025) % (Math.PI * 2); InvalidateVisual(); };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start(); else _anim.Stop(); };
    }

    public void SetDevices(List<LanDeviceInfo> devices)
    {
        _devices = devices;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        string? found = null;
        foreach (var h in _hits)
        {
            if ((p - h.Center).Length <= h.Radius + 8) { found = h.Device.Ip; break; }
        }
        if (found != _hoverIp) { _hoverIp = found; InvalidateVisual(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _hoverIp = null; InvalidateVisual(); base.OnMouseLeave(e); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        foreach (var h in _hits)
        {
            if ((p - h.Center).Length <= h.Radius + 8)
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
        if (w < 120 || h < 120) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var center = new Point(w / 2, h / 2);
        double maxR = Math.Min(w, h) * 0.42;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        Brush prim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush sec = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush cardBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(60, 20, 30, 50));

        // Radar orbit halqalari
        var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(35, 56, 189, 248)), 1) { DashStyle = DashStyles.Dash };
        dc.DrawEllipse(null, ringPen, center, maxR * 0.55, maxR * 0.55);
        dc.DrawEllipse(null, ringPen, center, maxR * 0.92, maxR * 0.92);

        // Pulsatsiyali radar to'lqini
        if (Motion.Enabled)
        {
            double t = _phase / (Math.PI * 2);
            double rPulse = 24 + (maxR - 24) * t;
            byte a = (byte)Math.Clamp((1 - t) * 85, 0, 85);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(a, 56, 189, 248)), 1.5), center, rPulse, rPulse);
        }

        _hits = new List<NodeHit>();
        var gw = _devices.FirstOrDefault(d => d.IsGateway);
        var others = _devices.Where(d => !d.IsGateway).Take(16).ToList();

        // Atrofdagi qurilmalar
        for (int i = 0; i < others.Count; i++)
        {
            var dev = others[i];
            double angle = -Math.PI / 2 + (2 * Math.PI * i / Math.Max(1, others.Count));
            double dist = others.Count > 10 && i % 2 == 1 ? maxR * 0.64 : maxR * 0.88;
            var pt = new Point(center.X + dist * Math.Cos(angle), center.Y + dist * Math.Sin(angle));

            Color col = dev.IsSelf ? Color.FromRgb(0x38, 0xBD, 0xF8)
                      : dev.Trusted ? Color.FromRgb(0x10, 0xB9, 0x81)
                      : Color.FromRgb(0xF4, 0x3F, 0x5E); // Begona qurilma!

            bool hi = dev.Ip == _hoverIp || dev.Ip == _selectedIp;
            dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(hi ? 170 : 65), col.R, col.G, col.B)), hi ? 2.0 : 1.2), center, pt);

            if (!dev.Trusted && Motion.Enabled)
            {
                double pr = 16 + 7 * (0.5 + 0.5 * Math.Sin(_phase * 2 + i));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, col.R, col.G, col.B)), null, pt, pr, pr);
            }

            double nr = hi ? 17 : 14;
            dc.DrawEllipse(cardBg, new Pen(new SolidColorBrush(col), hi ? 2.4 : 1.6), pt, nr, nr);
            dc.DrawEllipse(new SolidColorBrush(col), null, pt, 5, 5);

            string lbl = dev.DisplayName.Length > 14 ? dev.DisplayName[..13] + "…" : dev.DisplayName;
            var ft = new FormattedText(lbl, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, hi ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
                10.5, prim, dpi);
            dc.DrawText(ft, new Point(pt.X - ft.Width / 2, pt.Y + nr + 3));

            _hits.Add(new NodeHit(dev, pt, nr));
        }

        // Markaziy Router tuguni
        var gwCol = Color.FromRgb(0x38, 0xBD, 0xF8);
        dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(70, gwCol.R, gwCol.G, gwCol.B), Colors.Transparent), null, center, 38, 38);
        dc.DrawEllipse(cardBg, new Pen(new SolidColorBrush(gwCol), 2.2), center, 24, 24);
        var gwTxt = new FormattedText("Router", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 10.5, prim, dpi);
        dc.DrawText(gwTxt, new Point(center.X - gwTxt.Width / 2, center.Y - gwTxt.Height / 2));
        if (gw != null)
        {
            var gwIp = new FormattedText(gw.Ip, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9.5, sec, dpi);
            dc.DrawText(gwIp, new Point(center.X - gwIp.Width / 2, center.Y + 27));
            _hits.Add(new NodeHit(gw, center, 26));
        }
    }
}
