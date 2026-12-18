using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record SankeyLink(string Left, string Middle, string Right, double Value);

/// <summary>#3 Ko'p qatlamli Sankey oqim diagrammasi (Ilova -> Platforma -> Sayt/Manzil).</summary>
public sealed class SankeyFlowControl : FrameworkElement
{
    private List<SankeyLink> _links = new();

    private static readonly Color[] Palette =
    {
        Color.FromRgb(56, 189, 248), Color.FromRgb(16, 185, 129), Color.FromRgb(251, 146, 60),
        Color.FromRgb(168, 85, 247), Color.FromRgb(244, 63, 94), Color.FromRgb(234, 179, 8)
    };

    public SankeyFlowControl() => ClipToBounds = true;

    public void SetLinks(List<SankeyLink> links)
    {
        _links = links.Where(l => l.Value > 0).OrderByDescending(l => l.Value).Take(10).ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 60) return;

        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var mutedBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        bool mono = ThemeManager.IsMonochrome;

        if (_links.Count == 0)
        {
            var ft = MakeText("Sankey oqimi uchun jonli ilova-platforma trafigi kutilmoqda...", 12.5, mutedBrush, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        // Column X positions
        double pad = 16;
        double col1 = pad;
        double col2 = w * 0.45;
        double col3 = w - pad - 110;
        double nodeW = 10;

        // Column headers
        dc.DrawText(MakeText("ILOVA", 10, mutedBrush, true), new Point(col1, 4));
        dc.DrawText(MakeText("PLATFORMA", 10, mutedBrush, true), new Point(col2, 4));
        dc.DrawText(MakeText("MANZIL / HOLAT", 10, mutedBrush, true), new Point(col3, 4));

        var leftGroups = _links.GroupBy(l => l.Left).Select(g => (Name: g.Key, Val: g.Sum(x => x.Value))).OrderByDescending(x => x.Val).ToList();
        var midGroups = _links.GroupBy(l => l.Middle).Select(g => (Name: g.Key, Val: g.Sum(x => x.Value))).OrderByDescending(x => x.Val).ToList();
        var rightGroups = _links.GroupBy(l => l.Right).Select(g => (Name: g.Key, Val: g.Sum(x => x.Value))).OrderByDescending(x => x.Val).ToList();

        var lPos = LayoutColumn(leftGroups, col1, 24, h - 32);
        var mPos = LayoutColumn(midGroups, col2, 24, h - 32);
        var rPos = LayoutColumn(rightGroups, col3, 24, h - 32);

        double maxVal = Math.Max(1, _links.Max(l => l.Value));

        // Draw smooth Bezier ribbons
        for (int i = 0; i < _links.Count; i++)
        {
            var l = _links[i];
            Color c = mono ? Color.FromRgb(180, 180, 180) : Palette[i % Palette.Length];
            double thick = Math.Clamp(l.Value / maxVal * 16.0, 2.0, 18.0);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(115, c.R, c.G, c.B)), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

            if (lPos.TryGetValue(l.Left, out var lp) && mPos.TryGetValue(l.Middle, out var mp))
                DrawCurve(dc, new Point(lp.Right + nodeW, lp.MidY), new Point(mp.Left, mp.MidY), pen);
            if (mPos.TryGetValue(l.Middle, out mp) && rPos.TryGetValue(l.Right, out var rp))
                DrawCurve(dc, new Point(mp.Right + nodeW, mp.MidY), new Point(rp.Left, rp.MidY), pen);
        }

        // Draw nodes & labels
        DrawNodes(dc, leftGroups, lPos, nodeW, textBrush, mono, true);
        DrawNodes(dc, midGroups, mPos, nodeW, textBrush, mono, true);
        DrawNodes(dc, rightGroups, rPos, nodeW, textBrush, mono, false);
    }

    private static Dictionary<string, (double Left, double Right, double Top, double Height, double MidY)> LayoutColumn(
        List<(string Name, double Val)> items, double x, double top, double availH)
    {
        var map = new Dictionary<string, (double, double, double, double, double)>();
        double total = Math.Max(1, items.Sum(i => i.Val));
        double gap = 6;
        double usable = Math.Max(20, availH - gap * Math.Max(0, items.Count - 1));
        double y = top;
        foreach (var (name, val) in items)
        {
            double nh = Math.Max(14, usable * (val / total));
            map[name] = (x, x, y, nh, y + nh / 2);
            y += nh + gap;
        }
        return map;
    }

    private void DrawNodes(DrawingContext dc, List<(string Name, double Val)> items,
        Dictionary<string, (double Left, double Right, double Top, double Height, double MidY)> pos,
        double nodeW, Brush textBrush, bool mono, bool labelRight)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var (name, _) = items[i];
            if (!pos.TryGetValue(name, out var p)) continue;
            Color c = mono ? Color.FromRgb(220, 220, 220) : Palette[i % Palette.Length];
            dc.DrawRoundedRectangle(new SolidColorBrush(c), null, new Rect(p.Left, p.Top, nodeW, p.Height), 3, 3);
            var ft = MakeText(name, 11, textBrush, true, 120);
            double tx = labelRight ? p.Left + nodeW + 6 : p.Left + nodeW + 6;
            dc.DrawText(ft, new Point(tx, p.MidY - ft.Height / 2));
        }
    }

    private static void DrawCurve(DrawingContext dc, Point p1, Point p2, Pen pen)
    {
        double dx = (p2.X - p1.X) * 0.5;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p1, false, false);
            ctx.BezierTo(new Point(p1.X + dx, p1.Y), new Point(p2.X - dx, p2.Y), p2, true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    private FormattedText MakeText(string s, double size, Brush b, bool bold, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxW > 8) { ft.MaxTextWidth = maxW; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxLineCount = 1; }
        return ft;
    }
}
