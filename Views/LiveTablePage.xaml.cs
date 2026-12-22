using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Jonli trafik jadvalidagi yagona qator VM: nol-miltillash in-place yangilanish + 24s sparkline.</summary>
public sealed class LiveMonitorRowVm : INotifyPropertyChanged
{
    private const int SparkCap = 24;
    private readonly double[] _ring = new double[SparkCap];
    private int _ringPos;
    private int _ringCount;

    private string _display = "", _subtitle = "", _kindLabel = "", _downSpeedText = "—", _upSpeedText = "—";
    private string _peakText = "—", _sessionText = "0 MB", _todayText = "0 MB", _sharePctText = "0%", _blockActionLabel = "";
    private double _share;
    private bool _isActive, _blocked;
    private object? _icon;
    private IReadOnlyList<double>? _sparkSamples;

    public string RowKey { get; }
    public string Kind { get; }          // "App", "Platform", "Site"
    public string Name { get; }
    public string? Path { get; private set; }
    public string? Related { get; private set; }
    public List<string> Children { get; private set; } = new();
    public bool IsApp => Kind == "App";
    public string Letter => Display.Length > 0 ? Display[..1].ToUpperInvariant() : "?";
    public string AvatarColor { get; }

    public double DownBps { get; private set; }
    public double UpBps { get; private set; }
    public double TotalBps => DownBps + UpBps;
    public double PeakBps { get; private set; }
    public long SessionDown { get; private set; }
    public long SessionUp { get; private set; }
    public long SessionTotal => SessionDown + SessionUp;
    public long TodayDown { get; private set; }
    public long TodayUp { get; private set; }
    public long TodayTotal => TodayDown + TodayUp;
    public string LimitText { get; private set; } = "";

    public string Display { get => _display; private set => Set(ref _display, value, nameof(Display)); }
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value, nameof(Subtitle)); }
    public string KindLabel { get => _kindLabel; private set => Set(ref _kindLabel, value, nameof(KindLabel)); }
    public string DownSpeedText { get => _downSpeedText; private set => Set(ref _downSpeedText, value, nameof(DownSpeedText)); }
    public string UpSpeedText { get => _upSpeedText; private set => Set(ref _upSpeedText, value, nameof(UpSpeedText)); }
    public string PeakText { get => _peakText; private set => Set(ref _peakText, value, nameof(PeakText)); }
    public string SessionText { get => _sessionText; private set => Set(ref _sessionText, value, nameof(SessionText)); }
    public string TodayText { get => _todayText; private set => Set(ref _todayText, value, nameof(TodayText)); }
    public double Share { get => _share; private set => Set(ref _share, value, nameof(Share)); }
    public string SharePctText { get => _sharePctText; private set => Set(ref _sharePctText, value, nameof(SharePctText)); }
    public bool IsActive { get => _isActive; private set => Set(ref _isActive, value, nameof(IsActive)); }
    public bool Blocked { get => _blocked; private set => Set(ref _blocked, value, nameof(Blocked)); }
    public string BlockActionLabel { get => _blockActionLabel; private set => Set(ref _blockActionLabel, value, nameof(BlockActionLabel)); }
    public IReadOnlyList<double>? SparkSamples { get => _sparkSamples; private set => Set(ref _sparkSamples, value, nameof(SparkSamples)); }

    public object? Icon { get => _icon; set => Set(ref _icon, value, nameof(Icon), nameof(NoIcon), nameof(IconSize)); }
    public bool NoIcon => _icon == null;
    public double IconSize => _icon is System.Windows.Media.Imaging.BitmapSource b && b.PixelWidth < 48 ? 18 : 24;

    public LiveMonitorRowVm(string kind, string name, string display)
    {
        Kind = kind;
        Name = name;
        RowKey = $"{kind}:{name}";
        _display = display;
        AvatarColor = AvatarPalette.ColorFor(name);
    }

    public void UpdateFrom(
        LiveEntityRowDto dto,
        string display,
        long sessionBaseDown,
        long sessionBaseUp,
        double totalBandwidthBps,
        SpeedUnit speedUnit,
        StatsUnit statsUnit,
        bool pushSparkSample)
    {
        Path = dto.Path;
        Related = dto.Related;
        Children = dto.Children ?? new List<string>();
        DownBps = dto.DownBps;
        UpBps = dto.UpBps;
        if (dto.PeakBps > PeakBps) PeakBps = dto.PeakBps;
        if (TotalBps > PeakBps) PeakBps = TotalBps;

        SessionDown = Math.Max(0, dto.SessionDown - sessionBaseDown);
        SessionUp = Math.Max(0, dto.SessionUp - sessionBaseUp);
        TodayDown = dto.TodayDown;
        TodayUp = dto.TodayUp;
        LimitText = dto.LimitText;

        Display = display;
        KindLabel = Kind switch
        {
            "Platform" => Loc.T("lt_kind_platform"),
            "Site" => Loc.T("lt_kind_site"),
            _ => Loc.T("lt_kind_app")
        };

        string sub = !string.IsNullOrWhiteSpace(dto.LimitText)
            ? dto.LimitText
            : !string.IsNullOrWhiteSpace(dto.Related)
                ? (Kind == "App" ? $"→ {dto.Related}" : $"← {dto.Related}")
                : (Kind == "App" && !string.Equals(display, Name, StringComparison.OrdinalIgnoreCase) ? Name : (dto.Path != null && Kind != "App" ? dto.Path : ""));
        Subtitle = sub;

        IsActive = TotalBps >= 1;
        Blocked = dto.Blocked;
        DownSpeedText = DownBps >= 1 ? Format.Speed(DownBps, speedUnit) : "—";
        UpSpeedText = UpBps >= 1 ? Format.Speed(UpBps, speedUnit) : "—";
        PeakText = PeakBps >= 1 ? Format.Speed(PeakBps, speedUnit) : "—";
        SessionText = Format.Volume(SessionTotal, statsUnit);
        TodayText = Format.Volume(TodayTotal, statsUnit);

        double share = totalBandwidthBps >= 1 ? Math.Clamp(TotalBps / totalBandwidthBps, 0, 1) : 0;
        Share = share;
        SharePctText = share >= 0.005 ? $"{share * 100:0.#}%" : (IsActive ? "<1%" : "0%");

        BlockActionLabel = IsApp
            ? Loc.T(Blocked ? "lt_unblock_short" : "lt_block_short")
            : Loc.T("lt_shield_short");

        if (pushSparkSample)
        {
            _ring[_ringPos] = TotalBps;
            _ringPos = (_ringPos + 1) % SparkCap;
            if (_ringCount < SparkCap) _ringCount++;
            var arr = new double[_ringCount];
            int start = _ringCount == SparkCap ? _ringPos : 0;
            for (int i = 0; i < _ringCount; i++)
                arr[i] = _ring[(start + i) % SparkCap];
            SparkSamples = arr;
        }
    }

    public void ResetPeakAndSpark()
    {
        PeakBps = TotalBps;
        Array.Clear(_ring);
        _ringPos = 0;
        _ringCount = 0;
        SparkSamples = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, params string[] names)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        foreach (string n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>
/// Kengaytirilgan real-vaqt dinamik trafik jadvali:
/// Ilovalar, Platformalar va Saytlar bo'yicha 1 soniyalik tezlik, 24s sparkline, pik, sessiya, bugungi sarf, ulush % va 1-klik boshqaruv.
/// </summary>
public partial class LiveTablePage : UserControl
{
    private static readonly Brush LiveGreen = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush PausedAmber = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<LiveMonitorRowVm> _rows = new();
    private readonly Dictionary<string, LiveMonitorRowVm> _vmCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Down, long Up)> _sessionBaselines = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _iconLoading = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pinnedKeys = new(); // #6 Pinned Watchlist (max 3)
    private readonly List<(DateTime At, BackendSnapshot Snap)> _dvrFrames = new(); // #8 60s DVR
    private readonly ProcessResourceMonitor _procRes = new(); // #63 CPU% & RAM MB
    private int _dvrBackSeconds; // 0 = live
    private int _protoTick;
    private string _viewMode = "Table"; // Table, Bubbles, Treemap, Sankey, City3D, EKG, Packets

    private string _scope = "All";       // All, Apps, Platforms, Sites
    private string _sortBy = "Rate";     // Rate, Down, Up, Peak, Session, Today, Share, Name
    private bool _sortAsc;
    private bool _paused;
    private bool _loading = true;
    private bool _extendedMode;
    private bool _userToggledTableMode;

    public LiveTablePage()
    {
        InitializeComponent();
        LiveList.ItemsSource = _rows;
        _extendedMode = _app.Settings.IsAdvanced;
        LtSimpleBtn.IsChecked = !_extendedMode;
        LtExtendedBtn.IsChecked = _extendedMode;
        ScopeAll.IsChecked = _extendedMode;
        ScopeApps.IsChecked = !_extendedMode;
        if (!_extendedMode) _scope = "Apps";
        ViewTable.IsChecked = true;
        BubbleTreemap.ItemClicked += name =>
        {
            var m = _rows.FirstOrDefault(r => r.Display.Equals(name, StringComparison.OrdinalIgnoreCase) || r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (m != null) { LiveList.SelectedItem = m; UpdateDetailBar(m); }
        };
        _loading = false;
        ApplyModeUi();

        _timer.Tick += (_, _) => Refresh(pushSpark: true);
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            Loc.Instance.PropertyChanged -= OnLocChanged;
            Loc.Instance.PropertyChanged += OnLocChanged;
            Refresh(pushSpark: true);
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
            Loc.Instance.PropertyChanged -= OnLocChanged;
        };
    }

    private void OnSettingsChanged()
    {
        if (!_userToggledTableMode)
        {
            _extendedMode = _app.Settings.IsAdvanced;
            _loading = true;
            LtSimpleBtn.IsChecked = !_extendedMode;
            LtExtendedBtn.IsChecked = _extendedMode;
            _loading = false;
        }
        ApplyModeUi();
        Refresh(pushSpark: false);
    }

    private void OnTableModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _userToggledTableMode = true;
        _extendedMode = LtExtendedBtn.IsChecked == true;
        if (!_extendedMode)
        {
            _scope = "Apps";
            ScopeApps.IsChecked = true;
        }
        else if (_scope == "Apps")
        {
            _scope = "All";
            ScopeAll.IsChecked = true;
        }
        ApplyModeUi();
        Refresh(pushSpark: false);
    }

    private void ApplyModeUi()
    {
        bool ext = _extendedMode;
        var v = ext ? Visibility.Visible : Visibility.Collapsed;
        if (ScopeBar != null) ScopeBar.Visibility = v;
        if (ProViewModeBar != null) ProViewModeBar.Visibility = v;
        if (ProDvrProtoPanel != null) ProDvrProtoPanel.Visibility = v;
        if (BlockedFilterPanel != null) BlockedFilterPanel.Visibility = v;
        if (ResetSessBtn != null) ResetSessBtn.Visibility = v;
        if (ExportCsvBtn != null) ExportCsvBtn.Visibility = v;
        if (DetailIntelBtn != null) DetailIntelBtn.Visibility = v;

        // Oddiy rejimda faqat: Ilova nomi + Sarf dinamikasi (Trend) + Real-time (↓ / ↑) + Bugungi sarf!
        if (ColPeak != null) ColPeak.Width = ext ? 88 : 0;
        if (ColSession != null) ColSession.Width = ext ? 84 : 0;
        if (ColShare != null) ColShare.Width = ext ? 105 : 0;

        if (!ext && _viewMode != "Table")
        {
            _viewMode = "Table";
            ViewTable.IsChecked = true;
            LiveList.Visibility = Visibility.Visible;
            BubbleTreemap.Visibility = SankeyView.Visibility = City3dView.Visibility = EkgPulseView.Visibility = PacketsList.Visibility = Visibility.Collapsed;
            _dvrBackSeconds = 0;
        }
    }
    private void OnLocChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdatePauseButton();
        Refresh(pushSpark: false);
    }

    private void UpdatePauseButton()
    {
        PauseBtn.Content = Loc.T(_paused ? "lt_resume" : "lt_pause");
        LivePulseDot.Fill = _paused ? PausedAmber : LiveGreen;
    }

    private void OnTogglePause(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        UpdatePauseButton();
        if (!_paused) Refresh(pushSpark: false);
    }

    private void OnResetSession(object sender, RoutedEventArgs e)
    {
        var snap = _app.LatestSnapshot;
        if (snap != null)
        {
            foreach (var dto in AllDtos(snap))
                _sessionBaselines[$"{dto.Kind}:{dto.Name}"] = (dto.SessionDown, dto.SessionUp);
        }
        foreach (var vm in _vmCache.Values) vm.ResetPeakAndSpark();
        Refresh(pushSpark: false);
    }

    private static IEnumerable<LiveEntityRowDto> AllDtos(BackendSnapshot snap)
    {
        if (snap.LiveApps != null) foreach (var x in snap.LiveApps) yield return x;
        if (snap.LivePlatforms != null) foreach (var x in snap.LivePlatforms) yield return x;
        if (snap.LiveSites != null) foreach (var x in snap.LiveSites) yield return x;
    }

    private void Refresh(bool pushSpark)
    {
        if (_loading || (_paused && pushSpark)) return;
        ApplyModeUi();

        var status = _app.MonitorStatus;
        AdminBanner.Visibility = status.Active ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = status.Elevated && status.Error != null
            ? Loc.T("monitor_error") + ": " + status.Error
            : Loc.T("admin_needed_text");

        var latestSnap = _app.LatestSnapshot;
        if (pushSpark && latestSnap != null)
        {
            _dvrFrames.Add((DateTime.Now, latestSnap));
            if (_dvrFrames.Count > 60) _dvrFrames.RemoveAt(0);
        }

        // #8 DVR 60s replay tanlangan bo'lsa o'sha kadrni ko'rsatamiz
        BackendSnapshot? snap = latestSnap;
        if (_dvrBackSeconds > 0 && _dvrFrames.Count > 0)
        {
            int idx = Math.Clamp(_dvrFrames.Count - 1 - _dvrBackSeconds, 0, _dvrFrames.Count - 1);
            snap = _dvrFrames[idx].Snap;
        }
        var speedUnit = _app.Settings.SpeedUnit;
        var statsUnit = _app.Settings.StatsUnit;

        var liveApps = snap?.LiveApps ?? BuildFallbackApps(snap);
        var livePlatforms = snap?.LivePlatforms ?? new List<LiveEntityRowDto>();
        var liveSites = snap?.LiveSites ?? new List<LiveEntityRowDto>();

        // 1. KPI kartochkalari
        double totalDown = snap?.DownBps ?? liveApps.Sum(a => a.DownBps);
        double totalUp = snap?.UpBps ?? liveApps.Sum(a => a.UpBps);
        int activeAppsCount = liveApps.Count(a => a.DownBps + a.UpBps >= 1);
        int activePlatsCount = livePlatforms.Count(p => p.DownBps + p.UpBps >= 1);

        KpiDownText.Text = Format.Speed(totalDown, speedUnit);
        KpiUpText.Text = Format.Speed(totalUp, speedUnit);
        KpiActiveAppsText.Text = string.Format(Loc.T("lt_active_apps_fmt"), activeAppsCount);
        KpiActivePlatsText.Text = string.Format(Loc.T("lt_active_plats_fmt"), activePlatsCount);

        // Hozirgi tanlangan bo'lim bo'yicha ro'yxat
        var pool = new List<LiveEntityRowDto>();
        switch (_scope)
        {
            case "Apps":
                pool.AddRange(liveApps);
                break;
            case "Platforms":
                pool.AddRange(livePlatforms);
                break;
            case "Sites":
                pool.AddRange(liveSites);
                break;
            default: // All: Apps + Platforms birgalikda
                pool.AddRange(liveApps);
                pool.AddRange(livePlatforms);
                break;
        }

        double poolRateSum = Math.Max(1,
            _scope == "Platforms" ? livePlatforms.Sum(x => x.DownBps + x.UpBps)
            : _scope == "Sites" ? liveSites.Sum(x => x.DownBps + x.UpBps)
            : liveApps.Sum(x => x.DownBps + x.UpBps));

        // Eng faol manba (Top Consumer)
        var topConsumer = pool.OrderByDescending(x => x.DownBps + x.UpBps).FirstOrDefault();
        if (topConsumer != null && topConsumer.DownBps + topConsumer.UpBps >= 1)
        {
            double topRate = topConsumer.DownBps + topConsumer.UpBps;
            string disp = ResolveDisplay(topConsumer);
            double share = Math.Clamp(topRate / poolRateSum, 0, 1);
            KpiTopNameText.Text = $"{disp} · {Format.Speed(topRate, speedUnit)}";
            KpiTopShareText.Text = $"{share * 100:0}%";
            KpiTopBar.Value = share;
        }
        else
        {
            KpiTopNameText.Text = "—";
            KpiTopShareText.Text = "";
            KpiTopBar.Value = 0;
        }

        // Sessiya jami (ilovalar kesimida ikki marta sanalmasligi uchun liveApps bo'yicha)
        long sessDown = 0, sessUp = 0;
        foreach (var a in liveApps)
        {
            _sessionBaselines.TryGetValue($"App:{a.Name}", out var b);
            sessDown += Math.Max(0, a.SessionDown - b.Down);
            sessUp += Math.Max(0, a.SessionUp - b.Up);
        }
        KpiSessionText.Text = Format.Volume(sessDown + sessUp, statsUnit);
        KpiSessionDetail.Text = $"▼ {Format.Volume(sessDown, statsUnit)}  ▲ {Format.Volume(sessUp, statsUnit)}";

        // 2. Barcha qator VM larini yangilash
        string q = (SearchBox?.Text ?? "").Trim();
        bool activeOnly = ActiveOnlyToggle?.IsChecked == true;
        bool blockedOnly = BlockedOnlyToggle?.IsChecked == true;

        var matched = new List<LiveMonitorRowVm>(pool.Count);
        foreach (var dto in pool)
        {
            string key = $"{dto.Kind}:{dto.Name}";
            string display = ResolveDisplay(dto);
            if (!_vmCache.TryGetValue(key, out var vm))
            {
                vm = new LiveMonitorRowVm(dto.Kind, dto.Name, display);
                _vmCache[key] = vm;
                AttachIcon(vm, dto);
            }

            _sessionBaselines.TryGetValue(key, out var baseSess);
            double denom = dto.Kind == "Platform"
                ? Math.Max(1, livePlatforms.Sum(x => x.DownBps + x.UpBps))
                : dto.Kind == "Site"
                    ? Math.Max(1, liveSites.Sum(x => x.DownBps + x.UpBps))
                    : Math.Max(1, liveApps.Sum(x => x.DownBps + x.UpBps));

            vm.UpdateFrom(dto, display, baseSess.Down, baseSess.Up, denom, speedUnit, statsUnit, pushSpark);

            if (activeOnly && !vm.IsActive) continue;
            if (blockedOnly && !vm.Blocked) continue;
            if (q.Length > 0)
            {
                bool hit = vm.Display.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || vm.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || (vm.Related != null && vm.Related.Contains(q, StringComparison.OrdinalIgnoreCase))
                        || vm.KindLabel.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (!hit) continue;
            }
            matched.Add(vm);
        }

        // 3. Saralash
        IEnumerable<LiveMonitorRowVm> sorted = (_sortBy, _sortAsc) switch
        {
            ("Name", true) => matched.OrderBy(r => r.Display, StringComparer.OrdinalIgnoreCase),
            ("Name", false) => matched.OrderByDescending(r => r.Display, StringComparer.OrdinalIgnoreCase),
            ("Down", true) => matched.OrderBy(r => r.DownBps).ThenBy(r => r.TodayTotal),
            ("Down", false) => matched.OrderByDescending(r => r.DownBps).ThenByDescending(r => r.TodayTotal),
            ("Up", true) => matched.OrderBy(r => r.UpBps).ThenBy(r => r.TodayTotal),
            ("Up", false) => matched.OrderByDescending(r => r.UpBps).ThenByDescending(r => r.TodayTotal),
            ("Peak", true) => matched.OrderBy(r => r.PeakBps),
            ("Peak", false) => matched.OrderByDescending(r => r.PeakBps),
            ("Session", true) => matched.OrderBy(r => r.SessionTotal),
            ("Session", false) => matched.OrderByDescending(r => r.SessionTotal),
            ("Today", true) => matched.OrderBy(r => r.TodayTotal),
            ("Today", false) => matched.OrderByDescending(r => r.TodayTotal),
            ("Share", true) => matched.OrderBy(r => r.Share),
            ("Share", false) => matched.OrderByDescending(r => r.Share),
            ("Rate", true) => matched.OrderBy(r => r.TotalBps).ThenBy(r => r.TodayTotal),
            _ => matched.OrderByDescending(r => r.IsActive ? 1 : 0)
                        .ThenByDescending(r => r.TotalBps)
                        .ThenByDescending(r => r.SessionTotal)
                        .ThenByDescending(r => r.TodayTotal)
        };

        var finalList = sorted.ToList();

        // In-place sinxronizatsiya (scroll va tanlov saqlanadi, miltillash yo'q)
        var targetSet = new HashSet<LiveMonitorRowVm>(finalList);
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!targetSet.Contains(_rows[i])) _rows.RemoveAt(i);

        for (int i = 0; i < finalList.Count; i++)
        {
            var item = finalList[i];
            int cur = _rows.IndexOf(item);
            if (cur < 0) _rows.Insert(i, item);
            else if (cur != i) _rows.Move(cur, i);
        }

        int activeInView = finalList.Count(r => r.IsActive);
        CountBadgeText.Text = $"{activeInView} / {finalList.Count}";
        EmptyText.Visibility = (_viewMode == "Table" && finalList.Count == 0) ? Visibility.Visible : Visibility.Collapsed;

        RefreshVisualViews(finalList, snap, speedUnit);
        RefreshPinnedBar(speedUnit);
        UpdateDetailBar();
    }

    private void RefreshVisualViews(List<LiveMonitorRowVm> list, BackendSnapshot? snap, SpeedUnit su)
    {
        if (_viewMode is "Bubbles" or "Treemap")
        {
            BubbleTreemap.TreemapMode = _viewMode == "Treemap";
            var bItems = list.Where(r => r.TotalBps >= 1 || r.TodayTotal > 0).Take(16)
                .Select(r => new BubbleItem(r.Display, r.Subtitle, r.TotalBps >= 1 ? r.TotalBps : Math.Max(1, r.TodayTotal / 3600.0),
                    r.TotalBps >= 1 ? Format.Speed(r.TotalBps, su) : r.TodayText, r.Blocked))
                .ToList();
            BubbleTreemap.SetItems(bItems);
        }
        else if (_viewMode == "Sankey")
        {
            var links = new List<SankeyLink>();
            foreach (var r in list.Where(x => x.IsApp && (x.TotalBps >= 1 || x.TodayTotal > 0)).Take(10))
            {
                string plat = string.IsNullOrWhiteSpace(r.Related) ? AppCategoryCatalog.Categorize(r.Name) : r.Related!;
                string dest = r.Children.FirstOrDefault() ?? (r.Blocked ? "Bloklangan" : "Internet");
                links.Add(new SankeyLink(r.Display, plat, dest, Math.Max(1, r.TotalBps >= 1 ? r.TotalBps : r.TodayTotal / 3600.0)));
            }
            SankeyView.SetLinks(links);
        }
        else if (_viewMode == "City3D")
        {
            var blds = list.Where(r => r.TotalBps >= 1 || r.TodayTotal > 0).Take(12)
                .Select(r => new CityBuilding(r.Display, r.TotalBps >= 1 ? r.TotalBps : Math.Max(1, r.TodayTotal / 3600.0),
                    r.TotalBps >= 1 ? Format.Speed(r.TotalBps, su) : r.TodayText, r.Blocked))
                .ToList();
            City3dView.SetItems(blds);
        }
        else if (_viewMode == "EKG")
        {
            var cards = list.Where(r => r.IsApp).Take(6).Select(r =>
            {
                var res = _procRes.Get(r.Name);
                return new EkgPulseCard(r.Display, r.TotalBps >= 1 ? Format.Speed(r.TotalBps, su) : "0 B/s",
                    $"CPU {res.CpuPercent:0.#}% · RAM {res.RamMb:0} MB", r.SparkSamples ?? Array.Empty<double>(), r.IsActive);
            }).ToList();
            EkgPulseView.SetCards(cards);
        }
        else if (_viewMode == "Packets")
        {
            var pkts = (snap?.RecentPackets ?? new()).Select(p => new
            {
                TimeText = p.Utc.ToLocalTime().ToString("HH:mm:ss"),
                p.App,
                p.Protocol,
                p.Direction,
                p.Remote,
                p.Domain,
                SizeText = p.Bytes > 0 ? Format.Volume(p.Bytes, StatsUnit.MB) : "DNS",
                p.Action
            }).ToList();
            PacketsList.ItemsSource = pkts;
        }

        // #45 Protokollar bo'yicha jonli ulush (har 4 soniyada)
        if (_app.Settings.IsAdvanced && ++_protoTick % 4 == 1)
        {
            _ = Task.Run(() =>
            {
                var slices = ProtocolMixAnalyzer.Analyze(_app.Backend.GetConnections());
                Dispatcher.InvokeAsync(() => ProtocolMixBar?.SetSlices(slices));
            });
        }
    }

    private void RefreshPinnedBar(SpeedUnit su)
    {
        if (_pinnedKeys.Count == 0)
        {
            PinnedBar.Visibility = Visibility.Collapsed;
            return;
        }
        PinnedBar.Visibility = Visibility.Visible;
        PinnedGrid.Children.Clear();
        foreach (string key in _pinnedKeys.Take(3))
        {
            if (!_vmCache.TryGetValue(key, out var vm)) continue;
            var card = new Border
            {
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(10, 5, 10, 5),
                CornerRadius = new CornerRadius(8),
                Background = TryFindResource("SegBg") as Brush ?? Brushes.Transparent,
                BorderBrush = TryFindResource("CardBorder") as Brush ?? Brushes.Gray,
                BorderThickness = new Thickness(1)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = vm.Display, FontWeight = FontWeights.Bold, FontSize = 11.5, Foreground = TryFindResource("TextPrimary") as Brush ?? Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = $"▼ {Format.Speed(vm.DownBps, su)}  ▲ {Format.Speed(vm.UpBps, su)}", FontSize = 11, Foreground = TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue });
            card.Child = sp;
            PinnedGrid.Children.Add(card);
        }
    }

    private void OnViewModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string m }) return;
        _viewMode = m;
        LiveList.Visibility = m == "Table" ? Visibility.Visible : Visibility.Collapsed;
        BubbleTreemap.Visibility = m is "Bubbles" or "Treemap" ? Visibility.Visible : Visibility.Collapsed;
        SankeyView.Visibility = m == "Sankey" ? Visibility.Visible : Visibility.Collapsed;
        City3dView.Visibility = m == "City3D" ? Visibility.Visible : Visibility.Collapsed;
        EkgPulseView.Visibility = m == "EKG" ? Visibility.Visible : Visibility.Collapsed;
        PacketsList.Visibility = m == "Packets" ? Visibility.Visible : Visibility.Collapsed;
        Refresh(pushSpark: false);
    }

    private void OnDvrSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || DvrLabel == null) return;
        int val = (int)Math.Round(e.NewValue);
        _dvrBackSeconds = Math.Clamp(59 - val, 0, 59);
        if (_dvrBackSeconds == 0)
        {
            DvrLabel.Text = "● JONLI";
            DvrLabel.Foreground = LiveGreen;
        }
        else
        {
            DvrLabel.Text = $"⏪ -{_dvrBackSeconds}s";
            DvrLabel.Foreground = PausedAmber;
        }
        Refresh(pushSpark: false);
    }

    private void OnDetailPinToggle(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveMonitorRowVm row) return;
        if (_pinnedKeys.Contains(row.RowKey)) _pinnedKeys.Remove(row.RowKey);
        else
        {
            if (_pinnedKeys.Count >= 3) _pinnedKeys.RemoveAt(0);
            _pinnedKeys.Add(row.RowKey);
        }
        RefreshPinnedBar(_app.Settings.SpeedUnit);
        UpdateDetailBar(row);
    }

    private static List<LiveEntityRowDto> BuildFallbackApps(BackendSnapshot? snap)
    {
        if (snap == null) return new();
        return snap.Apps.Select(a => new LiveEntityRowDto(
            "App", a.Name, a.Path, null, a.DownBps, a.UpBps, a.DownBps + a.UpBps,
            0, 0, a.TodayDown, a.TodayUp, a.Blocked, a.LimitText, DateTime.UtcNow)).ToList();
    }

    private string ResolveDisplay(LiveEntityRowDto dto) =>
        dto.Kind == "App" ? AppInfoCache.Instance.Display(dto.Name, dto.Path) : dto.Name;

    private void AttachIcon(LiveMonitorRowVm vm, LiveEntityRowDto dto)
    {
        if (dto.Kind == "App")
        {
            var exeIc = AppInfoCache.Instance.Icon(dto.Name, dto.Path);
            if (exeIc != null) { vm.Icon = exeIc; return; }
            string? appDom = IconRules.ResolveDomainForEntity(dto.Name) ?? IconRules.ResolveDomainForEntity(vm.Display);
            vm.Icon = SiteIconService.Instance.TryGet(appDom);
            if (vm.Icon == null && !string.IsNullOrEmpty(appDom) && _iconLoading.Add(vm.RowKey))
                LoadSiteIconAsync(vm, appDom);
            return;
        }
        string? domain = dto.Kind == "Platform"
            ? (PlatformCatalog.DomainOf(dto.Name) ?? IconRules.ResolveDomainForEntity(dto.Name))
            : (IconRules.ResolveDomainForEntity(dto.Name) ?? dto.Name);
        vm.Icon = SiteIconService.Instance.TryGet(domain);
        if (vm.Icon == null && !string.IsNullOrEmpty(domain) && _iconLoading.Add(vm.RowKey))
            LoadSiteIconAsync(vm, domain);
    }

    private async void LoadSiteIconAsync(LiveMonitorRowVm vm, string domain)
    {
        try
        {
            var icon = await SiteIconService.Instance.GetAsync(domain, allowNetwork: true);
            if (icon != null) await Dispatcher.InvokeAsync(() => vm.Icon = icon);
        }
        catch { }
    }

    // ---------- Filtr, saralash va tanlov ----------

    private void OnScopeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string t }) return;
        _scope = t;
        Refresh(pushSpark: false);
    }

    private void OnFilterToggleClick(object sender, RoutedEventArgs e) => Refresh(pushSpark: false);

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder != null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        Refresh(pushSpark: false);
    }

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string col } || col == "Action") return;
        if (_sortBy == col) _sortAsc = !_sortAsc;
        else { _sortBy = col; _sortAsc = col == "Name"; }
        Refresh(pushSpark: false);
    }

    private void OnRowSelected(object sender, SelectionChangedEventArgs e) => UpdateDetailBar();
    private void OnCloseDetail(object sender, RoutedEventArgs e)
    {
        LiveList.SelectedItem = null;
        DetailBar.Visibility = Visibility.Collapsed;
    }

    private void UpdateDetailBar(LiveMonitorRowVm? explicitRow = null)
    {
        var row = explicitRow ?? LiveList.SelectedItem as LiveMonitorRowVm;
        if (row == null)
        {
            DetailBar.Visibility = Visibility.Collapsed;
            return;
        }
        DetailBar.Visibility = Visibility.Visible;
        var su = _app.Settings.SpeedUnit;
        var vu = _app.Settings.StatsUnit;

        DetailTitleText.Text = $"{row.Display} ({row.KindLabel})";
        DetailSubText.Text = string.IsNullOrWhiteSpace(row.Related)
            ? ""
            : (row.IsApp ? $"→ {row.Related}" : $"← {row.Related}");

        string extraPro = "";
        if (_app.Settings.IsAdvanced && row.IsApp)
        {
            var res = _procRes.Get(row.Name);
            var sig = SignatureAuditService.Verify(row.Path);
            extraPro = $"  ·  CPU {res.CpuPercent:0.#}% · RAM {res.RamMb:0} MB  ·  {sig.BadgeText}";
        }

        DetailMetricsText.Text =
            $"▼ {Format.Speed(row.DownBps, su)}  ·  ▲ {Format.Speed(row.UpBps, su)}  ·  " +
            $"{Loc.T("live_peak")}: {Format.Speed(row.PeakBps, su)}  ·  " +
            $"{Loc.T("lt_col_session")}: {Format.Volume(row.SessionTotal, vu)} (▼{Format.Volume(row.SessionDown, vu)} ▲{Format.Volume(row.SessionUp, vu)})  ·  " +
            $"{Loc.T("today")}: {Format.Volume(row.TodayTotal, vu)}{extraPro}";

        // #1 Kengayuvchi ichki bog'lanishlar (domenlar / ilovalar)
        if (row.Children.Count > 0)
        {
            DetailChildrenText.Text = (row.IsApp ? "Faol domenlar: " : "Faol ilovalar: ") + string.Join("  ·  ", row.Children);
            DetailChildrenText.Visibility = Visibility.Visible;
        }
        else
        {
            DetailChildrenText.Visibility = Visibility.Collapsed;
        }

        DetailPinBtn.Content = _pinnedKeys.Contains(row.RowKey) ? "📌 Yechish" : "📌 Qadash";
        DetailLimiterBtn.Visibility = row.IsApp ? Visibility.Visible : Visibility.Collapsed;
        DetailCap1MbBtn.Visibility = row.IsApp ? Visibility.Visible : Visibility.Collapsed;
        DetailBlockBtn.Content = row.IsApp
            ? Loc.T(row.Blocked ? "limiter_unblock" : "limiter_block")
            : Loc.T("lt_shield_block");
    }

    // ---------- Tezkor amallar ----------

    private void OnQuickLimitClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LiveMonitorRowVm row } && row.IsApp && Window.GetWindow(this) is AppWindow win)
            win.NavigateToLimiterApp(row.Name);
    }

    private async void OnQuickBlockClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LiveMonitorRowVm row })
            await ExecuteBlockActionAsync(row);
    }

    private void OnDetailOpenLimiter(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is LiveMonitorRowVm row && row.IsApp && Window.GetWindow(this) is AppWindow win)
            win.NavigateToLimiterApp(row.Name);
    }

    private async void OnDetailLimit1Mb(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveMonitorRowVm row || !row.IsApp) return;
        await Task.Run(() => _app.Backend.UpsertRule(new LimitRule
        {
            App = row.Name,
            ExePath = row.Path ?? _app.Hub.Usage.GetPath(row.Name) ?? "",
            DownloadCapBps = 1024 * 1024,
            Enabled = true
        }));
        await _app.RefreshSnapshotAsync();
        Refresh(pushSpark: false);
    }

    private async void OnDetailBlock(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is LiveMonitorRowVm row)
            await ExecuteBlockActionAsync(row);
    }

    private async Task ExecuteBlockActionAsync(LiveMonitorRowVm row)
    {
        if (row.IsApp)
        {
            if (row.Blocked)
                await Task.Run(() => _app.Backend.ManualUnblock(row.Name));
            else
                await Task.Run(() => _app.Backend.UpsertRule(new LimitRule
                {
                    App = row.Name,
                    ExePath = row.Path ?? _app.Hub.Usage.GetPath(row.Name) ?? "",
                    ManualBlock = true,
                    Enabled = true
                }));
            await _app.RefreshSnapshotAsync();
            Refresh(pushSpark: false);
        }
        else
        {
            string? domain = row.Kind == "Platform" ? PlatformCatalog.DomainOf(row.Name) : row.Name;
            if (string.IsNullOrWhiteSpace(domain)) return;
            await Task.Run(() => _app.Backend.AddShieldCustomRule(domain, isAllow: false));
            await _app.RefreshSnapshotAsync();
            DetailSubText.Text = $"🛡 {domain} — {Loc.T("limiter_blocked")}";
        }
    }

    private void OnExportCsv(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"netmeter-live-traffic-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("Kind,Name,Display,Related,DownBps,UpBps,PeakBps,SessionBytes,TodayBytes,SharePct,Blocked");
            foreach (var r in _rows)
            {
                static string Csv(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
                sb.AppendLine(string.Join(",",
                    Csv(r.Kind), Csv(r.Name), Csv(r.Display), Csv(r.Related),
                    r.DownBps.ToString("0.#", CultureInfo.InvariantCulture),
                    r.UpBps.ToString("0.#", CultureInfo.InvariantCulture),
                    r.PeakBps.ToString("0.#", CultureInfo.InvariantCulture),
                    r.SessionTotal.ToString(CultureInfo.InvariantCulture),
                    r.TodayTotal.ToString(CultureInfo.InvariantCulture),
                    (r.Share * 100).ToString("0.0", CultureInfo.InvariantCulture),
                    r.Blocked ? "true" : "false"));
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    // #51 IP / Domen Tezkor Whois + Abuse Razvedka
    private async void OnDetailWhoisClick(object sender, RoutedEventArgs e)
    {
        if (LiveList.SelectedItem is not LiveMonitorRowVm row) return;
        string query = row.IsApp
            ? (row.Children.FirstOrDefault()?.Split(' ')[0] ?? PlatformCatalog.DomainOf(row.Related ?? "") ?? "")
            : (row.Kind == "Platform" ? PlatformCatalog.DomainOf(row.Name) ?? row.Name : row.Name);
        if (string.IsNullOrWhiteSpace(query))
        {
            MessageBox.Show("Tekshirish uchun faol domen yoki IP topilmadi.", "Whois", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var intel = await IpIntelService.LookupAsync(query);
        string msg = $"🔎 WHOIS & ABUSE: {intel.Query}\n\nIP: {intel.Ip}\nJoylashuv: {intel.Country}, {intel.City}\nISP: {intel.Isp}\nTashkilot: {intel.Org}\nASN: {intel.Asn}\nXavf darajasi: {intel.RiskLevel}\nIzoh: {intel.Note}";
        MessageBox.Show(msg, $"Razvedka — {query}", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
