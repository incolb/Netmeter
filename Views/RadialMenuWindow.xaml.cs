using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.1 — Global Radial Wheel Menu (Alt+N): kursor atrofida 0.3 soniyada rejim almashish.
/// Ekran chegaralariga avtomatik moslashadi (multi-monitor screen-clamp).
/// </summary>
public partial class RadialMenuWindow : Window
{
    public event Action<string>? ActionChosen;

    public RadialMenuWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            var pt = System.Windows.Forms.Control.MousePosition;
            var scr = System.Windows.Forms.Screen.FromPoint(pt);
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

            double rawLeft = pt.X * sx - Width / 2;
            double rawTop = pt.Y * sy - Height / 2;
            double minL = scr.WorkingArea.Left * sx + 8;
            double maxL = Math.Max(minL, scr.WorkingArea.Right * sx - Width - 8);
            double minT = scr.WorkingArea.Top * sy + 8;
            double maxT = Math.Max(minT, scr.WorkingArea.Bottom * sy - Height - 8);

            Left = Math.Clamp(rawLeft, minL, maxL);
            Top = Math.Clamp(rawTop, minT, maxT);

            if (Motion.Enabled)
            {
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
                PopScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.8, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                PopScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.8, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
            else
            {
                PopScale.ScaleX = 1.0;
                PopScale.ScaleY = 1.0;
            }
            Activate();
        };
    }

    private void OnSliceClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
            ActionChosen?.Invoke(tag);
        Close();
    }

    private void OnCenterClick(object sender, RoutedEventArgs e)
    {
        ActionChosen?.Invoke("home");
        Close();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        try { Close(); } catch { }
    }
}
