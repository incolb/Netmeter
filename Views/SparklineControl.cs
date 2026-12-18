using System.Windows;
using System.Windows.Media;

namespace TrafficMonitor.Views;

/// <summary>
/// Jadval qatori ichidagi juda yengil 24 soniyalik jonli tezlik sparkline grafigi (GPU DrawingContext).
/// ListView virtualizatsiyasi (Recycling) bilan to'liq mos ishlaydi.
/// </summary>
public sealed class SparklineControl : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<double>), typeof(SparklineControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(SparklineControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Samples
    {
        get => (IReadOnlyList<double>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 16 || h < 8) return;

        var data = Samples;
        Brush lineBrush = IsActive
            ? (TryFindResource("DownBrush") as Brush ?? TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue)
            : (TryFindResource("TextSecondary") as Brush ?? Brushes.Gray);

        double baseY = h - 2;
        if (data == null || data.Count < 2)
        {
            dc.PushOpacity(0.25);
            dc.DrawLine(new Pen(lineBrush, 1), new Point(1, baseY), new Point(w - 1, baseY));
            dc.Pop();
            return;
        }

        double max = 0;
        for (int i = 0; i < data.Count; i++)
            if (data[i] > max) max = data[i];

        if (max < 1)
        {
            dc.PushOpacity(0.22);
            dc.DrawLine(new Pen(lineBrush, 1), new Point(1, baseY), new Point(w - 1, baseY));
            dc.Pop();
            return;
        }

        double top = 2;
        double span = Math.Max(1, baseY - top);
        double dx = (w - 2) / (data.Count - 1.0);

        var lineGeo = new StreamGeometry();
        var areaGeo = new StreamGeometry();
        using (var lc = lineGeo.Open())
        using (var ac = areaGeo.Open())
        {
            var first = new Point(1, baseY - (data[0] / max) * span);
            lc.BeginFigure(first, false, false);
            ac.BeginFigure(new Point(1, baseY), true, true);
            ac.LineTo(first, false, false);

            for (int i = 1; i < data.Count; i++)
            {
                var pt = new Point(1 + i * dx, baseY - (data[i] / max) * span);
                lc.LineTo(pt, true, true);
                ac.LineTo(pt, false, false);
            }
            ac.LineTo(new Point(1 + (data.Count - 1) * dx, baseY), false, false);
        }
        lineGeo.Freeze();
        areaGeo.Freeze();

        dc.PushOpacity(IsActive ? 0.22 : 0.08);
        dc.DrawGeometry(lineBrush, null, areaGeo);
        dc.Pop();

        dc.PushOpacity(IsActive ? 0.95 : 0.40);
        dc.DrawGeometry(null, new Pen(lineBrush, 1.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, lineGeo);
        dc.Pop();
    }
}
