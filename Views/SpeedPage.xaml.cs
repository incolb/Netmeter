using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Ping katagi (platforma) ko'rinishi.</summary>
public sealed class PingTileVm : INotifyPropertyChanged
{
    private object? _icon;
    private string _pingText = "…";
    private string _dotColor = "#8A8F98";


    public PingTile Tile { get; }
    public bool IsEmptySlot => Tile.IsEmptySlot;
    public string Name => Tile.IsEmptySlot ? Loc.T("tile_add") : Tile.Name;
    public string Host => Tile.Host;
    public string Letter => Tile.IsEmptySlot ? "+" : (Name.Length > 0 ? Name.Substring(0, 1).ToUpperInvariant() : "?");
    public string AvatarColor => Tile.IsEmptySlot ? "#6B7280" : AvatarPalette.ColorFor(Name);
    /// <summary>Kichik favicon asl o'lchamiga yaqin ko'rsatiladi (xiralashmasligi uchun).</summary>
    public double IconSize => _icon is System.Windows.Media.Imaging.BitmapSource b && b.PixelWidth < 48 ? 20 : 30;
    public PingResult? Result { get; set; }

    public PingTileVm(PingTile tile)
    {
        Tile = tile;
        if (tile.IsEmptySlot)
        {
            _pingText = "";
            _dotColor = "#00000000";
        }
    }

    public object? Icon { get => _icon; set { _icon = value; Raise(nameof(Icon)); Raise(nameof(NoIcon)); Raise(nameof(IconSize)); } }
    public bool NoIcon => _icon == null;
    public string PingText { get => _pingText; set { _pingText = value; Raise(nameof(PingText)); } }
    public string DotColor { get => _dotColor; set { _dotColor = value; Raise(nameof(DotColor)); } }

    public void SetResult(PingResult r)
    {
        Result = r;
        PingText = r.Ok ? r.Avg!.Value.ToString("0", CultureInfo.InvariantCulture) + " ms" : "—";
        DotColor = PingMath.QualityColor(r.Avg);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>Internet tezligi testi (kuchli effektli spidometr), mahalliy/global IP va mashhur platformalarga ping.</summary>
public partial class SpeedPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly SpeedHistoryStore _history = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ObservableCollection<PingTileVm> _tiles = new();
    private readonly DispatcherTimer _pingTimer = new() { Interval = TimeSpan.FromSeconds(45) };
    private readonly MultiPingService _multiPing = new();
    private readonly DispatcherTimer _multiPingTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly VpnCompareStore _vpnCompare = new(NetMeterDb.Default);
    private double _lastDownMbps, _lastUpMbps, _lastPingMs;
    private CancellationTokenSource? _cts, _pingCts, _detailCts;
    private bool _running;
    private SpeedPhase _lastPhase = SpeedPhase.Idle;
    private bool _ipLoaded;
    private GlobalIpInfo? _me;

    public SpeedPage()
    {
        InitializeComponent();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("NetMeter/1.4");
        Gauge.GaugeStyle = _app.Settings.GaugeStyle;
        SyncGaugeStyleRadios(_app.Settings.GaugeStyle);
        Gauge.StyleCycled += st =>
        {
            _app.Settings.GaugeStyle = st;
            _app.Settings.Commit();
            SyncGaugeStyleRadios(st);
        };
        _multiPingTimer.Tick += async (_, _) =>
        {
            var list = await _multiPing.ProbeOnceAsync();
            MultiPingStrip?.SetSamples(list);
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= ApplySpeedModeUi;
            _app.Settings.Changed += ApplySpeedModeUi;
            if (IspPromisedBox != null) IspPromisedBox.Text = _app.Settings.IspPromisedDownMbps.ToString("0", CultureInfo.InvariantCulture);
            ApplySpeedModeUi();
            RefreshVpnAndIspCards();
            if (_app.Settings.IsAdvanced)
            {
                _multiPingTimer.Start();
                _ = Task.Run(async () =>
                {
                    var list = await _multiPing.ProbeOnceAsync();
                    await Dispatcher.InvokeAsync(() => MultiPingStrip?.SetSamples(list));
                });
            }
        };
        Unloaded += (_, _) =>
        {
            _multiPingTimer.Stop();
            _app.Settings.Changed -= ApplySpeedModeUi;
        };

        TilesList.ItemsSource = _tiles;
        Gauge.Reset();
        UpdateButton();

        _pingTimer.Tick += async (_, _) => { if (!_running && Overlay.Visibility != Visibility.Visible) await PingAllAsync(); };
        Loaded += async (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            ShowLocal();
            LoadTiles();
            LoadHistory();
            _pingTimer.Start();
            if (!_ipLoaded) await LoadGlobalAsync();
            await PingAllAsync();
        };
        Unloaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _pingTimer.Stop();
            _pingCts?.Cancel();
            _detailCts?.Cancel();
        };
    }

    private int _tilesSignature;

    private void OnSettingsChanged()
    {
        UpdateButton();
        if (!_running) PhaseText.Text = _lastPhase == SpeedPhase.Done ? Loc.T("speed_done") : "";

        // Katalar ro'yxati (nom, manzil, tartib) o'zgargandagina qayta quramiz va ping yuboramiz
        int sig = string.Join("|", _app.Settings.PingTiles.Select(t => t.Name + "@" + t.Host)).GetHashCode();
        if (sig != _tilesSignature)
        {
            LoadTiles();
            _ = PingAllAsync();
        }
    }

    private void UpdateButton() =>
        StartBtn.Content = Loc.T(_running ? "speed_stop" : (_lastPhase == SpeedPhase.Done ? "speed_again" : "speed_start"));

    // ---------- Tezlik testi ----------

    private async void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            _cts?.Cancel();
            return;
        }
        await RunTestAsync();
    }

    private async Task RunTestAsync()
    {
        _running = true;
        _lastPhase = SpeedPhase.Idle;
        _cts = new CancellationTokenSource();
        PingText.Text = JitterText.Text = DownText.Text = UpText.Text = "—";
        Gauge.Reset();
        HighlightResults(false);
        UpdateButton();

        var progress = new Progress<SpeedProgress>(OnProgress);
        try
        {
            var result = await new SpeedTester(_http).RunAsync(progress, _cts.Token);
            var prevList = _history.Recent(1);
            var prev = prevList.Count > 0 ? prevList[0] : null;
            _history.Add(result.PingMs, result.JitterMs, result.DownMbps, result.UpMbps, "Cloudflare", _me?.Isp ?? "");

            PingText.Text = result.PingMs.ToString("0", CultureInfo.InvariantCulture) + " ms";
            JitterText.Text = result.JitterMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            DownText.Text = Mbit(result.DownMbps);
            UpText.Text = Mbit(result.UpMbps);
            ShowDeltas(result.PingMs, result.DownMbps, result.UpMbps, prev);
            LoadHistory();
            _lastPhase = SpeedPhase.Done;
            PhaseText.Text = Loc.T("speed_done");

            Gauge.Finish();          // mil sekin nolga qaytadi, raqam spidometrda ko'rsatilmaydi
            HighlightResults(true);  // e'tibor natija kartochkalariga: biroz kattalashadi, fon rangi o'zgaradi
        }
        catch (OperationCanceledException)
        {
            PhaseText.Text = "";
            Gauge.Reset();
            HighlightResults(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            PhaseText.Text = Loc.T("speed_failed");
            Gauge.Reset();
        }
        finally
        {
            _running = false;
            _cts?.Dispose();
            _cts = null;
            UpdateButton();
        }
    }

    private void HighlightResults(bool on)
    {
        Motion.Highlight(ScalePing, TintPing, on);
        Motion.Highlight(ScaleJitter, TintJitter, on);
        Motion.Highlight(ScaleDown, TintDown, on);
        Motion.Highlight(ScaleUp, TintUp, on);
    }

    private void ShowDeltas(double ping, double down, double up, SpeedTestRecord? prev)
    {
        if (prev == null)
        {
            PingDeltaText.Text = DownDeltaText.Text = UpDeltaText.Text = "";
            return;
        }
        double dp = ping - prev.PingMs;
        PingDeltaText.Text = dp == 0 ? "0 ms" : $"{(dp > 0 ? "+" : "")}{dp:0} ms";

        static string Pct(double cur, double old)
        {
            if (old <= 0.1) return "";
            double p = (cur - old) / old * 100.0;
            return $"{(p >= 0 ? "+" : "")}{p:0}%";
        }
        DownDeltaText.Text = Pct(down, prev.DownMbps);
        UpDeltaText.Text = Pct(up, prev.UpMbps);
    }

    private sealed record SpeedHistoryRowVm(string When, string Ping, string Down, string Up);

    private void LoadHistory()
    {
        var list = _history.Recent(20);
        HistoryEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryChart.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearHistoryBtn.IsEnabled = list.Count > 0;

        HistoryList.ItemsSource = list.Take(10).Select(r => new SpeedHistoryRowVm(
            r.TestedUtc.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture),
            $"{r.PingMs:0} ms",
            "▼ " + Mbit(r.DownMbps),
            "▲ " + Mbit(r.UpMbps))).ToList();

        if (list.Count > 0)
        {
            var chronological = list.Take(14).Reverse().ToList();
            HistoryChart.Mode = StatsChartMode.Bars;
            HistoryChart.ValueFormatter = v => Mbit(v);
            HistoryChart.SetData(chronological.Select(r => new ChartPoint(
                r.TestedUtc.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.InvariantCulture), r.DownMbps)).ToList());
        }
        RefreshVpnAndIspCards();
    }

    private void OnClearHistory(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        PingDeltaText.Text = DownDeltaText.Text = UpDeltaText.Text = "";
        LoadHistory();
    }

    private static string Mbit(double v) => v.ToString(v < 100 ? "0.0" : "0", CultureInfo.InvariantCulture) + " Mbit/s";

    private void OnProgress(SpeedProgress p)
    {
        if (p.Phase != _lastPhase)
        {
            _lastPhase = p.Phase;
            if (p.Phase is SpeedPhase.Download or SpeedPhase.Upload)
                Gauge.BeginPhase(p.Phase == SpeedPhase.Upload ? "▲ " : "▼ "); // har bosqich asosiy shkaladan boshlanadi
        }

        PhaseText.Text = Loc.T(p.Phase switch
        {
            SpeedPhase.Ping => "speed_phase_ping",
            SpeedPhase.Download => "speed_phase_down",
            SpeedPhase.Upload => "speed_phase_up",
            _ => "speed_done"
        });

        if (p.PingMs is double ping)
        {
            _lastPingMs = ping;
            PingText.Text = ping.ToString("0", CultureInfo.InvariantCulture) + " ms";
        }

        if (p.Phase is SpeedPhase.Download or SpeedPhase.Upload)
        {
            Gauge.SetTarget(p.Mbps);
            if (p.Phase == SpeedPhase.Download) { _lastDownMbps = p.Mbps; DownText.Text = Mbit(p.Mbps); }
            else { _lastUpMbps = p.Mbps; UpText.Text = Mbit(p.Mbps); }
        }
    }

    // ---------- IP manzillar ----------

    private void ShowLocal()
    {
        var info = NetInfo.GetLocal();
        LocalIpText.Text = info.Ip ?? Loc.T("ip_unknown");
        AdapterText.Text = info.Interface != null ? $"{Loc.T("ip_adapter")}: {info.Kind} · {info.Interface}" : "";
        GatewayText.Text = info.Gateway != null ? $"{Loc.T("ip_gateway")}: {info.Gateway}" : "";
    }

    private async void OnRefreshIp(object sender, RoutedEventArgs e)
    {
        ShowLocal();
        await LoadGlobalAsync();
    }

    private async Task LoadGlobalAsync()
    {
        GlobalIpText.Text = Loc.T("ip_loading");
        GeoText.Text = IspText.Text = "";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var info = await NetInfo.GetGlobalAsync(_http, cts.Token);
        _ipLoaded = true;
        _me = info;
        if (info == null)
        {
            GlobalIpText.Text = Loc.T("ip_unknown");
            return;
        }
        GlobalIpText.Text = info.Ip;
        string geo = string.Join(", ", new[] { info.City, info.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        GeoText.Text = geo.Length > 0 ? $"{Loc.T("ip_country")}: {geo}" : "";
        IspText.Text = !string.IsNullOrWhiteSpace(info.Isp) ? $"{Loc.T("ip_isp")}: {info.Isp}" : "";
    }

    // ---------- Ping katakchalari ----------

    private void LoadTiles()
    {
        var previous = new Dictionary<string, PingTileVm>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in _tiles) previous[t.Host] = t;

        _tiles.Clear();
        foreach (var tile in _app.Settings.PingTiles)
        {
            var vm = new PingTileVm(tile);
            if (previous.TryGetValue(tile.Host, out var old) && old.Result != null) vm.SetResult(old.Result);
            LoadTileIcon(vm);
            _tiles.Add(vm);
        }
        _tilesSignature = string.Join("|", _app.Settings.PingTiles.Select(t => t.Name + "@" + t.Host)).GetHashCode();
    }

    private async void LoadTileIcon(PingTileVm vm)
    {
        if (vm.IsEmptySlot) return;
        try
        {
            vm.Icon = SiteIconService.Instance.TryGet(vm.Tile.IconDomain);
            if (vm.Icon != null || !_app.Settings.LoadSiteIcons) return;
            var icon = await SiteIconService.Instance.GetAsync(vm.Tile.IconDomain, allowNetwork: true);
            if (icon != null) vm.Icon = icon;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
    }

    private async Task PingAllAsync()
    {
        _pingCts?.Cancel();
        var cts = _pingCts = new CancellationTokenSource();
        var ct = cts.Token;
        using var gate = new SemaphoreSlim(4); // bir vaqtda 4 tadan ortiq emas
        try
        {
            var jobs = _tiles.ToList().Where(t => !t.IsEmptySlot).Select(async vm =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var r = await PingService.ProbeAsync(vm.Tile.Host, 3, false, ct);
                    vm.SetResult(r);
                }
                finally { gate.Release(); }
            });
            await Task.WhenAll(jobs);
        }
        catch (OperationCanceledException) { }
    }

    private async void OnRefreshPing(object sender, RoutedEventArgs e) => await PingAllAsync();

    private static PingTileVm? TileOf(object sender)
    {
        if (sender is FrameworkElement fe && fe.DataContext is PingTileVm direct) return direct;
        if (sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement target } } && target.DataContext is PingTileVm vm) return vm;
        return null;
    }

    private void OnTileEdit(object sender, RoutedEventArgs e)
    {
        var vm = TileOf(sender);
        if (vm != null) EditTile(vm);
    }

    private void EditTile(PingTileVm vm)
    {
        var dlg = new PromptWindow(Loc.T(vm.IsEmptySlot ? "tile_add" : "tile_edit"), vm.IsEmptySlot ? "" : vm.Name, vm.Host) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        vm.Tile.Name = dlg.ResultName;
        vm.Tile.Host = dlg.ResultHost;
        vm.Tile.Domain = ""; // yangi manzil uchun ikonka qaytadan olinadi
        _app.Settings.Commit();
    }

    /// <summary>Custom katakni bo'shatish.</summary>
    private void OnTileClear(object sender, RoutedEventArgs e)
    {
        var vm = TileOf(sender);
        if (vm == null || !vm.Tile.Custom) return;
        vm.Tile.Name = "Custom";
        vm.Tile.Host = "";
        vm.Tile.Domain = "";
        _app.Settings.Commit();
    }

    private void OnTileEarlier(object sender, RoutedEventArgs e) => MoveTile(TileOf(sender), -1);
    private void OnTileLater(object sender, RoutedEventArgs e) => MoveTile(TileOf(sender), +1);

    private void MoveTile(PingTileVm? vm, int delta)
    {
        if (vm == null) return;
        var list = _app.Settings.PingTiles;
        int i = list.IndexOf(vm.Tile), j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        _app.Settings.Commit();
    }

    private void OnTilesReset(object sender, RoutedEventArgs e)
    {
        _app.Settings.PingTiles = PingTile.Defaults();
        _app.Settings.Commit();
    }

    // ---------- Tafsilot kartochkasi ----------

    private BlurEffect? _blur;

    private async void OnTileClick(object sender, RoutedEventArgs e)
    {
        var vm = TileOf(sender);
        if (vm == null) return;
        if (vm.IsEmptySlot) { EditTile(vm); return; } // bo'sh custom katak: avval manzil kiritiladi
        await OpenDetailAsync(vm);
    }

    private async Task OpenDetailAsync(PingTileVm vm)
    {
        _detailCts?.Cancel();
        var cts = _detailCts = new CancellationTokenSource();
        var ct = cts.Token;

        DetailName.Text = vm.Name;
        DetailHost.Text = vm.Host;
        DetailLetter.Text = vm.Letter;
        DetailAvatar.Background = (Brush)new BrushConverter().ConvertFromString(vm.AvatarColor)!;
        DetailAvatar.Visibility = vm.NoIcon ? Visibility.Visible : Visibility.Collapsed;
        DetailIcon.Source = vm.Icon as ImageSource;
        PingVal.Text = TimeVal.Text = HopVal.Text = LossVal.Text = CountryVal.Text = DistVal.Text = "…";
        DetailNote.Text = "";
        DetailSpinner.Visibility = Visibility.Visible;

        ShowOverlay();

        try
        {
            var r = await PingService.ProbeAsync(vm.Tile.Host, 8, true, ct);
            vm.SetResult(r);
            string none = Loc.T("ping_unavailable");

            PingVal.Text = r.Avg is double a ? a.ToString("0", CultureInfo.InvariantCulture) + " ms" : none;
            TimeVal.Text = r.Avg != null
                ? $"{r.Min!.Value.ToString("0", CultureInfo.InvariantCulture)} / {r.Avg.Value.ToString("0", CultureInfo.InvariantCulture)} / {r.Max!.Value.ToString("0", CultureInfo.InvariantCulture)} ms"
                : none;
            HopVal.Text = r.Hops?.ToString(CultureInfo.InvariantCulture) ?? none;
            LossVal.Text = r.LossPercent.ToString("0", CultureInfo.InvariantCulture) + "%";
            DetailNote.Text = r.Method == "tcp" ? Loc.T("ping_method_tcp") : "";

            GlobalIpInfo? geo = r.Ip != null ? await NetInfo.LookupAsync(_http, r.Ip, ct) : null;
            string place = string.Join(", ", new[] { geo?.City, geo?.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
            CountryVal.Text = place.Length > 0 ? place : none;

            if (_me?.Lat is double la && _me.Lon is double lo && geo?.Lat is double gla && geo.Lon is double glo)
            {
                DistVal.Text = "≈ " + NetInfo.DistanceKm(la, lo, gla, glo).ToString("#,0", CultureInfo.InvariantCulture) + " km";
                DetailNote.Text = string.Join("\n", new[] { DetailNote.Text, Loc.T("ping_anycast_note") }.Where(s => s.Length > 0));
            }
            else
            {
                DistVal.Text = none;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!ct.IsCancellationRequested) DetailSpinner.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowOverlay()
    {
        Overlay.Visibility = Visibility.Visible;
        Motion.Fade(Dim, 0, 1, 220);
        Motion.PopIn(DetailCard, DetailScale);

        _blur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian };
        ContentScroll.Effect = _blur;
        if (Motion.Enabled)
            _blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(12, TimeSpan.FromMilliseconds(260)));
        else
            _blur.Radius = 10;
    }

    private void OnOverlayDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => CloseDetail();
    private void OnCloseDetail(object sender, RoutedEventArgs e) => CloseDetail();

    private async void OnCopyShareCardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            const int w = 680, h = 340;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = new LinearGradientBrush(Color.FromRgb(0x0B, 0x10, 0x1D), Color.FromRgb(0x16, 0x1F, 0x35), 40);
                dc.DrawRoundedRectangle(bg, new Pen(new SolidColorBrush(Color.FromArgb(90, 56, 189, 248)), 1.6), new Rect(0, 0, w, h), 20, 20);

                // Yumshoq burchak nurlari
                var glow1 = new RadialGradientBrush(Color.FromArgb(65, 56, 189, 248), Colors.Transparent);
                dc.DrawEllipse(glow1, null, new Point(120, 40), 220, 140);
                var glow2 = new RadialGradientBrush(Color.FromArgb(55, 251, 146, 60), Colors.Transparent);
                dc.DrawEllipse(glow2, null, new Point(560, 290), 220, 140);

                var tfBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                var tfSemi = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
                var white = Brushes.White;
                var muted = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
                var cyan = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
                var orange = new SolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C));
                var emerald = new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99));

                dc.DrawText(new FormattedText("NetMeter 6.0  •  Speed Test", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, 20, white, 1.0), new Point(32, 26));
                dc.DrawText(new FormattedText(DateTime.Now.ToString("yyyy-MM-dd HH:mm"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfSemi, 13, muted, 1.0), new Point(w - 165, 31));

                // 4 ta metrika kartasi
                DrawShareMetric(dc, new Rect(32, 82, 298, 108), "DOWNLOAD", DownText.Text, cyan, tfBold, tfSemi, muted);
                DrawShareMetric(dc, new Rect(350, 82, 298, 108), "UPLOAD", UpText.Text, orange, tfBold, tfSemi, muted);
                DrawShareMetric(dc, new Rect(32, 206, 194, 86), "PING", PingText.Text, emerald, tfBold, tfSemi, muted);
                DrawShareMetric(dc, new Rect(242, 206, 194, 86), "JITTER", JitterText.Text, white, tfBold, tfSemi, muted);

                string isp = string.IsNullOrWhiteSpace(IspText.Text) ? "NetMeter" : IspText.Text;
                DrawShareMetric(dc, new Rect(452, 206, 196, 86), "ISP / GEO", isp.Length > 18 ? isp[..17] + "…" : isp, muted, tfSemi, tfSemi, muted, 16);

                dc.DrawText(new FormattedText("github.com/incolb/Netmeter", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfSemi, 11.5, muted, 1.0), new Point(32, h - 30));
            }

            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            Clipboard.SetImage(bmp);

            string prev = Loc.T("speed_copy_card");
            ShareCardBtn.Content = "✓ " + Loc.T("speed_copied");
            await Task.Delay(1800);
            ShareCardBtn.Content = prev;
        }
        catch { }
    }

    private static void DrawShareMetric(DrawingContext dc, Rect r, string label, string val, Brush valBrush,
        Typeface tfBold, Typeface tfSemi, Brush muted, double valSize = 28)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1), r, 14, 14);
        dc.DrawText(new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfSemi, 11, muted, 1.0), new Point(r.Left + 16, r.Top + 14));
        dc.DrawText(new FormattedText(string.IsNullOrWhiteSpace(val) ? "—" : val, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tfBold, valSize, valBrush, 1.0), new Point(r.Left + 16, r.Top + 38));
    }

    private void CloseDetail()
    {
        _detailCts?.Cancel();
        var blur = _blur;
        if (blur != null && Motion.Enabled)
            blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)));

        Motion.PopOut(DetailCard, DetailScale, () =>
        {
            Overlay.Visibility = Visibility.Collapsed;
            ContentScroll.Effect = null;
            _blur = null;
        });
    }

    // ---------- 1-Click Network Doctor, Visual Traceroute & Game Server Radar ----------

    private sealed record DoctorStepVm(string Stage, string Detail, string StatusIcon, Brush AccentBrush, Brush BorderBrush);
    private sealed record GameServerVm(string Game, string Region, string PingLabel, Brush PingBrush, Brush BorderBrush, bool IsBest);

    private CancellationTokenSource? _diagCts;

    private async void OnRunTraceroute(object sender, RoutedEventArgs e)
    {
        string target = (TraceTargetBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(target)) target = "1.1.1.1";

        _diagCts?.Cancel();
        _diagCts = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        TraceBtn.IsEnabled = false;
        DiagSummaryText.Visibility = Visibility.Visible;
        DiagSummaryText.Text = $"Traceroute -> {target} ...";
        TraceView.SetHops(new List<TracerouteHop>());

        try
        {
            var hops = await DiagnosticsService.RunTracerouteAsync(target, 14, _diagCts.Token);
            TraceView.SetHops(hops);
            DiagSummaryText.Text = $"Traceroute -> {target}: {hops.Count} hop";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { DiagSummaryText.Text = ex.Message; }
        finally { TraceBtn.IsEnabled = true; }
    }

    private async void OnRunDoctor(object sender, RoutedEventArgs e)
    {
        DoctorBtn.IsEnabled = false;
        DiagSummaryText.Visibility = Visibility.Visible;
        DiagSummaryText.Text = Loc.T("speed_doctor_running");
        try
        {
            var steps = await DiagnosticsService.RunNetworkDoctorAsync(CancellationToken.None);
            var okBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            var errBrush = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            var okBorder = new SolidColorBrush(Color.FromArgb(0x66, 0x10, 0xB9, 0x81));
            var errBorder = new SolidColorBrush(Color.FromArgb(0x88, 0xF8, 0x71, 0x71));

            DoctorStepsList.ItemsSource = steps.Select(st => new DoctorStepVm(
                st.Step,
                st.Detail,
                st.Ok ? (st.LatencyMs > 0 ? $"{st.LatencyMs} ms" : "OK") : "!",
                st.Ok ? okBrush : errBrush,
                st.Ok ? okBorder : errBorder)).ToList();

            bool allOk = steps.All(s => s.Ok);
            var failed = steps.FirstOrDefault(s => !s.Ok);
            DiagSummaryText.Text = allOk
                ? "✓ Adapter -> Router -> DNS -> Internet (100% OK)"
                : $"! {failed?.Step}: {failed?.Detail}";
            DiagSummaryText.Foreground = allOk ? okBrush : errBrush;
        }
        finally { DoctorBtn.IsEnabled = true; }
    }

    private async void OnRepairNet(object sender, RoutedEventArgs e)
    {
        RepairBtn.IsEnabled = false;
        DiagSummaryText.Visibility = Visibility.Visible;
        DiagSummaryText.Text = "DNS Flush...";
        try
        {
            string msg = await Task.Run(DiagnosticsService.RepairNetworkQuick);
            DiagSummaryText.Text = msg;
            DiagSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
        }
        finally { RepairBtn.IsEnabled = true; }
    }

    private async void OnScanGameServers(object sender, RoutedEventArgs e)
    {
        GameScanBtn.IsEnabled = false;
        GameServersHint.Text = Loc.T("radar_scanning");
        try
        {
            var results = await DiagnosticsService.ScanGameServersAsync(CancellationToken.None);
            GameServersList.ItemsSource = results.Select(r =>
            {
                bool ok = r.PingMs > 0;
                Color c = !ok ? Color.FromRgb(0x94, 0xA3, 0xB8)
                    : r.PingMs < 60 ? Color.FromRgb(0x10, 0xB9, 0x81)
                    : r.PingMs < 110 ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                    : Color.FromRgb(0xF8, 0x71, 0x71);
                var border = r.IsBest
                    ? new SolidColorBrush(Color.FromArgb(0x99, 0x10, 0xB9, 0x81))
                    : (Brush)FindResource("CardBorder");
                return new GameServerVm(
                    r.Game,
                    r.Region,
                    ok ? $"{r.PingMs} ms" : "—",
                    new SolidColorBrush(c),
                    border,
                    r.IsBest);
            }).ToList();
            GameServersHint.Visibility = Visibility.Collapsed;
        }
        finally { GameScanBtn.IsEnabled = true; }
    }

    // #27 Custom multi-ping target
    private void OnAddCustomPingTarget(object sender, RoutedEventArgs e)
    {
        string host = (CustomPingHostBox?.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(host)) return;
        _multiPing.SetCustomTarget(host, host);
        _ = Task.Run(async () =>
        {
            var list = await _multiPing.ProbeOnceAsync();
            await Dispatcher.InvokeAsync(() => MultiPingStrip?.SetSamples(list));
        });
    }

    // #28 VPN Taqqoslash
    private void OnSaveVpnOffTest(object sender, RoutedEventArgs e) => SaveVpnBench(false);
    private void OnSaveVpnOnTest(object sender, RoutedEventArgs e) => SaveVpnBench(true);

    private void SaveVpnBench(bool vpnOn)
    {
        var rec = _history.Recent(1).FirstOrDefault();
        double d = _lastDownMbps > 0 ? _lastDownMbps : (rec?.DownMbps ?? 0);
        double u = _lastUpMbps > 0 ? _lastUpMbps : (rec?.UpMbps ?? 0);
        double p = _lastPingMs > 0 ? _lastPingMs : (rec?.PingMs ?? 0);
        if (d <= 0 && p <= 0)
        {
            VpnCompareSummary.Text = "Avval kamida 1 marta tezlik testini o'tkazing.";
            return;
        }
        _vpnCompare.Save(vpnOn, vpnOn ? "VPN" : "Direct", d, u, p, _me?.Ip ?? "");
        RefreshVpnAndIspCards();
    }

    // #37 ISP Sifat Pasporti
    private void OnUpdateIspPassport(object sender, RoutedEventArgs e)
    {
        if (double.TryParse((IspPromisedBox?.Text ?? "").Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double mbps) && mbps > 0)
        {
            _app.Settings.IspPromisedDownMbps = mbps;
            if (!string.IsNullOrWhiteSpace(_me?.Isp)) _app.Settings.IspName = _me.Isp;
            _app.Settings.Commit();
        }
        RefreshVpnAndIspCards();
    }

    private void RefreshVpnAndIspCards()
    {
        if (VpnCompareSummary == null || IspPassportSummary == null) return;
        var vc = _vpnCompare.GetLatestComparison();
        VpnCompareSummary.Text = vc.Summary;
        string offS = vc.OffTest != null ? $"VPN O'chiq: {vc.OffTest.DownMbps:0.#} Mbps · {vc.OffTest.PingMs:0} ms" : "VPN O'chiq: —";
        string onS = vc.OnTest != null ? $"VPN Yoqiq: {vc.OnTest.DownMbps:0.#} Mbps · {vc.OnTest.PingMs:0} ms" : "VPN Yoqiq: —";
        VpnCompareDetail.Text = $"{offS}   |   {onS}";

        var tests = _history.Recent(30);
        var snap = _app.LatestSnapshot;
        var isp = AdvancedAnalyticsService.BuildIspPassport(
            _app.Settings.IspName, _app.Settings.IspPromisedDownMbps, _app.Settings.IspPromisedUpMbps,
            tests, snap?.TodayUptimePercent ?? 100, snap?.RecentOutages?.Count ?? 0);
        IspGradeText.Text = isp.Grade;
        IspGradeText.Foreground = new SolidColorBrush(isp.Grade.StartsWith("A") ? Color.FromRgb(0x10, 0xB9, 0x81) : isp.Grade == "B" ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0xFB, 0x92, 0x3C));
        IspPassportSummary.Text = $"{isp.Verdict}\nO'rtacha: {isp.ActualAvgDownMbps:0.#} / {isp.PromisedDownMbps:0.#} Mbps ({isp.DeliveryRatioPct:0}%) · Ping {isp.AvgPingMs:0.#} ms · Uptime {isp.UptimePercent30d:0.0}% ({isp.SampleCount} test)";
    }

    private void ApplySpeedModeUi()
    {
        bool adv = _app.Settings.IsAdvanced;
        if (SpeedProPanel != null) SpeedProPanel.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (AutoReconnectToggle != null) AutoReconnectToggle.IsChecked = _app.Settings.AutoReconnectEnabled;
        if (PingBoostStatusText != null) PingBoostStatusText.Text = PingBoosterService.Inspect().StatusText;
        if (adv && IsLoaded && !_multiPingTimer.IsEnabled) _multiPingTimer.Start();
        else if (!adv) _multiPingTimer.Stop();
    }

    // #55 1-Klik Ping Booster
    private void OnEnablePingBoostClick(object sender, RoutedEventArgs e)
    {
        var r = PingBoosterService.ApplyBoost(true);
        PingBoostStatusText.Text = r.Message;
    }

    private void OnResetPingBoostClick(object sender, RoutedEventArgs e)
    {
        var r = PingBoosterService.ApplyBoost(false);
        PingBoostStatusText.Text = r.Message;
    }

    // #58 Avto-Qayta Ulanish
    private void OnAutoReconnectToggle(object sender, RoutedEventArgs e)
    {
        _app.Settings.AutoReconnectEnabled = AutoReconnectToggle.IsChecked == true;
        _app.Settings.Commit();
    }

    private void SyncGaugeStyleRadios(SpeedGaugeStyle st)
    {
        if (GsCyber == null) return;
        GsCyber.IsChecked = st == SpeedGaugeStyle.CyberNeon;
        GsSport.IsChecked = st == SpeedGaugeStyle.SportCockpit;
        GsLiquid.IsChecked = st == SpeedGaugeStyle.LiquidGlass;
        GsMinimal.IsChecked = st == SpeedGaugeStyle.MinimalRing;
        GsMatrix.IsChecked = st == SpeedGaugeStyle.DigitalMatrix;
    }

    private void OnGaugeStyleChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsChecked: true, Tag: string tag } && Enum.TryParse<SpeedGaugeStyle>(tag, out var st))
        {
            if (Gauge.GaugeStyle == st) return;
            Gauge.GaugeStyle = st;
            _app.Settings.GaugeStyle = st;
            _app.Settings.Commit();
        }
    }
}
