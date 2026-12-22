using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class DoctorCheckVm
{
    private static readonly Brush OkCol = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush WarnCol = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly Brush FailCol = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush OkBg = Freeze(Color.FromArgb(0x24, 0x10, 0xB9, 0x81));
    private static readonly Brush WarnBg = Freeze(Color.FromArgb(0x24, 0xF5, 0x9E, 0x0B));
    private static readonly Brush FailBg = Freeze(Color.FromArgb(0x24, 0xEF, 0x44, 0x44));
    private static readonly Brush OkBorder = Freeze(Color.FromArgb(0x55, 0x10, 0xB9, 0x81));
    private static readonly Brush WarnBorder = Freeze(Color.FromArgb(0x70, 0xF5, 0x9E, 0x0B));
    private static readonly Brush FailBorder = Freeze(Color.FromArgb(0x88, 0xEF, 0x44, 0x44));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public string Title { get; }
    public string Detail { get; }
    public string Recommendation { get; }
    public string FixActionId { get; }
    public bool HasFix => !string.IsNullOrEmpty(FixActionId);
    public string StatusLabel { get; }
    public Brush AccentBrush { get; }
    public Brush BadgeBg { get; }
    public Brush BorderBrush { get; }
    public string FixLabel => FixActionId switch
    {
        "flush_dns" => "DNS Tozalash",
        "renew_dhcp" => "DHCP Yangilash",
        "dns_cloudflare" => "1.1.1.1 ga o'tish",
        "dns_adguard" => "AdGuard DNS",
        "ping_boost" => "Ping Boost",
        "disable_killswitch" => "Kill Switch O'chirish",
        "enable_paranoia" => "Paranoia Yoqish",
        "reconnect_wifi" => "Wi-Fi Qayta Ulash",
        _ => "Tuzatish"
    };

    public DoctorCheckVm(FullDoctorCheck c)
    {
        Title = c.Title;
        Detail = c.Detail;
        Recommendation = c.Recommendation;
        FixActionId = c.FixActionId;
        if (c.Status == "Ok")
        {
            StatusLabel = "✓ SOG'LOM";
            AccentBrush = OkCol; BadgeBg = OkBg; BorderBrush = OkBorder;
        }
        else if (c.Status == "Warn")
        {
            StatusLabel = "⚠ DIQQAT";
            AccentBrush = WarnCol; BadgeBg = WarnBg; BorderBrush = WarnBorder;
        }
        else
        {
            StatusLabel = "✕ MUAMMO";
            AccentBrush = FailCol; BadgeBg = FailBg; BorderBrush = FailBorder;
        }
    }
}

public sealed class DnsBenchVm
{
    public string Label { get; init; } = "";
    public string LatencyText { get; init; } = "";
    public Brush LatencyBrush { get; init; } = Brushes.Gray;
}

/// <summary>Net.Doctor: to'liq 6-bosqichli tarmoq salomatligi klinikasi, 1-klik davolash va vizual traceroute.</summary>
public partial class DoctorPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly MultiPingService _multiPing = new();
    private readonly DnsLatencyTracker _dnsTracker = new();
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private FullDoctorReport? _lastReport;
    private bool _running;
    private bool _autoRan;

    public DoctorPage()
    {
        InitializeComponent();
        DoctorRing.SetState(100, "—", "DOCTOR", Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x10, 0xB9, 0x81));
        _liveTimer.Tick += async (_, _) => await TickLiveMetersAsync();

        Loaded += (_, _) =>
        {
            _liveTimer.Start();
            _ = TickLiveMetersAsync();
            if (!_autoRan)
            {
                _autoRan = true;
                _ = RunFullDoctorAsync();
            }
        };
        Unloaded += (_, _) => _liveTimer.Stop();
    }

    private async Task TickLiveMetersAsync()
    {
        try
        {
            var pTask = _multiPing.ProbeOnceAsync();
            var dTask = _dnsTracker.ProbeAsync();
            await Task.WhenAll(pTask, dTask);
            DoctorPingStrip?.SetSamples(pTask.Result);
            LiveDnsChart?.Update(dTask.Result);
        }
        catch { }
    }

    private void OnRunFullDoctorClick(object sender, RoutedEventArgs e) => _ = RunFullDoctorAsync();
    private void OnOpenBoosterClick(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Booster);

    private async Task RunFullDoctorAsync()
    {
        if (_running) return;
        _running = true;
        RunFullBtn.IsEnabled = false;
        RootTitleText.Text = Loc.T("doc_scanning");
        RootDetailText.Text = "1/7 Adapter → Router → DNS → 8x Ping → ↓/↑ Tezlik & Bufferbloat → MTU → Xavfsizlik...";
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.Value = 8;
        DoctorRing.SetState(50, "...", "SCAN", Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0xA8, 0x55, 0xF7));
        try
        {
            var snap = _app.LatestSnapshot;
            bool ks = snap?.KillSwitch ?? _app.Settings.KillSwitch;
            bool wd = snap?.WinDivertActive ?? false;
            var conns = await Task.Run(() => _app.Backend.GetConnections());
            var rep = await DiagnosticsService.RunFullDoctorAsync(ks, wd, conns, default, (pct, msg) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    ScanProgressBar.Value = pct;
                    RootDetailText.Text = msg;
                });
            });
            _lastReport = rep;
            ScanProgressBar.Visibility = Visibility.Collapsed;
            DoctorKpiStrip.Visibility = Visibility.Visible;
            DocKpiPing.Text = rep.InternetPingMs > 0 ? $"{rep.InternetPingMs} ms" : "—";
            DocKpiLoss.Text = $"{rep.InternetLossPct}%";
            DocKpiLoss.Foreground = new SolidColorBrush(rep.InternetLossPct > 0 ? Color.FromRgb(0xF4, 0x3F, 0x5E) : Color.FromRgb(0x10, 0xB9, 0x81));
            DocKpiDown.Text = rep.MeasuredDownMbps > 0 ? $"{rep.MeasuredDownMbps:0.#} Mb/s" : "—";
            DocKpiUp.Text = rep.MeasuredUpMbps > 0 ? $"{rep.MeasuredUpMbps:0.#} Mb/s" : "—";
            DocKpiBloat.Text = $"+{rep.BufferbloatDeltaMs} ms";
            DocKpiBloat.Foreground = new SolidColorBrush(rep.BufferbloatDeltaMs >= 35 ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0x10, 0xB9, 0x81));
            DocKpiMtu.Text = $"{rep.PathMtuBytes} B";

            Color c1 = rep.HealthScore >= 85 ? Color.FromRgb(0x10, 0xB9, 0x81) : rep.HealthScore >= 60 ? Color.FromRgb(0xF5, 0x9E, 0x0B) : Color.FromRgb(0xEF, 0x44, 0x44);
            Color c2 = rep.HealthScore >= 85 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0xFB, 0x92, 0x3C);
            DoctorRing.SetState(rep.HealthScore, rep.HealthScore.ToString(), $"BAHO {rep.Grade}", c1, c2);

            GradeText.Text = $"Baho: {rep.Grade} ({rep.HealthScore}/100)";
            GradeText.Foreground = new SolidColorBrush(c1);
            GradeBadge.Background = new SolidColorBrush(Color.FromArgb(0x28, c1.R, c1.G, c1.B));

            RootTitleText.Text = rep.RootCauseTitle;
            RootDetailText.Text = rep.RootCauseDetail;
            if (rep.DetectedProblems is { Count: > 0 })
            {
                ProblemsBox.Visibility = Visibility.Visible;
                ProblemsListText.Text = string.Join("\n", rep.DetectedProblems.Select(p => "• " + p));
            }
            else
            {
                ProblemsBox.Visibility = Visibility.Collapsed;
            }
            ChecksList.ItemsSource = rep.Checks.Select(c => new DoctorCheckVm(c)).ToList();

            DnsBenchList.ItemsSource = rep.DnsBenchmarks.Select(d => new DnsBenchVm
            {
                Label = $"{d.Name} ({d.Ip})",
                LatencyText = d.Ok ? $"{d.LatencyMs} ms" : "Timeout",
                LatencyBrush = new SolidColorBrush(!d.Ok ? Color.FromRgb(0xEF, 0x44, 0x44)
                    : d.LatencyMs < 35 ? Color.FromRgb(0x10, 0xB9, 0x81)
                    : d.LatencyMs < 85 ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                    : Color.FromRgb(0xEF, 0x44, 0x44))
            }).ToList();

            var gw = rep.Gateway;
            GatewayDetailText.Text = gw.Found
                ? $"Router: {gw.ModelName} ({gw.GatewayIp}) · Tashqi IP: {(string.IsNullOrEmpty(gw.ExternalIp) ? "—" : gw.ExternalIp)} · Ochiq UPnP portlar: {gw.PortMappings.Count}"
                : gw.Note;
            CopyReportBtn.IsEnabled = true;
        }
        finally
        {
            RunFullBtn.IsEnabled = true;
            _running = false;
        }
    }

    private void OnInlineFixClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string act }) _ = ExecuteFixAsync(act);
    }

    private void OnToolkitActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string act }) _ = ExecuteFixAsync(act);
    }

    private async Task ExecuteFixAsync(string actionId)
    {
        ActionFeedbackText.Visibility = Visibility.Visible;
        ActionFeedbackText.Text = "Bajarilmoqda...";

        string msg;
        switch (actionId)
        {
            case "flush_dns":
                msg = await Task.Run(DiagnosticsService.RepairNetworkQuick);
                break;
            case "renew_dhcp":
                msg = (await Task.Run(DiagnosticsService.RepairRenewDhcp)).Message;
                break;
            case "dns_cloudflare":
                msg = (await Task.Run(() => _app.Backend.ApplyDnsPreset("cloudflare"))).Message;
                break;
            case "dns_adguard":
                msg = (await Task.Run(() => _app.Backend.ApplyDnsPreset("adguard"))).Message;
                break;
            case "ping_boost":
                msg = (await Task.Run(() => PingBoosterService.ApplyBoost(true))).Message;
                break;
            case "disable_killswitch":
                _app.Settings.KillSwitch = false;
                _app.Settings.Commit();
                await Task.Run(() => _app.Backend.SetKillSwitch(false));
                msg = "✓ Kill Switch o'chirildi — internet ochildi.";
                break;
            case "enable_paranoia":
                _app.Settings.ParanoiaMode = true;
                _app.Settings.Commit();
                await Task.Run(() => _app.Backend.SetParanoiaMode(true));
                msg = "✓ Paranoia maxfiylik rejimi yoqildi.";
                break;
            case "reconnect_wifi":
                var vpn = DiagnosticsService.DetectVpnAndNetwork();
                msg = (await Task.Run(() => AutoReconnectService.TryReconnectWifi(vpn.WifiSsid))).Message;
                break;
            case "reset_winsock":
                if (MessageBox.Show("Winsock va TCP/IP stekini tiklashni tasdiqlaysizmi? (Administrator huquqi kerak)",
                    "Net.Doctor", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                { ActionFeedbackText.Text = "Bekor qilindi."; return; }
                msg = (await Task.Run(DiagnosticsService.RepairResetWinsock)).Message;
                break;
            default:
                msg = "Noma'lum amal.";
                break;
        }

        ActionFeedbackText.Text = msg;
        SoundscapeService.Play(SoundCue.Success, _app.Settings.SoundAlertsEnabled);
        await RunFullDoctorAsync();
    }

    private void OnCopyReportClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null) return;
        try
        {
            Clipboard.SetText(DiagnosticsService.BuildDoctorTextReport(_lastReport));
            ActionFeedbackText.Visibility = Visibility.Visible;
            ActionFeedbackText.Text = "✓ Net.Doctor to'liq hisoboti buferga (Clipboard) nusxalandi!";
        }
        catch { }
    }

    private void OnQuickTraceTarget(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string host })
        {
            TraceHostBox.Text = host;
            _ = RunTraceAsync();
        }
    }

    private void OnRunTraceClick(object sender, RoutedEventArgs e) => _ = RunTraceAsync();

    private async Task RunTraceAsync()
    {
        string target = (TraceHostBox.Text ?? "1.1.1.1").Trim();
        if (string.IsNullOrWhiteSpace(target)) return;
        TraceRunBtn.IsEnabled = false;
        try
        {
            var hops = await DiagnosticsService.RunTracerouteAsync(target, 16);
            DoctorTraceroute.SetHops(hops);
        }
        finally { TraceRunBtn.IsEnabled = true; }
    }
}
