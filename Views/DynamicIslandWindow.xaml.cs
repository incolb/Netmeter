using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.0 — "Dynamic Island" Live Notification Pill (ekran yuqori markazida).
/// </summary>
public partial class DynamicIslandWindow : Window
{
    private readonly DispatcherTimer _revertTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _showingEvent;

    public event Action? Clicked;

    public DynamicIslandWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionTopCenter();
        _revertTimer.Tick += (_, _) =>
        {
            _revertTimer.Stop();
            _showingEvent = false;
            AnimateWidth(172);
            Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0x38, 0xBD, 0xF8));
        };
    }

    public void PositionTopCenter()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top;
    }

    public void UpdateSpeed(double downBps, double upBps, SpeedUnit unit, bool killSwitch)
    {
        if (_showingEvent) return;
        if (killSwitch)
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            MainText.Text = "⛔ Kill Switch Active";
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            MainText.Text = $"↓ {Format.Speed(downBps, unit)}  ·  ↑ {Format.Speed(upBps, unit)}";
        }
    }

    public void ShowEvent(string text, Color dotColor, int seconds = 4)
    {
        _showingEvent = true;
        StatusDot.Fill = new SolidColorBrush(dotColor);
        Pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, dotColor.R, dotColor.G, dotColor.B));
        MainText.Text = text;
        AnimateWidth(308);
        _revertTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 10));
        _revertTimer.Stop();
        _revertTimer.Start();
    }

    private void AnimateWidth(double target)
    {
        Pill.BeginAnimation(MinWidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void OnIslandClick(object sender, MouseButtonEventArgs e) => Clicked?.Invoke();
}
