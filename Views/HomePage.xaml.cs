using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public partial class HomePage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(6) };

    private DateTime? _focusEndUtc;
    private int _focusTotalSec;
    private bool _focusPriorSocial;
    private int _ticks;
    private bool _syncing;
    private NetworkHealthSnapshot? _lastHealth;
    private bool _probingHealth;

    public HomePage()
    {
        InitializeComponent();
        FocusRing.SetState(100, "25:00", "FOCUS", Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x38, 0xBD, 0xF8));

        _timer.Tick += (_, _) => TickUi();
        Loaded += (_, _) =>
        {
            ApplyGraphColors();
            TickUi();
            _ = RefreshSlowAsync();
            _timer.Start();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void ApplyGraphColors()
    {
        var (dHex, uHex) = ThemeManager.EffectiveSpeedColors(_app.Settings);
        MiniGraph.SetColors(
            ColorUtil.Parse(dHex, Color.FromRgb(0x38, 0xBD, 0xF8)),
            ColorUtil.Parse(uHex, Color.FromRgb(0xFB, 0x92, 0x3C)));
    }

    private void TickUi()
    {
        var unit = _app.Settings.SpeedUnit;
        var (dArr, uArr) = _app.History.Last(60);
        MiniGraph.Smooth = _app.Settings.SmoothGraphs;
        MiniGraph.SetSeries(dArr, uArr, 60);

        double curD = dArr.Length > 0 ? dArr[^1] : 0;
        double curU = uArr.Length > 0 ? uArr[^1] : 0;
        HomeDownText.Text = "↓ " + Format.Speed(curD, unit);
        HomeUpText.Text = "↑ " + Format.Speed(curU, unit);
        HomeTacho?.Update(curD + curU, unit, _app.Settings.LinkCapacityDownMbps);

        var snap = _app.LatestSnapshot;
        bool ksOn = snap?.KillSwitch ?? _app.Settings.KillSwitch;
        bool online = !ksOn && (_lastHealth?.IsOnline ?? (snap?.IsOnline ?? true));
        double uptime = snap?.TodayUptimePercent ?? 100;

        // Haqiqiy o'lchangan Tarmoq Salomatligi (hech qachon yolg'on 90 emas!)
        int score;
        string grade;
        string healthSub;
        if (ksOn)
        {
            score = 5; grade = "OFF";
            healthSub = "Kill Switch YOQIQ — internet to'silgan";
        }
        else if (_lastHealth != null)
        {
            score = _lastHealth.Score;
            grade = _lastHealth.Grade;
            string wifiPart = _lastHealth.WifiSignalPercent >= 0 ? $" · Wi-Fi {_lastHealth.WifiSignalPercent}%" : "";
            string tlsPart = _lastHealth.TlsConnectMs > 0 ? $" · TLS {_lastHealth.TlsConnectMs}ms" : "";
            healthSub = !_lastHealth.IsOnline
                ? "✕ Internet uzilgan (1.1.1.1 / HTTPS / DNS javob yo'q)"
                : $"Ping: {(_lastHealth.AvgPingMs > 0 ? $"{_lastHealth.AvgPingMs}ms" : "—")}{tlsPart} · Loss: {_lastHealth.PacketLossPercent}% · Jitter: {_lastHealth.JitterMs}ms · DNS: {(_lastHealth.DnsMs > 0 ? $"{_lastHealth.DnsMs}ms" : "—")}{wifiPart}";
        }
        else
        {
            score = online ? 0 : 0;
            grade = "...";
            healthSub = "Real ping va DNS tekshirilmoqda...";
        }

        Color c1 = !online || ksOn || score < 40 ? Color.FromRgb(0xF4, 0x3F, 0x5E)
                 : score >= 85 ? Color.FromRgb(0x10, 0xB9, 0x81)
                 : score >= 65 ? Color.FromRgb(0x38, 0xBD, 0xF8)
                 : Color.FromRgb(0xFB, 0xBF, 0x24);
        Color c2 = score >= 85 ? Color.FromRgb(0x38, 0xBD, 0xF8) : score >= 55 ? Color.FromRgb(0xFB, 0x92, 0x3C) : Color.FromRgb(0xE1, 0x1D, 0x48);
        HealthRing.SetState(_lastHealth == null && !ksOn ? 50 : score, _lastHealth == null && !ksOn ? "..." : score.ToString(), $"BAHO {grade}", c1, c2);
        HealthSummaryText.Text = healthSub;

        // Yuqoridagi "Bir qarashda holat" (Everyday Essentials Strip)
        QuickNetDot.Fill = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));
        QuickNetStatusText.Text = ksOn ? "Kill Switch yoqiq" : (online ? "Internet faol" : "Internet uzilgan!");
        QuickNetStatusText.Foreground = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));
        QuickNetSubText.Text = $"Bugungi barqarorlik: {uptime:0.0}%";

        double totSpeed = curD + curU;
        QuickTrafficStateText.Text = totSpeed > 1024 ? Format.Speed(totSpeed, unit) : "Trafik tinch";
        QuickTrafficSubText.Text = $"↓ {Format.Speed(curD, unit)}  ·  ↑ {Format.Speed(curU, unit)}";

        if (ksOn)
        {
            QuickQualityText.Text = "To'silgan (Kill Switch)";
            QuickQualityText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
            QuickProblemText.Text = "Internetni ochish uchun Kill Switch ni o'chiring.";
        }
        else if (_lastHealth != null)
        {
            QuickQualityText.Text = _lastHealth.IsOnline ? $"{_lastHealth.StatusLabel} ({_lastHealth.Grade})" : "Aloqa yo'q (OFF)";
            QuickQualityText.Foreground = new SolidColorBrush(c1);
            QuickProblemText.Text = _lastHealth.Problems.Count > 0 ? "⚠ " + _lastHealth.Problems[0] : "✓ Kuzatilayotgan muammo yo'q";
        }

        var topNow = _app.Hub.Rows.OrderByDescending(r => r.DownBps + r.UpBps).FirstOrDefault();
        if (topNow != null && (topNow.DownBps + topNow.UpBps) > 1024)
        {
            QuickTopAppText.Text = topNow.Display;
            QuickTopAppSubText.Text = $"{Format.Speed(topNow.DownBps + topNow.UpBps, unit)} · Bugun: {Format.Volume(topNow.TodayTotal, _app.Settings.StatsUnit)}";
        }
        else
        {
            QuickTopAppText.Text = "Faol yuklama yo'q";
            QuickTopAppSubText.Text = topNow != null ? $"Bugungi yetakchi: {topNow.Display}" : "Tarmoq tinch";
        }

        // Bugun vs Kecha + Oy oxiri prognozi
        DateTime today = DateTime.Today;
        var (td, tu) = _app.Store.Range(today, today);
        var (yd, yu) = _app.Store.Range(today.AddDays(-1), today.AddDays(-1));
        long todayTot = td + tu, yestTot = yd + yu;

        // Oddiy rejimdagi ixcham 3 kartali xulosa
        if (SimpleNetDot != null)
            SimpleNetDot.Fill = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));
        if (SimpleNetText != null)
        {
            SimpleNetText.Text = ksOn ? "To'silgan" : (online ? "Internet faol" : "Uzilgan");
            SimpleNetText.Foreground = new SolidColorBrush(online ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0xF4, 0x3F, 0x5E));
        }
        if (SimpleTodayTotalText != null)
            SimpleTodayTotalText.Text = Format.Volume(todayTot, _app.Settings.StatsUnit);
        if (SimpleTodaySplitText != null)
            SimpleTodaySplitText.Text = $"↓ {Format.Volume(td, _app.Settings.StatsUnit)}  ·  ↑ {Format.Volume(tu, _app.Settings.StatsUnit)}";
        if (SimpleTopAppText != null && SimpleTopAppSubText != null)
        {
            var lead = _app.Hub.Rows.OrderByDescending(r => r.TodayTotal).FirstOrDefault();
            if (lead != null && lead.TodayTotal > 0)
            {
                SimpleTopAppText.Text = lead.Display;
                SimpleTopAppSubText.Text = $"Bugun: {Format.Volume(lead.TodayTotal, _app.Settings.StatsUnit)}";
            }
            else
            {
                SimpleTopAppText.Text = "Tinch";
                SimpleTopAppSubText.Text = "Faol yuklama yo'q";
            }
        }
        if (yestTot > 0)
        {
            double pct = (todayTot - yestTot) * 100.0 / yestTot;
            TodayVsYestText.Text = $"{(pct >= 0 ? "+" : "")}{pct:0}% vs {Loc.T("home_yesterday")}";
        }
        else
        {
            TodayVsYestText.Text = Format.Volume(todayTot, _app.Settings.StatsUnit);
        }

        var (bf, bt) = _app.Settings.BillingPeriodRange(DateTime.Now);
        var (bd, bu) = _app.Store.Range(bf, bt);
        long monthTot = bd + bu;
        int daysElapsed = Math.Max(1, (today - bf).Days + 1);
        int totalDays = Math.Max(1, (bt - bf).Days + 1);
        long projected = (long)((double)monthTot / daysElapsed * totalDays);
        if (_app.Settings.DataPlanEnabled && _app.Settings.PlanLimitBytes > 0)
        {
            ForecastText.Text = $"{Loc.T("home_forecast")}: ~{Format.Volume(projected, StatsUnit.GB)} / {Format.Volume(_app.Settings.PlanLimitBytes, StatsUnit.GB)}";
        }
        else
        {
            ForecastText.Text = $"{Loc.T("today")}: {Format.Volume(todayTot, _app.Settings.StatsUnit)}  •  {Loc.T("home_forecast")}: ~{Format.Volume(projected, StatsUnit.GB)}";
        }

        HomeShieldVal.Text = (snap?.Shield?.BlockedToday ?? 0).ToString("N0");
        var topApps = _app.Hub.Rows.OrderByDescending(r => r.DownBps + r.UpBps).Take(4).ToList();
        HomeTopAppsText.Text = topApps.Count > 0
            ? $"{Loc.T("fly_top_apps")}: " + string.Join("  ·  ", topApps.Select(a => $"{a.Display} ({Format.Speed(a.DownBps + a.UpBps, unit)})"))
            : Loc.T("empty");

        UpdateFocusTick();
        ApplyHiddenBentoCards();

        if (++_ticks % 6 == 0) _ = RefreshSlowAsync();
    }

    private void ApplyHiddenBentoCards()
    {
        bool adv = _app.Settings.IsAdvanced;
        if (SimpleTopStrip != null) SimpleTopStrip.Visibility = adv ? Visibility.Collapsed : Visibility.Visible;
        if (TopEssentialsStrip != null) TopEssentialsStrip.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (HomeProQuickBar != null) HomeProQuickBar.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (VpnGuardCard != null) VpnGuardCard.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (VpnCol != null) VpnCol.Width = adv ? new GridLength(1.15, GridUnitType.Star) : new GridLength(0);
        if (BentoRow2 != null) BentoRow2.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (BentoRow3 != null) BentoRow3.Visibility = adv ? Visibility.Visible : Visibility.Collapsed;
        if (!adv) return;

        var hidden = (_app.Settings.HiddenHomeCards ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (TachoCard != null) TachoCard.Visibility = hidden.Contains("Tachometer") ? Visibility.Collapsed : Visibility.Visible;
        if (StreamCard != null) StreamCard.Visibility = hidden.Contains("Stream") ? Visibility.Collapsed : Visibility.Visible;
        if (InsightsCard != null) InsightsCard.Visibility = hidden.Contains("Insights") ? Visibility.Collapsed : Visibility.Visible;
    }

    // #65 Ish stoli mini-vidjetlari (Desktop Gadgets)
    private void OnOpenGadgetsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var m1 = new MenuItem { Header = "⚡ Mini Spidometr (yoqish/o'chirish)" };
        m1.Click += (_, _) => _app.ToggleDesktopGadget(DesktopGadgetKind.Speedometer);
        var m2 = new MenuItem { Header = "🛡 DNS Qalqon Hisoblagich" };
        m2.Click += (_, _) => _app.ToggleDesktopGadget(DesktopGadgetKind.ShieldCounter);
        var m3 = new MenuItem { Header = "📊 Top-3 Ilova Vidjeti" };
        m3.Click += (_, _) => _app.ToggleDesktopGadget(DesktopGadgetKind.TopApps);
        menu.Items.Add(m1); menu.Items.Add(m2); menu.Items.Add(m3);
        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }

    // #32 Moslanuvchan Bento Boshqaruv Markazi
    private void OnCustomizeBentoClick(object sender, RoutedEventArgs e)
    {
        var cur = (_app.Settings.HiddenHomeCards ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dlg = new Window
        {
            Title = "Bento tartiblash",
            Width = 310, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        var sp = new StackPanel { Margin = new Thickness(18) };
        var cbTacho = new CheckBox { Content = "Jonli Spidometr kartasi", IsChecked = !cur.Contains("Tachometer"), Margin = new Thickness(0, 0, 0, 8) };
        var cbStream = new CheckBox { Content = "Strim & Qo'ng'iroq tayyorligi", IsChecked = !cur.Contains("Stream"), Margin = new Thickness(0, 0, 0, 8) };
        var cbIns = new CheckBox { Content = "Tarmoq Maslahatchisi (Insights)", IsChecked = !cur.Contains("Insights"), Margin = new Thickness(0, 0, 0, 12) };
        var save = new Button { Content = "Saqlash", Style = (Style)FindResource("PillButton"), HorizontalAlignment = HorizontalAlignment.Right };
        save.Click += (_, _) =>
        {
            var h = new List<string>();
            if (cbTacho.IsChecked != true) h.Add("Tachometer");
            if (cbStream.IsChecked != true) h.Add("Stream");
            if (cbIns.IsChecked != true) h.Add("Insights");
            _app.Settings.HiddenHomeCards = string.Join(",", h);
            _app.Settings.Commit();
            ApplyHiddenBentoCards();
            dlg.Close();
        };
        sp.Children.Add(cbTacho); sp.Children.Add(cbStream); sp.Children.Add(cbIns); sp.Children.Add(save);
        dlg.Content = sp;
        dlg.ShowDialog();
    }

    private async Task RefreshSlowAsync()
    {
        try
        {
            var auto = await Task.Run(() => _app.Backend.GetAutopilotStatus()).ConfigureAwait(false);
            var lan = await Task.Run(() => _app.Backend.GetLanDevices()).ConfigureAwait(false);
            var anom = await Task.Run(() => _app.Backend.GetAnomalies()).ConfigureAwait(false);
            var speedTests = await Task.Run(() => new SpeedHistoryStore(NetMeterDb.Default).Recent(5)).ConfigureAwait(false);
            var idleItems = await Task.Run(() => new IdleUsageStore(NetMeterDb.Default).GetRange(DateTime.Today.AddDays(-2), DateTime.Today)).ConfigureAwait(false);

            if (!_probingHealth)
            {
                _probingHealth = true;
                try
                {
                    var snap0 = _app.LatestSnapshot;
                    bool ks0 = snap0?.KillSwitch ?? _app.Settings.KillSwitch;
                    double up0 = snap0?.TodayUptimePercent ?? 100;
                    int critAnom = anom.Count(a => a.Severity == "Critical");
                    _lastHealth = await NetworkHealthService.ProbeAsync(ks0, up0, critAnom).ConfigureAwait(false);
                }
                finally { _probingHealth = false; }
            }
            await Dispatcher.InvokeAsync(() =>
            {
                _syncing = true;
                try
                {
                    VpnKsToggle.IsChecked = auto.VpnKillSwitchEnabled;
                    bool vpnOn = auto.Vpn.IsConnected;
                    VpnDot.Fill = new SolidColorBrush(vpnOn ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x64, 0x74, 0x8B));
                    VpnStatusText.Text = vpnOn ? $"🔒 {auto.Vpn.AdapterName}" : Loc.T("home_vpn_off");
                    VpnDetailText.Text = vpnOn
                        ? $"VPN IP: {auto.Vpn.VpnIp}"
                        : (string.IsNullOrEmpty(auto.Vpn.WifiSsid) ? "Direct LAN / Ethernet" : $"Wi-Fi: {auto.Vpn.WifiSsid}");

                    HomeLanVal.Text = lan.Count > 0 ? $"{lan.Count}" : "Scan";
                    HomeWatchVal.Text = anom.Count.ToString();

                    // #14 Strim & Qo'ng'iroq tayyorligi
                    var lastT = speedTests.FirstOrDefault();
                    double dMbps = lastT?.DownMbps ?? _app.Settings.LinkCapacityDownMbps;
                    double uMbps = lastT?.UpMbps ?? _app.Settings.LinkCapacityUpMbps;
                    double ping = lastT?.PingMs ?? 25;
                    var sr = AdvancedAnalyticsService.EvaluateStreamReadiness(dMbps, uMbps, ping);
                    SetBadge(Badge4k, Badge4kText, "4K HDR", sr.Ready4kHdr);
                    SetBadge(Badge1080, Badge1080Text, "1080p60", sr.Ready1080p60);
                    SetBadge(BadgeZoom, BadgeZoomText, "Zoom HD", sr.ReadyZoomHd);
                    SetBadge(BadgeCloud, BadgeCloudText, "Cloud Gaming", sr.ReadyCloudGaming);
                    StreamSummaryText.Text = $"{sr.Summary} ({dMbps:0.#}↓ / {uMbps:0.#}↑ Mbps · {ping:0} ms)";

                    // #38 Lokal Tarmoq Maslahatchisi
                    var snap = _app.LatestSnapshot;
                    if (snap != null && InsightsPanel != null)
                    {
                        var todayApps = _app.Hub.Usage.Range(DateTime.Today, DateTime.Today).Apps;
                        var insights = AdvancedAnalyticsService.GenerateSmartInsights(snap, todayApps, idleItems, _app.Settings);
                        InsightsPanel.Children.Clear();
                        foreach (var ins in insights.Take(3))
                        {
                            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                            var btn = new Button
                            {
                                Content = ins.ActionLabel,
                                Style = (Style)FindResource("PillButton"),
                                Padding = new Thickness(8, 3, 8, 3),
                                FontSize = 10.5,
                                VerticalAlignment = VerticalAlignment.Center
                            };
                            DockPanel.SetDock(btn, Dock.Right);
                            btn.Click += (_, _) => ExecuteInsightAction(ins);
                            var txt = new TextBlock
                            {
                                Text = $"{ins.Title} — {ins.Detail}",
                                FontSize = 11,
                                TextWrapping = TextWrapping.Wrap,
                                VerticalAlignment = VerticalAlignment.Center,
                                Margin = new Thickness(0, 0, 8, 0)
                            };
                            txt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
                            row.Children.Add(btn);
                            row.Children.Add(txt);
                            InsightsPanel.Children.Add(row);
                        }
                    }
                }
                finally { _syncing = false; }
            });
        }
        catch { }
    }

    // ---- Focus / Pomodoro Detox ----

    private void StartFocus(int minutes)
    {
        _focusTotalSec = minutes * 60;
        _focusEndUtc = DateTime.UtcNow.AddMinutes(minutes);
        FocusStopBtn.Visibility = Visibility.Visible;
        _ = Task.Run(() =>
        {
            var cfg = _app.Backend.GetShieldSnapshot().Config.Clone();
            _focusPriorSocial = cfg.BlockSocial;
            cfg.Enabled = true;
            cfg.BlockSocial = true;
            _app.Backend.UpdateShieldConfig(cfg);
        });
        UpdateFocusTick();
    }

    private void StopFocus()
    {
        _focusEndUtc = null;
        FocusStopBtn.Visibility = Visibility.Collapsed;
        FocusRing.SetState(100, "25:00", "FOCUS", Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x38, 0xBD, 0xF8));
        _ = Task.Run(() =>
        {
            var cfg = _app.Backend.GetShieldSnapshot().Config.Clone();
            cfg.BlockSocial = _focusPriorSocial;
            _app.Backend.UpdateShieldConfig(cfg);
        });
    }

    private void UpdateFocusTick()
    {
        if (!_focusEndUtc.HasValue) return;
        double rem = (_focusEndUtc.Value - DateTime.UtcNow).TotalSeconds;
        if (rem <= 0)
        {
            StopFocus();
            FocusHintText.Text = "✓ " + Loc.T("home_focus_done");
            return;
        }
        var ts = TimeSpan.FromSeconds(rem);
        double pct = rem * 100.0 / Math.Max(1, _focusTotalSec);
        FocusRing.SetState(pct, $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}", "DETOX", Color.FromRgb(0xF4, 0x3F, 0x5E), Color.FromRgb(0xFB, 0x92, 0x3C));
    }

    private void OnFocus25Click(object sender, RoutedEventArgs e) => StartFocus(25);
    private void OnFocus50Click(object sender, RoutedEventArgs e) => StartFocus(50);
    private void OnFocusStopClick(object sender, RoutedEventArgs e) => StopFocus();

    // ---- Tezkor rejimlar ----

    private void OnQuickGamingClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.ActiveProfile = LimiterProfile.Gaming;
        _app.Settings.Commit();
        _ = Task.Run(() => _app.Backend.ApplyProfile(LimiterProfile.Gaming));
    }

    private void OnQuickWorkClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.ActiveProfile = LimiterProfile.Work;
        _app.Settings.Commit();
        _ = Task.Run(() => _app.Backend.ApplyProfile(LimiterProfile.Work));
    }

    private void OnQuickTerminatorClick(object sender, RoutedEventArgs e)
    {
        _ = Task.Run(() =>
        {
            var cfg = _app.Backend.GetShieldSnapshot().Config.Clone();
            cfg.ApplyLevel(ProtectionLevel.Terminator);
            _app.Backend.UpdateShieldConfig(cfg);
        });
    }

    private void OnQuickKillSwitchClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.KillSwitch = !_app.Settings.KillSwitch;
        _app.Settings.Commit();
        _ = Task.Run(() => _app.Backend.SetKillSwitch(_app.Settings.KillSwitch));
    }

    private void OnVpnKsToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool ks = VpnKsToggle.IsChecked == true;
        _ = Task.Run(() =>
        {
            var st = _app.Backend.GetAutopilotStatus();
            _app.Backend.ConfigureAutopilot(st.GamingAutopilotEnabled, st.SsidAutoProfileEnabled, ks);
        });
    }

    private async void OnDnsLeakTestClick(object sender, RoutedEventArgs e)
    {
        LeakTestBtn.IsEnabled = false;
        LeakResultText.Text = "...";
        try
        {
            string json = await _http.GetStringAsync("http://ip-api.com/json/?fields=query,country,isp");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            string ip = r.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "";
            string cc = r.TryGetProperty("country", out var c) ? c.GetString() ?? "" : "";
            string isp = r.TryGetProperty("isp", out var i) ? i.GetString() ?? "" : "";
            LeakResultText.Text = $"IP: {ip} • {cc} ({isp})";
        }
        catch { LeakResultText.Text = "Check failed (offline)"; }
        finally { LeakTestBtn.IsEnabled = true; }
    }

    private void OnGoStatsClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Stats);
    private void OnGoAppsClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Apps);
    private void OnGoShieldClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Shield);
    private void OnGoRadarClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Radar);
    private void OnGoSecurityClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Security);
    private void OnGoDoctorClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.Doctor);
    private void OnGoLiveTableClick(object sender, MouseButtonEventArgs e) => (Window.GetWindow(this) as AppWindow)?.Navigate(DashboardPage.LiveTable);

    private static void SetBadge(Border b, TextBlock t, string label, bool ok)
    {
        t.Text = (ok ? "✓ " : "✕ ") + label;
        b.Background = new SolidColorBrush(ok ? Color.FromArgb(40, 16, 185, 129) : Color.FromArgb(30, 148, 163, 184));
        t.Foreground = new SolidColorBrush(ok ? Color.FromRgb(16, 185, 129) : Color.FromRgb(148, 163, 184));
    }

    private void ExecuteInsightAction(SmartInsightItem ins)
    {
        var win = Window.GetWindow(this) as AppWindow;
        switch (ins.ActionKind)
        {
            case "Throttle1M":
                _ = Task.Run(() => _app.Backend.UpsertRule(new LimitRule { App = ins.Target, DownloadCapBps = 1024 * 1024, UploadCapBps = 1024 * 1024, Enabled = true }));
                break;
            case "OpenLimiter":
                win?.NavigateToLimiterApp(ins.Target);
                break;
            case "EnableShield":
                _ = Task.Run(() => { var cfg = _app.Backend.GetShieldSnapshot().Config.Clone(); cfg.Enabled = true; _app.Backend.UpdateShieldConfig(cfg); });
                break;
            case "EnableAntiBufferbloat":
                _app.Settings.AntiBufferbloatEnabled = true;
                _app.Settings.Commit();
                break;
            case "OpenApps":
                win?.Navigate(DashboardPage.Apps);
                break;
            default:
                win?.Navigate(DashboardPage.LiveTable);
                break;
        }
    }
}
