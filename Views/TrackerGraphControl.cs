using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>#21 Ilovalar/Saytlar -> Treker va Telemetriya tarmoqlari bog'lanish grafigi.</summary>
public sealed class TrackerGraphControl : FrameworkElement
{
    private List<TrackerGraphLink> _links = new();

    public TrackerGraphControl() => ClipToBounds = true;

    public void SetLinks(List<TrackerGraphLink> links)
    {
        _links = links ?? new();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 140 || h < 80) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        if (_links.Count == 0)
        {
            var ft = MakeText("Hozircha treker bog'lanishlari qayd etilmagan.", 12, muted, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        var leftNodes = _links.Select(l => l.SourceAppOrSite).Distinct().Take(8).ToList();
        var rightNodes = _links.Select(l => l.TrackerNetwork).Distinct().Take(6).ToList();

        double lx = 12, rx = w - 165;
        double lw = 130, rw = 152;
        var lPos = new Dictionary<string, Point>();
        var rPos = new Dictionary<string, Point>();

        for (int i = 0; i < leftNodes.Count; i++)
        {
            double y = 24 + (h - 36) * (i + 0.5) / Math.Max(1, leftNodes.Count);
            lPos[leftNodes[i]] = new Point(lx + lw, y);
        }
        for (int i = 0; i < rightNodes.Count; i++)
        {
            double y = 24 + (h - 36) * (i + 0.5) / Math.Max(1, rightNodes.Count);
            rPos[rightNodes[i]] = new Point(rx, y);
        }

        dc.DrawText(MakeText("ILOVA / SAYT", 10, muted, true), new Point(lx, 4));
        dc.DrawText(MakeText("TREKER / TELEMETRIYA", 10, muted, true), new Point(rx, 4));

        long maxH = Math.Max(1, _links.Max(l => l.HitsOrBytes));
        Color lineCol = mono ? Color.FromRgb(200, 200, 200) : Color.FromRgb(244, 63, 94);

        foreach (var l in _links)
        {
            if (!lPos.TryGetValue(l.SourceAppOrSite, out var p1) || !rPos.TryGetValue(l.TrackerNetwork, out var p2)) continue;
            double thick = Math.Clamp((double)l.HitsOrBytes / maxH * 5.0, 1.2, 5.5);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(135, lineCol.R, lineCol.G, lineCol.B)), thick);
            double dx = (p2.X - p1.X) * 0.45;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(p1, false, false);
                ctx.BezierTo(new Point(p1.X + dx, p1.Y), new Point(p2.X - dx, p2.Y), p2, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }

        var leftBg = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(50, 100, 116, 139));
        var rightBg = mono ? leftBg : new SolidColorBrush(Color.FromArgb(55, 244, 63, 94));
        var rightBorder = mono ? new Pen(muted, 1) : new Pen(new SolidColorBrush(Color.FromRgb(244, 63, 94)), 1);

        foreach (var n in leftNodes)
        {
            var p = lPos[n];
            dc.DrawRoundedRectangle(leftBg, new Pen(muted, 0.8), new Rect(lx, p.Y - 11, lw, 22), 6, 6);
            var ft = MakeText(n, 10.5, textBrush, true, lw - 12);
            dc.DrawText(ft, new Point(lx + 7, p.Y - ft.Height / 2));
        }
        foreach (var n in rightNodes)
        {
            var p = rPos[n];
            dc.DrawRoundedRectangle(rightBg, rightBorder, new Rect(rx, p.Y - 11, rw, 22), 6, 6);
            var ft = MakeText(n, 10.5, textBrush, true, rw - 12);
            dc.DrawText(ft, new Point(rx + 7, p.Y - ft.Height / 2));
        }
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
