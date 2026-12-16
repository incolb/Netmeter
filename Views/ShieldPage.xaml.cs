using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class DnsStreamRowView
{
    private static readonly Brush BlockedBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush HunterBrush = Freeze(Color.FromRgb(0xFB, 0x92, 0x3C));
    private static readonly Brush UrlBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush PornBrush = Freeze(Color.FromRgb(0xC0, 0x84, 0xFC));
    private static readonly Brush AllowedBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush BlockedBg = Freeze(Color.FromArgb(0x28, 0xEF, 0x44, 0x44));
    private static readonly Brush HunterBg = Freeze(Color.FromArgb(0x28, 0xFB, 0x92, 0x3C));
    private static readonly Brush UrlBg = Freeze(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8));
    private static readonly Brush PornBg = Freeze(Color.FromArgb(0x28, 0xA8, 0x55, 0xF7));
    private static readonly Brush AllowedBg = Freeze(Color.FromArgb(0x22, 0x10, 0xB9, 0x81));

    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string Domain { get; }
    public bool Blocked { get; }
    public string TimeText { get; }
    public string MetaText { get; }
    public string BadgeText { get; }
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
    public Brush StatusBrush => !Blocked ? AllowedBrush : BadgeText switch
    {
        "Hunter" => HunterBrush,
        "UrlFilter" => UrlBrush,
        "Adult" => PornBrush,
        _ => BlockedBrush
    };
    public Brush BadgeBg => !Blocked ? AllowedBg : BadgeText switch
    {
        "Hunter" => HunterBg,
        "UrlFilter" => UrlBg,
        "Adult" => PornBg,
        _ => BlockedBg
    };
    public string ActionLabel => Blocked ? Loc.T("shield_btn_allow") : Loc.T("shield_btn_block");

    public DnsStreamRowView(DnsQueryLogItem item)
    {
        Domain = item.Domain;
        Blocked = item.Blocked;
        TimeText = item.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
        MetaText = $"{item.App} • {item.Source} ({item.QueryType})";
        BadgeText = item.Blocked ? (string.IsNullOrEmpty(item.Category) ? "BLOCKED" : item.Category) : "";
    }
}

public sealed class TopBlockedRowView
{
    public string Domain { get; init; } = "";
    public string HitsText { get; init; } = "";
    public double Share { get; init; }
}

public sealed class CustomRuleRowView
{
    private static readonly Brush Red = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush Green = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string Domain { get; init; } = "";
    public bool IsAllow { get; init; }
    public Brush ColorBrush => IsAllow ? Green : Red;
}

public sealed class CustomFilterUrlRowView
{
    public string Id { get; init; } = "";
    public bool Enabled { get; init; }
    public string TitleLine { get; init; } = "";
    public string MetaLine { get; init; } = "";

    public static CustomFilterUrlRowView From(CustomFilterSource f) => new()
    {
        Id = f.Id,
        Enabled = f.Enabled,
        TitleLine = $"{f.Name}  [{f.Category}]  •  {(f.RuleCount > 0 ? $"+{f.RuleCount:N0}" : "…")}",
        MetaLine = f.LastUpdatedUtc.HasValue
            ? $"{f.Url}  ({f.LastUpdatedUtc.Value.ToLocalTime():dd.MM HH:mm})"
            : f.Url
    };
}

public sealed class DnsPresetRowView
{
    private static readonly Brush Fast = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush Mid = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush Slow = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush Muted = Freeze(Color.FromRgb(0x94, 0xA3, 0xB8));
    private static readonly Brush ActiveBorder = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush NormalBorder = Freeze(Color.FromArgb(0x33, 0x94, 0xA3, 0xB8));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string SubText { get; init; } = "";
    public bool BlocksAds { get; init; }
    public string LatencyText { get; init; } = "";
    public Brush LatencyBrush { get; init; } = Muted;
    public bool IsActive { get; init; }
    public Brush BorderBrush => IsActive ? ActiveBorder : NormalBorder;
    public string ButtonLabel => IsActive ? Loc.T("shield_dns_active") : Loc.T("shield_dns_apply");

    public static DnsPresetRowView From(DnsPreset p, int latencyMs, string activeId) => new()
    {
        Id = p.Id,
        Name = p.Name,
        SubText = string.IsNullOrEmpty(p.Primary) ? p.Tagline : $"{p.Primary} / {p.Secondary} • {p.Tagline}",
        BlocksAds = p.BlocksAds,
        LatencyText = latencyMs > 0 ? $"{latencyMs} ms" : "",
        LatencyBrush = latencyMs <= 0 ? Muted : latencyMs < 35 ? Fast : latencyMs < 85 ? Mid : Slow,
        IsActive = string.Equals(p.Id, activeId, StringComparison.OrdinalIgnoreCase)
    };
}

public partial class ShieldPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly Dictionary<string, int> _dnsLatencies = new(StringComparer.OrdinalIgnoreCase);
    private ShieldSnapshot? _snap;
    private List<ShieldDailyPoint> _last7 = new();
    private int _refreshBusy;
    private bool _syncingUi;

    public ShieldPage()
    {
        InitializeComponent();
        Shield7DayChart.Mode = StatsChartMode.Bars;
        Shield7DayChart.ValueFormatter = v => $"{v:N0}";
        Shield7DayChart.ActiveChanged += idx =>
        {
            if (idx >= 0 && idx < _last7.Count)
            {
                var p = _last7[idx];
                Chart7DaySelected.Text = $"{p.Day}: {p.Blocked:N0} / {p.Queries:N0} (Banner: {p.AntiBanner:N0}, Anti-Porn: {p.AntiPorn:N0}, Hunter: {p.Hunter:N0})";
            }
        };

        Radar.Clicked += () =>
        {
            if (MasterToggle != null)
            {
                MasterToggle.IsChecked = MasterToggle.IsChecked != true;
                PushConfig();
            }
        };

        BindPlaceholder(CustomDomainBox, CustomDomainPh);
        BindPlaceholder(HunterTestBox, HunterTestPh);
        BindPlaceholder(UrlPatternBox, UrlPatternPh);
        BindPlaceholder(FilterNameBox, FilterNamePh);
        BindPlaceholder(FilterUrlBox, FilterUrlPh);

        HunterTestBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) RunHunterTest(); };
        UrlPatternBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) OnAddUrlRuleClick(this, new RoutedEventArgs()); };

        _timer.Tick += (_, _) => _ = RefreshAsync();
        Loaded += (_, _) =>
        {
            RenderDnsPresets();
            LoadDetectedBrowsers();
            _ = RefreshAsync();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private static void BindPlaceholder(TextBox box, TextBlock ph) =>
        box.TextChanged += (_, _) => ph.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void OnSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelProtect == null) return;
        PanelProtect.Visibility = TabProtect.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelFilters.Visibility = TabFilters.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAnalytics.Visibility = TabAnalytics.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelBrowserDns.Visibility = TabBrowserDns.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabAnalytics.IsChecked == true && _snap != null) RenderAnalytics(_snap);
    }

    private void LoadDetectedBrowsers()
    {
        try { BrowserTerminatorService.EnsureExtensionGenerated(config: _snap?.Config, urlRules: _snap?.UrlRules, customBlockedDomains: _snap?.CustomBlock); } catch { }
        BrowsersWrap.Children.Clear();
        var browsers = BrowserTerminatorService.DetectInstalledBrowsers();
        var pillStyle = TryFindResource("PillButton") as Style;
        foreach (var b in browsers)
        {
            var captured = b;
            var btn = new Button
            {
                Style = pillStyle,
                Content = $"🛡 {b.Name}",
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 6),
                ToolTip = $"{b.ExtensionsUrl} — {BrowserTerminatorService.ExtensionDir}"
            };
            btn.Click += (_, _) =>
            {
                string dir = BrowserTerminatorService.EnsureExtensionGenerated(config: _snap?.Config, urlRules: _snap?.UrlRules, customBlockedDomains: _snap?.CustomBlock);
                try { Clipboard.SetText(dir); } catch { }
                BrowserTerminatorService.OpenBrowserExtensionsPage(captured);
                ExtStatusText.Text = $"✓ {captured.Name} ({captured.ExtensionsUrl}) — {Loc.T("shield_ext_copied")}: {dir}";
            };
            BrowsersWrap.Children.Add(btn);
        }
    }

    private void OnOpenExtFolderClick(object sender, RoutedEventArgs e)
    {
        BrowserTerminatorService.EnsureExtensionGenerated(config: _snap?.Config, urlRules: _snap?.UrlRules, customBlockedDomains: _snap?.CustomBlock);
        BrowserTerminatorService.OpenExtensionFolder();
        ExtStatusText.Text = $"📁 {BrowserTerminatorService.ExtensionDir}";
    }

    private void OnCopyExtPathClick(object sender, RoutedEventArgs e)
    {
        string dir = BrowserTerminatorService.EnsureExtensionGenerated(config: _snap?.Config, urlRules: _snap?.UrlRules, customBlockedDomains: _snap?.CustomBlock);
        try { Clipboard.SetText(dir); } catch { }
        ExtStatusText.Text = $"✓ {Loc.T("shield_ext_copied")}: {dir}";
    }

    private async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshBusy, 1) != 0) return;
        try
        {
            var snap = await Task.Run(() => _app.Backend.GetShieldSnapshot()).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => ApplySnapshot(snap));
        }
        catch { }
        finally { Volatile.Write(ref _refreshBusy, 0); }
    }

    private void ApplySnapshot(ShieldSnapshot snap)
    {
        _snap = snap;
        _syncingUi = true;
        try
        {
            var cfg = snap.Config;
            bool wdActive = _app.LatestSnapshot?.WinDivertActive == true;
            bool elevated = _app.LatestSnapshot?.Elevated == true || Services.Net.EtwNetworkMonitor.IsElevated;

            KernelDot.Fill = wdActive
                ? new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81))
                : new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
            KernelText.Text = wdActive
                ? Loc.T("shield_kernel_active")
                : (elevated ? Loc.T("shield_kernel_idle") : Loc.T("shield_admin_hint"));

            MasterToggle.IsChecked = cfg.Enabled;
            ModeStandard.IsChecked = cfg.Mode == ShieldMode.Standard;
            ModeStrict.IsChecked = cfg.Mode == ShieldMode.Strict;
            ModeTerminator.IsChecked = cfg.Mode == ShieldMode.Terminator;

            AntiBannerToggle.IsChecked = cfg.AntiBanner;
            UrlFilterToggle.IsChecked = cfg.UrlFilterEnabled;
            SmartAntiPornToggle.IsChecked = cfg.SmartAntiPorn || cfg.BlockAdult;
            SafeSearchToggle.IsChecked = cfg.EnforceSafeSearch;

            SniToggle.IsChecked = cfg.BlockTlsSni;
            QuicToggle.IsChecked = cfg.BlockQuic;
            DohToggle.IsChecked = cfg.BlockDohBypass;
            CnameHttpToggle.IsChecked = cfg.BlockCnameCloaking && cfg.BlockHttpAds;

            CatAdsToggle.IsChecked = cfg.BlockAds;
            CatTrackersToggle.IsChecked = cfg.BlockTrackers;
            CatMalwareToggle.IsChecked = cfg.BlockMalware;
            CatTelemetryToggle.IsChecked = cfg.BlockTelemetry;
            CatSocialToggle.IsChecked = cfg.BlockSocial;
            CatAdultToggle.IsChecked = cfg.BlockAdult || cfg.SmartAntiPorn;

            double ratio = snap.QueriesToday > 0 ? (double)snap.BlockedToday / snap.QueriesToday : 0;
            Radar.UpdateState(cfg.Enabled, ratio, cfg.Mode);

            ShieldStatusText.Text = !cfg.Enabled
                ? Loc.T("shield_status_off")
                : (cfg.Mode == ShieldMode.Terminator ? "TERMINATOR ACTIVE" : Loc.T("shield_status_on"));
            RulesCountText.Text = $"{snap.TotalRulesCount:N0} {Loc.T("shield_rules_unit")}";
            ListUpdateInfoText.Text = snap.UpdatingLists
                ? Loc.T("shield_updating")
                : (!string.IsNullOrEmpty(snap.UpdateMessage)
                    ? snap.UpdateMessage
                    : (snap.LastListUpdateUtc.HasValue
                        ? $"{Loc.T("shield_last_upd")}: {snap.LastListUpdateUtc.Value.ToLocalTime():dd.MM HH:mm}"
                        : Loc.T("shield_builtin_ready")));

            UpdateListsBtn.IsEnabled = !snap.UpdatingLists;

            BlockedCountText.Text = snap.BlockedToday.ToString("N0");
            BlockRateText.Text = $"{ratio * 100:0.0}% {Loc.T("shield_of_queries")}";
            SavedBytesText.Text = Format.Volume(snap.SavedBytesToday, _app.Settings.StatsUnit);
            QueriesCountText.Text = snap.QueriesToday.ToString("N0");

            AntiBannerSub.Text = $"{Loc.T("shield_antibanner_desc")} • {snap.AntiBannerBlockedToday:N0} {Loc.T("today").ToLowerInvariant()}";
            int urlCount = snap.UrlRules?.Count(r => r.Enabled) ?? 0;
            UrlFilterSub.Text = $"{urlCount} {Loc.T("shield_url_active")} • {snap.UrlFilterBlockedToday:N0} {Loc.T("today").ToLowerInvariant()}";
            int adultCount = snap.Categories.FirstOrDefault(c => c.Category == "Adult")?.DomainCount ?? 0;
            AntiPornSub.Text = $"{adultCount:N0} NSFW + Zero-Day AI • {snap.AntiPornBlockedToday:N0} {Loc.T("today").ToLowerInvariant()}";

            SetCatSub(snap, "Ads", CatAdsSub);
            SetCatSub(snap, "Trackers", CatTrackersSub);
            SetCatSub(snap, "Malware", CatMalwareSub);
            SetCatSub(snap, "Telemetry", CatTelemetrySub);
            SetCatSub(snap, "Social", CatSocialSub);
            SetCatSub(snap, "Adult", CatAdultSub);

            RenderStream();
            RenderCustomRules(snap);
            RenderFiltersTab(snap);
            if (TabAnalytics.IsChecked == true) RenderAnalytics(snap);
            RenderDnsPresets();
        }
        finally { _syncingUi = false; }
    }

    private void RenderFiltersTab(ShieldSnapshot snap)
    {
        UrlRulesList.ItemsSource = snap.UrlRules ?? new List<UrlFilterRule>();
        var cfRows = (snap.CustomFilters ?? new List<CustomFilterSource>()).Select(CustomFilterUrlRowView.From).ToList();
        CustomFilterUrlsList.ItemsSource = cfRows;
        CustomFiltersEmpty.Visibility = cfRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderAnalytics(ShieldSnapshot snap)
    {
        StatAntiBannerText.Text = snap.AntiBannerBlockedToday.ToString("N0");
        StatUrlFilterText.Text = snap.UrlFilterBlockedToday.ToString("N0");
        StatAntiPornText.Text = snap.AntiPornBlockedToday.ToString("N0");
        StatHunterText.Text = snap.HunterBlockedToday.ToString("N0");

        // 7-kunlik grafik
        _last7 = snap.Last7Days ?? new List<ShieldDailyPoint>();
        var pts = _last7.Select(p =>
        {
            string lbl = DateTime.TryParse(p.Day, out var dt) ? dt.ToString("dd.MM") : p.Day;
            return new ChartPoint(lbl, p.Blocked);
        }).ToList();
        Shield7DayChart.SetData(pts);

        // Kategoriyalar Donut diagrammasi
        long adsVal = snap.AntiBannerBlockedToday;
        long trkVal = snap.Categories.FirstOrDefault(c => c.Category == "Trackers")?.BlockedToday ?? 0;
        long telVal = snap.Categories.FirstOrDefault(c => c.Category == "Telemetry")?.BlockedToday ?? 0;
        long pornVal = snap.AntiPornBlockedToday;
        long huntVal = snap.HunterBlockedToday;
        long malVal = snap.Categories.FirstOrDefault(c => c.Category == "Malware")?.BlockedToday ?? 0;

        var slices = new List<DonutSlice>();
        AddSlice(slices, "Anti-Banner", adsVal, Color.FromRgb(0xF4, 0x3F, 0x5E));
        AddSlice(slices, "Trackers", trkVal, Color.FromRgb(0xFB, 0xBF, 0x24));
        AddSlice(slices, "Telemetry", telVal, Color.FromRgb(0x38, 0xBD, 0xF8));
        AddSlice(slices, "Ad-Hunter", huntVal, Color.FromRgb(0xFB, 0x92, 0x3C));
        AddSlice(slices, "Anti-Porn", pornVal, Color.FromRgb(0x10, 0xB9, 0x81));
        AddSlice(slices, "Malware", malVal, Color.FromRgb(0xA8, 0x55, 0xF7));
        ShieldDonut.SetData(slices);

        ShieldDonutLegend.Children.Clear();
        foreach (var sl in slices)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 10, 2) };
            sp.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = sl.Brush, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = $"{sl.Label}: {sl.Value:N0}", FontSize = 11, Foreground = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray });
            ShieldDonutLegend.Children.Add(sp);
        }

        // Ilovalar bo'yicha
        var apps = snap.TopBlockedApps ?? new List<ShieldAppStat>();
        long maxApp = apps.Count > 0 ? Math.Max(1, apps[0].Blocked) : 1;
        TopAppsBlockedList.ItemsSource = apps.Select(a => new TopBlockedRowView
        {
            Domain = a.App,
            HitsText = $"{a.Blocked:N0}",
            Share = a.Blocked * 100.0 / maxApp
        }).ToList();
        TopAppsEmpty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Top bloklangan domenlar
        long maxDom = snap.TopBlocked.Count > 0 ? Math.Max(1, snap.TopBlocked[0].Hits) : 1;
        TopBlockedList.ItemsSource = snap.TopBlocked.Take(10).Select(t => new TopBlockedRowView
        {
            Domain = t.Domain,
            HitsText = $"{t.Hits:N0}",
            Share = t.Hits * 100.0 / maxDom
        }).ToList();
        TopEmpty.Visibility = snap.TopBlocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void AddSlice(List<DonutSlice> list, string name, long val, Color c)
    {
        if (val <= 0) return;
        var b = new SolidColorBrush(c);
        b.Freeze();
        list.Add(new DonutSlice(name, val, b));
    }

    private static void SetCatSub(ShieldSnapshot snap, string name, TextBlock tb)
    {
        var st = snap.Categories.FirstOrDefault(c => string.Equals(c.Category, name, StringComparison.OrdinalIgnoreCase));
        if (st == null) { tb.Text = ""; return; }
        tb.Text = st.BlockedToday > 0
            ? $"{st.DomainCount:N0} • +{st.BlockedToday:N0} {Loc.T("today").ToLowerInvariant()}"
            : $"{st.DomainCount:N0} {Loc.T("shield_domains_short")}";
    }

    private void RenderStream()
    {
        if (_snap == null || StreamList == null) return;
        string q = (StreamSearch.Text ?? "").Trim();
        StreamSearchPh.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool onlyBlocked = StreamBlocked.IsChecked == true;
        bool onlyAllowed = StreamAllowed.IsChecked == true;

        var rows = _snap.RecentQueries.Where(item =>
        {
            if (onlyBlocked && !item.Blocked) return false;
            if (onlyAllowed && item.Blocked) return false;
            if (q.Length > 0 &&
                !item.Domain.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.App.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Category.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Source.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).Take(80).Select(x => new DnsStreamRowView(x)).ToList();

        StreamList.ItemsSource = rows;
        StreamEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderCustomRules(ShieldSnapshot snap)
    {
        var list = new List<CustomRuleRowView>();
        foreach (string d in snap.CustomBlock) list.Add(new CustomRuleRowView { Domain = d, IsAllow = false });
        foreach (string d in snap.CustomAllow) list.Add(new CustomRuleRowView { Domain = d, IsAllow = true });
        CustomRulesList.ItemsSource = list;
    }

    private void RenderDnsPresets()
    {
        string active = _snap?.Config.ActiveDnsPreset ?? "auto";
        var rows = DnsSwitcherService.Presets.Select(p =>
        {
            _dnsLatencies.TryGetValue(p.Id, out int ms);
            return DnsPresetRowView.From(p, ms, active);
        }).ToList();
        DnsPresetsList.ItemsSource = rows;
    }

    private void PushConfig()
    {
        if (_syncingUi) return;
        ShieldMode mode = ModeTerminator.IsChecked == true ? ShieldMode.Terminator
                        : ModeStrict.IsChecked == true ? ShieldMode.Strict
                        : ShieldMode.Standard;
        bool cnameHttp = CnameHttpToggle.IsChecked == true;
        bool antiPorn = SmartAntiPornToggle.IsChecked == true || CatAdultToggle.IsChecked == true;

        var cfg = new ShieldConfig
        {
            Enabled = MasterToggle.IsChecked == true,
            Mode = mode,
            BlockAds = CatAdsToggle.IsChecked == true,
            AntiBanner = AntiBannerToggle.IsChecked == true,
            UrlFilterEnabled = UrlFilterToggle.IsChecked == true,
            BlockTrackers = CatTrackersToggle.IsChecked == true,
            BlockMalware = CatMalwareToggle.IsChecked == true,
            BlockTelemetry = CatTelemetryToggle.IsChecked == true,
            BlockSocial = CatSocialToggle.IsChecked == true,
            BlockAdult = antiPorn,
            SmartAntiPorn = antiPorn,
            EnforceSafeSearch = SafeSearchToggle.IsChecked == true,
            BlockTlsSni = SniToggle.IsChecked == true,
            BlockQuic = QuicToggle.IsChecked == true,
            BlockDohBypass = DohToggle.IsChecked == true,
            BlockCnameCloaking = cnameHttp,
            BlockHttpAds = cnameHttp,
            ActiveDnsPreset = _snap?.Config.ActiveDnsPreset ?? "auto"
        };
        _ = Task.Run(() => _app.Backend.UpdateShieldConfig(cfg)).ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnSmartAntiPornToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncingUi) return;
        CatAdultToggle.IsChecked = SmartAntiPornToggle.IsChecked;
        PushConfig();
    }

    private void OnMasterToggleClick(object sender, RoutedEventArgs e) => PushConfig();
    private void OnCategoryToggleClick(object sender, RoutedEventArgs e)
    {
        if (!_syncingUi && ReferenceEquals(sender, CatAdultToggle))
            SmartAntiPornToggle.IsChecked = CatAdultToggle.IsChecked;
        PushConfig();
    }
    private void OnModeChanged(object sender, RoutedEventArgs e) => PushConfig();
    private void OnStreamFilterChanged(object sender, RoutedEventArgs e) => RenderStream();
    private void OnStreamSearchChanged(object sender, TextChangedEventArgs e) => RenderStream();

    private void OnTestDomainClick(object sender, RoutedEventArgs e) => RunHunterTest();

    private async void RunHunterTest()
    {
        string dom = (HunterTestBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(dom)) return;
        var res = await Task.Run(() => _app.Backend.TestShieldDomain(dom));
        if (res.Blocked)
        {
            HunterVerdictText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
            HunterVerdictText.Text = $"🛡 TERMINATED ({res.Score}/100) • {res.Reason}";
        }
        else
        {
            HunterVerdictText.Foreground = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));
            HunterVerdictText.Text = $"✓ SAFE ({res.Score}/100)";
        }
    }

    private void OnStreamQuickAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DnsStreamRowView row }) return;
        bool makeAllow = row.Blocked;
        _ = Task.Run(() => _app.Backend.AddShieldCustomRule(row.Domain, makeAllow))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnAddCustomBlock(object sender, RoutedEventArgs e) => AddCustom(false);
    private void OnAddCustomAllow(object sender, RoutedEventArgs e) => AddCustom(true);

    private void AddCustom(bool isAllow)
    {
        string dom = DnsShieldEngine.NormalizeDomain(CustomDomainBox.Text);
        if (string.IsNullOrEmpty(dom) || !dom.Contains('.')) return;
        CustomDomainBox.Text = "";
        _ = Task.Run(() => _app.Backend.AddShieldCustomRule(dom, isAllow))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnRemoveCustomRule(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string dom }) return;
        _ = Task.Run(() => _app.Backend.RemoveShieldCustomRule(dom))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    // ---- URL-Filtr amallari ----

    private void OnAddUrlRuleClick(object sender, RoutedEventArgs e)
    {
        string pat = (UrlPatternBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(pat)) return;
        UrlPatternBox.Text = "";
        var rule = new UrlFilterRule { Pattern = pat, Category = "CustomURL", Enabled = true };
        _ = Task.Run(() => _app.Backend.UpsertUrlFilterRule(rule))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnToggleUrlRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: UrlFilterRule rule } cb) return;
        var upd = new UrlFilterRule { Id = rule.Id, Pattern = rule.Pattern, Category = rule.Category, Enabled = cb.IsChecked == true };
        _ = Task.Run(() => _app.Backend.UpsertUrlFilterRule(upd))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnRemoveUrlRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _ = Task.Run(() => _app.Backend.RemoveUrlFilterRule(id))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    // ---- Custom Filter URL amallari ----

    private void OnAddCustomFilterUrlClick(object sender, RoutedEventArgs e)
    {
        string url = (FilterUrlBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(url)) return;
        string name = (FilterNameBox.Text ?? "").Trim();
        string cat = (FilterCatCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ads";
        FilterNameBox.Text = "";
        FilterUrlBox.Text = "";
        _ = Task.Run(() => _app.Backend.AddCustomFilterUrl(name, url, cat))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnPresetStevenBlack(object sender, RoutedEventArgs e) =>
        AddFilterPreset("StevenBlack Unified", "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts", "Ads");

    private void OnPresetOisdNsfw(object sender, RoutedEventArgs e) =>
        AddFilterPreset("OISD NSFW Mega", "https://nsfw.oisd.nl/domainswild2", "Adult");

    private void OnPresetHageziGambling(object sender, RoutedEventArgs e) =>
        AddFilterPreset("HaGeZi Gambling", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/gambling-onlydomains.txt", "Ads");

    private void AddFilterPreset(string name, string url, string cat)
    {
        _ = Task.Run(() => _app.Backend.AddCustomFilterUrl(name, url, cat))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnToggleCustomFilterUrlClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: CustomFilterUrlRowView row } cb) return;
        _ = Task.Run(() => _app.Backend.ToggleCustomFilterUrl(row.Id, cb.IsChecked == true))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnRemoveCustomFilterUrlClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _ = Task.Run(() => _app.Backend.RemoveCustomFilterUrl(id))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private async void OnUpdateListsClick(object sender, RoutedEventArgs e)
    {
        UpdateListsBtn.IsEnabled = false;
        ListUpdateInfoText.Text = Loc.T("shield_updating");
        try
        {
            var res = await Task.Run(() => _app.Backend.UpdateShieldLists());
            ListUpdateInfoText.Text = res.Message;
            await RefreshAsync();
        }
        finally
        {
            UpdateListsBtn.IsEnabled = true;
        }
    }

    private async void OnClearStatsClick(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _app.Backend.ClearShieldStats());
        await RefreshAsync();
    }

    private async void OnBenchmarkDnsClick(object sender, RoutedEventArgs e)
    {
        BenchDnsBtn.IsEnabled = false;
        DnsStatusText.Text = Loc.T("shield_dns_benching");
        try
        {
            var results = await DnsSwitcherService.BenchmarkAllAsync();
            foreach (var r in results)
                if (r.LatencyMs > 0) _dnsLatencies[r.Id] = r.LatencyMs;

            var fastest = results.Where(r => r.LatencyMs > 0).OrderBy(r => r.LatencyMs).FirstOrDefault();
            DnsStatusText.Text = fastest != null
                ? $"{Loc.T("shield_dns_fastest")}: {fastest.Name} ({fastest.LatencyMs} ms)"
                : Loc.T("shield_dns_hint");
            RenderDnsPresets();
        }
        finally
        {
            BenchDnsBtn.IsEnabled = true;
        }
    }

    private async void OnApplyDnsClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string presetId } btn) return;
        btn.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _app.Backend.ApplyDnsPreset(presetId));
            DnsStatusText.Text = res.Ok ? $"✓ {res.Message}" : $"⚠ {res.Message}";
            await RefreshAsync();
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }
}
