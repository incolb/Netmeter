using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record CityBuilding(string Name, double Value, string SpeedText, bool Blocked);

/// <summary>#41 3D Izometrik "Trafik Shahri" (Isometric Traffic City) — tezlikka proporsional o'suvchi 3D minoralar.</summary>
public sealed class IsometricCityControl : FrameworkElement
{
    private List<CityBuilding> _items = new();

    private static readonly Color[] Palette =
    {
        Color.FromRgb(56, 189, 248), Color.FromRgb(16, 185, 129), Color.FromRgb(251, 146, 60),
        Color.FromRgb(168, 85, 247), Color.FromRgb(244, 63, 94), Color.FromRgb(234, 179, 8),
        Color.FromRgb(59, 130, 246), Color.FromRgb(20, 184, 166)
    };

    public IsometricCityControl() => ClipToBounds = true;

    public void SetItems(List<CityBuilding> items)
    {
        _items = items.Where(i => i.Value > 0).OrderByDescending(i => i.Value).Take(12).ToList();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 120 || h < 80) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;

        if (_items.Count == 0)
        {
            var ft = MakeText("3D Trafik Shahri uchun jonli trafik kutilmoqda...", 12.5, muted, false);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        // Izometrik yer to'ri (4x3 grid)
        int cols = 4, rows = 3;
        double tileW = Math.Min(w / 6.2, 86);
        double tileH = tileW * 0.48;
        double originX = w * 0.5;
        double originY = h * 0.46;

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(35, 148, 163, 184)), 1);
        for (int r = 0; r <= rows; r++)
        {
            Point a = Iso(0, r, originX, originY, tileW, tileH);
            Point b = Iso(cols, r, originX, originY, tileW, tileH);
            dc.DrawLine(gridPen, a, b);
        }
        for (int c = 0; c <= cols; c++)
        {
            Point a = Iso(c, 0, originX, originY, tileW, tileH);
            Point b = Iso(c, rows, originX, originY, tileW, tileH);
            dc.DrawLine(gridPen, a, b);
        }

        double maxVal = Math.Max(1, _items.Max(i => i.Value));
        double maxTowerH = Math.Max(45, h * 0.48);

        // Back-to-front painter's order (r + c ascending)
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int idx = r * cols + c;
                if (idx >= _items.Count) continue;
                var bld = _items[idx];
                double norm = Math.Pow(bld.Value / maxVal, 0.55);
                double towerH = Math.Clamp(16 + norm * maxTowerH, 16, maxTowerH);

                Point center = Iso(c + 0.5, r + 0.5, originX, originY, tileW, tileH);
                double hw = tileW * 0.36, hh = tileH * 0.36;

                Color baseCol = bld.Blocked ? Color.FromRgb(239, 68, 68)
                    : mono ? Color.FromRgb((byte)Math.Clamp(225 - idx * 14, 90, 225), (byte)Math.Clamp(225 - idx * 14, 90, 225), (byte)Math.Clamp(225 - idx * 14, 90, 225))
                    : Palette[idx % Palette.Length];

                Color topCol = Lighten(baseCol, 38);
                Color leftCol = Darken(baseCol, 28);
                Color rightCol = Darken(baseCol, 65);

                // Base diamond points
                Point bTop = new(center.X, center.Y - hh);
                Point bRight = new(center.X + hw, center.Y);
                Point bBot = new(center.X, center.Y + hh);
                Point bLeft = new(center.X - hw, center.Y);

                // Roof diamond points
                Point tTop = new(bTop.X, bTop.Y - towerH);
                Point tRight = new(bRight.X, bRight.Y - towerH);
                Point tBot = new(bBot.X, bBot.Y - towerH);
                Point tLeft = new(bLeft.X, bLeft.Y - towerH);

                // Left face
                DrawQuad(dc, tLeft, tBot, bBot, bLeft, new SolidColorBrush(Color.FromArgb(220, leftCol.R, leftCol.G, leftCol.B)));
                // Right face
                DrawQuad(dc, tBot, tRight, bRight, bBot, new SolidColorBrush(Color.FromArgb(225, rightCol.R, rightCol.G, rightCol.B)));
                // Top glass face
                DrawQuad(dc, tTop, tRight, tBot, tLeft, new SolidColorBrush(Color.FromArgb(240, topCol.R, topCol.G, topCol.B)),
                    new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 0.9));

                // Floating label above building
                var nameFt = MakeText(bld.Name, 10, textBrush, true, 78);
                var spdFt = MakeText(bld.SpeedText, 9, new SolidColorBrush(topCol), false, 78);
                dc.DrawText(nameFt, new Point(center.X - nameFt.Width / 2, tTop.Y - nameFt.Height - spdFt.Height - 2));
                dc.DrawText(spdFt, new Point(center.X - spdFt.Width / 2, tTop.Y - spdFt.Height - 1));
            }
        }
    }

    private static Point Iso(double col, double row, double ox, double oy, double tw, double th)
    {
        double x = ox + (col - row) * (tw * 0.55);
        double y = oy + (col + row) * (th * 0.55) - th * 0.4;
        return new Point(x, y);
    }

    private static void DrawQuad(DrawingContext dc, Point p1, Point p2, Point p3, Point p4, Brush fill, Pen? pen = null)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p1, true, true);
            ctx.LineTo(p2, true, false);
            ctx.LineTo(p3, true, false);
            ctx.LineTo(p4, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(fill, pen, g);
    }

    private static Color Lighten(Color c, int d) => Color.FromRgb((byte)Math.Min(255, c.R + d), (byte)Math.Min(255, c.G + d), (byte)Math.Min(255, c.B + d));
    private static Color Darken(Color c, int d) => Color.FromRgb((byte)Math.Max(0, c.R - d), (byte)Math.Max(0, c.G - d), (byte)Math.Max(0, c.B - d));

    private FormattedText MakeText(string s, double size, Brush b, bool bold, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxW > 8) { ft.MaxTextWidth = maxW; ft.Trimming = TextTrimming.CharacterEllipsis; ft.MaxLineCount = 1; }
        return ft;
    }
}
