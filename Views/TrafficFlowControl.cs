using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Interaktiv Jonli Tarmoq Oqimi (Sankey/Bezier):
/// [This PC] ===> [Faol Ilovalar] ===> [Port / Protokol / Manzil]
/// Jonli harakatlanuvchi zarrachalar + hover highlight + tugunni bosib filtrlash.
/// </summary>
public sealed class TrafficFlowControl : FrameworkElement
{
    private sealed record FlowAppNode(string Name, int ConnCount, Color Color, Rect Bounds);
    private sealed record FlowTargetNode(string Label, int ConnCount, Rect Bounds);
    private sealed record FlowEdge(int AppIdx, int TargetIdx, int Weight);

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x38, 0xBD, 0xF8),
        Color.FromRgb(0x34, 0xD3, 0x99),
        Color.FromRgb(0xA7, 0x8B, 0xFA),
        Color.FromRgb(0xFB, 0x92, 0x3C),
        Color.FromRgb(0xF4, 0x72, 0xB6),
        Color.FromRgb(0xFB, 0xBF, 0x24),
        Color.FromRgb(0x2D, 0xD4, 0xBF),
        Color.FromRgb(0x60, 0xA5, 0xFA),
    };

    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private double _phase;
    private List<ActiveConnection> _connections = new();
    private List<FlowAppNode> _appNodes = new();
    private List<FlowTargetNode> _targetNodes = new();
    private List<FlowEdge> _edges = new();
    private int _hoverAppIdx = -1;
    private int _hoverTargetIdx = -1;

    public event Action<string>? NodeClicked;

    public TrafficFlowControl()
    {
        Cursor = Cursors.Hand;
        _anim.Tick += (_, _) =>
        {
            _phase = (_phase + 0.014) % 1.0;
            InvalidateVisual();
        };
        Loaded += (_, _) => { if (Motion.Enabled) _anim.Start(); };
        Unloaded += (_, _) => _anim.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && IsLoaded && Motion.Enabled) _anim.Start();
            else _anim.Stop();
        };
    }

    public void UpdateConnections(List<ActiveConnection> connections)
    {
        _connections = connections;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        Point p = e.GetPosition(this);
        int ha = -1, ht = -1;
        for (int i = 0; i < _appNodes.Count; i++)
            if (_appNodes[i].Bounds.Contains(p)) { ha = i; break; }
        if (ha < 0)
        {
            for (int i = 0; i < _targetNodes.Count; i++)
                if (_targetNodes[i].Bounds.Contains(p)) { ht = i; break; }
        }
        if (ha != _hoverAppIdx || ht != _hoverTargetIdx)
        {
            _hoverAppIdx = ha;
            _hoverTargetIdx = ht;
            InvalidateVisual();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hoverAppIdx != -1 || _hoverTargetIdx != -1)
        {
            _hoverAppIdx = -1;
            _hoverTargetIdx = -1;
            InvalidateVisual();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(this);
        foreach (var n in _appNodes)
        {
            if (n.Bounds.Contains(p)) { NodeClicked?.Invoke(n.Name); return; }
        }
        foreach (var t in _targetNodes)
        {
            if (t.Bounds.Contains(p))
            {
                string key = t.Label.Split(' ')[0].TrimStart(':');
                NodeClicked?.Invoke(key);
                return;
            }
        }
        base.OnMouseLeftButtonUp(e);
    }

    private static string TargetBucket(ActiveConnection c)
    {
        if (c.RemotePort == 443) return "HTTPS :443";
        if (c.RemotePort == 80) return "HTTP :80";
        if (c.RemotePort == 53) return "DNS :53";
        if (c.RemotePort == 22) return "SSH :22";
        if (c.RemotePort == 3389) return "RDP :3389";
        if (c.RemotePort is 3478 or 19302) return "STUN/Voice";
        if (c.Protocol == "UDP" && c.RemotePort == 0) return "UDP Local";
        if (c.State == "LISTEN") return "Listening";
        if (c.RemoteAddress is "127.0.0.1" or "::1" or "0.0.0.0" or "*") return "Localhost";
        return c.RemotePort > 0 ? $":{c.RemotePort} ({c.Protocol})" : c.Protocol;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 200 || h < 140) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        Brush textPrim = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush textSec = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Brush cardBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
        Brush borderBrush = TryFindResource("CardBorder") as Brush ?? Brushes.Gray;

        var active = _connections.Where(c => c.State != "LISTEN").ToList();
        if (active.Count == 0) active = _connections;
        if (active.Count == 0)
        {
            var empty = MakeText(Loc.T("conn_empty"), 13, textSec, dpi, false);
            dc.DrawText(empty, new Point((w - empty.Width) / 2, (h - empty.Height) / 2));
            return;
        }

        // Top 8 apps & Top 8 target buckets
        var topApps = active
            .GroupBy(c => string.IsNullOrWhiteSpace(c.ProcessName) ? "System" : c.ProcessName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .ToList();

        var appSet = topApps.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scoped = active.Where(c => appSet.Contains(string.IsNullOrWhiteSpace(c.ProcessName) ? "System" : c.ProcessName)).ToList();

        var topTargets = scoped
            .GroupBy(TargetBucket)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .ToList();

        var targetIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < topTargets.Count; i++) targetIndex[topTargets[i].Key] = i;

        double padX = 22, padY = 26;
        double pcW = 112, pcH = 74;
        double appW = Math.Clamp(w * 0.24, 145, 210);
        double tgtW = Math.Clamp(w * 0.23, 140, 200);

        var pcRect = new Rect(padX, (h - pcH) / 2, pcW, pcH);
        double appX = (w - appW) / 2;
        double tgtX = w - padX - tgtW;

        // App node bounds
        _appNodes = new List<FlowAppNode>();
        double appGap = 8;
        double appNodeH = Math.Min(42, Math.Max(26, (h - padY * 2 - appGap * (topApps.Count - 1)) / Math.Max(1, topApps.Count)));
        double appTotalH = topApps.Count * appNodeH + Math.Max(0, topApps.Count - 1) * appGap;
        double appStartY = (h - appTotalH) / 2;
        for (int i = 0; i < topApps.Count; i++)
        {
            var r = new Rect(appX, appStartY + i * (appNodeH + appGap), appW, appNodeH);
            _appNodes.Add(new FlowAppNode(topApps[i].Key, topApps[i].Count(), Palette[i % Palette.Length], r));
        }

        // Target node bounds
        _targetNodes = new List<FlowTargetNode>();
        double tgtNodeH = Math.Min(42, Math.Max(26, (h - padY * 2 - appGap * (topTargets.Count - 1)) / Math.Max(1, topTargets.Count)));
        double tgtTotalH = topTargets.Count * tgtNodeH + Math.Max(0, topTargets.Count - 1) * appGap;
        double tgtStartY = (h - tgtTotalH) / 2;
        for (int i = 0; i < topTargets.Count; i++)
        {
            var r = new Rect(tgtX, tgtStartY + i * (tgtNodeH + appGap), tgtW, tgtNodeH);
            _targetNodes.Add(new FlowTargetNode(topTargets[i].Key, topTargets[i].Count(), r));
        }

        // Edges
        _edges = new List<FlowEdge>();
        for (int ai = 0; ai < topApps.Count; ai++)
        {
            foreach (var grp in topApps[ai].GroupBy(TargetBucket))
            {
                if (targetIndex.TryGetValue(grp.Key, out int ti))
                    _edges.Add(new FlowEdge(ai, ti, grp.Count()));
            }
        }

        int maxAppW = Math.Max(1, _appNodes.Max(n => n.ConnCount));
        int maxEdgeW = Math.Max(1, _edges.Count > 0 ? _edges.Max(e => e.Weight) : 1);

        // 1) PC -> App curves
        for (int i = 0; i < _appNodes.Count; i++)
        {
            var node = _appNodes[i];
            bool dim = (_hoverAppIdx >= 0 && _hoverAppIdx != i) || (_hoverTargetIdx >= 0 && !_edges.Any(e => e.AppIdx == i && e.TargetIdx == _hoverTargetIdx));
            double thick = 1.6 + (node.ConnCount / (double)maxAppW) * 5.0;
            var p0 = new Point(pcRect.Right, pcRect.Top + pcRect.Height / 2);
            var p3 = new Point(node.Bounds.Left, node.Bounds.Top + node.Bounds.Height / 2);
            DrawFlowCurve(dc, p0, p3, node.Color, thick, dim, (_phase + i * 0.13) % 1.0);
        }

        // 2) App -> Target curves
        for (int idx = 0; idx < _edges.Count; idx++)
        {
            var e = _edges[idx];
            var an = _appNodes[e.AppIdx];
            var tn = _targetNodes[e.TargetIdx];
            bool dim = (_hoverAppIdx >= 0 && _hoverAppIdx != e.AppIdx) || (_hoverTargetIdx >= 0 && _hoverTargetIdx != e.TargetIdx);
            double thick = 1.4 + (e.Weight / (double)maxEdgeW) * 4.5;
            var p0 = new Point(an.Bounds.Right, an.Bounds.Top + an.Bounds.Height / 2);
            var p3 = new Point(tn.Bounds.Left, tn.Bounds.Top + tn.Bounds.Height / 2);
            DrawFlowCurve(dc, p0, p3, an.Color, thick, dim, (_phase + idx * 0.17 + 0.3) % 1.0);
        }

        // 3) Draw PC Node
        var pcAccent = Color.FromRgb(0x38, 0xBD, 0xF8);
        dc.DrawRoundedRectangle(cardBg, new Pen(new SolidColorBrush(Color.FromArgb(140, pcAccent.R, pcAccent.G, pcAccent.B)), 1.6), pcRect, 14, 14);
        var pcTitle = MakeText("This PC", 13.5, textPrim, dpi, true);
        var pcSub = MakeText($"{active.Count} active", 11, textSec, dpi, false);
        dc.DrawText(pcTitle, new Point(pcRect.Left + (pcRect.Width - pcTitle.Width) / 2, pcRect.Top + 17));
        dc.DrawText(pcSub, new Point(pcRect.Left + (pcRect.Width - pcSub.Width) / 2, pcRect.Top + 39));

        // 4) Draw App Nodes
        for (int i = 0; i < _appNodes.Count; i++)
        {
            var n = _appNodes[i];
            bool hi = _hoverAppIdx == i;
            var stroke = new Pen(new SolidColorBrush(Color.FromArgb((byte)(hi ? 230 : 120), n.Color.R, n.Color.G, n.Color.B)), hi ? 1.8 : 1.1);
            dc.DrawRoundedRectangle(cardBg, stroke, n.Bounds, 10, 10);
            dc.DrawRoundedRectangle(new SolidColorBrush(n.Color), null, new Rect(n.Bounds.Left + 4, n.Bounds.Top + 6, 4, n.Bounds.Height - 12), 2, 2);

            var nameTxt = MakeText(Truncate(n.Name, 17), 12, textPrim, dpi, true);
            var cntTxt = MakeText(n.ConnCount.ToString(), 11, new SolidColorBrush(n.Color), dpi, true);
            dc.DrawText(nameTxt, new Point(n.Bounds.Left + 15, n.Bounds.Top + (n.Bounds.Height - nameTxt.Height) / 2));
            dc.DrawText(cntTxt, new Point(n.Bounds.Right - cntTxt.Width - 10, n.Bounds.Top + (n.Bounds.Height - cntTxt.Height) / 2));
        }

        // 5) Draw Target Nodes
        for (int i = 0; i < _targetNodes.Count; i++)
        {
            var t = _targetNodes[i];
            bool hi = _hoverTargetIdx == i;
            dc.DrawRoundedRectangle(cardBg, new Pen(hi ? textPrim : borderBrush, hi ? 1.6 : 1), t.Bounds, 10, 10);
            var lbl = MakeText(Truncate(t.Label, 16), 11.5, textPrim, dpi, true);
            var cnt = MakeText(t.ConnCount.ToString(), 11, textSec, dpi, false);
            dc.DrawText(lbl, new Point(t.Bounds.Left + 12, t.Bounds.Top + (t.Bounds.Height - lbl.Height) / 2));
            dc.DrawText(cnt, new Point(t.Bounds.Right - cnt.Width - 10, t.Bounds.Top + (t.Bounds.Height - cnt.Height) / 2));
        }
    }

    private static void DrawFlowCurve(DrawingContext dc, Point p0, Point p3, Color color, double thickness, bool dim, double t)
    {
        double dx = (p3.X - p0.X) * 0.48;
        var p1 = new Point(p0.X + dx, p0.Y);
        var p2 = new Point(p3.X - dx, p3.Y);

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(p0, false, false);
            g.BezierTo(p1, p2, p3, true, false);
        }
        geo.Freeze();

        byte alpha = (byte)(dim ? 22 : 95);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B)), thickness), geo);

        // Harakatlanuvchi nur zarrachasi
        if (!dim && Motion.Enabled)
        {
            Point pt = EvalCubic(p0, p1, p2, p3, t);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(75, color.R, color.G, color.B)), null, pt, 5.5, 5.5);
            dc.DrawEllipse(new SolidColorBrush(color), null, pt, 2.5, 2.5);
        }
    }

    private static Point EvalCubic(Point p0, Point p1, Point p2, Point p3, double t)
    {
        double u = 1 - t;
        double tt = t * t, uu = u * u;
        double uuu = uu * u, ttt = tt * t;
        double x = uuu * p0.X + 3 * uu * t * p1.X + 3 * u * tt * p2.X + ttt * p3.X;
        double y = uuu * p0.Y + 3 * uu * t * p1.Y + 3 * u * tt * p2.Y + ttt * p3.Y;
        return new Point(x, y);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static FormattedText MakeText(string text, double size, Brush brush, double dpi, bool bold) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, brush, dpi);
}
