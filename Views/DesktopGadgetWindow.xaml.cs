using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public enum DesktopGadgetKind { Speedometer, ShieldCounter, TopApps }

/// <summary>#65 Ish stoli mini-vidjetlari (Desktop Gadgets: Spidometr / DNS Qalqon / Top-3 Ilova).</summary>
public partial class DesktopGadgetWindow : Window
{
    private readonly App _app = (App)Application.Current;
    private readonly DesktopGadgetKind _kind;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public DesktopGadgetWindow(DesktopGadgetKind kind)
    {
        InitializeComponent();
        _kind = kind;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - 245;
        Top = kind switch
        {
            DesktopGadgetKind.Speedometer => wa.Top + 28,
            DesktopGadgetKind.ShieldCounter => wa.Top + 205,
            _ => wa.Top + 325
        };

        TitleTxt.Text = kind switch
        {
            DesktopGadgetKind.Speedometer => "⚡ Mini Spidometr",
            DesktopGadgetKind.ShieldCounter => "🛡 DNS Qalqon",
            _ => "📊 Top-3 Ilova"
        };
        SpeedGadget.Visibility = kind == DesktopGadgetKind.Speedometer ? Visibility.Visible : Visibility.Collapsed;
        TextBody.Visibility = kind == DesktopGadgetKind.Speedometer ? Visibility.Collapsed : Visibility.Visible;

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void Refresh()
    {
        var su = _app.Settings.SpeedUnit;
        if (_kind == DesktopGadgetKind.Speedometer)
        {
            var (d, u) = _app.History.Last(1);
            SpeedGadget.Update((d.Length > 0 ? d[0] : 0) + (u.Length > 0 ? u[0] : 0), su, _app.Settings.LinkCapacityDownMbps);
        }
        else if (_kind == DesktopGadgetKind.ShieldCounter)
        {
            var sh = _app.LatestSnapshot?.Shield;
            long blk = sh?.BlockedToday ?? 0;
            var sav = Services.Net.AdvancedAnalyticsService.EstimateShieldSavings(blk);
            MainVal.Text = $"{blk:N0} blok";
            SubVal.Text = $"~{sav.SavedMb:0.#} MB · ~{sav.SavedMinutes:0.#} daq tejaldi";
        }
        else
        {
            var top = (_app.LatestSnapshot?.LiveApps ?? new()).OrderByDescending(a => a.DownBps + a.UpBps).Take(3).ToList();
            MainVal.Text = top.Count > 0 ? top[0].Name : "Faol yo'q";
            SubVal.Text = top.Count > 0
                ? string.Join("\n", top.Select(a => $"• {a.Name}: ↓{Format.Speed(a.DownBps, su)} ↑{Format.Speed(a.UpBps, su)}"))
                : "Jonli ilovalar kutilmoqda...";
        }
    }

    private void OnDragMove(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
