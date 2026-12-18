using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>#30 Windows vazifalar paneli (soat yonida) doimiy turadigan ixcham mini-kapsula.</summary>
public partial class TaskbarPillWindow : Window
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public TaskbarPillWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => { SnapNearClock(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Refresh();
    }

    public void SnapNearClock()
    {
        var wa = SystemParameters.WorkArea;
        var screenW = SystemParameters.PrimaryScreenWidth;
        var screenH = SystemParameters.PrimaryScreenHeight;
        UpdateLayout();
        double taskbarH = Math.Max(32, screenH - wa.Bottom);
        Left = Math.Max(12, screenW - ActualWidth - 210);
        Top = wa.Bottom + Math.Max(3, (taskbarH - ActualHeight) / 2);
    }

    private void Refresh()
    {
        var (dArr, uArr) = _app.History.Last(1);
        double d = dArr.Length > 0 ? dArr[0] : 0;
        double u = uArr.Length > 0 ? uArr[0] : 0;
        DownTxt.Text = "↓ " + Format.Speed(d, _app.Settings.SpeedUnit);
        UpTxt.Text = "↑ " + Format.Speed(u, _app.Settings.SpeedUnit);

        bool online = _app.LatestSnapshot?.IsOnline ?? true;
        Dot.Fill = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xEF, 0x44, 0x44));
        if (ThemeManager.IsMonochrome)
        {
            DownTxt.Foreground = Brushes.White;
            UpTxt.Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 180));
        }
        else
        {
            DownTxt.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            UpTxt.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C));
        }
        SnapNearClock();
    }

    private void OnClick(object sender, MouseButtonEventArgs e) => _app.OpenDashboard(DashboardPage.LiveTable);
}
