using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>#4 So'nggi 5 daqiqalik Waterfall / Spektr issiqlik to'lqini analizatori.</summary>
public sealed class WaterfallSpectrumControl : FrameworkElement
{
    private readonly Queue<(double DownBps, double UpBps)> _history = new();
    private const int MaxSamples = 180;

    public WaterfallSpectrumControl() => ClipToBounds = true;

    public void Push(double downBps, double upBps)
    {
        _history.Enqueue((Math.Max(0, downBps), Math.Max(0, upBps)));
        while (_history.Count > MaxSamples) _history.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 30) return;

        bool mono = ThemeManager.IsMonochrome;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var arr = _history.ToArray();

        if (arr.Length < 2)
        {
            var ft = new FormattedText("Spektr yig'ilmoqda...", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11.5, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
            return;
        }

        double peak = Math.Max(100_000, arr.Max(x => x.DownBps + x.UpBps));
        int bands = 14;
        double colW = w / MaxSamples;
        double bandH = (h - 18) / bands;
        int offset = MaxSamples - arr.Length;

        for (int i = 0; i < arr.Length; i++)
        {
            double norm = Math.Clamp((arr[i].DownBps + arr[i].UpBps) / peak, 0, 1);
            int lit = (int)Math.Ceiling(norm * bands);
            double x = (offset + i) * colW;

            for (int b = 0; b < lit; b++)
            {
                double t = (double)b / bands;
                Color c = HeatColor(t, mono);
                byte alpha = (byte)(90 + t * 155);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)), null,
                    new Rect(x, h - 18 - (b + 1) * bandH, Math.Max(1.5, colW - 0.6), Math.Max(1.5, bandH - 1.2)));
            }
        }

        var lbl = new FormattedText($"Spektr cho'qqi: {Format.Speed(peak, SpeedUnit.MBps)}  ·  {arr.Length}s oynasi",
            CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5, muted,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(lbl, new Point(4, h - 15));
    }

    private static Color HeatColor(double t, bool mono)
    {
        if (mono)
        {
            byte v = (byte)(80 + t * 175);
            return Color.FromRgb(v, v, v);
        }
        if (t < 0.35) return Color.FromRgb(14, 165, 233);   // Sky blue
        if (t < 0.65) return Color.FromRgb(16, 185, 129);   // Emerald
        if (t < 0.85) return Color.FromRgb(251, 146, 60);   // Orange
        return Color.FromRgb(244, 63, 94);                  // Rose peak
    }
}
