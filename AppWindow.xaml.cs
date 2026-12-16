using System.ComponentModel;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Views;

namespace TrafficMonitor;

/// <summary>Asosiy oyna: chap menyu + Statistika / Jonli / Sozlamalar sahifalari.</summary>
public partial class AppWindow : Window
{
    private readonly AppSettings _settings = ((App)Application.Current).Settings;
    private StatsPage? _stats;
    private LivePage? _live;
    private ConnectionsPage? _connections;
    private AppsPage? _apps;
    private SpeedPage? _speed;
    private LimiterPage? _limiter;
    private SettingsPage? _settingsPage;
    private bool _forceClose;
    private bool _closing;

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
        Closed += (_, _) =>
        {
            _settings.Changed -= OnSettingsChanged;
            Loc.Instance.PropertyChanged -= OnLocChanged;
        };

        UpdateThemeButton();
    }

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

        e.Cancel = true; // avval yopilish animatsiyasi, keyin haqiqiy yopish
        if (_closing) return;
        _closing = true;
        Motion.PopOut(LayoutRoot, RootScale, () =>
        {
            _forceClose = true;
            Close();
        });
    }

    /// <summary>Dasturdan chiqishda animatsiyasiz yopadi.</summary>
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
            DashboardPage.Apps => _apps ??= new AppsPage(),
            DashboardPage.Live => _live ??= new LivePage(),
            DashboardPage.Connections => _connections ??= new ConnectionsPage(),
            DashboardPage.Speed => _speed ??= new SpeedPage(),
            DashboardPage.Limiter => _limiter ??= new LimiterPage(),
            DashboardPage.Settings => _settingsPage ??= new SettingsPage(),
            _ => _stats ??= new StatsPage()
        };

        bool changed = !ReferenceEquals(PageHost.Content, view);
        PageHost.Content = view;

        switch (page)
        {
            case DashboardPage.Apps: NavApps.IsChecked = true; break;
            case DashboardPage.Live: NavLive.IsChecked = true; break;
            case DashboardPage.Connections: NavConnections.IsChecked = true; break;
            case DashboardPage.Speed: NavSpeed.IsChecked = true; break;
            case DashboardPage.Limiter: NavLimiter.IsChecked = true; break;
            case DashboardPage.Settings: NavSettings.IsChecked = true; break;
            default: NavStats.IsChecked = true; break;
        }

        if (changed)
        {
            Motion.Fade(view, 0, 1, 180);
            view.UpdateLayout();
            Motion.Stagger(Cards(view)); // kartochkalar birin-ketin paydo bo'ladi
        }
    }

    /// <summary>Sahifaning yuqori darajadagi kartochkalari (CardPanel uslubidagi Border).</summary>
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
        if (ReferenceEquals(sender, NavApps)) Navigate(DashboardPage.Apps);
        else if (ReferenceEquals(sender, NavLive)) Navigate(DashboardPage.Live);
        else if (ReferenceEquals(sender, NavConnections)) Navigate(DashboardPage.Connections);
        else if (ReferenceEquals(sender, NavSpeed)) Navigate(DashboardPage.Speed);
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
    }

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e) => UpdateThemeButton();

    /// <summary>Tugma bosilganda o'tiladigan rejim ikonkasini ko'rsatadi: tungi -> quyosh, kunduzgi -> oy.</summary>
    private void UpdateThemeButton()
    {
        bool dark = _settings.Theme == AppTheme.Dark;
        ThemeBtn.Content = dark ? "\uE706" : "\uE708";
        ThemeBtn.ToolTip = Loc.T(dark ? "theme_light" : "theme_dark");
    }
}
