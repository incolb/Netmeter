using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Vazifalar paneli indikatorining ichki ko'rinishi: 6 xil joylashuv, 10 xil uslub, kunduz/tun, yaltirash.
/// Hamma narsa AppSettings'dan quriladi (Build), har soniyada faqat Update chaqiriladi.
/// </summary>
public sealed class IndicatorView : Border
{
    private TextBlock? _upText, _downText;
    private MiniGauge? _upGauge, _downGauge;

    public GraphControl Graph { get; } = new();

    /// <summary>Hozirgi joylashuvda grafik ko'rinadimi (cho'zish tutqichlari faqat shunda ishlaydi).</summary>
    public bool HasGraph { get; private set; }

    private static Color ParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return fallback; }
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Alfa=0 bo'lsa, qatlamli oyna sichqoncha bosishlarini o'tkazib yuboradi: eng kamida 1 qilamiz.</summary>
    private static Color Clickable(Color c) => c.A == 0 ? Color.FromArgb(1, 0, 0, 0) : c;

    private FontInfo ChosenFont(AppSettings s)
    {
        var f = FontCatalog.Find(FontCatalog.Widget, s.WidgetFontId);
        return FontResolver.IsAvailable(f) ? f : FontCatalog.Find(FontCatalog.Widget, FontCatalog.DefaultWidgetId);
    }

    public void Build(AppSettings s)
    {
        _upText = _downText = null;
        _upGauge = _downGauge = null;
        if (Graph.Parent is Panel old) old.Children.Remove(Graph);
        Child = null;

        bool night = s.WidgetIsNight;
        var look = WidgetStyleCatalog.Get(s.IndicatorStyle, night);
        string backdrop = WidgetStyleCatalog.Backdrop(night);

        // Monochrome indikator uslubida sof oq-qora-kulrang kontrast, boshqalarda foydalanuvchi rangi
        string rawDown = s.IndicatorStyle == WidgetStyle.Monochrome ? (night ? "#FAFAFA" : "#09090B") : s.DownloadColor;
        string rawUp = s.IndicatorStyle == WidgetStyle.Monochrome ? (night ? "#A1A1AA" : "#71717A") : s.UploadColor;

        // Matn rangi fon ustida o'qilishi uchun kerak bo'lsa moslanadi (rang turi saqlanadi)
        Color down = ParseColor(ColorMath.EnsureContrast(rawDown, look.Bg1, backdrop), Colors.DeepSkyBlue);
        Color up = ParseColor(ColorMath.EnsureContrast(rawUp, look.Bg1, backdrop), Colors.Orange);
        Brush downBrush = Frozen(down), upBrush = Frozen(up);

        ApplyChrome(look, s.IndicatorStyle);

        var font = ChosenFont(s);
        var ff = FontResolver.Get(font);
        FontWeight weight = FontResolver.Weight(font, FontWeights.SemiBold);
        double size = s.WidgetFontSize;

        bool glow = s.GlowEnabled || look.GlowBorder;
        Effect? Glow(Color c)
        {
            if (!glow) return null;
            Color gc = string.IsNullOrEmpty(s.GlowColor) ? c : ParseColor(s.GlowColor, c);
            double k = s.GlowEnabled ? s.GlowIntensity : 0.5;
            return new DropShadowEffect { Color = gc, BlurRadius = 3 + k * 16, ShadowDepth = 0, Opacity = 0.35 + 0.65 * k };
        }

        (FrameworkElement Row, TextBlock Value) Row(bool isDown, double fs)
        {
            Brush b = isDown ? downBrush : upBrush;
            Color c = isDown ? down : up;
            var arrow = new TextBlock
            {
                Text = isDown ? "▼" : "▲",
                FontSize = Math.Max(6, fs * 0.62),
                Foreground = b,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, Math.Max(3, fs * 0.3), 0),
                Effect = Glow(c)
            };
            var value = new TextBlock
            {
                Text = "0",
                FontSize = fs,
                FontFamily = ff,
                FontWeight = weight,
                Foreground = b,
                TextAlignment = TextAlignment.Right,
                MinWidth = fs * 6.4, // raqamlar "sakramasligi" uchun barqaror kenglik
                VerticalAlignment = VerticalAlignment.Center,
                LineHeight = fs * 1.06, // qatorlar orasida ortiqcha joy yo'q: panel balandligini to'liq to'ldiradi
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Effect = Glow(c)
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(arrow);
            panel.Children.Add(value);
            return (panel, value);
        }

        MiniGauge Gauge(bool isDown, double gs)
        {
            var g = new MiniGauge
            {
                Width = gs, Height = gs, Font = ff, Weight = weight,
                ArcBrush = isDown ? downBrush : upBrush, Glyph = isDown ? "▼" : "▲",
                GlowEffect = Glow(isDown ? down : up), VerticalAlignment = VerticalAlignment.Center
            };
            return g;
        }

        var host = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        double graphH = size * 2.2;
        bool wantGraph = s.ShowGraph;

        switch (s.Layout)
        {
            case IndicatorLayout.SideBySide:
            {
                var (upRow, upVal) = Row(false, size);
                var (dnRow, dnVal) = Row(true, size);
                (_upText, _downText) = (upVal, dnVal);
                dnRow.Margin = new Thickness(size * 0.9, 0, 0, 0);
                var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                p.Children.Add(upRow);
                p.Children.Add(dnRow);
                host.Children.Add(p);
                graphH = size * 1.7;
                break;
            }
            case IndicatorLayout.DownMain:
            case IndicatorLayout.UpMain:
            {
                bool downMain = s.Layout == IndicatorLayout.DownMain;
                var (upRow, upVal) = Row(false, downMain ? size * 0.62 : size);
                var (dnRow, dnVal) = Row(true, downMain ? size : size * 0.62);
                (_upText, _downText) = (upVal, dnVal);
                var p = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
                // Asosiy tomon yuqorida
                if (downMain) { p.Children.Add(dnRow); p.Children.Add(upRow); }
                else { p.Children.Add(upRow); p.Children.Add(dnRow); }
                host.Children.Add(p);
                graphH = size * 1.06 + size * 0.62 * 1.06;
                break;
            }
            case IndicatorLayout.GraphOnly:
                wantGraph = true;
                graphH = size * 2.2;
                break;
            case IndicatorLayout.Gauges:
            {
                double gs = Math.Max(24, size * 2.5);
                _downGauge = Gauge(true, gs);
                _upGauge = Gauge(false, gs);
                _upGauge.Margin = new Thickness(Math.Max(4, size * 0.3), 0, 0, 0);
                host.Children.Add(_downGauge);
                host.Children.Add(_upGauge);
                wantGraph = false;
                break;
            }
            default: // Stacked
            {
                var (upRow, upVal) = Row(false, size);
                var (dnRow, dnVal) = Row(true, size);
                (_upText, _downText) = (upVal, dnVal);
                var p = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
                p.Children.Add(upRow);
                p.Children.Add(dnRow);
                host.Children.Add(p);
                graphH = size * 2.12;
                break;
            }
        }

        Graph.Smooth = s.SmoothGraphs;
        if (wantGraph)
        {
            Graph.Height = graphH;
            // Qo'lda cho'zilgan kenglik (sozlamada saqlanadi) yoki avtomatik; kengroq grafik ko'proq vaqtni ko'rsatadi
            double autoWidth = s.Layout == IndicatorLayout.GraphOnly ? graphH * 4.0 : graphH * 2.4;
            Graph.Width = s.GraphWidth > 0 ? s.GraphWidth : autoWidth;
            Graph.Capacity = GraphMath.CapacityFor(Graph.Width);
            Graph.Margin = s.Layout == IndicatorLayout.GraphOnly ? new Thickness(0) : new Thickness(Math.Max(6, size * 0.6), 0, 0, 0);
            Graph.VerticalAlignment = VerticalAlignment.Center;
            Graph.SetColors(down, up);
            host.Children.Add(Graph);
        }

        HasGraph = wantGraph;
        Child = host;
    }

    private void ApplyChrome(WidgetLook look, WidgetStyle style)
    {
        Color bg1 = Clickable(ParseColor(look.Bg1, Colors.Transparent));
        if (look.HasGradient)
        {
            double rad = look.Angle * Math.PI / 180.0;
            double dx = Math.Sin(rad), dy = -Math.Cos(rad);
            var g = new LinearGradientBrush
            {
                StartPoint = new Point(0.5 - dx / 2, 0.5 - dy / 2),
                EndPoint = new Point(0.5 + dx / 2, 0.5 + dy / 2)
            };
            g.GradientStops.Add(new GradientStop(bg1, 0));
            g.GradientStops.Add(new GradientStop(ParseColor(look.Bg2!, bg1), 1));
            g.Freeze();
            Background = g;
        }
        else
        {
            Background = Frozen(bg1);
        }

        if (style == WidgetStyle.Neumorphism || style == WidgetStyle.LiquidGlass || style == WidgetStyle.Glass)
        {
            Color tl = ParseColor(look.Border, Colors.White);
            Color br = style == WidgetStyle.Neumorphism
                ? ParseColor(look.ShadowColor, Colors.Gray)
                : Color.FromArgb((byte)(tl.A * 0.45), tl.R, tl.G, tl.B);
            var bevel = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            bevel.GradientStops.Add(new GradientStop(Color.FromArgb(235, tl.R, tl.G, tl.B), 0.0));
            bevel.GradientStops.Add(new GradientStop(Color.FromArgb(140, br.R, br.G, br.B), 1.0));
            bevel.Freeze();
            BorderBrush = bevel;
        }
        else
        {
            BorderBrush = Frozen(ParseColor(look.Border, Colors.Transparent));
        }

        BorderThickness = look.BottomBorderOnly ? new Thickness(0, 0, 0, look.BorderThickness) : new Thickness(look.BorderThickness);
        CornerRadius = new CornerRadius(look.Radius);
        Padding = new Thickness(look.PadX, look.PadY, look.PadX, look.PadY);
    }

    /// <summary>Har soniyada: matnlar, mini spidometrlar va grafik yangilanadi.</summary>
    public void Update(double downBps, double upBps, SpeedUnit unit)
    {
        if (_downText != null) _downText.Text = Format.Speed(downBps, unit);
        if (_upText != null) _upText.Text = Format.Speed(upBps, unit);
        _downGauge?.SetTarget(SpeedMath.LiveFraction(downBps), Format.SpeedParts(downBps, unit).Value);
        _upGauge?.SetTarget(SpeedMath.LiveFraction(upBps), Format.SpeedParts(upBps, unit).Value);
        Graph.Push(downBps, upBps);
    }
}
