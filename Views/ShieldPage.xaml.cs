using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        MetaText = $"{item.TimestampUtc.ToLocalTime():HH:mm:ss} • {item.Source}";
        BadgeText = item.Blocked ? (string.IsNullOrEmpty(item.Category) ? "BLOCKED" : item.Category) : "";
    }
}

public sealed class TopBlockedRowView
{
    public string Domain { get; init; } = "";
    public string HitsText { get; init; } = "";
    public double Share { get; init; }
}

public sealed class LanDnsClientRowView
{
    public string ClientIp { get; init; } = "";
    public string StatsLine { get; init; } = "";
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
        TitleLine = $"{f.Name} [{f.Category}] • {(f.RuleCount > 0 ? $"+{f.RuleCount:N0}" : "…")}",
        MetaLine = f.LastUpdatedUtc.HasValue ? $"{f.Url} ({f.LastUpdatedUtc.Value.ToLocalTime():dd.MM HH:mm})" : f.Url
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
    private static readonly Brush GreenAccent = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush CyanAccent = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush CrimsonAccent = Freeze(Color.FromRgb(0xF4, 0x3F, 0x5E));
    private static readonly Brush PurpleAccent = Freeze(Color.FromRgb(0xA8, 0x55, 0xF7));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DnsLatencyTracker _dnsLatency = new();
    private int _dnsProbeTick;
    private readonly Dictionary<string, int> _dnsLatencies = new(StringComparer.OrdinalIgnoreCase);
    private ShieldSnapshot? _snap;
    private LanDnsServerStatus? _lanDnsSnap;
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
                Chart7DaySelected.Text = $"{p.Day}: {p.Blocked:N0} / {p.Queries:N0}";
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

        HunterTestBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) RunHunterTest(); };
        UrlPatternBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) OnAddUrlRuleClick(this, new RoutedEventArgs()); };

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

    private void OnViewTabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelSimple == null) return;
        bool simple = TabSimple.IsChecked == true;
        PanelSimple.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
        PanelPro.Visibility = simple ? Visibility.Collapsed : Visibility.Visible;
        if (!simple && _snap != null) RenderProExtras(_snap);
    }

    private async void OnParanoiaToggleClick(object sender, RoutedEventArgs e)
    {
        bool next = !(_app.LatestSnapshot?.ParanoiaMode == true || _app.Settings.ParanoiaMode);
        _app.Settings.ParanoiaMode = next;
        _app.Settings.Commit();
        await Task.Run(() => _app.Backend.SetParanoiaMode(next));
        await _app.RefreshSnapshotAsync();
        await RefreshAsync();
    }

    // #47 Windows hosts fayli vizual tahrirchisi
    private void OnOpenHostsEditorClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Window
        {
            Title = "Windows Hosts Tahrirchisi",
            Width = 520, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        var dp = new DockPanel { Margin = new Thickness(16) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var ipBox = new TextBox { Width = 110, Text = "0.0.0.0", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 0) };
        var hostBox = new TextBox { Width = 190, Text = "ads.example.com", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 0) };
        var addBtn = new Button { Content = "+ Qo'shish", Style = (Style)FindResource("PillButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
        var delBtn = new Button { Content = "O'chirish", Style = (Style)FindResource("DangerPillButton"), Padding = new Thickness(10, 4, 10, 4) };
        top.Children.Add(ipBox); top.Children.Add(hostBox); top.Children.Add(addBtn); top.Children.Add(delBtn);
        DockPanel.SetDock(top, Dock.Top);

        var statusTxt = new TextBlock { FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };
        statusTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        DockPanel.SetDock(statusTxt, Dock.Bottom);

        var list = new ListBox { Background = Brushes.Transparent };
        void Reload()
        {
            var entries = HostsFileService.ReadEntries();
            list.ItemsSource = entries.Select(x => $"{x.Ip,-16} {x.Host} {(string.IsNullOrEmpty(x.Comment) ? "" : "# " + x.Comment)}").ToList();
            statusTxt.Text = $"Jami {entries.Count} ta yozuv ({HostsFileService.HostsPath})";
        }
        addBtn.Click += (_, _) => { var r = HostsFileService.AddEntry(ipBox.Text, hostBox.Text); statusTxt.Text = r.Message; Reload(); };
        delBtn.Click += (_, _) =>
        {
            if (list.SelectedItem is string s)
            {
                var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) { var r = HostsFileService.RemoveEntry(parts[1]); statusTxt.Text = r.Message; Reload(); }
            }
        };
        Reload();
        dp.Children.Add(top); dp.Children.Add(statusTxt); dp.Children.Add(list);
        dlg.Content = dp;
        dlg.ShowDialog();
    }

    private void LoadDetectedBrowsers()
    {
        _ = Task.Run(() =>
        {
            var pre = BrowserTerminatorService.CheckExtensionStatus();
            int rulesCnt = _app.Backend.SyncBrowserExtension();
            var post = BrowserTerminatorService.CheckExtensionStatus();
            Dispatcher.InvokeAsync(() =>
            {
                if (ExtRulesCountText != null)
                    ExtRulesCountText.Text = $"{rulesCnt:N0} DNR qoida";
                if (ExtVerText != null && ExtVerBadge != null)
                {
                    if (!post.Exists)
                    {
                        ExtVerText.Text = "⚠ O'rnatilmagan";
                        ExtVerText.Foreground = CrimsonAccent;
                        ExtVerBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0xF4, 0x3F, 0x5E));
                    }
                    else if (pre.UpdateAvailable && pre.Exists)
                    {
                        ExtVerText.Text = $"↻ v{pre.InstalledVersion} → v{post.InstalledVersion}";
                        ExtVerText.Foreground = CyanAccent;
                        ExtVerBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8));
                    }
                    else
                    {
                        ExtVerText.Text = $"✓ v{post.InstalledVersion}";
                        ExtVerText.Foreground = GreenAccent;
                        ExtVerBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x10, 0xB9, 0x81));
                    }
                }
            });
        });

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
                Padding = new Thickness(11, 6, 11, 6),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = $"{b.ExtensionsUrl} — {BrowserTerminatorService.ExtensionDir}"
            };
            btn.Click += async (_, _) =>
            {
                int rulesCnt = await Task.Run(() => _app.Backend.SyncBrowserExtension());
                string dir = BrowserTerminatorService.ExtensionDir;
                try { Clipboard.SetText(dir); } catch { }
                BrowserTerminatorService.OpenBrowserExtensionsPage(captured);
                if (ExtRulesCountText != null) ExtRulesCountText.Text = $"{rulesCnt:N0} DNR qoida";
                ExtStatusText.Text = $"✓ {captured.Name} ({captured.ExtensionsUrl}) — Ad-Terminator v4 ({rulesCnt:N0} qoida) {Loc.T("shield_ext_copied")}: {dir}";
            };
            BrowsersWrap.Children.Add(btn);
        }
    }

    private async void OnOpenExtFolderClick(object sender, RoutedEventArgs e)
    {
        int rulesCnt = await Task.Run(() => _app.Backend.SyncBrowserExtension());
        if (ExtRulesCountText != null) ExtRulesCountText.Text = $"{rulesCnt:N0} DNR qoida";
        BrowserTerminatorService.OpenExtensionFolder();
        ExtStatusText.Text = $"📁 {BrowserTerminatorService.ExtensionDir} ({rulesCnt:N0} DNR qoida)";
    }

    private async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshBusy, 1) != 0) return;
        try
        {
            var (snap, lanDns) = await Task.Run(() => (_app.Backend.GetShieldSnapshot(), _app.Backend.GetLanDnsStatus())).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                _lanDnsSnap = lanDns;
                ApplySnapshot(snap);
            });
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

            KernelDot.Fill = wdActive ? GreenAccent : new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
            KernelText.Text = wdActive
                ? Loc.T("shield_kernel_active")
                : (elevated ? Loc.T("shield_kernel_idle") : Loc.T("shield_admin_hint"));

            MasterToggle.IsChecked = cfg.Enabled;
            HighlightLevelCard(cfg.Level, cfg.Enabled);

            // Pro switches
            CatAdsToggle.IsChecked = cfg.BlockAds;
            AntiBannerToggle.IsChecked = cfg.AntiBanner;
            UrlFilterToggle.IsChecked = cfg.UrlFilterEnabled;
            CatTrackersToggle.IsChecked = cfg.BlockTrackers;
            CatMalwareToggle.IsChecked = cfg.BlockMalware;
            CatTelemetryToggle.IsChecked = cfg.BlockTelemetry;
            CatSocialToggle.IsChecked = cfg.BlockSocial;
            SmartAntiPornToggle.IsChecked = cfg.SmartAntiPorn || cfg.BlockAdult;
            SafeSearchToggle.IsChecked = cfg.EnforceSafeSearch;
            SniToggle.IsChecked = cfg.BlockTlsSni;
            QuicToggle.IsChecked = cfg.BlockQuic;
            DohToggle.IsChecked = cfg.BlockDohBypass;
            CnameHttpToggle.IsChecked = cfg.BlockCnameCloaking && cfg.BlockHttpAds;
            CisAdsToggle.IsChecked = cfg.BlockCisAds;
            DesktopAppAdsToggle.IsChecked = cfg.BlockDesktopAppAds;
            SponsorBlockToggle.IsChecked = cfg.SponsorBlockEnabled;

            double ratio = snap.QueriesToday > 0 ? (double)snap.BlockedToday / snap.QueriesToday : 0;
            Radar.UpdateState(cfg.Enabled, ratio, cfg.Mode);

            ShieldStatusText.Text = !cfg.Enabled
                ? Loc.T("shield_status_off")
                : cfg.Level switch
                {
                    ProtectionLevel.Light => Loc.T("shield_lvl_light"),
                    ProtectionLevel.Balanced => Loc.T("shield_lvl_balanced"),
                    ProtectionLevel.Family => Loc.T("shield_lvl_family"),
                    _ => "TERMINATOR"
                };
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
            var sav = AdvancedAnalyticsService.EstimateShieldSavings(snap.BlockedToday);
            SavedBytesText.Text = snap.SavedBytesToday > 0 ? Format.Volume(snap.SavedBytesToday, _app.Settings.StatsUnit) : $"{sav.SavedMb:0.#} MB";
            SavedTimeText.Text = $"⏱ ~{sav.SavedMinutes:0.#} daq va ~{sav.SavedMb:0.#} MB tejaldi";
            QueriesCountText.Text = snap.QueriesToday.ToString("N0");

            // #23 Paranoia holati
            bool paranoia = _app.LatestSnapshot?.ParanoiaMode == true || _app.Settings.ParanoiaMode;
            ParanoiaBtn.Content = paranoia ? "🔒 Paranoia: YOQIQ" : "🔒 Paranoia";

            // #21 Trekerlar bog'lanish grafigi & #42 Jonli DNS kechikishi
            TrackerGraph?.SetLinks(AdvancedAnalyticsService.BuildTrackerGraph(NetMeterDb.Default, snap.RecentQueries));
            if (++_dnsProbeTick % 2 == 1)
            {
                _ = Task.Run(async () =>
                {
                    var dl = await _dnsLatency.ProbeAsync();
                    await Dispatcher.InvokeAsync(() => DnsLatencyChart?.Update(dl));
                });
            }

            // 7 kunlik grafik + 4 modul hisoblagichi (Umumiy ekranda)
            StatAntiBannerText.Text = snap.AntiBannerBlockedToday.ToString("N0");
            StatUrlFilterText.Text = snap.UrlFilterBlockedToday.ToString("N0");
            StatAntiPornText.Text = snap.AntiPornBlockedToday.ToString("N0");
            StatHunterText.Text = snap.HunterBlockedToday.ToString("N0");

            _last7 = snap.Last7Days ?? new List<ShieldDailyPoint>();
            var pts = _last7.Select(p =>
            {
                string lbl = DateTime.TryParse(p.Day, out var dt) ? dt.ToString("dd.MM") : p.Day;
                return new ChartPoint(lbl, p.Blocked);
            }).ToList();
            Shield7DayChart.SetData(pts);

            RenderStream();
            if (TabPro.IsChecked == true) RenderProExtras(snap);
        }
        finally { _syncingUi = false; }
    }

    private void HighlightLevelCard(ProtectionLevel level, bool enabled)
    {
        var defBorder = TryFindResource("CardBorder") as Brush ?? Brushes.Gray;
        SetCardHighlight(LvlLightCard, enabled && level == ProtectionLevel.Light, GreenAccent, defBorder);
        SetCardHighlight(LvlBalancedCard, enabled && level == ProtectionLevel.Balanced, CyanAccent, defBorder);
        SetCardHighlight(LvlTerminatorCard, enabled && level == ProtectionLevel.Terminator, CrimsonAccent, defBorder);
        SetCardHighlight(LvlFamilyCard, enabled && level == ProtectionLevel.Family, PurpleAccent, defBorder);
    }

    private static void SetCardHighlight(Border card, bool active, Brush accent, Brush def)
    {
        card.BorderBrush = active ? accent : def;
        card.BorderThickness = active ? new Thickness(2) : new Thickness(1);
        card.Opacity = active ? 1.0 : 0.78;
    }

    private void ApplyProtectionLevel(ProtectionLevel lvl)
    {
        var cfg = (_snap?.Config ?? new ShieldConfig()).Clone();
        cfg.ApplyLevel(lvl);
        _ = Task.Run(() => _app.Backend.UpdateShieldConfig(cfg))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnLevelLightClick(object sender, MouseButtonEventArgs e) => ApplyProtectionLevel(ProtectionLevel.Light);
    private void OnLevelBalancedClick(object sender, MouseButtonEventArgs e) => ApplyProtectionLevel(ProtectionLevel.Balanced);
    private void OnLevelTerminatorClick(object sender, MouseButtonEventArgs e) => ApplyProtectionLevel(ProtectionLevel.Terminator);
    private void OnLevelFamilyClick(object sender, MouseButtonEventArgs e) => ApplyProtectionLevel(ProtectionLevel.Family);

    private void RenderProExtras(ShieldSnapshot snap)
    {
        UrlRulesList.ItemsSource = snap.UrlRules ?? new List<UrlFilterRule>();
        var cfRows = (snap.CustomFilters ?? new List<CustomFilterSource>()).Select(CustomFilterUrlRowView.From).ToList();
        CustomFilterUrlsList.ItemsSource = cfRows;
        CustomFiltersEmpty.Visibility = cfRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Custom domain rules
        var cList = new List<CustomRuleRowView>();
        foreach (string d in snap.CustomBlock) cList.Add(new CustomRuleRowView { Domain = d, IsAllow = false });
        foreach (string d in snap.CustomAllow) cList.Add(new CustomRuleRowView { Domain = d, IsAllow = true });
        CustomRulesList.ItemsSource = cList;

        // Donut
        var slices = new List<DonutSlice>();
        AddSlice(slices, "Banner", snap.AntiBannerBlockedToday, Color.FromRgb(0xF4, 0x3F, 0x5E));
        AddSlice(slices, "Trackers", snap.Categories.FirstOrDefault(c => c.Category == "Trackers")?.BlockedToday ?? 0, Color.FromRgb(0xFB, 0xBF, 0x24));
        AddSlice(slices, "Telemetry", snap.Categories.FirstOrDefault(c => c.Category == "Telemetry")?.BlockedToday ?? 0, Color.FromRgb(0x38, 0xBD, 0xF8));
        AddSlice(slices, "Hunter", snap.HunterBlockedToday, Color.FromRgb(0xFB, 0x92, 0x3C));
        AddSlice(slices, "Anti-Porn", snap.AntiPornBlockedToday, Color.FromRgb(0x10, 0xB9, 0x81));
        AddSlice(slices, "Malware", snap.Categories.FirstOrDefault(c => c.Category == "Malware")?.BlockedToday ?? 0, Color.FromRgb(0xA8, 0x55, 0xF7));
        ShieldDonut.SetData(slices);

        ShieldDonutLegend.Children.Clear();
        foreach (var sl in slices)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 8, 2) };
            sp.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = sl.Brush, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = $"{sl.Label}: {sl.Value:N0}", FontSize = 10.5, Foreground = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray });
            ShieldDonutLegend.Children.Add(sp);
        }

        // Top blocked domains
        long maxDom = snap.TopBlocked.Count > 0 ? Math.Max(1, snap.TopBlocked[0].Hits) : 1;
        TopBlockedList.ItemsSource = snap.TopBlocked.Take(8).Select(t => new TopBlockedRowView
        {
            Domain = t.Domain,
            HitsText = $"{t.Hits:N0}",
            Share = t.Hits * 100.0 / maxDom
        }).ToList();
        TopEmpty.Visibility = snap.TopBlocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderProxyAndLanDns();
        RenderDnsPresets();
    }

    private void RenderProxyAndLanDns()
    {
        var ps = _app.HttpsProxy?.GetStatus();
        if (ps != null)
        {
            ProxyStatusDot.Fill = ps.Running ? GreenAccent : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            ProxyStatusText.Text = ps.Running ? $"Faol • 127.0.0.1:{ps.Port}" : "O'chiq";
            ProxyToggleBtn.Content = ps.Running ? "⏹ Proxy O'chirish" : "▶ Proxy Yoqish";
            ProxyCertText.Text = !string.IsNullOrEmpty(ps.LastError)
                ? $"⚠ {ps.LastError}"
                : (ps.CertInstalled
                    ? $"✓ CA sertifikat o'rnatilgan ({ps.CertThumbprint[..Math.Min(10, ps.CertThumbprint.Length)]}...) • Bank/Gov avtomatik chetlab o'tiladi"
                    : "ℹ Sertifikat hali o'rnatilmagan (HTTPS kontent tozalash uchun avval sertifikatni o'rnating)");
            ProxyAdsText.Text = ps.AdsBlocked.ToString("N0");
            ProxyVideoText.Text = ps.VideoAdsStripped.ToString("N0");
            ProxyHtmlText.Text = ps.HtmlInjected.ToString("N0");
            ProxyBypassText.Text = ps.BypassedTunnels.ToString("N0");
        }

        var ld = _lanDnsSnap;
        if (ld != null)
        {
            LanDnsDot.Fill = ld.Running ? GreenAccent : new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            LanDnsStatusText.Text = ld.Running ? $"Faol • {ld.BindIp}:{ld.Port} ({ld.UpstreamMode})" : "O'chiq";
            LanDnsToggleBtn.Content = ld.Running ? "⏹ LAN DNS O'chirish" : "▶ LAN DNS Yoqish";
            LanDnsHintText.Text = !string.IsNullOrEmpty(ld.LastError)
                ? $"⚠ {ld.LastError}"
                : $"Router / Telefon / Smart TV DNS manzili: {ld.BindIp} (Upstream: {ld.UpstreamDns})";
            LanDnsQueriesText.Text = ld.TotalQueries.ToString("N0");
            LanDnsBlockedText.Text = ld.BlockedQueries.ToString("N0");
            LanDnsCacheText.Text = ld.CachedHits.ToString("N0");
            if (LanDnsEncText != null) LanDnsEncText.Text = ld.EncryptedQueries.ToString("N0");
            SyncLanDnsUpstreamCombo();
            LanDnsClientsList.ItemsSource = ld.Clients.Select(c => new LanDnsClientRowView
            {
                ClientIp = c.ClientIp,
                StatsLine = $"{c.Queries:N0} so'rov • {c.Blocked:N0} blok"
            }).ToList();
        }
    }

    private void SyncLanDnsUpstreamCombo()
    {
        if (LanDnsUpstreamCombo == null || _syncingUi) return;
        _syncingUi = true;
        try
        {
            string mode = _app.Settings.LanDnsUpstreamMode ?? "UDP";
            string url = _app.Settings.LanDnsDohUrl ?? LanDnsServerService.DefaultDohUrl;
            int idx = 0;
            for (int i = 0; i < LanDnsUpstreamCombo.Items.Count; i++)
            {
                if (LanDnsUpstreamCombo.Items[i] is ComboBoxItem { Tag: string tag })
                {
                    var parts = tag.Split('|');
                    if (parts[0].Equals(mode, StringComparison.OrdinalIgnoreCase) &&
                        (mode != "DoH" || (parts.Length > 1 && parts[1].Equals(url, StringComparison.OrdinalIgnoreCase))))
                    {
                        idx = i;
                        break;
                    }
                }
            }
            if (LanDnsUpstreamCombo.SelectedIndex != idx)
                LanDnsUpstreamCombo.SelectedIndex = idx;
        }
        finally { _syncingUi = false; }
    }

    private async void OnLanDnsUpstreamChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi) return;
        if (LanDnsUpstreamCombo?.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var parts = tag.Split('|');
        string mode = parts[0];
        string dohUrl = parts.Length > 1 && mode == "DoH" ? parts[1] : _app.Settings.LanDnsDohUrl;
        _app.Settings.LanDnsUpstreamMode = mode;
        _app.Settings.LanDnsDohUrl = dohUrl;
        _app.Settings.Commit();
        _lanDnsSnap = await Task.Run(() => _app.Backend.SetLanDnsUpstream(mode, dohUrl));
        RenderProxyAndLanDns();
    }

    private async void OnInstallProxyCertClick(object sender, RoutedEventArgs e)
    {
        InstallCertBtn.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _app.HttpsProxy.InstallRootCertificate());
            ProxyCertText.Text = res.Ok ? $"✓ {res.Message}" : $"⚠ {res.Message}";
            RenderProxyAndLanDns();
        }
        finally { InstallCertBtn.IsEnabled = true; }
    }

    private async void OnUninstallProxyCertClick(object sender, RoutedEventArgs e)
    {
        UninstallCertBtn.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _app.HttpsProxy.UninstallRootCertificate());
            var cfg = (_snap?.Config ?? new ShieldConfig()).Clone();
            if (cfg.HttpsProxyEnabled)
            {
                cfg.HttpsProxyEnabled = false;
                await Task.Run(() => _app.Backend.UpdateShieldConfig(cfg));
            }
            ProxyCertText.Text = res.Ok ? $"✓ {res.Message}" : $"⚠ {res.Message}";
            RenderProxyAndLanDns();
        }
        finally { UninstallCertBtn.IsEnabled = true; }
    }

    private async void OnToggleHttpsProxyClick(object sender, RoutedEventArgs e)
    {
        ProxyToggleBtn.IsEnabled = false;
        try
        {
            bool running = _app.HttpsProxy.IsRunning;
            if (!running)
            {
                if (!_app.HttpsProxy.IsRootCertificateInstalled(out _))
                {
                    var certRes = await Task.Run(() => _app.HttpsProxy.InstallRootCertificate());
                    if (!certRes.Ok)
                    {
                        ProxyCertText.Text = $"⚠ {certRes.Message}";
                        return;
                    }
                }
                _app.ReloadLocalHttpsShield();
                var res = await Task.Run(() => _app.HttpsProxy.Start());
                ProxyCertText.Text = res.Ok ? $"✓ {res.Message}" : $"⚠ {res.Message}";
            }
            else
            {
                await Task.Run(() => _app.HttpsProxy.Stop());
            }

            var cfg = (_snap?.Config ?? new ShieldConfig()).Clone();
            cfg.HttpsProxyEnabled = _app.HttpsProxy.IsRunning;
            await Task.Run(() => _app.Backend.UpdateShieldConfig(cfg));
            RenderProxyAndLanDns();
        }
        finally { ProxyToggleBtn.IsEnabled = true; }
    }

    private async void OnToggleLanDnsClick(object sender, RoutedEventArgs e)
    {
        LanDnsToggleBtn.IsEnabled = false;
        try
        {
            bool next = !(_lanDnsSnap?.Running == true);
            _lanDnsSnap = await Task.Run(() => _app.Backend.SetLanDnsRunning(next));
            RenderProxyAndLanDns();
        }
        finally { LanDnsToggleBtn.IsEnabled = true; }
    }

    private void OnCopyLanDnsIpClick(object sender, RoutedEventArgs e)
    {
        string ip = _lanDnsSnap?.BindIp ?? LanDnsServerService.GetPrimaryLanIpv4() ?? "127.0.0.1";
        try { Clipboard.SetText(ip); } catch { }
        LanDnsHintText.Text = $"✓ Nusxalandi: {ip} — Router/Telefon DNS sozlamasiga kiriting";
    }

    private static void AddSlice(List<DonutSlice> list, string name, long val, Color c)
    {
        if (val <= 0) return;
        list.Add(new DonutSlice(name, val, Freeze(c)));
    }

    private void RenderStream()
    {
        if (_snap == null || StreamList == null) return;
        string q = (StreamSearch.Text ?? "").Trim();
        StreamSearchPh.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool onlyBlocked = StreamBlocked.IsChecked == true;

        var rows = _snap.RecentQueries.Where(item =>
        {
            if (onlyBlocked && !item.Blocked) return false;
            if (q.Length > 0 &&
                !item.Domain.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Category.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !item.Source.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).Take(60).Select(x => new DnsStreamRowView(x)).ToList();

        StreamList.ItemsSource = rows;
        StreamEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        bool cnameHttp = CnameHttpToggle.IsChecked == true;
        bool antiPorn = SmartAntiPornToggle.IsChecked == true;
        var prev = _snap?.Config ?? new ShieldConfig();

        var cfg = new ShieldConfig
        {
            Enabled = MasterToggle.IsChecked == true,
            Level = antiPorn ? ProtectionLevel.Family : prev.Level,
            Mode = prev.Mode,
            BlockAds = CatAdsToggle.IsChecked == true,
            BlockCisAds = CisAdsToggle.IsChecked == true,
            BlockDesktopAppAds = DesktopAppAdsToggle.IsChecked == true,
            AntiBanner = AntiBannerToggle.IsChecked == true,
            SponsorBlockEnabled = SponsorBlockToggle.IsChecked == true,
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
            HttpsProxyEnabled = prev.HttpsProxyEnabled,
            LanDnsServerEnabled = prev.LanDnsServerEnabled,
            ActiveDnsPreset = prev.ActiveDnsPreset
        };
        _ = Task.Run(() =>
        {
            _app.Backend.UpdateShieldConfig(cfg);
            _app.ReloadLocalHttpsShield();
        }).ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnMasterToggleClick(object sender, RoutedEventArgs e) => PushConfig();
    private void OnManualSwitchClick(object sender, RoutedEventArgs e) => PushConfig();
    private void OnStreamFilterChanged(object sender, RoutedEventArgs e) => RenderStream();
    private void OnStreamSearchChanged(object sender, TextChangedEventArgs e) => RenderStream();

    private void OnTestDomainClick(object sender, RoutedEventArgs e) => RunHunterTest();

    private async void RunHunterTest()
    {
        string dom = (HunterTestBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(dom)) return;
        var res = await Task.Run(() => _app.Backend.TestShieldDomain(dom));
        HunterVerdictText.Foreground = res.Blocked ? CrimsonAccent : GreenAccent;
        HunterVerdictText.Text = res.Blocked
            ? $"🛡 TERMINATED ({res.Score}/100) • {res.Reason}"
            : $"✓ SAFE ({res.Score}/100)";
    }

    private void OnStreamQuickAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DnsStreamRowView row }) return;
        bool isAllow = row.Blocked;
        if (!isAllow && DnsShieldEngine.IsOfficialProtectedDomain(DnsShieldEngine.NormalizeDomain(row.Domain)))
        {
            var ans = MessageBox.Show(
                $"\"{row.Domain}\" — rasmiy ishonchli platforma! Uni bloklasangiz ushbu sayt/ilova ochilmay qoladi.\n\nRostdan ham bloklamoqchimisiz?",
                "NetMeter DNS Qalqon",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;
        }
        _ = Task.Run(() => _app.Backend.AddShieldCustomRule(row.Domain, isAllow))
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

    private void OnAddUrlRuleClick(object sender, RoutedEventArgs e)
    {
        string pat = (UrlPatternBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(pat)) return;
        UrlPatternBox.Text = "";
        _ = Task.Run(() => _app.Backend.UpsertUrlFilterRule(new UrlFilterRule { Pattern = pat, Category = "CustomURL", Enabled = true }))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnToggleUrlRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: UrlFilterRule rule } cb) return;
        _ = Task.Run(() => _app.Backend.UpsertUrlFilterRule(new UrlFilterRule { Id = rule.Id, Pattern = rule.Pattern, Category = rule.Category, Enabled = cb.IsChecked == true }))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnRemoveUrlRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        _ = Task.Run(() => _app.Backend.RemoveUrlFilterRule(id))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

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

    private void OnPresetStevenBlack(object sender, RoutedEventArgs e) => AddFilterPreset("StevenBlack", "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts", "Ads");
    private void OnPresetOisdNsfw(object sender, RoutedEventArgs e) => AddFilterPreset("OISD NSFW", "https://nsfw.oisd.nl/domainswild2", "Adult");
    private void OnPresetHageziGambling(object sender, RoutedEventArgs e) => AddFilterPreset("HaGeZi Gambling", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/gambling-onlydomains.txt", "Ads");

    private void AddFilterPreset(string name, string url, string cat) =>
        _ = Task.Run(() => _app.Backend.AddCustomFilterUrl(name, url, cat))
            .ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));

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
        finally { UpdateListsBtn.IsEnabled = true; }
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
        finally { BenchDnsBtn.IsEnabled = true; }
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
        finally { btn.IsEnabled = true; }
    }
}
