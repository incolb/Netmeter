using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed record CommandEntry(string Title, string Category, string Glyph, string Keywords, Action Run);

/// <summary>
/// Ctrl+K Tezkor Buyruqlar Paneli: sahifalar, profil/Kill Switch/mavzu/uslub va faol ilovalarni 1 soniyada boshqarish.
/// </summary>
public partial class CommandPaletteOverlay : UserControl
{
    private List<CommandEntry> _all = new();
    private AppWindow? _owner;

    public CommandPaletteOverlay()
    {
        InitializeComponent();
    }

    public void Open(AppWindow owner)
    {
        _owner = owner;
        BuildCommands();
        QueryBox.Text = "";
        Placeholder.Visibility = Visibility.Visible;
        ApplyFilter();
        Visibility = Visibility.Visible;
        Motion.Fade(this, 0, 1, 140);
        Dispatcher.BeginInvoke(() => { QueryBox.Focus(); Keyboard.Focus(QueryBox); });
    }

    public void Close()
    {
        Visibility = Visibility.Collapsed;
    }

    private void BuildCommands()
    {
        var app = (App)Application.Current;
        var list = new List<CommandEntry>
        {
            new(Loc.T("nav_home"), "Page", "\uE80F", "home bosh sahifa command center bento focus vpn", () => _owner?.Navigate(DashboardPage.Home)),
            new(Loc.T("nav_stats"), "Page", "\uE81C", "stats statistika", () => _owner?.Navigate(DashboardPage.Stats)),
            new(Loc.T("nav_apps"), "Page", "\uE71D", "apps ilovalar saytlar", () => _owner?.Navigate(DashboardPage.Apps)),
            new(Loc.T("nav_live_table"), "Page", "\uE9D2", "live table jonli jadval realtime apps platforms monitor", () => _owner?.Navigate(DashboardPage.LiveTable)),
            new(Loc.T("nav_live"), "Page", "\uE895", "live jonli grafik", () => _owner?.Navigate(DashboardPage.Live)),
            new(Loc.T("nav_connections"), "Page", "\uE701", "connections ulanishlar tcp udp flow", () => _owner?.Navigate(DashboardPage.Connections)),
            new(Loc.T("nav_shield"), "Page", "\uEA18", "shield adblock reklama dns blok treker", () => _owner?.Navigate(DashboardPage.Shield)),
            new(Loc.T("nav_radar"), "Page", "\uE704", "radar lan wifi airdrop qr telefon remote", () => _owner?.Navigate(DashboardPage.Radar)),
            new(Loc.T("nav_security"), "Page", "\uE909", "security kiber geo map xarita night watch anomaly automation", () => _owner?.Navigate(DashboardPage.Security)),
            new(Loc.T("nav_speed"), "Page", "\uE774", "speed tezlik ping game server", () => _owner?.Navigate(DashboardPage.Speed)),
            new(Loc.T("nav_doctor"), "Page", "\uE9D9", "doctor net.doctor shifokor diagnoz repair tuzatish dns flush traceroute", () => _owner?.Navigate(DashboardPage.Doctor)),
            new(Loc.T("nav_booster"), "Page", "\uE945", "booster net.booster turbo tezlashtirish kuchaytirish multi stream download focus", () => _owner?.Navigate(DashboardPage.Booster)),
            new(Loc.T("nav_limiter"), "Page", "\uE72E", "limiter netlimiter cheklov", () => _owner?.Navigate(DashboardPage.Limiter)),
            new(Loc.T("nav_settings"), "Page", "\uE713", "settings sozlamalar", () => _owner?.Navigate(DashboardPage.Settings)),

            new($"{Loc.T("tray_hud_mode")} ({(app.Settings.WidgetClickThroughHud ? "OFF" : "ON")})", "Widget", "\uE7FC", "gaming hud click through transparent overlay", () =>
            {
                app.Settings.WidgetClickThroughHud = !app.Settings.WidgetClickThroughHud;
                app.Settings.Commit();
            }),
            new(Loc.T("radar_scan"), "LAN", "\uE704", "scan lan wifi devices radar", () =>
            {
                _owner?.Navigate(DashboardPage.Radar);
                _ = Task.Run(() => app.Backend.ScanLanDevices());
            }),

            new($"{Loc.T("shield_title")} ({(app.LatestSnapshot?.Shield?.Enabled == true ? "OFF" : "ON")})", "Shield", "\uEA18", "shield adblock toggle reklama", () =>
            {
                _ = Task.Run(() =>
                {
                    var snap = app.Backend.GetShieldSnapshot();
                    var cfg = snap.Config.Clone();
                    cfg.Enabled = !cfg.Enabled;
                    app.Backend.UpdateShieldConfig(cfg);
                });
            }),
            new(Loc.T("shield_update_lists"), "Shield", "\uE895", "update adblock lists filter", () => _ = Task.Run(() => app.Backend.UpdateShieldLists())),
            new("DNS → AdGuard DNS (AdBlock)", "Shield", "\uE774", "dns adguard block ads", () => _ = Task.Run(() => app.Backend.ApplyDnsPreset("adguard"))),
            new(Loc.T("nav_toggle_sidebar"), "View", "\uE700", "sidebar collapse compact menyu", () => _owner?.ToggleSidebar()),

            new($"{Loc.T("tray_kill_switch")} ({(app.Settings.KillSwitch ? "OFF" : "ON")})", "Action", "\uE711", "kill switch block internet", () =>
            {
                app.Settings.KillSwitch = !app.Settings.KillSwitch;
                app.Settings.Commit();
                Task.Run(() => app.Backend.SetKillSwitch(app.Settings.KillSwitch));
            }),
            new($"{Loc.T("set_theme")}: {Loc.T(app.Settings.Theme == AppTheme.Dark ? "theme_light" : "theme_dark")}", "Theme", "\uE706", "dark light theme mavzu tungi kunduzgi", () =>
            {
                app.Settings.Theme = app.Settings.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
                app.Settings.Commit();
            }),
            new($"{Loc.T("set_style")}: Liquid Glass", "Style", "\uE771", "liquid glass style", () => { app.Settings.Style = UiStyle.LiquidGlass; app.Settings.Commit(); }),
            new($"{Loc.T("set_style")}: Neumorphism", "Style", "\uE771", "neumorphism soft style", () => { app.Settings.Style = UiStyle.Neumorphism; app.Settings.Commit(); }),
            new($"{Loc.T("set_style")}: Monochrome UI", "Style", "\uE771", "monochrome black white style", () => { app.Settings.Style = UiStyle.Monochrome; app.Settings.Commit(); }),
            new($"{Loc.T("set_style")}: Glassmorphism", "Style", "\uE771", "glassmorphism style", () => { app.Settings.Style = UiStyle.Glass; app.Settings.Commit(); }),
        };

        foreach (LimiterProfile prof in Enum.GetValues<LimiterProfile>())
        {
            var captured = prof;
            list.Add(new($"{Loc.T("limiter_profile")}: {prof}", "Profile", "\uE945", $"profile {prof}", () =>
            {
                app.Settings.ActiveProfile = captured;
                app.Settings.Commit();
                Task.Run(() => app.Backend.ApplyProfile(captured));
            }));
        }

        foreach (var row in app.Hub.Rows.Take(15))
        {
            string appName = row.Name;
            string? path = row.Path;
            list.Add(new($"{Loc.T("limiter_block")}: {row.Display}", "NetLimiter", "\uE72E", $"block blok {row.Name} {row.Display}", () =>
            {
                Task.Run(() => app.Backend.UpsertRule(new LimitRule { App = appName, ExePath = path ?? "", ManualBlock = true, Enabled = true }));
                _ = app.RefreshSnapshotAsync();
            }));
        }

        _all = list;
    }

    private void ApplyFilter()
    {
        string q = (QueryBox.Text ?? "").Trim();
        Placeholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filtered = q.Length == 0
            ? _all
            : _all.Where(c => c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)
                           || c.Category.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        ResultsList.ItemsSource = filtered;
        if (filtered.Count > 0) ResultsList.SelectedIndex = 0;
    }

    private void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is not CommandEntry entry) return;
        Close();
        entry.Run();
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Enter) { ExecuteSelected(); e.Handled = true; }
        else if (e.Key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.Items.Count - 1, ResultsList.SelectedIndex + 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
    }

    private void OnItemActivate(object sender, MouseButtonEventArgs e) => ExecuteSelected();
    private void OnDimClick(object sender, MouseButtonEventArgs e) => Close();
}
