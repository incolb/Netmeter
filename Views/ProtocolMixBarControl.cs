using System.Globalization;
using System.Windows;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>#45 Protokollar bo'yicha jonli ulush chizig'i (HTTPS / QUIC / DNS / HTTP / RTP / SSH).</summary>
public sealed class ProtocolMixBarControl : FrameworkElement
{
    private List<ProtocolSlice> _slices = new();

    public ProtocolMixBarControl() => ClipToBounds = true;

    public void SetSlices(List<ProtocolSlice> slices)
    {
        _slices = slices ?? new();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 28) return;

        bool mono = ThemeManager.IsMonochrome;
        var textBrush = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        var muted = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        var track = TryFindResource("SegBg") as Brush ?? new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

        double barH = 10;
        dc.DrawRoundedRectangle(track, null, new Rect(0, 2, w, barH), 5, 5);
        if (_slices.Count == 0)
        {
            dc.DrawText(MakeText("Faol protokollar aniqlanmoqda...", 10.5, muted), new Point(0, 16));
            return;
        }

        double x = 0;
        double lx = 0;
        for (int i = 0; i < _slices.Count; i++)
        {
            var s = _slices[i];
            double segW = Math.Max(3, w * s.Percent / 100.0);
            Color col = mono
                ? Color.FromRgb((byte)Math.Clamp(235 - i * 32, 70, 235), (byte)Math.Clamp(235 - i * 32, 70, 235), (byte)Math.Clamp(235 - i * 32, 70, 235))
                : (Color)ColorConverter.ConvertFromString(s.ColorHex);
            var brush = new SolidColorBrush(col);
            dc.DrawRoundedRectangle(brush, null, new Rect(x, 2, Math.Min(segW, Math.Max(0, w - x)), barH), 3, 3);
            x += segW + 1.5;

            if (lx < w - 70 && i < 6)
            {
                dc.DrawEllipse(brush, null, new Point(lx + 4, 23), 3.5, 3.5);
                var ft = MakeText($"{s.Protocol} {s.Percent:0}%", 10.5, textBrush);
                dc.DrawText(ft, new Point(lx + 11, 16));
                lx += ft.Width + 22;
            }
        }
    }

    private FormattedText MakeText(string s, double size, Brush b) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
