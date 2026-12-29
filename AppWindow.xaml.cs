using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Views;

namespace TrafficMonitor;

/// <summary>Asosiy oyna: yig'iladigan jonli chap menyu + 8 ta boshqaruv sahifasi.</summary>
public partial class AppWindow : Window
{
    private readonly App _app = (App)Application.Current;
    private readonly AppSettings _settings = ((App)Application.Current).Settings;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private HomePage? _home;
    private StatsPage? _stats;
    private LiveTablePage? _liveTable;
    private LivePage? _live;
    private ConnectionsPage? _connections;
    private ShieldPage? _shield;
    private RadarPage? _radar;
    private SecurityPage? _security;
    private AppsPage? _apps;
    private SpeedPage? _speed;
    private DoctorPage? _doctor;
    private BoosterPage? _booster;
    private LimiterPage? _limiter;
    private SettingsPage? _settingsPage;
    private bool _forceClose;
    private bool _closing;
    private bool _sidebarCollapsed;
    private bool _splitEnabled;
    private bool _syncingMode;
    private DashboardPage _currentPage = DashboardPage.Home;
    private object? _parkedPrimary;
    private object? _parkedSecondary;

    public AppWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            ThemeManager.ApplyTitleBar(this, _settings.Theme);
            ThemeManager.ApplyBackdrop(this, _settings.Backdrop);
        };
        Loaded += OnLoaded;
        Closing += OnClosing;
        PreviewKeyDown += OnPreviewKeyDown;
        _settings.Changed += OnSettingsChanged;
        Loc.Instance.PropertyChanged += OnLocChanged;
        _statusTimer.Tick += (_, _) => UpdateLiveSidebarStatus();
        Closed += (_, _) =>
        {
            _statusTimer.Stop();
            _settings.Changed -= OnSettingsChanged;
            Loc.Instance.PropertyChanged -= OnLocChanged;
        };

        UpdateThemeButton();
        ApplyExperienceMode();
        UpdateLiveSidebarStatus();
        IsVisibleChanged += (_, _) => SyncIdleTimer();
        StateChanged += (_, _) => SyncIdleTimer();
        _statusTimer.Start();
    }

    private void SyncIdleTimer()
    {
        bool active = IsVisible && WindowState != WindowState.Minimized;
        if (active)
        {
            if (_parkedPrimary != null && PageHost.Content == null)
            {
                PageHost.Content = _parkedPrimary;
                _parkedPrimary = null;
            }
            if (_parkedSecondary != null && _splitEnabled && PageHostSecondary.Content == null)
            {
                PageHostSecondary.Content = _parkedSecondary;
                _parkedSecondary = null;
            }
            if (!_statusTimer.IsEnabled)
            {
                UpdateLiveSidebarStatus();
                _statusTimer.Start();
            }
        }
        else
        {
            if (_statusTimer.IsEnabled) _statusTimer.Stop();
            // Zero-Idle: oyna yig'ilganda/yashirilganda ochiq sahifaning Unloaded hodisasini chaqirib barcha taymerlarni to'xtatamiz
            if (PageHost.Content != null)
            {
                _parkedPrimary = PageHost.Content;
                PageHost.Content = null;
            }
            if (PageHostSecondary.Content != null)
            {
                _parkedSecondary = PageHostSecondary.Content;
                PageHostSecondary.Content = null;
            }
        }
    }

    private void ApplyExperienceMode()
    {
        bool adv = _settings.IsAdvanced;
        _syncingMode = true;
        try
        {
            ModeSimpleBtn.IsChecked = !adv;
            ModeAdvancedBtn.IsChecked = adv;
        }
        finally { _syncingMode = false; }

        // Oddiy rejimda 6 ta asosiy sahifa: Boshqaruv Markazi, Statistika, Ilovalar, Tezlik testi, kengaytirilgan NetLimiter (grafik + Booster), Sozlamalar
        var proVis = adv ? Visibility.Visible : Visibility.Collapsed;
        NavLiveTable.Visibility = proVis;
        NavLive.Visibility = proVis;
        NavConnections.Visibility = proVis;
        NavShield.Visibility = proVis;
        NavRadar.Visibility = proVis;
        NavSecurity.Visibility = proVis;
        NavDoctor.Visibility = proVis;
        NavBooster.Visibility = proVis;
        NavLimiter.Visibility = Visibility.Visible;
        SplitBtn.Visibility = proVis;
        LiveStatusCard.Visibility = (!_sidebarCollapsed && adv) ? Visibility.Visible : Visibility.Collapsed;
        CmdBtn.Visibility = (!_sidebarCollapsed && adv) ? Visibility.Visible : Visibility.Collapsed;

        if (!adv && _splitEnabled) OnToggleSplitView(this, new RoutedEventArgs());
        if (!adv && _currentPage is not (DashboardPage.Home or DashboardPage.Stats or DashboardPage.Apps or DashboardPage.Speed or DashboardPage.Limiter or DashboardPage.Settings))
            Navigate(DashboardPage.Home);
    }

    private void OnExperienceModeChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingMode) return;
        _settings.ExperienceMode = ModeAdvancedBtn.IsChecked == true ? UiExperienceMode.Advanced : UiExperienceMode.Simple;
        _settings.Commit();
    }

    private void UpdateLiveSidebarStatus()
    {
        var (dArr, uArr) = _app.History.Last(1);
        double d = dArr.Length > 0 ? dArr[0] : 0;
        double u = uArr.Length > 0 ? uArr[0] : 0;
        SideDownText.Text = "↓ " + Format.Speed(d, _settings.SpeedUnit);
        SideUpText.Text = "↑ " + Format.Speed(u, _settings.SpeedUnit);

        var snap = _app.LatestSnapshot;
        bool online = snap?.IsOnline ?? true;
        LiveOnlineDot.Fill = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xEF, 0x44, 0x44));

        LiveProfileText.Text = _settings.KillSwitch
            ? "Kill Switch"
            : _settings.ActiveProfile.ToString();

        var sh = snap?.Shield;
        if (sh != null)
        {
            ShieldMiniText.Text = sh.Enabled ? $"🛡 {sh.BlockedToday:N0}" : "🛡 OFF";
            ShieldMiniBadge.Background = new SolidColorBrush(sh.Enabled
                ? Color.FromArgb(0x24, 0x10, 0xB9, 0x81)
                : Color.FromArgb(0x24, 0x94, 0xA3, 0xB8));
            ShieldMiniText.Foreground = new SolidColorBrush(sh.Enabled
                ? Color.FromRgb(0x10, 0xB9, 0x81)
                : Color.FromRgb(0x94, 0xA3, 0xB8));
        }

        // #31 Breathing Glass: trafik yuklamasiga mos fon nuri
        if (_settings.BreathingGlassEnabled && _settings.Animations)
        {
            double capBps = Math.Max(1_000_000, _settings.LinkCapacityDownMbps * 125_000.0);
            double load = Math.Clamp((d + u) / capBps, 0, 1);
            double targetOp = load > 0.02 ? 0.14 + load * 0.55 : 0.05;
            BreathingGlowLayer.Opacity = BreathingGlowLayer.Opacity * 0.65 + targetOp * 0.35;
        }
        else
        {
            BreathingGlowLayer.Opacity = 0;
        }
    }

    private void OnToggleSplitView(object sender, RoutedEventArgs e)
    {
        _splitEnabled = !_splitEnabled;
        if (_splitEnabled)
        {
            SplitGapCol.Width = new GridLength(16);
            SecondaryCol.Width = new GridLength(1, GridUnitType.Star);
            SecondaryHostBorder.Visibility = Visibility.Visible;
            if (SecondaryPageBox.SelectedIndex < 0) SecondaryPageBox.SelectedIndex = 0;
            LoadSecondaryPage();
        }
        else
        {
            SplitGapCol.Width = new GridLength(0);
            SecondaryCol.Width = new GridLength(0);
            SecondaryHostBorder.Visibility = Visibility.Collapsed;
            PageHostSecondary.Content = null;
        }
    }

    private void OnSecondaryPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_splitEnabled) LoadSecondaryPage();
    }

    private void LoadSecondaryPage()
    {
        string tag = (SecondaryPageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Limiter";
        FrameworkElement view = tag switch
        {
            "Security" => new SecurityPage(),
            "Live" => new LivePage(),
            "Connections" => new ConnectionsPage(),
            "Shield" => new ShieldPage(),
            "Doctor" => new DoctorPage(),
            "Booster" => new BoosterPage(),
            "LiveTable" => new LiveTablePage(),
            _ => new LimiterPage()
        };
        PageHostSecondary.Content = view;
        Motion.PageEnter(view);
    }

    public void ToggleSidebar()
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        SidebarCol.Width = new GridLength(_sidebarCollapsed ? 72 : 236);
        BrandPanel.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpModeBox.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CmdBtn.Visibility = (_sidebarCollapsed || !_settings.IsAdvanced) ? Visibility.Collapsed : Visibility.Visible;
        LiveStatusCard.Visibility = (_sidebarCollapsed || !_settings.IsAdvanced) ? Visibility.Collapsed : Visibility.Visible;
        SidebarDock.Margin = _sidebarCollapsed ? new Thickness(10, 18, 10, 14) : new Thickness(14, 18, 14, 14);
        ThemeBtn.HorizontalAlignment = _sidebarCollapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    private void OnToggleSidebar(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void OnStatusCardClick(object sender, MouseButtonEventArgs e) => Navigate(DashboardPage.Shield);

    // ---------- Animatsiyalar ----------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Motion.PopIn(LayoutRoot, RootScale);
        if (!Motion.Enabled) return;

        LoadingOverlay.Visibility = Visibility.Visible;
        LoadingOverlay.Opacity = 1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Motion.Fade(LoadingOverlay, 1, 0, 260, () => LoadingOverlay.Visibility = Visibility.Collapsed);
        };
        timer.Start();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_forceClose || !Motion.Enabled) return;

        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        Motion.PopOut(LayoutRoot, RootScale, () =>
        {
            _forceClose = true;
            Close();
        });
    }

    public void CloseImmediately()
    {
        _forceClose = true;
        Close();
    }

    // ---------- Navigatsiya ----------

    public void Navigate(DashboardPage page)
    {
        FrameworkElement view = page switch
        {
            DashboardPage.Home => _home ??= new HomePage(),
            DashboardPage.Apps => _apps ??= new AppsPage(),
            DashboardPage.LiveTable => _liveTable ??= new LiveTablePage(),
            DashboardPage.Live => _live ??= new LivePage(),
            DashboardPage.Connections => _connections ??= new ConnectionsPage(),
            DashboardPage.Shield => _shield ??= new ShieldPage(),
            DashboardPage.Radar => _radar ??= new RadarPage(),
            DashboardPage.Security => _security ??= new SecurityPage(),
            DashboardPage.Speed => _speed ??= new SpeedPage(),
            DashboardPage.Doctor => _doctor ??= new DoctorPage(),
            DashboardPage.Booster => _booster ??= new BoosterPage(),
            DashboardPage.Limiter => _limiter ??= new LimiterPage(),
            DashboardPage.Settings => _settingsPage ??= new SettingsPage(),
            _ => _stats ??= new StatsPage()
        };

        bool changed = !ReferenceEquals(PageHost.Content, view);
        _parkedPrimary = null;
        _currentPage = page;
        PageHost.Content = view;

        switch (page)
        {
            case DashboardPage.Home: NavHome.IsChecked = true; break;
            case DashboardPage.Apps: NavApps.IsChecked = true; break;
            case DashboardPage.LiveTable: NavLiveTable.IsChecked = true; break;
            case DashboardPage.Live: NavLive.IsChecked = true; break;
            case DashboardPage.Connections: NavConnections.IsChecked = true; break;
            case DashboardPage.Shield: NavShield.IsChecked = true; break;
            case DashboardPage.Radar: NavRadar.IsChecked = true; break;
            case DashboardPage.Security: NavSecurity.IsChecked = true; break;
            case DashboardPage.Speed: NavSpeed.IsChecked = true; break;
            case DashboardPage.Doctor: NavDoctor.IsChecked = true; break;
            case DashboardPage.Booster: NavBooster.IsChecked = true; break;
            case DashboardPage.Limiter: NavLimiter.IsChecked = true; break;
            case DashboardPage.Settings: NavSettings.IsChecked = true; break;
            default: NavStats.IsChecked = true; break;
        }

        if (changed)
        {
            Motion.PageEnter(view);
            view.UpdateLayout();
            Motion.Stagger(Cards(view));
        }
    }

    private IEnumerable<UIElement> Cards(DependencyObject root)
    {
        var cardStyle = TryFindResource("CardPanel") as Style;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Border b && ReferenceEquals(b.Style, cardStyle)) yield return b;
            else if (child is DependencyObject d)
                foreach (var inner in Cards(d)) yield return inner;
        }
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, NavHome)) Navigate(DashboardPage.Home);
        else if (ReferenceEquals(sender, NavApps)) Navigate(DashboardPage.Apps);
        else if (ReferenceEquals(sender, NavLiveTable)) Navigate(DashboardPage.LiveTable);
        else if (ReferenceEquals(sender, NavLive)) Navigate(DashboardPage.Live);
        else if (ReferenceEquals(sender, NavConnections)) Navigate(DashboardPage.Connections);
        else if (ReferenceEquals(sender, NavShield)) Navigate(DashboardPage.Shield);
        else if (ReferenceEquals(sender, NavRadar)) Navigate(DashboardPage.Radar);
        else if (ReferenceEquals(sender, NavSecurity)) Navigate(DashboardPage.Security);
        else if (ReferenceEquals(sender, NavSpeed)) Navigate(DashboardPage.Speed);
        else if (ReferenceEquals(sender, NavDoctor)) Navigate(DashboardPage.Doctor);
        else if (ReferenceEquals(sender, NavBooster)) Navigate(DashboardPage.Booster);
        else if (ReferenceEquals(sender, NavLimiter)) Navigate(DashboardPage.Limiter);
        else if (ReferenceEquals(sender, NavSettings)) Navigate(DashboardPage.Settings);
        else Navigate(DashboardPage.Stats);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (CmdPalette.Visibility == Visibility.Visible) CmdPalette.Close();
            else CmdPalette.Open(this);
            e.Handled = true;
        }
        else if (e.Key == Key.Oem5 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OnToggleSplitView(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void OnCommandPaletteClick(object sender, RoutedEventArgs e) => CmdPalette.Open(this);

    public void NavigateToLimiterApp(string appName)
    {
        Navigate(DashboardPage.Limiter);
        _limiter?.SelectAppByName(appName);
    }

    // ---------- Mavzu tugmasi ----------

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        _settings.Theme = _settings.Theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        _settings.Commit();
    }

    private void OnSettingsChanged()
    {
        ThemeManager.ApplyTitleBar(this, _settings.Theme);
        ThemeManager.ApplyBackdrop(this, _settings.Backdrop);
        UpdateThemeButton();
        ApplyExperienceMode();
        UpdateLiveSidebarStatus();
    }

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e) => UpdateThemeButton();

    private void UpdateThemeButton()
    {
        bool dark = _settings.Theme == AppTheme.Dark;
        ThemeBtn.Content = dark ? "\uE706" : "\uE708";
        ThemeBtn.ToolTip = Loc.T(dark ? "theme_light" : "theme_dark");
    }
}
