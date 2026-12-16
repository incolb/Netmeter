using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class DnsStreamRowView
{
    private static readonly Brush BlockedBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush AllowedBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush BlockedBg = Freeze(Color.FromArgb(0x28, 0xEF, 0x44, 0x44));
    private static readonly Brush AllowedBg = Freeze(Color.FromArgb(0x22, 0x10, 0xB9, 0x81));

    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string Domain { get; }
    public bool Blocked { get; }
    public string TimeText { get; }
    public string MetaText { get; }
    public string BadgeText { get; }
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
    public Brush StatusBrush => Blocked ? BlockedBrush : AllowedBrush;
    public Brush BadgeBg => Blocked ? BlockedBg : AllowedBg;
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
    private int _refreshBusy;
    private bool _syncingUi;

    public ShieldPage()
    {
        InitializeComponent();
        Radar.Clicked += () =>
        {
            if (MasterToggle != null)
            {
                MasterToggle.IsChecked = MasterToggle.IsChecked != true;
                PushConfig();
            }
        };
        CustomDomainBox.TextChanged += (_, _) =>
            CustomDomainPh.Visibility = string.IsNullOrEmpty(CustomDomainBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        _timer.Tick += (_, _) => _ = RefreshAsync();
        Loaded += (_, _) =>
        {
            RenderDnsPresets();
            _ = RefreshAsync();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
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
            SniToggle.IsChecked = cfg.BlockTlsSni;
            QuicToggle.IsChecked = cfg.BlockQuic;
            CatAdsToggle.IsChecked = cfg.BlockAds;
            CatTrackersToggle.IsChecked = cfg.BlockTrackers;
            CatMalwareToggle.IsChecked = cfg.BlockMalware;
            CatTelemetryToggle.IsChecked = cfg.BlockTelemetry;
            CatSocialToggle.IsChecked = cfg.BlockSocial;
            CatAdultToggle.IsChecked = cfg.BlockAdult;

            double ratio = snap.QueriesToday > 0 ? (double)snap.BlockedToday / snap.QueriesToday : 0;
            Radar.UpdateState(cfg.Enabled, ratio);

            ShieldStatusText.Text = cfg.Enabled ? Loc.T("shield_status_on") : Loc.T("shield_status_off");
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

            SetCatSub(snap, "Ads", CatAdsSub);
            SetCatSub(snap, "Trackers", CatTrackersSub);
            SetCatSub(snap, "Malware", CatMalwareSub);
            SetCatSub(snap, "Telemetry", CatTelemetrySub);
            SetCatSub(snap, "Social", CatSocialSub);
            SetCatSub(snap, "Adult", CatAdultSub);

            RenderStream();
            RenderTopBlocked(snap);
            RenderCustomRules(snap);
            RenderDnsPresets();
        }
        finally { _syncingUi = false; }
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
                !item.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).Take(80).Select(x => new DnsStreamRowView(x)).ToList();

        StreamList.ItemsSource = rows;
        StreamEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderTopBlocked(ShieldSnapshot snap)
    {
        long max = snap.TopBlocked.Count > 0 ? Math.Max(1, snap.TopBlocked[0].Hits) : 1;
        var list = snap.TopBlocked.Take(7).Select(t => new TopBlockedRowView
        {
            Domain = t.Domain,
            HitsText = $"{t.Hits:N0}",
            Share = t.Hits * 100.0 / max
        }).ToList();
        TopBlockedList.ItemsSource = list;
        TopEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        var cfg = new ShieldConfig
        {
            Enabled = MasterToggle.IsChecked == true,
            BlockAds = CatAdsToggle.IsChecked == true,
            BlockTrackers = CatTrackersToggle.IsChecked == true,
            BlockMalware = CatMalwareToggle.IsChecked == true,
            BlockTelemetry = CatTelemetryToggle.IsChecked == true,
            BlockSocial = CatSocialToggle.IsChecked == true,
            BlockAdult = CatAdultToggle.IsChecked == true,
            BlockTlsSni = SniToggle.IsChecked == true,
            BlockQuic = QuicToggle.IsChecked == true,
            ActiveDnsPreset = _snap?.Config.ActiveDnsPreset ?? "auto"
        };
        _ = Task.Run(() => _app.Backend.UpdateShieldConfig(cfg)).ContinueWith(_ => Dispatcher.InvokeAsync(() => _ = RefreshAsync()));
    }

    private void OnMasterToggleClick(object sender, RoutedEventArgs e) => PushConfig();
    private void OnCategoryToggleClick(object sender, RoutedEventArgs e) => PushConfig();
    private void OnStreamFilterChanged(object sender, RoutedEventArgs e) => RenderStream();
    private void OnStreamSearchChanged(object sender, TextChangedEventArgs e) => RenderStream();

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
            DnsStatusText.Text = res.Ok
                ? $"✓ {res.Message}"
                : $"⚠ {res.Message}";
            await RefreshAsync();
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }
}
