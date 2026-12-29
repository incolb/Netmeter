using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed record StreamBarVm(string Label, double Pct, string PctText);
public sealed record IspThrottleRowVm(string Platform, string MetricLine, string StatusText, Brush AccentBrush);

/// <summary>
/// Net.Booster — Internet Kuchaytirish Markazi:
/// 1) Windows TCP/IP + NIC Maksimal Turbo (Auto-Tuning, CUBIC, RSS/RSC, NetworkThrottling=OFF, Nagle=OFF, 55k port)
/// 2) 1-Klik Fokus Liniyasi (bitta ilovaga 95% kanal — fon ilovalarini 16 KB/s ga vaqtincha cheklaydi)
/// 3) Haqiqiy 4 / 8 / 16 Parallel Oqimli Turbo Yuklab Oluvchi (Multi-Stream HTTP Range)
/// 4) Upload Anti-Bufferbloat & Session Keep-Alive barqarorlashtirgich.
/// </summary>
public partial class BoosterPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _keepAliveTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    private CancellationTokenSource? _dlCts;
    private string? _lastSavedPath;
    private readonly HashSet<string> _focusThrottledApps = new(StringComparer.OrdinalIgnoreCase);
    private string? _focusTargetApp;
    private double _focusPeakUpBps, _focusPeakDownBps;
    private int _sustainTick;
    private QuickBenchSample? _beforeSample;

    public BoosterPage()
    {
        InitializeComponent();
        TurboRing.SetState(50, "...", "TURBO", Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x10, 0xB9, 0x81));
        _uiTimer.Tick += (_, _) => TickLiveUi();
        _keepAliveTimer.Tick += async (_, _) => await SendKeepAlivePulseAsync();

        Loaded += (_, _) =>
        {
            BoosterAdminBanner.Visibility = EtwNetworkMonitor.IsElevated ? Visibility.Collapsed : Visibility.Visible;
            AntiBloatToggle.IsChecked = _app.Settings.AntiBufferbloatEnabled;
            var (dh, uh) = ThemeManager.EffectiveSpeedColors(_app.Settings);
            FocusLiveGraph.SetColors(
                ColorUtil.Parse(dh, Color.FromRgb(0x38, 0xBD, 0xF8)),
                ColorUtil.Parse(uh, Color.FromRgb(0xFB, 0x92, 0x3C)));
            RefreshFocusAppsList();
            _ = RefreshStackStatusAsync();
            TickLiveUi();
            _uiTimer.Start();
        };
        Unloaded += (_, _) => _uiTimer.Stop();
    }

    private void OnRestartAdminClick(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    private void TickLiveUi()
    {
        var (d, u) = _app.History.Last(1);
        double dn = d.Length > 0 ? d[0] : 0;
        double up = u.Length > 0 ? u[0] : 0;
        var unit = _app.Settings.SpeedUnit;
        LiveSpeedBadge.Text = $"↓ {Format.Speed(dn, unit)}   ↑ {Format.Speed(up, unit)}";

        string? watchApp = _focusTargetApp ?? (FocusAppCombo?.SelectedItem as string);
        if (!string.IsNullOrEmpty(watchApp))
        {
            var row = _app.Hub.Rows.FirstOrDefault(r => r.Name.Equals(watchApp, StringComparison.OrdinalIgnoreCase));
            double ad = row?.DownBps ?? 0, au = row?.UpBps ?? 0;
            FocusLiveGraph.Push(ad, au);
            FocusTargetLiveText.Text = $"{watchApp}: ↓ {Format.Speed(ad, unit)} · ↑ {Format.Speed(au, unit)}";

            if (_focusTargetApp != null)
            {
                if (au > _focusPeakUpBps) _focusPeakUpBps = au;
                if (ad > _focusPeakDownBps) _focusPeakDownBps = ad;

                // Uzluksiz 2-soniyalik Sustain Watchdog: yangi uyg'ongan fon ilovalarini ham darhol 12 KB/s ga jilovlaydi!
                if (++_sustainTick % 2 == 0)
                    _ = EnforceContinuousSustainTickAsync(_focusTargetApp);

                // Agar pik tezlikka nisbatan 60%+ pasaysa, sababini ochiq ko'rsatamiz
                double peak = Math.Max(_focusPeakUpBps, _focusPeakDownBps);
                double cur = Math.Max(au, ad);
                if (peak > 1_000_000 && cur > 10_000 && cur < peak * 0.35 && _sustainTick > 15)
                {
                    FocusStatusText.Text = $"🎯 SUSTAIN FAOL [{_focusTargetApp}] · Fon cheklangan: {_focusThrottledApps.Count} ta · ⚠ Pikdan ({Format.Speed(peak, unit)}) pasaydi — bu server tomonlama cheklov (masalan Telegram Free DC) yoki ISP shaping bo'lishi mumkin.";
                }
            }
        }
    }

    private async Task EnforceContinuousSustainTickAsync(string target)
    {
        var newHogs = _app.Hub.Rows
            .Where(r => !string.IsNullOrWhiteSpace(r.Name)
                     && !r.Name.Equals(target, StringComparison.OrdinalIgnoreCase)
                     && !PacketShaper.ProtectedProcesses.Contains(r.Name)
                     && (r.DownBps + r.UpBps) > 16_384
                     && !_focusThrottledApps.Contains(r.Name))
            .Select(r => r.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (newHogs.Count == 0) return;
        await Task.Run(() =>
        {
            foreach (string appName in newHogs)
            {
                _app.Backend.UpsertRule(new LimitRule { App = appName, DownloadCapBps = 12_288, UploadCapBps = 12_288, Enabled = true });
                lock (_focusThrottledApps) _focusThrottledApps.Add(appName);
            }
        });
    }

    private void RefreshFocusAppsList()
    {
        string? prev = FocusAppCombo.SelectedItem as string;
        var apps = _app.Hub.Rows
            .Where(r => !string.IsNullOrWhiteSpace(r.Name) && !PacketShaper.ProtectedProcesses.Contains(r.Name))
            .OrderByDescending(r => r.DownBps + r.UpBps)
            .ThenByDescending(r => r.TodayTotal)
            .Select(r => r.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(25)
            .ToList();
        if (apps.Count == 0) apps.AddRange(new[] { "chrome", "browser", "msedge", "Telegram", "Steam" });
        FocusAppCombo.ItemsSource = apps;
        FocusAppCombo.SelectedItem = prev != null && apps.Contains(prev) ? prev : apps.FirstOrDefault();
    }

    private async Task RefreshStackStatusAsync()
    {
        var st = await Task.Run(NetBoosterService.InspectStack);
        Color c1 = st.OptimizationScore >= 85 ? Color.FromRgb(0x10, 0xB9, 0x81) : st.OptimizationScore >= 60 ? Color.FromRgb(0x38, 0xBD, 0xF8) : Color.FromRgb(0xF5, 0x9E, 0x0B);
        TurboRing.SetState(st.OptimizationScore, st.OptimizationScore.ToString(), "TURBO", c1, Color.FromRgb(0x38, 0xBD, 0xF8));
        TurboHeadlineText.Text = st.Summary;

        StackBadgesPanel.Children.Clear();
        AddStackBadge($"TCP Auto-Tuning: {st.TcpAutoTuning}", st.TcpAutoTuning.Equals("normal", StringComparison.OrdinalIgnoreCase) || st.TcpAutoTuning.Equals("experimental", StringComparison.OrdinalIgnoreCase));
        AddStackBadge($"Congestion: {st.CongestionProvider.ToUpperInvariant()}", st.CongestionProvider.Equals("bbr2", StringComparison.OrdinalIgnoreCase) || st.CongestionProvider.Equals("cubic", StringComparison.OrdinalIgnoreCase));
        AddStackBadge($"TCP Heuristics: {(st.HeuristicsDisabled ? "O'CHIQ (Barqaror)" : "Cheklovchi")}", st.HeuristicsDisabled);
        AddStackBadge($"RSS: {(st.RssEnabled ? "ON" : "OFF")}", st.RssEnabled);
        AddStackBadge($"Win Throttle: {(st.ThrottlingDisabled ? "O'CHIQ (Tez)" : "Cheklangan")}", st.ThrottlingDisabled);
        AddStackBadge($"Nagle: {(st.NagleDisabled ? "O'CHIQ (Past ping)" : "Standart")}", st.NagleDisabled);
        AddStackBadge($"Dinamik Portlar: {st.DynamicPortCount:N0}", st.DynamicPortCount >= 40000);
        if (!string.IsNullOrEmpty(st.ActiveQosApp))
            AddStackBadge($"QoS DSCP-46: {st.ActiveQosApp}", true);
    }

    private void AddStackBadge(string label, bool good)
    {
        var col = good ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF5, 0x9E, 0x0B);
        var b = new Border
        {
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(36, col.R, col.G, col.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(95, col.R, col.G, col.B)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = (good ? "✓ " : "⚠ ") + label, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(col) }
        };
        StackBadgesPanel.Children.Add(b);
    }

    private async void OnApplyMaxTurboClick(object sender, RoutedEventArgs e)
    {
        MaxTurboBtn.IsEnabled = false;
        ShowFeedback("1/2: Oldingi bazaviy tezlik/ping o'lchanmoqda...");
        try
        {
            _beforeSample ??= await NetBoosterService.CaptureQuickBenchmarkAsync();
            ShowFeedback("2/2: Windows TCP/IP, BBRv2, NIC va dinamik portlar maksimal turbo rejimiga o'tkazilmoqda...");
            var res = await Task.Run(NetBoosterService.ApplyMaxTurbo);
            ShowFeedback(res.Message);
            await RefreshStackStatusAsync();
            if (res.Ok)
            {
                var after = await NetBoosterService.CaptureQuickBenchmarkAsync();
                var cmp = NetBoosterService.ComputeBeforeAfter(_beforeSample, after);
                BeforeAfterBanner.Visibility = Visibility.Visible;
                BeforeAfterText.Text = "📊 " + cmp.Summary;
            }
        }
        finally { MaxTurboBtn.IsEnabled = true; }
    }

    private async void OnMeasureBeforeAfterClick(object sender, RoutedEventArgs e)
    {
        CompareBeforeAfterBtn.IsEnabled = false;
        try
        {
            var cur = await NetBoosterService.CaptureQuickBenchmarkAsync();
            if (_beforeSample == null)
            {
                _beforeSample = cur;
                BeforeAfterBanner.Visibility = Visibility.Visible;
                BeforeAfterText.Text = $"📊 Bazaviy (Oldin) qayd etildi: {cur.DownMbps:0.#} Mbps · {cur.PingMs} ms. Endi 'Maksimal Turbo' yoki 'Sustain' yoqib qayta bosing!";
            }
            else
            {
                var cmp = NetBoosterService.ComputeBeforeAfter(_beforeSample, cur);
                BeforeAfterBanner.Visibility = Visibility.Visible;
                BeforeAfterText.Text = "📊 " + cmp.Summary;
                _beforeSample = cur;
            }
        }
        finally { CompareBeforeAfterBtn.IsEnabled = true; }
    }

    private async void OnRunIspThrottleClick(object sender, RoutedEventArgs e)
    {
        IspThrottleBtn.IsEnabled = false;
        IspThrottleVerdictText.Text = "⏳ Cloudflare, YouTube, Telegram va GitHub ulanishlari navbat bilan o'lchanmoqda...";
        try
        {
            var rep = await NetBoosterService.RunIspThrottlingTestAsync();
            IspThrottleVerdictText.Text = rep.Verdict;
            IspThrottleVerdictText.Foreground = new SolidColorBrush(rep.AnyThrottlingDetected
                ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                : Color.FromRgb(0x10, 0xB9, 0x81));

            var okBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            var warnBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
            IspThrottleList.ItemsSource = rep.Targets.Select(t => new IspThrottleRowVm(
                t.Platform,
                t.SpeedMbps > 0 ? $"{t.SpeedMbps:0.#} Mbps · {t.TtfbMs} ms" : (t.TtfbMs > 0 ? $"{t.TtfbMs} ms" : "Ulanmadi"),
                t.StatusText,
                t.Throttled ? warnBrush : okBrush)).ToList();
        }
        finally { IspThrottleBtn.IsEnabled = true; }
    }

    private async void OnRestoreDefaultsClick(object sender, RoutedEventArgs e)
    {
        RestoreDefaultsBtn.IsEnabled = false;
        try
        {
            var res = await Task.Run(NetBoosterService.RestoreDefaults);
            ShowFeedback(res.Message);
            await RefreshStackStatusAsync();
        }
        finally { RestoreDefaultsBtn.IsEnabled = true; }
    }

    private async void OnRefreshStackClick(object sender, RoutedEventArgs e) => await RefreshStackStatusAsync();

    private async void OnAutoFastestDnsClick(object sender, RoutedEventArgs e)
    {
        AutoFastDnsBtn.IsEnabled = false;
        ShowFeedback("Cloudflare, Google, AdGuard va Quad9 DNS serverlari sinovdan o'tkazilmoqda...");
        try
        {
            var presets = new[] { ("cloudflare", "1.1.1.1", "Cloudflare"), ("google", "8.8.8.8", "Google DNS"), ("adguard", "94.140.14.14", "AdGuard"), ("quad9", "9.9.9.9", "Quad9") };
            string bestId = "cloudflare", bestName = "Cloudflare";
            long bestMs = long.MaxValue;
            foreach (var (id, ip, name) in presets)
            {
                try
                {
                    using var p = new Ping();
                    var r = await p.SendPingAsync(ip, 1000);
                    if (r.Status == IPStatus.Success && r.RoundtripTime < bestMs)
                    {
                        bestMs = Math.Max(1, r.RoundtripTime);
                        bestId = id; bestName = name;
                    }
                }
                catch { }
            }
            var res = await Task.Run(() => _app.Backend.ApplyDnsPreset(bestId));
            ShowFeedback($"✓ Eng tez DNS tanlandi: {bestName} ({bestMs} ms) — {res.Message}");
        }
        finally { AutoFastDnsBtn.IsEnabled = true; }
    }

    // ---- 1-Klik Fokus Liniyasi (95% kanal bitta ilovaga) ----

    private async void OnStartFocusLaneClick(object sender, RoutedEventArgs e)
    {
        string? target = FocusAppCombo.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(target)) return;

        FocusStartBtn.IsEnabled = false;
        try
        {
            await ClearFocusLaneInternalAsync();
            _focusTargetApp = target;
            _focusPeakUpBps = 0;
            _focusPeakDownBps = 0;
            _sustainTick = 0;

            // 1. Tanlangan ilovadan cheklovni olib tashlaymiz + Windows QoS DSCP-46 ustuvorlik qo'yamiz
            await Task.Run(() => _app.Backend.RemoveRule(target));
            var qosRes = await Task.Run(() => NetBoosterService.ApplyAppDscpPriority(target));

            // 2. Anti-Bufferbloat ni avtomatik yoqamiz (uzoq upload da TCP ACK lar bo'g'ilmasin!)
            if (!_app.Settings.AntiBufferbloatEnabled)
            {
                _app.Settings.AntiBufferbloatEnabled = true;
                _app.Settings.Commit();
                AntiBloatToggle.IsChecked = true;
            }

            // 3. Barcha fon ilovalarini 12 KB/s ga vaqtincha tushiramiz (+ Watchdog yangi chiqqanlarini ham ushlab turadi)
            var others = _app.Hub.Rows
                .Select(r => r.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n)
                         && !n.Equals(target, StringComparison.OrdinalIgnoreCase)
                         && !PacketShaper.ProtectedProcesses.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await Task.Run(() =>
            {
                foreach (string appName in others)
                {
                    _app.Backend.UpsertRule(new LimitRule
                    {
                        App = appName,
                        DownloadCapBps = 12_288,
                        UploadCapBps = 12_288,
                        Enabled = true
                    });
                    lock (_focusThrottledApps) _focusThrottledApps.Add(appName);
                }
            });

            FocusStopBtn.Visibility = Visibility.Visible;
            FocusStatusText.Text = $"🎯 SUSTAIN FAOL [{target}] · {_focusThrottledApps.Count} ta fon ilova 12 KB/s ga jilovlandi · {qosRes.Message}";
            FocusStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            await RefreshStackStatusAsync();
            await _app.RefreshSnapshotAsync();
        }
        finally { FocusStartBtn.IsEnabled = true; }
    }

    private async void OnStopFocusLaneClick(object sender, RoutedEventArgs e)
    {
        await ClearFocusLaneInternalAsync();
        FocusStopBtn.Visibility = Visibility.Collapsed;
        FocusStatusText.Text = "Sustain to'xtatildi — barcha fon ilovalari cheklovi va QoS DSCP olib tashlandi.";
        FocusStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        await RefreshStackStatusAsync();
        await _app.RefreshSnapshotAsync();
    }

    private async Task ClearFocusLaneInternalAsync()
    {
        List<string> list;
        lock (_focusThrottledApps) { list = _focusThrottledApps.ToList(); _focusThrottledApps.Clear(); }
        _focusTargetApp = null;
        await Task.Run(() =>
        {
            NetBoosterService.ClearAppDscpPriority();
            foreach (string appName in list)
                _app.Backend.RemoveRule(appName);
        });
    }

    // ---- Upload Anti-Bufferbloat & Session Keep-Alive ----

    private void OnAntiBloatToggleClick(object sender, RoutedEventArgs e)
    {
        bool on = AntiBloatToggle.IsChecked == true;
        _app.Settings.AntiBufferbloatEnabled = on;
        _app.Settings.Commit();
        ShowFeedback(on ? "✓ Anti-Bufferbloat yoqildi — katta yuklama/upload da ping barqaror saqlanadi." : "Anti-Bufferbloat o'chirildi.");
    }

    private void OnKeepAliveToggleClick(object sender, RoutedEventArgs e)
    {
        if (KeepAliveToggle.IsChecked == true)
        {
            _keepAliveTimer.Start();
            KeepAliveStatusText.Text = "● FAOL: har 12 soniyada ulanish signali yuborilmoqda (NAT uzilishi bloklangan)";
            _ = SendKeepAlivePulseAsync();
        }
        else
        {
            _keepAliveTimer.Stop();
            KeepAliveStatusText.Text = "O'chiq — uzoq upload/yuklash sessiyalari uchun yoqing.";
        }
    }

    private async Task SendKeepAlivePulseAsync()
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync("1.1.1.1", 1000);
            if (r.Status == IPStatus.Success)
                KeepAliveStatusText.Text = $"● FAOL: aloqa barqaror ({r.RoundtripTime} ms · {DateTime.Now:HH:mm:ss})";
        }
        catch { }
    }

    // ---- Ko'p Oqimli Turbo Downloader (4 / 8 / 16 Parallel Streams) ----

    private int SelectedStreamCount => Str16.IsChecked == true ? 16 : Str4.IsChecked == true ? 4 : 8;

    private async void OnProbeUrlClick(object sender, RoutedEventArgs e)
    {
        ProbeUrlBtn.IsEnabled = false;
        TurboDlStatusText.Text = "Havola va serverning Multi-Stream qo'llab-quvvatlashi tekshirilmoqda...";
        try
        {
            var probe = await TurboDownloaderService.ProbeAsync(TurboUrlBox.Text);
            TurboDlStatusText.Text = $"{probe.Message} · Fayl: {probe.FileName}";
        }
        finally { ProbeUrlBtn.IsEnabled = true; }
    }

    private async void OnStartTurboDownloadClick(object sender, RoutedEventArgs e)
    {
        string url = (TurboUrlBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        _dlCts?.Cancel();
        _dlCts = new CancellationTokenSource();
        StartTurboDlBtn.IsEnabled = false;
        CancelTurboDlBtn.Visibility = Visibility.Visible;
        OpenSavedFileBtn.Visibility = Visibility.Collapsed;
        TurboTotalBar.Value = 0;

        try
        {
            var probe = await TurboDownloaderService.ProbeAsync(url, _dlCts.Token);
            if (!probe.Ok)
            {
                TurboDlStatusText.Text = "✕ " + probe.Message;
                return;
            }
            string dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "NetMeterTurbo");
            string dest = Path.Combine(dlDir, probe.FileName);
            int streams = SelectedStreamCount;
            TurboDlStatusText.Text = $"Boshlandi: {probe.FileName} ({streams} oqim)...";

            var finalRes = await TurboDownloaderService.DownloadAsync(url, dest, streams, prog =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    double pct = prog.TotalBytes > 0 ? Math.Clamp(prog.DownloadedBytes * 100.0 / prog.TotalBytes, 0, 100) : 0;
                    TurboTotalBar.Value = pct;
                    TurboDlStatusText.Text = prog.StatusText;
                    TurboDlSpeedText.Text = $"{Format.Speed(prog.LiveBytesPerSec, SpeedUnit.MBps)} (Pik: {Format.Speed(prog.PeakBytesPerSec, SpeedUnit.MBps)})";
                    StreamBarsList.ItemsSource = prog.StreamPercents
                        .Select((p, idx) => new StreamBarVm($"Oqim #{idx + 1}", p, $"{p:0}%"))
                        .ToList();
                });
            }, _dlCts.Token);

            if (finalRes.Completed && !string.IsNullOrEmpty(finalRes.SavedPath))
            {
                _lastSavedPath = finalRes.SavedPath;
                OpenSavedFileBtn.Visibility = Visibility.Visible;
                TurboTotalBar.Value = 100;
                SoundscapeService.Play(SoundCue.Success, _app.Settings.SoundAlertsEnabled);
            }
        }
        finally
        {
            StartTurboDlBtn.IsEnabled = true;
            CancelTurboDlBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancelTurboDownloadClick(object sender, RoutedEventArgs e) => _dlCts?.Cancel();

    private void OnOpenSavedFileClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastSavedPath)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastSavedPath}\"") { UseShellExecute = true }); }
        catch { }
    }

    private void ShowFeedback(string msg)
    {
        TurboFeedbackText.Visibility = Visibility.Visible;
        TurboFeedbackText.Text = msg;
    }
}
