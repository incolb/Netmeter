using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace TrafficMonitor.Views;

/// <summary>
/// Download/upload tezligi grafigi (chiziq + yengil to'ldirish).
/// Kichik rejim (vidjet) va katta rejim (to'r va shkala yozuvlari bilan) uchun ishlatiladi.
/// </summary>
public sealed class GraphControl : FrameworkElement
{
    private const double MinScale = 10 * 1024; // bo'sh turganda shovqin to'lqin bo'lib ko'rinmasligi uchun

    private List<double> _down = new();
    private List<double> _up = new();

    private Pen _downPen = MakePen(Colors.White);
    private Pen _upPen = MakePen(Colors.Cyan);
    private Brush _downFill = MakeFill(Colors.White);
    private Brush _upFill = MakeFill(Colors.Cyan);

    /// <summary>true = silliq (egri) chiziq, false = burchakli. Sozlamalardan olinadi.</summary>
    public bool Smooth { get; set; } = true;

    /// <summary>Gorizontal o'qdagi o'lchovlar soni (soniyada 1 ta).</summary>
    public int Capacity { get; set; } = 60;

    /// <summary>Katta rejim: gorizontal to'r va qiymat yozuvlari.</summary>
    public bool ShowGrid { get; set; }

    /// <summary>Pastki o'qdagi vaqt yozuvlari (chapdan o'ngga teng taqsimlanadi). Faqat katta rejimda.</summary>
    public string[]? XLabels { get; set; }

    /// <summary>Shkala yozuvlari uchun format (baytlar/soniya -> matn).</summary>
    public Func<double, string>? Formatter { get; set; }

    private static Pen MakePen(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        var pen = new Pen(brush, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static Brush MakeFill(Color c)
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    public void SetColors(Color down, Color up)
    {
        _downPen = MakePen(down);
        _upPen = MakePen(up);
        _downFill = MakeFill(down);
        _upFill = MakeFill(up);
        InvalidateVisual();
    }

    public void Push(double downBps, double upBps)
    {
        _down.Add(downBps);
        _up.Add(upBps);
        int extra = _down.Count - Capacity;
        if (extra > 0)
        {
            _down.RemoveRange(0, extra);
            _up.RemoveRange(0, extra);
        }
        InvalidateVisual();
    }

    /// <summary>Tayyor qatorni ko'rsatadi (jonli sahifa). <paramref name="window"/> = gorizontal o'qdagi o'lchovlar soni.</summary>
    public void SetSeries(double[] down, double[] up, int window)
    {
        Capacity = Math.Max(2, window);
        _down = new List<double>(down);
        _up = new List<double>(up);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double max = MinScale;
        foreach (double v in _down) if (v > max) max = v;
        foreach (double v in _up) if (v > max) max = v;

        bool labels = ShowGrid && XLabels is { Length: > 1 };
        double ph = labels ? h - 18 : h; // pastki 18 piksel vaqt yozuvlari uchun
        if (ShowGrid)
        {
            max *= 1.15;
            DrawGrid(dc, w, ph, max);
            if (labels) DrawXLabels(dc, w, h);
        }

        DrawSeries(dc, _down, _downPen, _downFill, w, ph, max, Capacity, Smooth);
        DrawSeries(dc, _up, _upPen, _upFill, w, ph, max, Capacity, Smooth);
    }

    private void DrawXLabels(DrawingContext dc, double w, double h)
    {
        Brush textBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var labels = XLabels!;
        for (int i = 0; i < labels.Length; i++)
        {
            var t = new FormattedText(labels[i], CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, textBrush, pixelsPerDip);
            double x = i == 0 ? 2 : i == labels.Length - 1 ? w - t.Width - 2 : w * i / (labels.Length - 1) - t.Width / 2;
            dc.DrawText(t, new Point(x, h - t.Height - 1));
        }
    }

    private void DrawGrid(DrawingContext dc, double w, double h, double max)
    {
        Brush lineBrush = TryFindResource("RowLine") as Brush ?? Brushes.Gray;
        Brush textBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var pen = new Pen(lineBrush, 1);
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (int i = 0; i <= 4; i++)
        {
            double y = (h - 1) - (h - 4) * i / 4.0;
            dc.DrawLine(pen, new Point(0, y), new Point(w, y));

            if (i > 0 && Formatter != null)
            {
                var label = new FormattedText(Formatter(max * i / 4.0), CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5, textBrush, pixelsPerDip);
                dc.DrawText(label, new Point(4, y - label.Height - 1));
            }
        }
    }

    private static void DrawSeries(DrawingContext dc, List<double> series, Pen pen, Brush fill,
        double w, double h, double max, int capacity, bool smooth)
    {
        int n = series.Count;
        if (n < 2) return;

        double step = w / (capacity - 1);
        var points = new Point[n];
        for (int i = 0; i < n; i++)
        {
            double x = w - (n - 1 - i) * step;
            double y = (h - 2) - (series[i] / max) * (h - 4) + 1;
            points[i] = new Point(x, y);
        }

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, h), true, true);
            ctx.LineTo(points[0], false, false);
            CurveDrawing.Append(ctx, points, smooth, 1, h - 1, false);
            ctx.LineTo(new Point(points[n - 1].X, h), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(fill, null, area);

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            CurveDrawing.Append(ctx, points, smooth, 1, h - 1, true);
        }
        line.Freeze();
        dc.DrawGeometry(null, pen, line);
    }
}
