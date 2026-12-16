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

        _timer.Tick += (_, _) => RefreshState();
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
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

    private LimitRule? FindRule(string app)
    {
        var snap = _app.LatestSnapshot;
        if (snap != null)
            return snap.Rules.FirstOrDefault(r => string.Equals(r.App, app, StringComparison.OrdinalIgnoreCase));
        return _app.Hub.Limits.Find(app);
    }

    private void RefreshState()
    {
        var status = _app.MonitorStatus;
        AdminBanner.Visibility = status.Active ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = status.Elevated && status.Error != null
            ? Loc.T("monitor_error") + ": " + status.Error
            : Loc.T("admin_needed_text");
        EmptyText.Visibility = _app.Hub.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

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
            var (dh, uh) = ThemeManager.EffectiveSpeedColors(_app.Settings);
            AppMiniGraph.SetColors(
                ColorUtil.Parse(dh, System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8)),
                ColorUtil.Parse(uh, System.Windows.Media.Color.FromRgb(0xFB, 0x92, 0x3C)));
            AppMiniGraph.Smooth = _app.Settings.SmoothGraphs;
            AppMiniGraph.Formatter = v => Format.Speed(v, _app.Settings.SpeedUnit);
            AppMiniGraph.Push(row.DownBps, row.UpBps);
        }
        SyncBlocklist();
        SyncSchedules(snap?.Schedules);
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
        if (bps <= 0) { DownCapBox.Text = ""; return; }
        var (v, u) = RateUnits.Best(bps);
        _downUnit = u;
        DownCapBox.Text = v.ToString("0.#", CultureInfo.InvariantCulture);
        UpdateUnitButtons();
    }

    private void OnUpSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || UpCapBox == null) return;
        double bps = SliderToBps(e.NewValue);
        if (bps <= 0) { UpCapBox.Text = ""; return; }
        var (v, u) = RateUnits.Best(bps);
        _upUnit = u;
        UpCapBox.Text = v.ToString("0.#", CultureInfo.InvariantCulture);
        UpdateUnitButtons();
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

        AppMiniGraph.SetSeries([], [], 40);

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

        _syncingSliders = true;
        try
        {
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

    private void OnDownUnitClick(object sender, RoutedEventArgs e) { _downUnit = NextUnit(_downUnit); UpdateUnitButtons(); }
    private void OnUpUnitClick(object sender, RoutedEventArgs e) { _upUnit = NextUnit(_upUnit); UpdateUnitButtons(); }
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
        QuotaBox.Text = "";
        DownCapBox.Text = "";
        UpCapBox.Text = "";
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
}
