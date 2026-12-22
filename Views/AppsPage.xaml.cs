using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Jadval qatori: ikonka, tushunarli nom, yuklab olish/yuborish, jami, ulush va bosilganda domenlar tafsiloti.</summary>
public sealed class UsageRowVm : INotifyPropertyChanged
{
    private string _down = "", _up = "", _total = "", _expandedSitesText = "";
    private double _share;
    private object? _icon;
    private bool _isExpanded;

    public string Key { get; }
    public string Display { get; }
    public string Sub { get; }
    public bool HasSub => Sub.Length > 0;
    public string Letter { get; }
    public string AvatarColor { get; }

    public UsageRowVm(string key, string display, string sub)
    {
        Key = key;
        Display = display;
        Sub = sub;
        Letter = display.Length > 0 ? display.Substring(0, 1).ToUpperInvariant() : "?";
        AvatarColor = AvatarPalette.ColorFor(key);
    }

    public string Down { get => _down; private set => Set(ref _down, value, nameof(Down)); }
    public string Up { get => _up; private set => Set(ref _up, value, nameof(Up)); }
    public string Total { get => _total; private set => Set(ref _total, value, nameof(Total)); }
    public double Share { get => _share; private set => Set(ref _share, value, nameof(Share)); }
    public object? Icon { get => _icon; set => Set(ref _icon, value, nameof(Icon), nameof(NoIcon), nameof(IconSize)); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value, nameof(IsExpanded)); }
    public string ExpandedSitesText { get => _expandedSitesText; set => Set(ref _expandedSitesText, value, nameof(ExpandedSitesText)); }
    public bool IsAppRow { get; set; } = true;
    public bool IsSiteRow { get; set; }
    public double IconSize => _icon is System.Windows.Media.Imaging.BitmapSource b && b.PixelWidth < 48 ? 20 : 28;
    public bool NoIcon => _icon == null;

    public void Update(string down, string up, string total, double share)
    {
        Down = down;
        Up = up;
        Total = total;
        Share = share;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, params string[] names)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        foreach (string n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>Kun/hafta/oy bo'yicha qaysi ilova, sayt va platforma qancha trafik sarflagani (qidiruv, Top-5 Donut va domenlar tafsiloti bilan).</summary>
public partial class AppsPage : UserControl
{
    private static readonly string[] DonutPalette = ["#38BDF8", "#818CF8", "#34D399", "#FB923C", "#F472B6"];
    private static readonly string[] MonoPaletteDark = ["#FAFAFA", "#D4D4D8", "#A1A1AA", "#71717A", "#52525B"];
    private static readonly string[] MonoPaletteLight = ["#09090B", "#3F3F46", "#71717A", "#A1A1AA", "#D4D4D8"];

    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<UsageRowVm> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string _period = "today";
    private string _view = "apps";
    private string? _expandedKey;
    private int _reloadBusy;
    private int _ticks;

    public AppsPage()
    {
        InitializeComponent();
        RowsList.ItemsSource = _rows;
        PToday.IsChecked = true;
        VApps.IsChecked = true;

        _timer.Tick += (_, _) =>
        {
            if (_app.IsRemoteBackend && (++_ticks % 2 == 1)) _ = ReloadRemoteUsageAsync();
            else Refresh();
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            if (_app.IsRemoteBackend) _ = ReloadRemoteUsageAsync();
            else Refresh();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
        };
    }

    private void OnSettingsChanged() => Refresh();

    private async Task ReloadRemoteUsageAsync()
    {
        if (Interlocked.Exchange(ref _reloadBusy, 1) != 0) return;
        try
        {
            await Task.Run(() => _app.Hub.Usage.Load()).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(Refresh);
        }
        catch { }
        finally { Volatile.Write(ref _reloadBusy, 0); }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder != null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string t) { _period = t; Refresh(); }
    }

    private void OnViewChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string t) { _view = t; _expandedKey = null; _rows.Clear(); Refresh(); }
    }

    private void OnAppRowClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) != null) return;
        if (_view == "platforms") return;
        if (sender is not FrameworkElement { DataContext: UsageRowVm vm }) return;
        _expandedKey = _expandedKey == vm.Key ? null : vm.Key;
        Refresh();
    }

    private static Button? FindParentButton(DependencyObject obj)
    {
        DependencyObject? cur = obj;
        while (cur != null)
        {
            if (cur is Button b) return b;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private void OnQuickOpenLimiter(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UsageRowVm vm }) return;
        if (Window.GetWindow(this) is AppWindow win) win.NavigateToLimiterApp(vm.Key);
    }

    private void OnQuickBlockApp(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UsageRowVm vm }) return;
        string? path = _app.Hub.Usage.GetPath(vm.Key);
        _ = Task.Run(() => _app.Backend.UpsertRule(new LimitRule
        {
            App = vm.Key,
            ExePath = path ?? "",
            ManualBlock = true,
            Enabled = true
        }));
    }

    private void OnQuickBlockSite(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UsageRowVm vm }) return;
        _ = Task.Run(() => _app.Backend.AddShieldCustomRule(vm.Key, isAllow: false));
        vm.ExpandedSitesText = $"🛡 {vm.Key} — {Loc.T("shield_site_blocked_msg")}";
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    private (DateTime From, DateTime To) Range()
    {
        DateTime today = DateTime.Today;
        return _period switch
        {
            "week" => (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
            "month" => (new DateTime(today.Year, today.Month, 1), today),
            _ => (today, today)
        };
    }

    private static SolidColorBrush FreezeHex(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private void UpdateDonut(List<UsageItem> items, StatsUnit unit)
    {
        Top5Card.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) return;

        string[] pal = _app.Settings.Style == UiStyle.Monochrome
            ? (_app.Settings.Theme == AppTheme.Dark ? MonoPaletteDark : MonoPaletteLight)
            : DonutPalette;

        var top5 = items.Take(5).ToList();
        long sumAll = Math.Max(1, items.Sum(i => i.Total));
        var slices = new List<DonutSlice>();
        Top5Legend.Children.Clear();

        for (int i = 0; i < top5.Count; i++)
        {
            var it = top5[i];
            string label = _view == "apps"
                ? AppInfoCache.Instance.Display(it.Name, _app.Hub.Usage.GetPath(it.Name))
                : it.Name;
            var brush = FreezeHex(pal[i % pal.Length]);
            slices.Add(new DonutSlice(label, it.Total, brush));

            double pct = it.Total * 100.0 / sumAll;
            var pill = new Border
            {
                Margin = new Thickness(0, 0, 8, 6),
                Padding = new Thickness(9, 4, 9, 4),
                CornerRadius = new CornerRadius(10)
            };
            pill.SetResourceReference(Border.BackgroundProperty, "SegBg");
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = brush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            var txt = new TextBlock { Text = $"{label}  {pct:0}% ({Format.Volume(it.Total, unit)})", FontSize = 11.5, FontWeight = FontWeights.SemiBold };
            txt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(txt);
            pill.Child = sp;
            Top5Legend.Children.Add(pill);
        }

        Top5Donut.SetData(slices);
        if (SunburstChart != null)
            SunburstChart.SetData(AppCategoryCatalog.GroupForSunburst(items), unit);
    }

    private void OnChartTypeChanged(object sender, RoutedEventArgs e)
    {
        if (DonutPanel == null || SunburstChart == null) return;
        bool sun = ChartSunburstBtn?.IsChecked == true;
        DonutPanel.Visibility = sun ? Visibility.Collapsed : Visibility.Visible;
        SunburstChart.Visibility = sun ? Visibility.Visible : Visibility.Collapsed;
    }

    // #20 Ilova Xulq-atvor Pasporti + #50 Authenticode Raqamli Imzo
    private async void OnQuickPassport(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UsageRowVm row }) return;
        var conns = await Task.Run(() => _app.Backend.GetConnections());
        var pass = await Task.Run(() => AdvancedAnalyticsService.BuildAppPassport(NetMeterDb.Default, row.Key, conns));
        var sig = await Task.Run(() => SignatureAuditService.Verify(_app.Hub.Usage.GetPath(row.Key)));
        var u = _app.Settings.StatsUnit;
        string cost = TrafficCostCalculator.FormatCost(pass.TotalBytes, _app.Settings.PricePerGb, _app.Settings.CurrencySymbol);
        string text =
            $"🪪 ILOVA PASPORTI: {row.Display} ({pass.App})\n\n" +
            $"Toifa: {pass.Category}  |  Raqamli imzo: {sig.BadgeText}\n" +
            $"Birinchi aniqlangan: {(pass.FirstSeenDate.HasValue ? pass.FirstSeenDate.Value.ToString("dd.MM.yyyy") : "—")}\n" +
            $"Faol kunlar: {pass.ActiveDays} kun  |  Jami: {Format.Volume(pass.TotalBytes, u)}{(string.IsNullOrEmpty(cost) ? "" : $" (~{cost})")}\n" +
            $"Xavf darajasi: {pass.RiskLevel} ({pass.RiskReason})\n" +
            $"Faol portlar: {(pass.ActivePorts.Count > 0 ? string.Join(", ", pass.ActivePorts) : "yo'q")}\n" +
            $"Top domenlar: {(pass.TopDomains.Count > 0 ? string.Join(", ", pass.TopDomains) : "yo'q")}";
        MessageBox.Show(text, $"Pasport — {row.Display}", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Refresh()
    {
        var status = _app.MonitorStatus;
        AdminBanner.Visibility = status.Active ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = status.Elevated && status.Error != null
            ? Loc.T("monitor_error") + ": " + status.Error
            : Loc.T("admin_needed_text");

        var (from, to) = Range();
        var (apps, sites) = _app.Hub.Usage.Range(from, to);
        List<UsageItem> allItems = _view switch
        {
            "sites" => sites.Take(200).ToList(),
            "platforms" => AppUsageStore.GroupByPlatform(sites).Take(100).ToList(),
            _ => apps.Take(100).ToList()
        };

        bool adv = _app.Settings.IsAdvanced;
        if (AppChartModeBox != null) AppChartModeBox.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (!adv && ChartSunburstBtn?.IsChecked == true) { ChartDonutBtn.IsChecked = true; OnChartTypeChanged(this, new RoutedEventArgs()); }

        var unit = _app.Settings.StatsUnit;
        var weeklyTrends = adv && _view == "apps" ? ProAnalyticsExtras.ComputeWeeklyTrends(_app.Hub.Usage, DateTime.Today) : null;
        UpdateDonut(allItems, unit);

        string q = (SearchBox?.Text ?? "").Trim();
        List<UsageItem> items = q.Length == 0
            ? allItems
            : allItems.Where(i =>
            {
                if (i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
                if (_view == "apps")
                {
                    string disp = AppInfoCache.Instance.Display(i.Name, _app.Hub.Usage.GetPath(i.Name));
                    if (disp.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }).ToList();

        long max = items.Count > 0 ? items.Max(i => i.Total) : 0;

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            string down = Format.Volume(it.Down, unit), up = Format.Volume(it.Up, unit);
            string trend = (weeklyTrends != null && weeklyTrends.TryGetValue(it.Name, out double tr))
                ? (tr >= 0 ? $" ↑+{tr:0}%" : $" ↓{tr:0}%")
                : "";
            string total = Format.Volume(it.Total, unit) + trend;
            double share = max > 0 ? (double)it.Total / max : 0;

            UsageRowVm vm;
            if (i < _rows.Count && _rows[i].Key == it.Name)
            {
                vm = _rows[i];
                vm.Update(down, up, total, share);
            }
            else
            {
                vm = CreateRow(it);
                vm.Update(down, up, total, share);
                if (i < _rows.Count) _rows[i] = vm; else _rows.Add(vm);
            }

            bool exp = (_view is "apps" or "sites") && string.Equals(_expandedKey, it.Name, StringComparison.OrdinalIgnoreCase);
            vm.IsAppRow = _view == "apps";
            vm.IsSiteRow = _view == "sites";
            vm.IsExpanded = exp;
            if (exp && _view == "apps")
            {
                var appSites = _app.Hub.Usage.SitesForApp(it.Name, from, to, 12);
                string cost = TrafficCostCalculator.FormatCost(it.Total, _app.Settings.PricePerGb, _app.Settings.CurrencySymbol);
                string cat = AppCategoryCatalog.Categorize(it.Name);
                string prefix = $"[{cat}{(string.IsNullOrEmpty(cost) ? "" : $" · {cost}")}]  ";
                vm.ExpandedSitesText = appSites.Count == 0
                    ? prefix + Loc.T("apps_no_sites")
                    : prefix + string.Join("   ·   ", appSites.Select(s => $"{s.Name} ({Format.Volume(s.Total, unit)})"));
            }
            else if (exp && _view == "sites")
            {
                vm.ExpandedSitesText = $"{it.Name}  •  ↓ {down}  ↑ {up}";
            }
        }
        while (_rows.Count > items.Count) _rows.RemoveAt(_rows.Count - 1);

        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UsageRowVm CreateRow(UsageItem it)
    {
        if (_view == "apps")
        {
            string? path = _app.Hub.Usage.GetPath(it.Name);
            string display = AppInfoCache.Instance.Display(it.Name, path);
            var vm = new UsageRowVm(it.Name, display, string.Equals(display, it.Name, StringComparison.OrdinalIgnoreCase) ? "" : it.Name);
            vm.Icon = AppInfoCache.Instance.Icon(it.Name, path);
            if (vm.Icon == null)
            {
                string? appDom = IconRules.ResolveDomainForEntity(it.Name) ?? IconRules.ResolveDomainForEntity(display);
                vm.Icon = SiteIconService.Instance.TryGet(appDom);
                if (vm.Icon == null && !string.IsNullOrEmpty(appDom)) LoadSiteIcon(vm, appDom);
            }
            return vm;
        }

        var site = new UsageRowVm(it.Name, it.Name, "");
        string? domain = _view == "platforms"
            ? (PlatformCatalog.DomainOf(it.Name) ?? IconRules.ResolveDomainForEntity(it.Name))
            : (IconRules.ResolveDomainForEntity(it.Name) ?? it.Name);
        site.Icon = SiteIconService.Instance.TryGet(domain);
        if (site.Icon == null && !string.IsNullOrEmpty(domain)) LoadSiteIcon(site, domain);
        return site;
    }

    private async void LoadSiteIcon(UsageRowVm vm, string? domain)
    {
        try
        {
            var icon = await SiteIconService.Instance.GetAsync(domain, allowNetwork: true);
            if (icon != null) await Dispatcher.InvokeAsync(() => vm.Icon = icon);
        }
        catch { }
    }
}
