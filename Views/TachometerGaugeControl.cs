using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>#7 Jonli Analog/Digital Spidometr (Tachometer Gauge).</summary>
public sealed class TachometerGaugeControl : FrameworkElement
{
    private double _valueBps;
    private double _displayBps;
    private double _peakBps;
    private double _maxScaleBps = 25 * 1024 * 1024; // 25 MB/s default auto-scaling
    private SpeedUnit _unit = SpeedUnit.MBps;

    public TachometerGaugeControl() => ClipToBounds = true;

    public void Update(double bps, SpeedUnit unit, double? capacityMbps = null)
    {
        _valueBps = Math.Max(0, bps);
        _unit = unit;
        _displayBps = _displayBps * 0.45 + _valueBps * 0.55;
        if (_valueBps > _peakBps) _peakBps = _valueBps;
        double capBps = capacityMbps is > 0 ? capacityMbps.Value * 125_000.0 : 25 * 1024 * 1024;
        _maxScaleBps = Math.Max(capBps, _peakBps * 1.15);
        InvalidateVisual();
    }

    public void ResetPeak() { _peakBps = 0; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 60) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var mutedBrush = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var trackBrush = TryFindResource("CardBorder") as Brush ?? new SolidColorBrush(Color.FromArgb(60, 150, 150, 150));
        var downBrush = TryFindResource("DownBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(56, 189, 248));

        double r = Math.Min(w * 0.44, h * 0.54);
        var center = new Point(w / 2, h * 0.62);
        double startDeg = 150, sweepTotal = 240;

        // Background track arc
        DrawArc(dc, center, r, startDeg, sweepTotal, new Pen(trackBrush, 10) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

        // Active value arc
        double frac = Math.Clamp(_displayBps / Math.Max(1, _maxScaleBps), 0, 1);
        double peakFrac = Math.Clamp(_peakBps / Math.Max(1, _maxScaleBps), 0, 1);
        if (frac > 0.005)
        {
            Brush arcBrush = mono
                ? textBrush
                : new LinearGradientBrush(Color.FromRgb(56, 189, 248), frac > 0.75 ? Color.FromRgb(244, 63, 94) : Color.FromRgb(16, 185, 129), 0);
            DrawArc(dc, center, r, startDeg, sweepTotal * frac, new Pen(arcBrush, 10) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        }

        // Tick marks
        for (int i = 0; i <= 10; i++)
        {
            double ang = (startDeg + sweepTotal * i / 10.0) * Math.PI / 180.0;
            var p1 = new Point(center.X + Math.Cos(ang) * (r - 13), center.Y + Math.Sin(ang) * (r - 13));
            var p2 = new Point(center.X + Math.Cos(ang) * (r - 7), center.Y + Math.Sin(ang) * (r - 7));
            dc.DrawLine(new Pen(mutedBrush, i % 5 == 0 ? 1.8 : 1.0), p1, p2);
        }

        // Peak marker dot
        if (peakFrac > 0.02)
        {
            double pang = (startDeg + sweepTotal * peakFrac) * Math.PI / 180.0;
            var pp = new Point(center.X + Math.Cos(pang) * r, center.Y + Math.Sin(pang) * r);
            dc.DrawEllipse(mono ? textBrush : new SolidColorBrush(Color.FromRgb(251, 146, 60)), null, pp, 4, 4);
        }

        // Needle
        double needleAng = (startDeg + sweepTotal * frac) * Math.PI / 180.0;
        var tip = new Point(center.X + Math.Cos(needleAng) * (r - 16), center.Y + Math.Sin(needleAng) * (r - 16));
        dc.DrawLine(new Pen(downBrush, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, center, tip);
        dc.DrawEllipse(textBrush, null, center, 4.5, 4.5);

        // Digital odometer readout
        var valFt = new FormattedText(Format.Speed(_displayBps, _unit), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            Math.Clamp(r * 0.25, 13, 21), textBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(valFt, new Point(center.X - valFt.Width / 2, center.Y + r * 0.22));

        var peakFt = new FormattedText($"Peak: {Format.Speed(_peakBps, _unit)}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 10, mutedBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(peakFt, new Point(center.X - peakFt.Width / 2, center.Y + r * 0.22 + valFt.Height + 1));
    }

    private static void DrawArc(DrawingContext dc, Point c, double r, double startDeg, double sweepDeg, Pen pen)
    {
        if (sweepDeg <= 0.1) return;
        double a1 = startDeg * Math.PI / 180.0;
        double a2 = (startDeg + sweepDeg) * Math.PI / 180.0;
        var p1 = new Point(c.X + Math.Cos(a1) * r, c.Y + Math.Sin(a1) * r);
        var p2 = new Point(c.X + Math.Cos(a2) * r, c.Y + Math.Sin(a2) * r);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p1, false, false);
            ctx.ArcTo(p2, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}
