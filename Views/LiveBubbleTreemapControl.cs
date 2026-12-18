using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record BubbleItem(string Name, string Subtitle, double Value, string DisplaySpeed, bool Blocked);

/// <summary>#2 Real-vaqt Trafik Pufakchalari (Bubbles) va Treemap vizualizatsiyasi.</summary>
public sealed class LiveBubbleTreemapControl : FrameworkElement
{
    private List<BubbleItem> _items = new();
    private readonly List<(Rect Box, Point Center, double Radius, BubbleItem Item)> _hits = new();
    private int _hoverIdx = -1;
    private bool _treemapMode;

    public bool TreemapMode
    {
        get => _treemapMode;
        set { _treemapMode = value; InvalidateVisual(); }
    }

    public event Action<string>? ItemClicked;

    private static readonly Color[] Palette =
    {
        Color.FromRgb(56, 189, 248), Color.FromRgb(16, 185, 129), Color.FromRgb(251, 146, 60),
        Color.FromRgb(168, 85, 247), Color.FromRgb(244, 63, 94), Color.FromRgb(234, 179, 8),
        Color.FromRgb(59, 130, 246), Color.FromRgb(20, 184, 166), Color.FromRgb(236, 72, 153)
    };

    public LiveBubbleTreemapControl()
    {
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    public void SetItems(List<BubbleItem> items)
    {
        _items = items.Where(i => i.Value > 0).OrderByDescending(i => i.Value).Take(16).ToList();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        int found = -1;
        for (int i = 0; i < _hits.Count; i++)
        {
            if (_treemapMode ? _hits[i].Box.Contains(p) : (p - _hits[i].Center).Length <= _hits[i].Radius)
            { found = i; break; }
        }
        if (found != _hoverIdx) { _hoverIdx = found; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIdx != -1) { _hoverIdx = -1; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_hoverIdx >= 0 && _hoverIdx < _hits.Count)
            ItemClicked?.Invoke(_hits[_hoverIdx].Item.Name);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        _hits.Clear();

        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var mutedBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        bool mono = ThemeManager.IsMonochrome;

        if (_items.Count == 0)
        {
            var ft = MakeText("Faol jonli trafik kutilmoqda...", 13, mutedBrush, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        double total = Math.Max(1, _items.Sum(i => i.Value));

        if (_treemapMode)
            RenderTreemap(dc, w, h, total, textBrush, mono);
        else
            RenderBubbles(dc, w, h, total, textBrush, mono);
    }

    private void RenderTreemap(DrawingContext dc, double w, double h, double total, Brush textBrush, bool mono)
    {
        Rect rem = new(4, 4, w - 8, h - 8);
        double remVal = total;

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (rem.Width < 12 || rem.Height < 12) break;
            double frac = Math.Clamp(item.Value / Math.Max(1, remVal), 0.06, 1.0);
            Rect box;
            if (i == _items.Count - 1)
            {
                box = rem;
            }
            else if (rem.Width >= rem.Height)
            {
                double bw = Math.Max(28, rem.Width * frac);
                box = new Rect(rem.X, rem.Y, Math.Min(bw, rem.Width), rem.Height);
                rem = new Rect(rem.X + box.Width + 4, rem.Y, Math.Max(0, rem.Width - box.Width - 4), rem.Height);
            }
            else
            {
                double bh = Math.Max(24, rem.Height * frac);
                box = new Rect(rem.X, rem.Y, rem.Width, Math.Min(bh, rem.Height));
                rem = new Rect(rem.X, rem.Y + box.Height + 4, rem.Width, Math.Max(0, rem.Height - box.Height - 4));
            }
            remVal -= item.Value;
            _hits.Add((box, new Point(box.X + box.Width / 2, box.Y + box.Height / 2), 0, item));

            Color c = PickColor(i, item.Blocked, mono);
            bool hov = i == _hoverIdx;
            var fill = new SolidColorBrush(Color.FromArgb((byte)(hov ? 215 : 155), c.R, c.G, c.B));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(hov ? 255 : 190), c.R, c.G, c.B)), hov ? 2 : 1);
            dc.DrawRoundedRectangle(fill, pen, box, 10, 10);

            if (box.Width > 54 && box.Height > 32)
            {
                var nameFt = MakeText(item.Name, box.Width > 110 ? 12.5 : 10.5, Brushes.White, true, box.Width - 14);
                dc.DrawText(nameFt, new Point(box.X + 8, box.Y + 7));
                if (box.Height > 50)
                {
                    var spdFt = MakeText(item.DisplaySpeed, 11, new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), false, box.Width - 14);
                    dc.DrawText(spdFt, new Point(box.X + 8, box.Y + 25));
                }
            }
        }
    }

    private void RenderBubbles(DrawingContext dc, double w, double h, double total, Brush textBrush, bool mono)
    {
        double maxR = Math.Min(w, h) * 0.27;
        double minR = 24;
        var placed = new List<(Point C, double R)>();
        double cx0 = w / 2, cy0 = h / 2;

        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            double ratio = Math.Sqrt(item.Value / total);
            double r = Math.Clamp(minR + ratio * (maxR - minR) * 1.45, minR, maxR);

            Point c = new(cx0, cy0);
            if (i > 0)
            {
                bool ok = false;
                for (double dist = r + 8; dist < Math.Max(w, h) && !ok; dist += 6)
                {
                    for (int step = 0; step < 36 && !ok; step++)
                    {
                        double ang = step * (Math.PI * 2 / 36) + i * 0.7;
                        var cand = new Point(cx0 + Math.Cos(ang) * dist * 1.25, cy0 + Math.Sin(ang) * dist * 0.85);
                        if (cand.X - r < 4 || cand.X + r > w - 4 || cand.Y - r < 4 || cand.Y + r > h - 4) continue;
                        if (placed.All(p => (cand - p.C).Length >= r + p.R + 5))
                        { c = cand; ok = true; }
                    }
                }
            }
            placed.Add((c, r));
            _hits.Add((new Rect(c.X - r, c.Y - r, r * 2, r * 2), c, r, item));

            Color col = PickColor(i, item.Blocked, mono);
            bool hov = i == _hoverIdx;
            var grad = new RadialGradientBrush(
                Color.FromArgb((byte)(hov ? 235 : 190), col.R, col.G, col.B),
                Color.FromArgb((byte)(hov ? 175 : 115), col.R, col.G, col.B));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(hov ? 255 : 200), col.R, col.G, col.B)), hov ? 2.4 : 1.2);
            dc.DrawEllipse(grad, pen, c, r, r);

            var nameFt = MakeText(item.Name, r > 44 ? 12 : 10, Brushes.White, true, r * 1.75);
            dc.DrawText(nameFt, new Point(c.X - nameFt.Width / 2, c.Y - (r > 36 ? 13 : nameFt.Height / 2)));
            if (r > 36)
            {
                var spdFt = MakeText(item.DisplaySpeed, 10, new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), false, r * 1.75);
                dc.DrawText(spdFt, new Point(c.X - spdFt.Width / 2, c.Y + 3));
            }
        }
    }

    private static Color PickColor(int i, bool blocked, bool mono)
    {
        if (blocked) return Color.FromRgb(239, 68, 68);
        if (mono)
        {
            byte g = (byte)Math.Clamp(225 - i * 18, 70, 225);
            return Color.FromRgb(g, g, g);
        }
        return Palette[i % Palette.Length];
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
