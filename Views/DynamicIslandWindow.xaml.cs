using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// NetMeter 7.1 — "Dynamic Island v2" Live Notification Pill:
/// - Hoverda kengayib Top-3 faol ilova, Shield blok hisoblagichi, faol Boost va 1-klik Kill Switch ni ko'rsatadi
/// - To'liq ekranli o'yin/video da avtomatik yashirinish (Fullscreen Auto-Hide) + ko'p monitor tanlovi
/// - Freeze qilingan statik cho'tkalar (0-allocation yangilanish)
/// </summary>
public partial class DynamicIslandWindow : Window
{
    private static readonly SolidColorBrush BrushGreen = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)));
    private static readonly SolidColorBrush BrushRed = Freeze(new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)));
    private static readonly SolidColorBrush BrushDefaultBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x44, 0x38, 0xBD, 0xF8)));
    private static readonly SolidColorBrush BrushHoverBorder = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x38, 0xBD, 0xF8)));
    private static T Freeze<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private readonly DispatcherTimer _revertTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(360) };
    private bool _showingEvent;
    private bool _expanded;
    private int _monitorIndex;

    public event Action? Clicked;
    public event Action? KillSwitchClicked;
    public event Action? ShieldClicked;

    public DynamicIslandWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionTopCenter(_monitorIndex);
        _revertTimer.Tick += (_, _) =>
        {
            _revertTimer.Stop();
            _showingEvent = false;
            if (!_expanded)
            {
                AnimateWidth(182);
                Pill.BorderBrush = BrushDefaultBorder;
            }
        };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            SetExpanded(false);
        };
    }

    public void PositionTopCenter(int monitorIndex = 0)
    {
        _monitorIndex = Math.Max(0, monitorIndex);
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var scr = screens.Length > 0 ? screens[Math.Clamp(_monitorIndex, 0, screens.Length - 1)] : System.Windows.Forms.Screen.PrimaryScreen;
            if (scr != null)
            {
                var src = PresentationSource.FromVisual(this);
                double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
                double sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
                double waLeft = scr.WorkingArea.Left * sx;
                double waTop = scr.WorkingArea.Top * sy;
                double waW = scr.WorkingArea.Width * sx;
                Left = waLeft + (waW - Width) / 2;
                Top = waTop;
                return;
            }
        }
        catch { }

        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top;
    }

    public void UpdateSpeed(double downBps, double upBps, SpeedUnit unit, bool killSwitch)
    {
        if (_showingEvent) return;
        if (killSwitch)
        {
            StatusDot.Fill = BrushRed;
            MainText.Text = Loc.T("island_ks_active");
        }
        else
        {
            StatusDot.Fill = BrushGreen;
            MainText.Text = $"↓ {Format.Speed(downBps, unit)}  ·  ↑ {Format.Speed(upBps, unit)}";
        }
    }

    public void UpdateFromSnapshot(BackendSnapshot snap, SpeedUnit unit, string? boostedApp, bool autoHideFullscreen, int monitorIndex)
    {
        if (monitorIndex != _monitorIndex) PositionTopCenter(monitorIndex);

        if (autoHideFullscreen && !_expanded && IsFullscreenAppRunningOnMonitor(_monitorIndex))
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
            return;
        }
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;

        UpdateSpeed(snap.DownBps, snap.UpBps, unit, snap.KillSwitch);

        if (!string.IsNullOrWhiteSpace(boostedApp))
        {
            BoostBadge.Visibility = Visibility.Visible;
            BoostBadgeText.Text = $"⚡ {boostedApp}";
        }
        else
        {
            BoostBadge.Visibility = Visibility.Collapsed;
        }

        long blocked = snap.Shield?.BlockedToday ?? 0;
        ShieldBadgeText.Text = $"🛡 {blocked:N0}";

        var top = (snap.Apps ?? new())
            .Where(a => a.DownBps + a.UpBps > 512)
            .OrderByDescending(a => a.DownBps + a.UpBps)
            .Take(3)
            .Select(a => $"• {a.Name}  ↓ {Format.Speed(a.DownBps, unit)}  ↑ {Format.Speed(a.UpBps, unit)}")
            .ToList();
        TopAppsText.Text = top.Count > 0 ? string.Join("\n", top) : Loc.T("island_idle");
    }

    public void ShowEvent(string text, Color dotColor, int seconds = 4)
    {
        if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
        _showingEvent = true;
        var dot = new SolidColorBrush(dotColor); dot.Freeze();
        var brd = new SolidColorBrush(Color.FromArgb(0xAA, dotColor.R, dotColor.G, dotColor.B)); brd.Freeze();
        StatusDot.Fill = dot;
        Pill.BorderBrush = brd;
        MainText.Text = text;
        AnimateWidth(320);
        _revertTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(seconds, 2, 10));
        _revertTimer.Stop();
        _revertTimer.Start();
    }

    private void SetExpanded(bool expand)
    {
        if (_expanded == expand) return;
        _expanded = expand;
        ExpandedPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        Pill.BorderBrush = expand ? BrushHoverBorder : BrushDefaultBorder;
        AnimateWidth(expand ? 332 : (_showingEvent ? 320 : 182));
    }

    private void AnimateWidth(double target)
    {
        if (!Motion.Enabled) { Pill.MinWidth = target; return; }
        Pill.BeginAnimation(MinWidthProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private bool IsFullscreenAppRunningOnMonitor(int monitorIndex)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            var myHwnd = new WindowInteropHelper(this).Handle;
            if (fg == myHwnd) return false;
            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId) return false;
            if (!GetWindowRect(fg, out var r)) return false;

            var screens = System.Windows.Forms.Screen.AllScreens;
            var scr = screens.Length > 0 ? screens[Math.Clamp(monitorIndex, 0, screens.Length - 1)] : System.Windows.Forms.Screen.PrimaryScreen;
            if (scr == null) return false;
            var b = scr.Bounds;
            // Desktop / Shell oynalarini istisno qilish uchun: aniq to'liq ekran qoplagan o'yin/video
            bool covers = r.Left <= b.Left + 2 && r.Top <= b.Top + 2 && r.Right >= b.Right - 2 && r.Bottom >= b.Bottom - 2;
            if (!covers) return false;
            try
            {
                using var proc = System.Diagnostics.Process.GetProcessById((int)fgPid);
                if (proc.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false;
            }
            catch { }
            return true;
        }
        catch { return false; }
    }

    private void OnPillMouseEnter(object sender, MouseEventArgs e)
    {
        _collapseTimer.Stop();
        SetExpanded(true);
    }

    private void OnPillMouseLeave(object sender, MouseEventArgs e)
    {
        _collapseTimer.Stop();
        _collapseTimer.Start();
    }

    private void OnIslandClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && IsInsideButton(d)) return;
        Clicked?.Invoke();
    }

    private static bool IsInsideButton(DependencyObject d)
    {
        while (d != null)
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void OnQuickKillSwitchClick(object sender, RoutedEventArgs e) { e.Handled = true; KillSwitchClicked?.Invoke(); }
    private void OnQuickShieldClick(object sender, RoutedEventArgs e) { e.Handled = true; ShieldClicked?.Invoke(); }
    private void OnQuickDashboardClick(object sender, RoutedEventArgs e) { e.Handled = true; Clicked?.Invoke(); }
}
