using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>NetLimiter: ilovalar bo'yicha real vaqt jadvali va tanlangan ilovaga kvota / upload tezlik chegarasi.</summary>
public partial class LimiterPage : UserControl
{
    private const double MiB = 1024 * 1024, GiB = 1024 * 1024 * 1024;

    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private AppLiveRow? Selected => RowsList.SelectedItem as AppLiveRow;

    private RateUnit _downUnit = RateUnit.MBps;
    private RateUnit _upUnit = RateUnit.KBps;
    private TimerUnit _timerUnit = TimerUnit.Minutes;
    private readonly System.Collections.ObjectModel.ObservableCollection<AppLiveRow> _blocked = new();
    private bool _syncingControls;
    private bool _syncingSliders;

    public LimiterPage()
    {
        InitializeComponent();
        RowsList.ItemsSource = _app.Hub.Rows;
        PDay.IsChecked = true;
        UMb.IsChecked = true;
        TAlways.IsChecked = true;
        UpdateUnitButtons();
        BlockedList.ItemsSource = _blocked;

        // "Boshqa" taymer tanlansa, vaqt kiritish qatori ko'rinadi
        foreach (var rb in Radios(Fields).Where(r => r.GroupName == "lt"))
            rb.Checked += (_, _) => CustomTimerRow.Visibility = TCustom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        _timer.Tick += (_, _) =>
        {
            RefreshState();
            if (ModeKanbanBtn?.IsChecked == true) RebuildKanban();
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            if (AntiBufferToggle != null) AntiBufferToggle.IsChecked = _app.Settings.AntiBufferbloatEnabled;
            RefreshState();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
        };
    }

    public void SelectAppByName(string appName)
    {
        var row = _app.Hub.Rows.FirstOrDefault(r => string.Equals(r.Name, appName, StringComparison.OrdinalIgnoreCase));
        if (row != null)
        {
            RowsList.SelectedItem = row;
            RowsList.ScrollIntoView(row);
        }
    }

    private void OnSettingsChanged() => RefreshState();

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    private void OnOpenAutopilot(object sender, RoutedEventArgs e) => _app.OpenDashboard(DashboardPage.Security);

    private async void OnPriorityLaneClick(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null || sender is not FrameworkElement { Tag: string s } || !long.TryParse(s, out long bps)) return;
        _app.FocusBooster.ReleaseIfTargetModified(row.Name);
        var rule = FindRule(row.Name) ?? new LimitRule { App = row.Name };
        rule.ExePath = row.Path ?? rule.ExePath ?? "";
        rule.DownloadCapBps = bps;
        rule.UploadCapBps = bps > 0 ? Math.Max(65536, bps / 2) : 0;
        rule.Enabled = true;
        await Task.Run(() => _app.Backend.UpsertRule(rule));
        await _app.RefreshSnapshotAsync();
        OnSelectionChanged(RowsList, null!);
        Status(Loc.T("limiter_saved"));
    }

    private async void OnRowBoostClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not AppLiveRow row) return;
        if (sender is Button btn) btn.IsEnabled = false;
        try
        {
            var res = await _app.ToggleAppBoostAsync(row.Name);
            Status(res.Message);
            RefreshState();
            if (Selected != null && Selected.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))
                OnSelectionChanged(RowsList, null!);
        }
        finally
        {
            if (sender is Button btn2) btn2.IsEnabled = true;
        }
    }

    private async void OnSelectedBoostClick(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        SelectedBoostBtn.IsEnabled = false;
        try
        {
            var res = await _app.ToggleAppBoostAsync(row.Name);
            Status(res.Message);
            RefreshState();
            OnSelectionChanged(RowsList, null!);
        }
        finally
        {
            SelectedBoostBtn.IsEnabled = true;
        }
    }

    private async void OnStopBoostBannerClick(object sender, RoutedEventArgs e)
    {
        var res = await _app.StopAppBoostAsync();
        Status(res.Message);
        RefreshState();
        if (Selected != null) OnSelectionChanged(RowsList, null!);
    }

    private void ApplyExperienceMode()
    {
        bool adv = _app.Settings.IsAdvanced;
        var proVis = adv ? Visibility.Visible : Visibility.Collapsed;
        if (AskPanel != null) AskPanel.Visibility = proVis;
        if (ViewModeSeg != null) ViewModeSeg.Visibility = proVis;
        if (AppGroupsBtn != null) AppGroupsBtn.Visibility = proVis;
        if (DomainLimitBtn != null) DomainLimitBtn.Visibility = proVis;
        if (AutopilotBtn != null) AutopilotBtn.Visibility = proVis;
        if (ScheduleSection != null) ScheduleSection.Visibility = proVis;
        if (DailyQuotaSection != null) DailyQuotaSection.Visibility = proVis;
        if (PeriodQuotaSection != null) PeriodQuotaSection.Visibility = proVis;

        if (!adv && ModeKanbanBtn?.IsChecked == true)
        {
            ModeListBtn.IsChecked = true;
            RowsList.Visibility = Visibility.Visible;
            KanbanBoard.Visibility = Visibility.Collapsed;
        }
    }

    private LimitRule? FindRule(string app)
    {
        var snap = _app.LatestSnapshot;
        if (snap != null)
            return snap.Rules.FirstOrDefault(r => string.Equals(r.App, app, StringComparison.OrdinalIgnoreCase));
        return _app.Hub.Limits.Find(app);
    }

    private void RefreshState()
    {
        ApplyExperienceMode();
        var status = _app.MonitorStatus;
        AdminBanner.Visibility = status.Active ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = status.Elevated && status.Error != null
            ? Loc.T("monitor_error") + ": " + status.Error
            : Loc.T("admin_needed_text");
        EmptyText.Visibility = _app.Hub.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Eksklyuziv faol Booster banneri
        string? boostedApp = _app.FocusBooster?.ActiveApp;
        if (!string.IsNullOrEmpty(boostedApp))
        {
            int bgCount = _app.FocusBooster!.ThrottledBackgroundCount;
            BoostActiveBanner.Visibility = Visibility.Visible;
            BoostActiveBannerText.Text = $"BOOSTER FAOL: {boostedApp} — maksimal tezlik va QoS DSCP-46 ({bgCount} ta fon ilova 12 KB/s ga jilovlandi)";
        }
        else
        {
            BoostActiveBanner.Visibility = Visibility.Collapsed;
        }

        var snap = _app.LatestSnapshot;
        bool wd = snap?.WinDivertActive == true;
        EngineStatusText.Text = Loc.T(wd ? "limiter_engine_wd" : "limiter_engine_fallback");

        _syncingControls = true;
        try
        {
            var prof = snap?.ActiveProfile ?? _app.Settings.ActiveProfile;
            ProfNormal.IsChecked = prof == LimiterProfile.Normal;
            ProfGaming.IsChecked = prof == LimiterProfile.Gaming;
            ProfWork.IsChecked = prof == LimiterProfile.Work;
            ProfStrict.IsChecked = prof == LimiterProfile.Strict;
            KillSwitchToggle.IsChecked = snap?.KillSwitch ?? _app.Settings.KillSwitch;
            AskToggle.IsChecked = snap?.AskToConnect ?? _app.Settings.AskToConnect;
            if (AntiBufferToggle != null) AntiBufferToggle.IsChecked = _app.Settings.AntiBufferbloatEnabled;
        }
        finally
        {
            _syncingControls = false;
        }

        var row = Selected;
        UnblockBtn.Visibility = row is { Blocked: true } ? Visibility.Visible : Visibility.Collapsed;
        BlockBtn.Visibility = row is { Blocked: false } ? Visibility.Visible : Visibility.Collapsed;
        if (row != null)
        {
            UpdateSelectedBoostButtonVisual(row);
            var (dh, uh) = ThemeManager.EffectiveSpeedColors(_app.Settings);
            AppMiniGraph.SetColors(
                ColorUtil.Parse(dh, System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8)),
                ColorUtil.Parse(uh, System.Windows.Media.Color.FromRgb(0xFB, 0x92, 0x3C)));
            AppMiniGraph.Smooth = _app.Settings.SmoothGraphs;
            AppMiniGraph.Formatter = v => Format.Speed(v, _app.Settings.SpeedUnit);
            var (hd, hu) = row.GetHistoryArrays();
            AppMiniGraph.SetSeries(hd, hu, AppLiveRow.HistoryCapacity);
            UpdateMiniGraphOverlayPreview();
        }
        SyncBlocklist();
        SyncSchedules(snap?.Schedules);
    }

    private void UpdateSelectedBoostButtonVisual(AppLiveRow row)
    {
        if (SelectedBoostBtn == null) return;
        if (row.IsBoosted)
        {
            SelectedBoostBtn.Content = "⚡ BOOSTER FAOL — To'xtatish uchun bosing";
            SelectedBoostBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
            SelectedBoostBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6E, 0xE7, 0xB7));
            SelectedBoostBtn.Foreground = System.Windows.Media.Brushes.White;
        }
        else
        {
            SelectedBoostBtn.Content = "⚡ Booster yoqish (Maksimal tezlik va fokus)";
            SelectedBoostBtn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x22, 0x10, 0xB9, 0x81));
            SelectedBoostBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0x10, 0xB9, 0x81));
            SelectedBoostBtn.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
        }
    }

    /// <summary>Tanlangan ilova grafigidagi qizil gorizontal cheklov chizig'ini slayder/kiritilgan qiymatga mos jonli yangilaydi.</summary>
    private void UpdateMiniGraphOverlayPreview()
    {
        var row = Selected;
        if (row == null || AppMiniGraph == null) return;

        double downBps = TryNumber(DownCapBox?.Text ?? "", out double d) && d > 0 ? RateUnits.ToBytesPerSec(d, _downUnit) : 0;
        double upBps = TryNumber(UpCapBox?.Text ?? "", out double u) && u > 0 ? RateUnits.ToBytesPerSec(u, _upUnit) : 0;
        double primary = downBps > 0 ? downBps : upBps;
        double secondary = downBps > 0 && upBps > 0 ? upBps : 0;
        string tag = LimiterGraphMath.FormatCapTag(downBps, upBps);

        AppMiniGraph.SetLimiterOverlay(primary, secondary, tag, row.Blocked, row.IsBoosted);

        if (MiniGraphCapLabel != null)
        {
            if (row.Blocked)
            {
                MiniGraphCapLabel.Text = "⛔ BLOKLANGAN";
                MiniGraphCapLabel.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF4, 0x3F, 0x5E));
            }
            else if (primary > 0)
            {
                MiniGraphCapLabel.Text = $"LIMIT {tag}";
                MiniGraphCapLabel.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF4, 0x3F, 0x5E));
            }
            else if (row.IsBoosted)
            {
                MiniGraphCapLabel.Text = "⚡ BOOST MAX";
                MiniGraphCapLabel.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
            }
            else
            {
                MiniGraphCapLabel.Text = "";
            }
        }
    }

    private void SyncSchedules(List<ScheduleRule>? rules)
    {
        var list = rules ?? new List<ScheduleRule>();
        ScheduleList.ItemsSource = list;
        ScheduleEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool TryParseHm(string raw, out int h, out int m)
    {
        h = m = 0;
        var parts = (raw ?? "").Trim().Split(':');
        return parts.Length == 2
            && int.TryParse(parts[0], out h) && h >= 0 && h <= 23
            && int.TryParse(parts[1], out m) && m >= 0 && m <= 59;
    }

    private async void OnAddSchedule(object sender, RoutedEventArgs e)
    {
        if (!TryParseHm(SchedStartBox.Text, out int sh, out int sm) || !TryParseHm(SchedEndBox.Text, out int eh, out int em))
            return;

        LimiterProfile prof = LimiterProfile.Work;
        foreach (var rb in Radios(ScheduleSection))
            if (rb.GroupName == "sprof" && rb.IsChecked == true && rb.Tag is string tag && Enum.TryParse<LimiterProfile>(tag, out var parsed))
                prof = parsed;

        var rule = new ScheduleRule { StartHour = sh, StartMinute = sm, EndHour = eh, EndMinute = em, Profile = prof, Enabled = true };
        await Task.Run(() => _app.Backend.UpsertSchedule(rule));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    private async void OnDeleteSchedule(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        await Task.Run(() => _app.Backend.RemoveSchedule(id));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    // Logarifmik slayder (0 = cheklovsiz, 1..100 => 32 KB/s .. 50 MB/s)
    private static double SliderToBps(double pos)
    {
        if (pos <= 0.5) return 0;
        double minLog = Math.Log(32 * 1024.0);
        double maxLog = Math.Log(50 * 1024 * 1024.0);
        return Math.Exp(minLog + (pos / 100.0) * (maxLog - minLog));
    }

    private static double BpsToSlider(double bps)
    {
        if (bps <= 0) return 0;
        double minLog = Math.Log(32 * 1024.0);
        double maxLog = Math.Log(50 * 1024 * 1024.0);
        return Math.Clamp((Math.Log(Math.Max(32 * 1024.0, bps)) - minLog) / (maxLog - minLog) * 100.0, 1, 100);
    }

    private void OnDownSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || DownCapBox == null) return;
        double bps = SliderToBps(e.NewValue);
        if (bps <= 0) { DownCapBox.Text = ""; UpdateMiniGraphOverlayPreview(); return; }
        var (v, u) = RateUnits.Best(bps);
        _downUnit = u;
        DownCapBox.Text = v.ToString("0.#", CultureInfo.InvariantCulture);
        UpdateUnitButtons();
        UpdateMiniGraphOverlayPreview();
    }

    private void OnUpSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || UpCapBox == null) return;
        double bps = SliderToBps(e.NewValue);
        if (bps <= 0) { UpCapBox.Text = ""; UpdateMiniGraphOverlayPreview(); return; }
        var (v, u) = RateUnits.Best(bps);
        _upUnit = u;
        UpCapBox.Text = v.ToString("0.#", CultureInfo.InvariantCulture);
        UpdateUnitButtons();
        UpdateMiniGraphOverlayPreview();
    }

    private void OnCapTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingSliders) return;
        UpdateMiniGraphOverlayPreview();
    }

    private void OnDownPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw } || !double.TryParse(raw, CultureInfo.InvariantCulture, out double bps)) return;
        _syncingSliders = true;
        try
        {
            DownSlider.Value = BpsToSlider(bps);
            if (bps <= 0) { DownCapBox.Text = ""; }
            else
            {
                var (v, u) = RateUnits.Best(bps);
                _downUnit = u;
                DownCapBox.Text = v.ToString("0.##", CultureInfo.InvariantCulture);
                UpdateUnitButtons();
            }
        }
        finally { _syncingSliders = false; }
        UpdateMiniGraphOverlayPreview();
    }

    private async void OnProfileChecked(object sender, RoutedEventArgs e)
    {
        if (_syncingControls || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse<LimiterProfile>(tag, out var profile)) return;
        _app.Settings.ActiveProfile = profile;
        _app.Settings.Commit();
        await Task.Run(() => _app.Backend.ApplyProfile(profile));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    private async void OnKillSwitchClick(object sender, RoutedEventArgs e)
    {
        if (_syncingControls) return;
        bool on = KillSwitchToggle.IsChecked == true;
        _app.Settings.KillSwitch = on;
        _app.Settings.Commit();
        await Task.Run(() => _app.Backend.SetKillSwitch(on));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    private async void OnAskClick(object sender, RoutedEventArgs e)
    {
        if (_syncingControls) return;
        bool on = AskToggle.IsChecked == true;
        _app.Settings.AskToConnect = on;
        _app.Settings.Commit();
        await Task.Run(() => _app.Backend.SetAskToConnect(on));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    // ---------- Tanlash ----------

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var row = Selected;
        Fields.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        NoneText.Visibility = row == null ? Visibility.Visible : Visibility.Collapsed;
        SelectedTitle.Text = row?.Name ?? "";
        StatusText.Text = "";
        if (row == null) return;

        var rule = FindRule(row.Name);
        PDay.IsChecked = rule == null || rule.Period == LimitPeriod.Day;
        PWeek.IsChecked = rule?.Period == LimitPeriod.Week;
        PMonth.IsChecked = rule?.Period == LimitPeriod.Month;

        if (rule != null && rule.QuotaBytes > 0)
        {
            (double v, StatsUnit u) = rule.QuotaBytes >= GiB ? (rule.QuotaBytes / GiB, StatsUnit.GB)
                                    : rule.QuotaBytes >= MiB ? (rule.QuotaBytes / MiB, StatsUnit.MB)
                                    : (rule.QuotaBytes / 1024.0, StatsUnit.KB);
            QuotaBox.Text = v.ToString("0.##", CultureInfo.InvariantCulture);
            UGb.IsChecked = u == StatsUnit.GB;
            UMb.IsChecked = u == StatsUnit.MB;
            UKb.IsChecked = u == StatsUnit.KB;
        }
        else
        {
            QuotaBox.Text = "";
            UMb.IsChecked = true;
        }

        var (histD, histU) = row.GetHistoryArrays();
        AppMiniGraph.SetSeries(histD, histU, AppLiveRow.HistoryCapacity);

        _syncingSliders = true;
        try
        {
            if (rule != null && rule.DownloadCapBps > 0)
            {
                var (v, u) = RateUnits.Best(rule.DownloadCapBps);
                DownCapBox.Text = v.ToString("0.##", CultureInfo.InvariantCulture);
                _downUnit = u;
            }
            else DownCapBox.Text = "";

            if (rule != null && rule.UploadCapBps > 0)
            {
                var (v, u) = RateUnits.Best(rule.UploadCapBps);
                UpCapBox.Text = v.ToString("0.##", CultureInfo.InvariantCulture);
                _upUnit = u;
            }
            else UpCapBox.Text = "";

            DownSlider.Value = BpsToSlider(rule?.DownloadCapBps ?? 0);
            UpSlider.Value = BpsToSlider(rule?.UploadCapBps ?? 0);
        }
        finally { _syncingSliders = false; }
        UpdateUnitButtons();

        TAlways.IsChecked = true; // taymer qayta tanlanadi; mavjud qoida holati jadvalda ("⏱ ...") ko'rinadi
        RefreshState();
    }

    /// <summary>Blocklist: hozir bloklangan ilovalar (jadvaldagi qatorlar bilan bir obyektlar).</summary>
    private void SyncBlocklist()
    {
        var now = _app.Hub.Rows.Where(r => r.Blocked).ToList();
        for (int i = _blocked.Count - 1; i >= 0; i--)
            if (!now.Contains(_blocked[i])) _blocked.RemoveAt(i);
        foreach (var r in now)
            if (!_blocked.Contains(r)) _blocked.Add(r);
        BlockedEmpty.Visibility = _blocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnUnblockRow(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppLiveRow row) return;
        await Task.Run(() => _app.Backend.ManualUnblock(row.Name));
        await _app.RefreshSnapshotAsync();
        RefreshState();
    }

    /// <summary>Tanlangan ilovani qo'lda bloklash (Blocklist): u o'zi ochilmaguncha bloklangan turadi.</summary>
    private async void OnBlockApp(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        bool wd = _app.LatestSnapshot?.WinDivertActive == true;
        if (!wd && string.IsNullOrEmpty(row.Path)) { Status(Loc.T("limiter_no_path")); return; }

        _app.FocusBooster.ReleaseIfTargetModified(row.Name);
        var rule = FindRule(row.Name) ?? new LimitRule { App = row.Name };
        rule.ExePath = row.Path ?? rule.ExePath ?? "";
        rule.ManualBlock = true;
        rule.Enabled = true;

        BlockBtn.IsEnabled = false;
        try
        {
            await Task.Run(() => _app.Backend.UpsertRule(rule));
            await _app.RefreshSnapshotAsync();
            Status(Loc.T("limiter_saved"));
        }
        finally
        {
            BlockBtn.IsEnabled = true;
            RefreshState();
        }
    }

    // ---------- Amallar ----------

    private void Status(string text) => StatusText.Text = text;

    private static IEnumerable<RadioButton> Radios(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is RadioButton rb) yield return rb;
            if (child is DependencyObject d)
                foreach (var inner in Radios(d)) yield return inner;
        }
    }

    private void UpdateUnitButtons()
    {
        DownUnitBtn.Content = RateUnits.Label(_downUnit) + " ▾";
        UpUnitBtn.Content = RateUnits.Label(_upUnit) + " ▾";
        TimerUnitBtn.Content = Loc.T(_timerUnit switch { TimerUnit.Hours => "unit_h", TimerUnit.Days => "unit_d", _ => "unit_min" }) + " ▾";
    }

    private static RateUnit NextUnit(RateUnit u) => (RateUnit)(((int)u + 1) % Enum.GetValues<RateUnit>().Length);

    private void OnDownUnitClick(object sender, RoutedEventArgs e) { _downUnit = NextUnit(_downUnit); UpdateUnitButtons(); UpdateMiniGraphOverlayPreview(); }
    private void OnUpUnitClick(object sender, RoutedEventArgs e) { _upUnit = NextUnit(_upUnit); UpdateUnitButtons(); UpdateMiniGraphOverlayPreview(); }
    private void OnTimerUnitClick(object sender, RoutedEventArgs e)
    {
        _timerUnit = (TimerUnit)(((int)_timerUnit + 1) % Enum.GetValues<TimerUnit>().Length);
        UpdateUnitButtons();
    }

    private static bool TryNumber(string text, out double value)
    {
        value = 0;
        string t = text.Trim().Replace(',', '.');
        if (t.Length == 0) return true; // bo'sh = chegara yo'q
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0 && value < 1_000_000_000;
    }

    private bool TryReadInputs(out long quota, out double downBps, out double upBps, out int timerMinutes)
    {
        quota = 0;
        downBps = upBps = 0;
        timerMinutes = 0;

        if (!TryNumber(QuotaBox.Text, out double q)) return false;
        double unit = UGb.IsChecked == true ? GiB : UKb.IsChecked == true ? 1024.0 : MiB;
        quota = (long)(q * unit);

        if (!TryNumber(DownCapBox.Text, out double d) || !TryNumber(UpCapBox.Text, out double u)) return false;
        downBps = d > 0 ? RateUnits.ToBytesPerSec(d, _downUnit) : 0;
        upBps = u > 0 ? RateUnits.ToBytesPerSec(u, _upUnit) : 0;
        // Juda kichik chegara ilovani amalda ishlamaydigan qiladi: pastki chegara 8 KB/s
        if (downBps > 0 && downBps < DownloadThrottler.MinCapBps) return false;

        foreach (var rb in Radios(Fields))
        {
            if (rb.GroupName != "lt" || rb.IsChecked != true) continue;
            if ((rb.Tag as string) == "custom")
            {
                // O'zi kiritgan muddat (daqiqa / soat / kun)
                if (!TimerSpec.TryMinutes(TimerBox.Text, _timerUnit, out timerMinutes)) return false;
            }
            else if (int.TryParse(rb.Tag as string, out int m)) timerMinutes = m;
        }
        return true;
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;

        bool wd = _app.LatestSnapshot?.WinDivertActive == true;
        if (!wd && string.IsNullOrEmpty(row.Path)) { Status(Loc.T("limiter_no_path")); return; }
        if (!TryReadInputs(out long quota, out double downBps, out double upBps, out int timerMin)) { Status(Loc.T("limiter_invalid")); return; }

        if (quota == 0 && downBps == 0 && upBps == 0 && FindRule(row.Name)?.ManualBlock != true)
        {
            await RemoveAsync(row);
            return;
        }

        var period = PWeek.IsChecked == true ? LimitPeriod.Week : PMonth.IsChecked == true ? LimitPeriod.Month : LimitPeriod.Day;
        DateTime now = DateTime.Now;
        if (downBps > 0 || upBps > 0 || quota > 0)
            _app.FocusBooster.ReleaseIfTargetModified(row.Name);
        var existing = FindRule(row.Name);
        var rule = new LimitRule
        {
            App = row.Name, ExePath = row.Path ?? existing?.ExePath ?? "", Period = period, QuotaBytes = quota,
            DownloadCapBps = downBps, UploadCapBps = upBps, Enabled = true,
            ManualBlock = existing?.ManualBlock ?? false,
            ExpiresAt = timerMin > 0 ? now.AddMinutes(timerMin) : null
        };

        ApplyBtn.IsEnabled = false;
        try
        {
            await Task.Run(() => _app.Backend.UpsertRule(rule));
            await _app.RefreshSnapshotAsync();
            wd = _app.LatestSnapshot?.WinDivertActive == true;
            Status(Loc.T("limiter_saved") + (!wd && downBps > 0 ? "\n" + Loc.T("limiter_down_note") : ""));
        }
        finally
        {
            ApplyBtn.IsEnabled = true;
            RefreshState();
        }
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row != null) await RemoveAsync(row);
    }

    private async Task RemoveAsync(AppLiveRow row)
    {
        await Task.Run(() => _app.Backend.RemoveRule(row.Name));
        await _app.RefreshSnapshotAsync();
        _syncingSliders = true;
        try
        {
            QuotaBox.Text = "";
            DownCapBox.Text = "";
            UpCapBox.Text = "";
            DownSlider.Value = 0;
            UpSlider.Value = 0;
        }
        finally { _syncingSliders = false; }
        Status(Loc.T("limiter_saved"));
        RefreshState();
    }

    private async void OnUnblock(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        await Task.Run(() => _app.Backend.ManualUnblock(row.Name));
        await _app.RefreshSnapshotAsync();
        QuotaBox.Text = "";
        Status(Loc.T("limiter_saved"));
        RefreshState();
    }

    // #26 Avto-Balanser (Anti-Bufferbloat)
    private void OnAntiBufferClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.AntiBufferbloatEnabled = AntiBufferToggle.IsChecked == true;
        _app.Settings.Commit();
    }

    // #24 Kunlik GB Kvota saqlash
    private async void OnSaveDailyGbQuota(object sender, RoutedEventArgs e)
    {
        var row = Selected;
        if (row == null) return;
        if (!TryNumber(DailyGbQuotaBox.Text, out double gb) || gb < 0) { Status(Loc.T("limiter_invalid")); return; }
        if (gb <= 0)
        {
            await Task.Run(() => _app.Backend.RemoveAppQuota(row.Name));
            DailyQuotaStatusText.Text = "Kunlik GB kvota o'chirildi";
        }
        else
        {
            string act = (DailyQuotaActionBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Throttle";
            long bytes = (long)(gb * GiB);
            await Task.Run(() => _app.Backend.UpsertAppQuota(new AppQuotaRule(row.Name, bytes, act, 256 * 1024, true)));
            DailyQuotaStatusText.Text = $"Faol: {gb:0.##} GB/kun ({act})";
        }
        await _app.RefreshSnapshotAsync();
    }

    // #25 Drag-and-Drop QoS Kanban taxtasi
    private void OnLimiterViewChanged(object sender, RoutedEventArgs e)
    {
        if (KanbanBoard == null || RowsList == null) return;
        bool kanban = ModeKanbanBtn?.IsChecked == true;
        RowsList.Visibility = kanban ? Visibility.Collapsed : Visibility.Visible;
        KanbanBoard.Visibility = kanban ? Visibility.Visible : Visibility.Collapsed;
        if (kanban) RebuildKanban();
    }

    private void RebuildKanban()
    {
        if (KanbanKritik == null) return;
        KanbanKritik.Children.Clear(); KanbanYuqori.Children.Clear(); KanbanOddiy.Children.Clear();
        KanbanChek.Children.Clear(); KanbanBlok.Children.Clear();

        foreach (var row in _app.Hub.Rows.Take(35))
        {
            var r = FindRule(row.Name);
            StackPanel col = row.Blocked ? KanbanBlok
                : r is { Enabled: true, DownloadCapBps: > 0 and <= 512 * 1024 } ? KanbanChek
                : r is { Enabled: true, DownloadCapBps: > 512 * 1024 and <= 4 * 1024 * 1024 } ? KanbanOddiy
                : r is { Enabled: true, DownloadCapBps: > 4 * 1024 * 1024 } ? KanbanYuqori
                : KanbanKritik;

            var card = new Border
            {
                Margin = new Thickness(0, 0, 0, 5),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(7),
                Background = TryFindResource("Card") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent,
                BorderBrush = TryFindResource("CardBorder") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray,
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.SizeAll,
                Tag = row.Name
            };
            card.MouseMove += (s, ev) =>
            {
                if (ev.LeftButton == System.Windows.Input.MouseButtonState.Pressed && s is Border { Tag: string appName })
                    DragDrop.DoDragDrop(card, appName, DragDropEffects.Move);
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = row.Display, FontWeight = FontWeights.SemiBold, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = $"↓ {Format.Speed(row.DownBps, _app.Settings.SpeedUnit)}", FontSize = 9.5, Foreground = TryFindResource("TextSecondary") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray });
            card.Child = sp;
            col.Children.Add(card);
        }
    }

    private void OnKanbanDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.StringFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnKanbanDrop(object sender, DragEventArgs e)
    {
        if (sender is not Border { Tag: string lane } || e.Data.GetData(DataFormats.StringFormat) is not string appName) return;
        _app.FocusBooster.ReleaseIfTargetModified(appName);
        var row = _app.Hub.Rows.FirstOrDefault(x => x.Name.Equals(appName, StringComparison.OrdinalIgnoreCase));
        var rule = FindRule(appName) ?? new LimitRule { App = appName, ExePath = row?.Path ?? "" };
        rule.Enabled = true;
        switch (lane)
        {
            case "Blok": rule.ManualBlock = true; break;
            case "Cheklangan": rule.ManualBlock = false; rule.DownloadCapBps = 256 * 1024; rule.UploadCapBps = 128 * 1024; break;
            case "Oddiy": rule.ManualBlock = false; rule.DownloadCapBps = 2 * 1024 * 1024; rule.UploadCapBps = 1024 * 1024; break;
            case "Yuqori": rule.ManualBlock = false; rule.DownloadCapBps = 10 * 1024 * 1024; rule.UploadCapBps = 5 * 1024 * 1024; break;
            default: rule.ManualBlock = false; rule.DownloadCapBps = 0; rule.UploadCapBps = 0; break;
        }
        await Task.Run(() => _app.Backend.UpsertRule(rule));
        await _app.RefreshSnapshotAsync();
        RebuildKanban();
    }

    // #53 Ilovalar Guruhi (App Groups) uchun umumiy limit
    private void OnAppGroupsClick(object sender, RoutedEventArgs e)
    {
        var store = new AppGroupStore(NetMeterDb.Default);
        var dlg = new Window
        {
            Title = "Ilovalar Guruhi (Umumiy limit)",
            Width = 480, Height = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        var dp = new DockPanel { Margin = new Thickness(16) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var nameBox = new TextBox { Width = 95, Text = "Brauzerlar", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 4) };
        var appsBox = new TextBox { Width = 175, Text = "chrome,msedge,browser,firefox", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 4) };
        var capBox = new TextBox { Width = 62, Text = "5", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 4), ToolTip = "MB/s" };
        var addBtn = new Button { Content = "+ Saqlash (MB/s)", Style = (Style)FindResource("PillButton"), Padding = new Thickness(9, 4, 9, 4) };
        top.Children.Add(nameBox); top.Children.Add(appsBox); top.Children.Add(capBox); top.Children.Add(addBtn);
        DockPanel.SetDock(top, Dock.Top);

        var delBtn = new Button { Content = "Tanlangan guruhni o'chirish", Style = (Style)FindResource("DangerPillButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(delBtn, Dock.Bottom);

        var list = new ListBox { Background = System.Windows.Media.Brushes.Transparent };
        void Reload() => list.ItemsSource = store.GetAll().Select(g => $"{g.Name}  —  {Format.Speed(g.CapBps, SpeedUnit.MBps)}  [{g.AppsCsv}]").ToList();
        addBtn.Click += (_, _) =>
        {
            if (TryNumber(capBox.Text, out double mb) && mb > 0)
            {
                store.Upsert(new AppGroupRule(nameBox.Text, appsBox.Text, (long)(mb * MiB), true));
                Reload();
            }
        };
        delBtn.Click += (_, _) =>
        {
            if (list.SelectedItem is string s)
            {
                string n = s.Split("  —  ")[0];
                store.Remove(n);
                Reload();
            }
        };
        Reload();
        dp.Children.Add(top); dp.Children.Add(delBtn); dp.Children.Add(list);
        dlg.Content = dp;
        dlg.ShowDialog();
    }

    // #54 Domen / Sayt bo'yicha tezlik cheklovi
    private void OnDomainThrottleClick(object sender, RoutedEventArgs e)
    {
        var store = new DomainThrottleStore(NetMeterDb.Default);
        var dlg = new Window
        {
            Title = "Domen bo'yicha tezlik cheklovi",
            Width = 440, Height = 340, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        var dp = new DockPanel { Margin = new Thickness(16) };
        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var domBox = new TextBox { Width = 175, Text = "youtube.com", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 4) };
        var capBox = new TextBox { Width = 66, Text = "2", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 6, 4), ToolTip = "MB/s" };
        var addBtn = new Button { Content = "+ Cheklash (MB/s)", Style = (Style)FindResource("PillButton"), Padding = new Thickness(9, 4, 9, 4) };
        top.Children.Add(domBox); top.Children.Add(capBox); top.Children.Add(addBtn);
        DockPanel.SetDock(top, Dock.Top);

        var delBtn = new Button { Content = "O'chirish", Style = (Style)FindResource("DangerPillButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(delBtn, Dock.Bottom);

        var list = new ListBox { Background = System.Windows.Media.Brushes.Transparent };
        void Reload() => list.ItemsSource = store.GetAll().Select(d => $"{d.Domain}  —  {Format.Speed(d.CapBps, SpeedUnit.MBps)}").ToList();
        addBtn.Click += (_, _) =>
        {
            if (TryNumber(capBox.Text, out double mb) && mb > 0)
            {
                store.Upsert(new DomainThrottleRule(domBox.Text, (long)(mb * MiB), true));
                Reload();
            }
        };
        delBtn.Click += (_, _) =>
        {
            if (list.SelectedItem is string s) { store.Remove(s.Split("  —  ")[0]); Reload(); }
        };
        Reload();
        dp.Children.Add(top); dp.Children.Add(delBtn); dp.Children.Add(list);
        dlg.Content = dp;
        dlg.ShowDialog();
    }
}
