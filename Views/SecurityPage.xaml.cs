using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class CountryRowVm : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly Brush ActiveBorder = Freeze(Color.FromArgb(0x45, 0x38, 0xBD, 0xF8));
    private static readonly Brush BlockedBorder = Freeze(Color.FromArgb(0x78, 0xF4, 0x3F, 0x5E));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private ImageSource? _flag;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public GeoCountryPoint Raw { get; }
    public string Code => Raw.Code;
    public string Title => Raw.Blocked ? $"⛔ {Raw.Name} ({Raw.Code})" : $"{Raw.Name} ({Raw.Code})";
    public string Sub => $"{Raw.ConnectionCount} ulanish" + (Raw.Apps.Count > 0 ? $" · {string.Join(", ", Raw.Apps.Take(3))}" : "");
    public string SitesLine => Raw.Sites is { Count: > 0 } ? $"Saytlar: {string.Join(", ", Raw.Sites.Take(3))}" : "";
    public string ActionLabel => Raw.Blocked ? Loc.T("shield_btn_allow") : Loc.T("shield_btn_block");
    public Brush CardBorder => Raw.Blocked ? BlockedBorder : ActiveBorder;
    public bool NoFlag => _flag == null;
    public ImageSource? Flag
    {
        get => _flag;
        set { _flag = value; PropertyChanged?.Invoke(this, new(nameof(Flag))); PropertyChanged?.Invoke(this, new(nameof(NoFlag))); }
    }

    public CountryRowVm(GeoCountryPoint raw)
    {
        Raw = raw;
        _flag = CountryFlagService.Instance.TryGet(raw.Code);
        if (_flag == null)
        {
            _ = Task.Run(async () =>
            {
                var img = await CountryFlagService.Instance.GetAsync(raw.Code).ConfigureAwait(false);
                if (img != null) Application.Current?.Dispatcher.BeginInvoke(() => Flag = img);
            });
        }
    }
}

public sealed class GeoFlowRowVm : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly Brush ActiveFg = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush ActiveBg = Freeze(Color.FromArgb(0x24, 0x38, 0xBD, 0xF8));
    private static readonly Brush BlockedFg = Freeze(Color.FromRgb(0xFB, 0x71, 0x85));
    private static readonly Brush BlockedBg = Freeze(Color.FromArgb(0x28, 0xF4, 0x3F, 0x5E));
    private static readonly Brush ActiveRowBorder = Freeze(Color.FromArgb(0x32, 0x38, 0xBD, 0xF8));
    private static readonly Brush BlockedRowBorder = Freeze(Color.FromArgb(0x64, 0xF4, 0x3F, 0x5E));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private ImageSource? _flag, _appIcon, _siteIcon;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public string CountryCode { get; }
    public string CountryName { get; }
    public string App { get; }
    public string TargetTitle { get; }
    public string TargetSub { get; }
    public string RemoteIp { get; }
    public string Endpoint { get; }
    public string SpeedText { get; }
    public Brush CountryFg { get; }
    public Brush CountryBg { get; }
    public Brush RowBorder { get; }

    public string AppLetter => App.Length > 0 ? App[..1].ToUpperInvariant() : "?";
    public string AppAvatarColor => AvatarPalette.ColorFor(App);
    public string SiteLetter => TargetTitle.TrimStart('→', ' ').Length > 0 ? TargetTitle.TrimStart('→', ' ')[..1].ToUpperInvariant() : "W";
    public string SiteAvatarColor => AvatarPalette.ColorFor(TargetTitle);

    public bool NoFlag => _flag == null;
    public ImageSource? Flag { get => _flag; set { _flag = value; PropertyChanged?.Invoke(this, new(nameof(Flag))); PropertyChanged?.Invoke(this, new(nameof(NoFlag))); } }
    public bool NoAppIcon => _appIcon == null;
    public ImageSource? AppIcon { get => _appIcon; set { _appIcon = value; PropertyChanged?.Invoke(this, new(nameof(AppIcon))); PropertyChanged?.Invoke(this, new(nameof(NoAppIcon))); } }
    public bool NoSiteIcon => _siteIcon == null;
    public ImageSource? SiteIcon { get => _siteIcon; set { _siteIcon = value; PropertyChanged?.Invoke(this, new(nameof(SiteIcon))); PropertyChanged?.Invoke(this, new(nameof(NoSiteIcon))); } }

    public GeoFlowRowVm(GeoCountryPoint country, GeoFlowDetail flow, SpeedUnit unit)
    {
        CountryCode = country.Code;
        CountryName = country.Name;
        App = flow.App;
        RemoteIp = flow.RemoteIp;
        bool hasDistinctPlatform = !string.IsNullOrWhiteSpace(flow.Platform)
            && !flow.Platform.Equals(flow.Site, StringComparison.OrdinalIgnoreCase);
        TargetTitle = hasDistinctPlatform ? $"{flow.Platform} ({flow.Site})" : flow.Site;
        TargetSub = hasDistinctPlatform ? flow.Site : (flow.Port == 443 ? "HTTPS / TLS" : flow.Port == 80 ? "HTTP (Ochiq)" : $"{flow.Protocol} port {flow.Port}");
        Endpoint = $"{flow.RemoteIp}:{flow.Port} · {flow.Protocol}";
        SpeedText = flow.LiveBps > 512 ? Format.Speed(flow.LiveBps, unit) : "Faol";
        CountryFg = country.Blocked ? BlockedFg : ActiveFg;
        CountryBg = country.Blocked ? BlockedBg : ActiveBg;
        RowBorder = country.Blocked ? BlockedRowBorder : ActiveRowBorder;

        // 1. Davlat bayrog'i (yagona vizual uslub)
        _flag = CountryFlagService.Instance.TryGet(country.Code);
        if (_flag == null)
            _ = Task.Run(async () => { var f = await CountryFlagService.Instance.GetAsync(country.Code).ConfigureAwait(false); if (f != null) Application.Current?.Dispatcher.BeginInvoke(() => Flag = f); });

        // 2. Ilova ikonkasi (mahalliy EXE -> online avtomatik)
        _appIcon = AppInfoCache.Instance.Icon(flow.App, null)
                   ?? SiteIconService.Instance.TryGet(IconRules.ResolveDomainForEntity(flow.App));
        if (_appIcon == null)
            _ = Task.Run(async () => { var ic = await SiteIconService.Instance.ResolveAnyAsync(flow.App).ConfigureAwait(false); if (ic != null) Application.Current?.Dispatcher.BeginInvoke(() => AppIcon = ic); });

        // 3. Sayt / Platforma ikonkasi (online avtomatik)
        string? siteDom = IconRules.ResolveDomainForEntity(flow.Site) ?? IconRules.ResolveDomainForEntity(flow.Platform);
        _siteIcon = SiteIconService.Instance.TryGet(siteDom);
        if (_siteIcon == null && !string.IsNullOrEmpty(siteDom))
            _ = Task.Run(async () => { var ic = await SiteIconService.Instance.GetAsync(siteDom, allowNetwork: true).ConfigureAwait(false); if (ic != null) Application.Current?.Dispatcher.BeginInvoke(() => SiteIcon = ic); });
    }
}

public sealed class AnomalyRowVm
{
    private static readonly Brush Crit = Freeze(Color.FromRgb(0xF4, 0x3F, 0x5E));
    private static readonly Brush Med = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush Info = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush CritBg = Freeze(Color.FromArgb(0x28, 0xF4, 0x3F, 0x5E));
    private static readonly Brush MedBg = Freeze(Color.FromArgb(0x28, 0xFB, 0xBF, 0x24));
    private static readonly Brush InfoBg = Freeze(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string App { get; }
    public string Severity { get; }
    public string Title { get; }
    public string Sub { get; }
    public Brush SeverityBrush => Severity == "Critical" ? Crit : Severity == "Medium" ? Med : Info;
    public Brush SeverityBg => Severity == "Critical" ? CritBg : Severity == "Medium" ? MedBg : InfoBg;

    public AnomalyRowVm(AnomalyEvent ev)
    {
        App = ev.App;
        Severity = ev.Severity;
        Title = ev.Title;
        Sub = $"{ev.TimestampUtc.ToLocalTime():HH:mm:ss} • {ev.Detail}";
    }
}

public sealed class AutoRuleRowVm
{
    public string Id { get; init; } = "";
    public string Summary { get; init; } = "";
}

public partial class SecurityPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private List<GeoCountryPoint> _lastPoints = new();
    private string? _selectedCountryCode;
    private string? _selectedCountryName;
    private bool _syncing;
    private bool _homeGeoLoaded;

    public SecurityPage()
    {
        InitializeComponent();
        WorldMap.CountrySelected += SelectCountryForFlows;
        WorldMap.AnyCountryPolygonClicked += SelectEmptyCountryForFlows;
        WorldMap.CountryClicked += cp => _ = ToggleCountryAsync(cp);
        Globe3D.CountryClicked += SelectCountryForFlows;
        Loaded += (_, _) =>
        {
            _ = RefreshAllAsync();
            if (!_homeGeoLoaded) { _homeGeoLoaded = true; _ = ResolveGlobeHomeAsync(); }
        };
    }

    private async Task ResolveGlobeHomeAsync()
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var g = await NetInfo.GetGlobalAsync(http, default).ConfigureAwait(false);
            if (g?.Lat is double lat && g.Lon is double lon)
            {
                string? code = GeoFirewallService.CountryCoords
                    .FirstOrDefault(kv => !string.IsNullOrEmpty(g.Country) && kv.Value.Name.Equals(g.Country, StringComparison.OrdinalIgnoreCase)).Key;
                await Dispatcher.InvokeAsync(() => Globe3D?.SetHomeCoordinates(lat, lon, code));
            }
        }
        catch { }
    }

    private void OnMapDimChanged(object sender, RoutedEventArgs e)
    {
        if (WorldMap == null || Globe3D == null) return;
        bool is3d = MapMode3D?.IsChecked == true;
        WorldMap.Visibility = is3d ? Visibility.Collapsed : Visibility.Visible;
        Globe3D.Visibility = is3d ? Visibility.Visible : Visibility.Collapsed;
        if (is3d) Globe3D.SetPoints(_lastPoints);
    }

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelGeo == null) return;
        PanelGeo.Visibility = TabGeo.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelWatch.Visibility = TabWatch.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAuto.Visibility = TabAuto.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _ = RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        try
        {
            var pts = await Task.Run(() => _app.Backend.GetGeoMapPoints());
            _lastPoints = pts;
            WorldMap.SetPoints(pts);
            Globe3D.SetPoints(pts);
            CountriesList.ItemsSource = pts.Select(p => new CountryRowVm(p)).ToList();
            RenderFlowInspector();

            var anoms = await Task.Run(() => _app.Backend.GetAnomalies());
            AnomaliesList.ItemsSource = anoms.Select(a => new AnomalyRowVm(a)).ToList();
            WatchEmpty.Visibility = anoms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // #22 ARP Spoofing / Evil Twin + #19 HTTP:80 & TLS Shifrlash Auditi
            var arp = await Task.Run(() => _app.Backend.CheckArpGuardNow());
            ArpStatusText.Text = arp.Safe ? "✓ " + arp.AlertMessage : "⚠ " + arp.AlertMessage;
            ArpStatusText.Foreground = new SolidColorBrush(arp.Safe ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));
            ArpDetailText.Text = $"Gateway: {arp.GatewayIp} ({arp.GatewayMac})  ·  Wi-Fi: {(string.IsNullOrEmpty(arp.ActiveSsid) ? "Ethernet/LAN" : $"{arp.ActiveSsid} [{arp.ActiveBssid}]")}";

            var conns = await Task.Run(() => _app.Backend.GetConnections());
            var encRep = EncryptionAuditService.Evaluate(conns);
            TlsScoreText.Text = $"{encRep.HygieneScore}%";
            TlsScoreText.Foreground = new SolidColorBrush(encRep.HygieneScore >= 85 ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xFB, 0x92, 0x3C));
            TlsSummaryText.Text = $"Shifrlangan (TLS/443): {encRep.EncryptedCount}  ·  Ochiq (HTTP:80/FTP): {encRep.PlaintextCount}  ·  Jami: {encRep.TotalConnections}";
            TlsInsecureListText.Text = encRep.InsecureItems.Count > 0
                ? "Ochiq ulanishlar: " + string.Join(" · ", encRep.InsecureItems.Take(5).Select(x => $"{x.App} -> {x.Remote} ({x.Protocol})"))
                : "Barcha tashqi ulanishlar xavfsiz shifrlangan.";

            // #49 Kripto-Mayner & #57 LISTENING Portlar Radari
            var miners = MinerBeaconDetector.Scan(conns, _app.LatestSnapshot?.LiveSites?.Select(s => s.Name));
            MinerStatusText.Text = miners.Count == 0
                ? "✓ Kripto-mayner (Stratum) va C2 beacon aniqlanmadi"
                : $"⚠ {miners.Count} ta shubhali faollik: " + string.Join(" · ", miners.Take(4).Select(m => $"{m.App} ({m.Detail})"));
            MinerStatusText.Foreground = new SolidColorBrush(miners.Count == 0 ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));

            var listeners = await Task.Run(() => ListeningPortsService.GetListeningPorts(conns));
            int pubCount = listeners.Count(l => l.Exposure.StartsWith("Tashqi"));
            ListeningPortsText.Text = $"Jami {listeners.Count} port (Tashqi 0.0.0.0: {pubCount}) — " +
                string.Join(", ", listeners.Take(10).Select(l => $"{l.Protocol}:{l.Port} ({l.App})"));

            // #48 Geo-Fence & #52 Public Wi-Fi UI sync
            _syncing = true;
            try
            {
                if (GeoWhitelistToggle != null) GeoWhitelistToggle.IsChecked = _app.Settings.GeoWhitelistMode;
                if (GeoAllowedBox != null && !GeoAllowedBox.IsKeyboardFocused) GeoAllowedBox.Text = _app.Settings.GeoAllowedCountries;
                if (PublicWifiToggle != null) PublicWifiToggle.IsChecked = _app.Settings.PublicWifiGuardEnabled;
                if (TrustedSsidsBox != null && !TrustedSsidsBox.IsKeyboardFocused) TrustedSsidsBox.Text = _app.Settings.TrustedWifiSsids;
            }
            finally { _syncing = false; }

            var ap = await Task.Run(() => _app.Backend.GetAutopilotStatus());
            _syncing = true;
            try
            {
                GamingAutoToggle.IsChecked = ap.GamingAutopilotEnabled;
                SsidAutoToggle.IsChecked = ap.SsidAutoProfileEnabled;
                VpnKsAutoToggle.IsChecked = ap.VpnKillSwitchEnabled;
                if (!string.IsNullOrEmpty(ap.ActiveDetectedGameOrCall))
                    GamingAutoSub.Text = $"Active: {ap.ActiveDetectedGameOrCall}";
            }
            finally { _syncing = false; }

            var rules = await Task.Run(() => _app.Backend.GetAutomationRules());
            AutoRulesList.ItemsSource = rules.Select(r => new AutoRuleRowVm
            {
                Id = r.Id,
                Summary = $"AGAR {r.Trigger} ({r.Threshold:0})  ──▶  UNDA {r.Action}"
            }).ToList();
            AutoEmpty.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            await RefreshProxyRoutesAsync();
        }
        catch { }
    }

    private void SelectCountryForFlows(GeoCountryPoint cp)
    {
        _selectedCountryCode = cp.Code;
        _selectedCountryName = cp.Name;
        WorldMap.SetSelectedCountry(cp.Code);
        RenderFlowInspector();
    }

    private void SelectEmptyCountryForFlows(string code, string name)
    {
        _selectedCountryCode = code;
        _selectedCountryName = name;
        WorldMap.SetSelectedCountry(code);
        RenderFlowInspector();
    }

    private void RenderFlowInspector()
    {
        if (FlowList == null) return;
        var unit = _app.Settings.SpeedUnit;
        var rows = new List<GeoFlowRowVm>();

        if (!string.IsNullOrEmpty(_selectedCountryCode))
        {
            var cp = _lastPoints.FirstOrDefault(p => p.Code.Equals(_selectedCountryCode, StringComparison.OrdinalIgnoreCase));
            string name = cp?.Name ?? _selectedCountryName ?? _selectedCountryCode;
            bool blocked = cp?.Blocked ?? false;

            FlowShowAllBtn.Visibility = Visibility.Visible;
            FlowBlockCountryBtn.Visibility = Visibility.Visible;
            FlowBlockCountryBtn.Content = blocked ? $"✓ {cp?.Code ?? _selectedCountryCode} ga ruxsat" : $"⛔ {_selectedCountryCode} ni bloklash";

            if (cp?.Flows is { Count: > 0 })
            {
                foreach (var f in cp.Flows)
                    rows.Add(new GeoFlowRowVm(cp, f, unit));
            }

            FlowInspectorTitle.Text = $"{_selectedCountryCode} — {name} ({rows.Count} ta jonli oqim)";
            string appsStr = cp?.Apps is { Count: > 0 } ? string.Join(", ", cp.Apps.Take(6)) : "—";
            string sitesStr = cp?.Sites is { Count: > 0 } ? string.Join(", ", cp.Sites.Take(6)) : "—";
            FlowInspectorSub.Text = blocked
                ? $"⛔ GeoFirewall da BLOKLANGAN · Ilovalar: {appsStr}"
                : $"Ilovalar: {appsStr}   ·   Saytlar / Platformalar: {sitesStr}";
        }
        else
        {
            FlowShowAllBtn.Visibility = Visibility.Collapsed;
            FlowBlockCountryBtn.Visibility = Visibility.Collapsed;
            foreach (var cp in _lastPoints)
            {
                if (cp.Flows is not { Count: > 0 }) continue;
                foreach (var f in cp.Flows)
                    rows.Add(new GeoFlowRowVm(cp, f, unit));
            }
            FlowInspectorTitle.Text = $"🌍 Barcha faol global oqimlar ({rows.Count} ta oqim · {_lastPoints.Count} davlat)";
            FlowInspectorSub.Text = "Chap klik: davlat oqimlarini filtrlash · O'ng klik: davlatni bloklash/ruxsat · Har bir qatorda aniq Ilova → Sayt ko'rsatilgan.";
        }

        FlowList.ItemsSource = rows.Take(80).ToList();
        FlowEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ToggleCountryAsync(GeoCountryPoint cp)
    {
        bool nextBlock = !cp.Blocked;
        await Task.Run(() => _app.Backend.SetCountryBlocked(cp.Code, nextBlock));
        GeoInfoText.Text = nextBlock ? $"⛔ {cp.Name} ({cp.Code}) GeoFirewall orqali bloklandi" : $"✓ {cp.Name} ({cp.Code}) ruxsat etildi";
        await RefreshAllAsync();
    }

    private async void OnRefreshMapClick(object sender, RoutedEventArgs e)
    {
        RefreshMapBtn.IsEnabled = false;
        try { await RefreshAllAsync(); }
        finally { RefreshMapBtn.IsEnabled = true; }
    }

    private void OnZoomInMapClick(object sender, RoutedEventArgs e) => WorldMap.ZoomBy(1.35);
    private void OnZoomOutMapClick(object sender, RoutedEventArgs e) => WorldMap.ZoomBy(0.74);
    private void OnResetMapZoomClick(object sender, RoutedEventArgs e) => WorldMap.ResetZoom();

    private void OnShowAllFlowsClick(object sender, RoutedEventArgs e)
    {
        _selectedCountryCode = null;
        _selectedCountryName = null;
        WorldMap.SetSelectedCountry(null);
        RenderFlowInspector();
    }

    private async void OnToggleSelectedCountryBlockClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedCountryCode)) return;
        var cp = _lastPoints.FirstOrDefault(p => p.Code.Equals(_selectedCountryCode, StringComparison.OrdinalIgnoreCase))
                 ?? new GeoCountryPoint(_selectedCountryCode, _selectedCountryName ?? _selectedCountryCode, 0, 0, 0, false, new());
        await ToggleCountryAsync(cp);
    }

    private void OnCountryCardClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d)
        {
            while (d != null)
            {
                if (d is Button) return;
                d = VisualTreeHelper.GetParent(d);
            }
        }
        if (sender is FrameworkElement { Tag: CountryRowVm vm })
            SelectCountryForFlows(vm.Raw);
    }

    private async void OnWhoisFlowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string ip } || string.IsNullOrWhiteSpace(ip)) return;
        WhoisQueryBox.Text = ip;
        WhoisOutText.Text = $"Tekshirilmoqda: {ip}...";
        var res = await IpIntelService.LookupAsync(ip);
        WhoisOutText.Text = $"{res.Query} -> {res.Ip} | {res.Country}, {res.City} | {res.Isp} ({res.Asn}) | Xavf: {res.RiskLevel}";
    }

    private void OnBlockFlowAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appName } || string.IsNullOrWhiteSpace(appName)) return;
        _ = Task.Run(() => _app.Backend.UpsertRule(new LimitRule { App = appName, ManualBlock = true, Enabled = true }));
        GeoInfoText.Text = $"⛔ {appName} ilovasi NetLimiter orqali bloklandi.";
    }

    private void OnLimitFlowAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appName } btn || string.IsNullOrWhiteSpace(appName)) return;
        var menu = new ContextMenu();
        void AddOpt(string label, long capBps)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                if (capBps <= 0)
                    _ = Task.Run(() => _app.Backend.RemoveRule(appName));
                else
                    _ = Task.Run(() => _app.Backend.UpsertRule(new LimitRule { App = appName, DownloadCapBps = capBps, UploadCapBps = Math.Max(65536, capBps / 2), Enabled = true }));
                GeoInfoText.Text = capBps <= 0 ? $"✓ {appName} tezlik cheklovi olib tashlandi." : $"⏱ {appName} cheklandi: {label}";
            };
            menu.Items.Add(mi);
        }
        AddOpt("256 KB/s (Sekin)", 262_144);
        AddOpt("1 MB/s (O'rtacha)", 1_048_576);
        AddOpt("5 MB/s (Yuqori)", 5_242_880);
        menu.Items.Add(new Separator());
        AddOpt("∞ Cheklovni olib tashlash", 0);
        menu.PlacementTarget = btn;
        menu.IsOpen = true;
    }

    private async void OnFocusFlowAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appName } || string.IsNullOrWhiteSpace(appName)) return;
        await Task.Run(() =>
        {
            _app.Backend.RemoveRule(appName);
            var others = _app.Hub.Rows.Select(r => r.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.Equals(appName, StringComparison.OrdinalIgnoreCase) && !PacketShaper.ProtectedProcesses.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string o in others)
                _app.Backend.UpsertRule(new LimitRule { App = o, DownloadCapBps = 16_384, UploadCapBps = 16_384, Enabled = true });
        });
        GeoInfoText.Text = $"🎯 Fokus yo'naltirildi: [{appName}] ga 95% kanal berildi (fon ilovalari 16 KB/s ga tushirildi).";
    }

    private async void OnCheckArpGuardClick(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    // #48 Geo-Fence Whitelist saqlash
    private void OnGeoWhitelistSave(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _app.Settings.GeoWhitelistMode = GeoWhitelistToggle.IsChecked == true;
        _app.Settings.GeoAllowedCountries = (GeoAllowedBox.Text ?? "").Trim().ToUpperInvariant();
        _app.Settings.Commit();
        GeoInfoText.Text = _app.Settings.GeoWhitelistMode
            ? $"🔒 Geo-Fence Whitelist FAOL — faqat [{_app.Settings.GeoAllowedCountries}] davlatlariga ruxsat."
            : "Standart GeoFirewall rejimi (faqat bloklangan davlatlar to'siladi).";
    }

    // #51 IP / Domen Whois + Abuse Razvedka
    private async void OnWhoisLookupClick(object sender, RoutedEventArgs e)
    {
        WhoisOutText.Text = "Tekshirilmoqda...";
        var res = await IpIntelService.LookupAsync(WhoisQueryBox.Text);
        WhoisOutText.Text = $"{res.Query} -> {res.Ip} | {res.Country}, {res.City} | {res.Isp} ({res.Asn}) | Xavf: {res.RiskLevel}";
    }

    // #52 Ochiq Wi-Fi qalqoni saqlash
    private void OnSavePublicWifiGuard(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _app.Settings.PublicWifiGuardEnabled = PublicWifiToggle.IsChecked == true;
        _app.Settings.TrustedWifiSsids = (TrustedSsidsBox.Text ?? "").Trim();
        _app.Settings.Commit();
    }

    private void OnToggleCountryBlockClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CountryRowVm vm })
            _ = ToggleCountryAsync(vm.Raw);
    }

    private async void OnClearAnomaliesClick(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _app.Backend.ClearAnomalies());
        await RefreshAllAsync();
    }

    private void OnFreezeAnomalyAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appName } || string.IsNullOrWhiteSpace(appName)) return;
        _ = Task.Run(() => _app.Backend.UpsertRule(new LimitRule { App = appName, ManualBlock = true, Enabled = true }));
    }

    private void OnAutopilotToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool g = GamingAutoToggle.IsChecked == true;
        bool s = SsidAutoToggle.IsChecked == true;
        bool v = VpnKsAutoToggle.IsChecked == true;
        _ = Task.Run(() => _app.Backend.ConfigureAutopilot(g, s, v));
    }

    private async void OnAddAutoRuleClick(object sender, RoutedEventArgs e)
    {
        string trigStr = (TrigCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "VpnDropped";
        string actStr = (ActCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Notify";
        double.TryParse(TrigValBox.Text, out double thr);

        var rule = new AutomationRule
        {
            Name = $"{trigStr} -> {actStr}",
            Trigger = Enum.TryParse<AutomationTrigger>(trigStr, out var t) ? t : AutomationTrigger.VpnDropped,
            Threshold = thr,
            Action = Enum.TryParse<AutomationAction>(actStr, out var a) ? a : AutomationAction.Notify,
            Enabled = true
        };
        await Task.Run(() => _app.Backend.UpsertAutomationRule(rule));
        await RefreshAllAsync();
    }

    private async void OnRemoveAutoRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        await Task.Run(() => _app.Backend.RemoveAutomationRule(id));
        await RefreshAllAsync();
    }

    // ---- 7.0 / 7.1: Per-App Split-Tunnel, PAC Server & SOCKS5/HTTP Proxy Launcher ----
    private List<ProxyRouteRule> _proxyRules = new();
    private ProxyPacStatus? _pacStatus;

    private async Task RefreshProxyRoutesAsync()
    {
        if (ProxyRoutesList == null) return;
        var list = await Task.Run(() => _app.Backend.GetProxyRoutes());
        _proxyRules = list;
        ProxyRoutesList.ItemsSource = list;
        if (ProxyEmptyText != null)
            ProxyEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        _pacStatus = await Task.Run(() => _app.Backend.GetProxyPacStatus());
        RenderPacStatus();
    }

    private void RenderPacStatus()
    {
        if (_pacStatus == null || ProxyPacStatusText == null || PacToggleBtn == null) return;
        PacToggleBtn.Content = _pacStatus.Running ? "⏹ PAC O'chirish" : "🌐 PAC Server";
        ProxyPacStatusText.Text = _pacStatus.Running
            ? $"🟢 PAC faol: {_pacStatus.PacUrl} ({_pacStatus.ActiveRuleCount} ta qoida) — Windows Proxy → Script manziliga qo'ying"
            : (!string.IsNullOrEmpty(_pacStatus.LastError) ? $"⚠ PAC xato: {_pacStatus.LastError}" : $"PAC serveri o'chiq ({_pacStatus.PacUrl})");
    }

    private async void OnTogglePacServerClick(object sender, RoutedEventArgs e)
    {
        bool next = !(_pacStatus?.Running == true);
        _pacStatus = await Task.Run(() => _app.Backend.SetProxyPacRunning(next));
        RenderPacStatus();
    }

    private void OnCopyPacUrlClick(object sender, RoutedEventArgs e)
    {
        string url = _pacStatus?.PacUrl ?? $"http://127.0.0.1:{SplitTunnelProxyService.DefaultPacPort}/proxy.pac";
        try { Clipboard.SetText(url); ProxyStatusText.Text = $"✓ PAC URL nusxalandi: {url}"; } catch { }
    }

    private async void OnLaunchProxyAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var res = await Task.Run(() => _app.Backend.LaunchProxyApp(id));
        ProxyStatusText.Text = res.Message;
    }

    private async void OnAddProxyRouteClick(object sender, RoutedEventArgs e)
    {
        string app = (ProxyAppBox?.Text ?? "").Trim();
        if (string.IsNullOrEmpty(app)) return;
        string modeTag = (ProxyModeCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Socks5";
        int.TryParse(ProxyPortBox?.Text, out int port);
        var rule = new ProxyRouteRule
        {
            App = app,
            Mode = Enum.TryParse<ProxyRouteMode>(modeTag, out var m) ? m : ProxyRouteMode.Socks5,
            Host = (ProxyHostBox?.Text ?? "127.0.0.1").Trim(),
            Port = port > 0 ? port : 1080,
            Enabled = true
        };
        await Task.Run(() => _app.Backend.UpsertProxyRoute(rule));
        ProxyStatusText.Text = $"✓ Saqlandi: {rule.App} → {rule.EndpointLabel}";
        await RefreshProxyRoutesAsync();
    }

    private async void OnRemoveProxyRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        await Task.Run(() => _app.Backend.RemoveProxyRoute(id));
        await RefreshProxyRoutesAsync();
    }

    private void OnCopyProxyFlagClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var r = _proxyRules.FirstOrDefault(x => x.Id == id);
        if (r == null) return;
        string flag = SplitTunnelProxyService.BuildLaunchArg(r);
        if (!string.IsNullOrEmpty(flag))
        {
            try { Clipboard.SetText(flag); ProxyStatusText.Text = $"✓ Nusxalandi: {flag}"; } catch { }
        }
    }

    private async void OnTestProxyClick(object sender, RoutedEventArgs e)
    {
        string host = (ProxyHostBox?.Text ?? "127.0.0.1").Trim();
        int.TryParse(ProxyPortBox?.Text, out int port);
        string modeTag = (ProxyModeCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Socks5";
        Enum.TryParse<ProxyRouteMode>(modeTag, out var mode);
        ProxyStatusText.Text = $"Tekshirilmoqda: {host}:{port} ({mode})...";
        var res = await SplitTunnelProxyService.TestProxyAsync(host, port > 0 ? port : 1080, expectedMode: mode);
        ProxyStatusText.Text = res.Message;
    }
}
