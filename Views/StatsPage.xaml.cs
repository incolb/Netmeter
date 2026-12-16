using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record StatRow(DateTime Start, string Title, string Subtitle, string Down, string Up, string Total);

public partial class StatsPage : UserControl
{
    private enum Period { Days, Weeks, Months }
    private enum VisualMode { Line, Bars, Hourly, Calendar }

    private static readonly Brush OnlineBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush OfflineBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static Brush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<StatRow> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Period _period = Period.Days;
    private VisualMode _visualMode = VisualMode.Line;
    private DateTime _selectedDay = DateTime.Today;
    private bool _loading;
    private int _reloadBusy;
    private int _ticks;

    public StatsPage()
    {
        InitializeComponent();
        RowsList.ItemsSource = _rows;

        _loading = true;
        TabDays.IsChecked = true;
        ModeLine.IsChecked = true;
        _loading = false;

        Chart.ActiveChanged += OnChartActive;
        CalHeatmap.DaySelected += day =>
        {
            _selectedDay = day.Date;
            ShowDayInInfo(day.Date);
        };
        _timer.Tick += (_, _) => OnTick();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnTick()
    {
        if (_app.IsRemoteBackend && (++_ticks % 2 == 1))
            _ = ReloadRemoteStoreAsync();
        else
            Refresh();
    }

    private async Task ReloadRemoteStoreAsync()
    {
        if (Interlocked.Exchange(ref _reloadBusy, 1) != 0) return;
        try
        {
            await Task.Run(() => _app.Store.Load()).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(Refresh);
        }
        catch { }
        finally { Volatile.Write(ref _reloadBusy, 0); }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _app.Settings.Changed += Refresh;
        Loc.Instance.PropertyChanged += OnLocChanged;
        _timer.Start();
        if (_app.IsRemoteBackend) _ = ReloadRemoteStoreAsync();
        else Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        _app.Settings.Changed -= Refresh;
        Loc.Instance.PropertyChanged -= OnLocChanged;
    }

    private void OnLocChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();

    private void OnUnitChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var tag = (string)((RadioButton)sender).Tag;
        _app.Settings.StatsUnit = tag == "GB" ? StatsUnit.GB : tag == "KB" ? StatsUnit.KB : StatsUnit.MB;
        _app.Settings.Commit();
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _period = (string)((RadioButton)sender).Tag switch
        {
            "Weeks" => Period.Weeks,
            "Months" => Period.Months,
            _ => Period.Days
        };
        Refresh();
    }

    private void OnChartModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _visualMode = (string)((RadioButton)sender).Tag switch
        {
            "Bars" => VisualMode.Bars,
            "Hourly" => VisualMode.Hourly,
            "Calendar" => VisualMode.Calendar,
            _ => VisualMode.Line
        };
        _chartSignature = 0;
        Refresh();
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (_period != Period.Days) return;
        if (sender is FrameworkElement { DataContext: StatRow row })
        {
            _selectedDay = row.Start.Date;
            _loading = true;
            ModeHourly.IsChecked = true;
            _visualMode = VisualMode.Hourly;
            _loading = false;
            _chartSignature = 0;
            Refresh();
        }
    }

    private void OnEditPlanClick(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings;
        var dlg = new Window
        {
            Title = Loc.T("plan_title"),
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        dlg.SetResourceReference(FontFamilyProperty, "UiFontFamily");
        dlg.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dlg, s.Theme);

        var gbBox = new TextBox { Text = s.DataPlanEnabled ? Math.Round(s.PlanLimitBytes / (1024.0 * 1024 * 1024), 1).ToString(CultureInfo.InvariantCulture) : "0" };
        var dayBox = new TextBox { Text = s.PlanBillingDay.ToString(CultureInfo.InvariantCulture) };
        var ok = new Button { Content = Loc.T("dlg_ok"), Style = (Style)FindResource("PillButton"), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.T("dlg_cancel"), Style = (Style)FindResource("PillButton"), IsCancel = true };

        ok.Click += (_, _) =>
        {
            if (double.TryParse(gbBox.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double gb))
            {
                s.DataPlanEnabled = gb > 0;
                if (gb > 0) s.PlanLimitBytes = (long)(gb * 1024 * 1024 * 1024);
            }
            if (int.TryParse(dayBox.Text.Trim(), out int bday))
                s.PlanBillingDay = Math.Clamp(bday, 1, 28);
            s.Commit();
            dlg.DialogResult = true;
        };

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);

        var lblStyle = (Style)FindResource("Label");
        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = Loc.T("plan_limit_gb"), Style = lblStyle });
        root.Children.Add(gbBox);
        root.Children.Add(new TextBlock { Text = Loc.T("plan_bill_day"), Style = lblStyle, Margin = new Thickness(0, 12, 0, 6) });
        root.Children.Add(dayBox);
        root.Children.Add(btns);
        dlg.Content = root;
        dlg.ShowDialog();
    }

    private void Refresh()
    {
        var unit = _app.Settings.StatsUnit;
        var store = _app.Store;

        _loading = true;
        UnitKB.IsChecked = unit == StatsUnit.KB;
        UnitMB.IsChecked = unit == StatsUnit.MB;
        UnitGB.IsChecked = unit == StatsUnit.GB;
        _loading = false;

        DateTime today = DateTime.Today;
        DateTime weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        DateTime monthStart = new(today.Year, today.Month, 1);

        var vToday = store.Range(today, today);
        var vWeek = store.Range(weekStart, today);
        var vMonth = store.Range(monthStart, today);

        SetSummary(TodayTotal, TodayDetail, TodayShareText, TodayShareBar, vToday, unit);
        SetSummary(WeekTotal, WeekDetail, WeekShareText, WeekShareBar, vWeek, unit);
        SetSummary(MonthTotal, MonthDetail, MonthShareText, MonthShareBar, vMonth, unit);

        long mTot = vMonth.Down + vMonth.Up;
        long wTot = vWeek.Down + vWeek.Up;
        long tTot = vToday.Down + vToday.Up;
        double dlShare = mTot > 0 ? (double)vMonth.Down / mTot : 0;
        double weekOfMonth = mTot > 0 ? Math.Clamp((double)wTot / mTot, 0.05, 1.0) : 0;
        double todayOfWeek = wTot > 0 ? Math.Clamp((double)tTot / wTot, 0.05, 1.0) : 0;
        MixRings.SetData(
            new[]
            {
                new RadialRing("Month", dlShare),
                new RadialRing("Week", weekOfMonth),
                new RadialRing("Today", todayOfWeek)
            },
            mTot > 0 ? $"{Math.Round(dlShare * 100):0}%" : "0%",
            "▼ DL");

        RefreshPlanAndUptime(store, today);

        Sync(BuildRows(store, unit, today));
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateChart(store);
        UpdateTimeTravel();
    }

    private void RefreshPlanAndUptime(UsageStore store, DateTime today)
    {
        var s = _app.Settings;
        if (s.DataPlanEnabled && s.PlanLimitBytes > 0)
        {
            var (from, to) = s.BillingPeriodRange(today);
            var (pd, pu) = store.Range(from, today);
            long used = pd + pu;
            double ratio = Math.Clamp((double)used / s.PlanLimitBytes, 0, 1);
            PlanBar.Value = ratio;
            PlanValueText.Text = $"{Format.Volume(used, StatsUnit.GB)} / {Format.Volume(s.PlanLimitBytes, StatsUnit.GB)} ({Math.Round(ratio * 100):0}%)";
            int daysLeft = Math.Max(0, (to.Date - today).Days + 1);
            PlanDaysText.Text = string.Format(Loc.T("plan_days_left"), daysLeft);
        }
        else
        {
            PlanBar.Value = 0;
            PlanValueText.Text = Loc.T("plan_off");
            PlanDaysText.Text = "";
        }

        var snap = _app.LatestSnapshot;
        bool online = snap?.IsOnline ?? true;
        double pct = snap?.TodayUptimePercent ?? 100.0;
        var outages = snap?.RecentOutages;
        UptimeDot.Fill = online ? OnlineBrush : OfflineBrush;
        UptimeStatusText.Text = Loc.T(online ? "uptime_online" : "uptime_offline");
        UptimePctText.Text = $"{pct:0.0}%";
        if (outages != null && outages.Count > 0)
        {
            var last = outages[0];
            OutagesText.Text = string.Format(Loc.T("uptime_outages"), outages.Count) +
                               $" · {last.StartedUtc.ToLocalTime():dd.MM HH:mm} ({last.DurationSec:0}s)";
        }
        else
        {
            OutagesText.Text = Loc.T("uptime_no_outages");
        }
    }

    // ---------- Infografika (Chiziq / Ustun / 24 soat / Kalendar) ----------

    private List<(string Label, string Title, string Sub, UsageRow Row)> _chartRows = new();
    private int _chartSignature;
    private Period? _chartPeriod;

    private void ShowDayInInfo(DateTime day)
    {
        var unit = _app.Settings.StatsUnit;
        var (d, u) = _app.Store.Range(day, day);
        InfoTitle.Text = day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        InfoSub.Text = Loc.Weekday(day.DayOfWeek);
        InfoTotal.Text = Format.Volume(d + u, unit);
        InfoDown.Text = "▼ " + Format.Volume(d, unit);
        InfoUp.Text = "▲ " + Format.Volume(u, unit);
    }

    private void UpdateChart(UsageStore store)
    {
        bool isCal = _visualMode == VisualMode.Calendar;
        Chart.Visibility = isCal ? Visibility.Collapsed : Visibility.Visible;
        CalHeatmap.Visibility = isCal ? Visibility.Visible : Visibility.Collapsed;

        var unit = _app.Settings.StatsUnit;
        if (isCal)
        {
            var dailyMap = store.Daily(400).ToDictionary(r => r.Start.Date, r => r.Total);
            int calSig = HashCode.Combine(_visualMode, _selectedDay, unit, _app.Settings.Style, _app.Settings.Theme, dailyMap.Count,
                dailyMap.TryGetValue(DateTime.Today, out long tv) ? tv : 0L);
            if (calSig == _chartSignature) return;
            _chartSignature = calSig;
            CalHeatmap.SetData(dailyMap, unit, _selectedDay);
            ShowDayInInfo(_selectedDay);
            return;
        }

        if (_visualMode == VisualMode.Hourly)
        {
            var hourly = store.Hourly(_selectedDay);
            _chartRows = hourly.Select(r => (
                r.Start.ToString("HH", CultureInfo.InvariantCulture),
                $"{_selectedDay:dd.MM.yyyy} · {r.Start:HH}:00",
                string.Format(Loc.T("hourly_hint"), _selectedDay.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)),
                r)).ToList();

            int hSig = HashCode.Combine(_visualMode, _selectedDay, unit, _app.Settings.Style, _app.Settings.Theme,
                string.Join("|", _chartRows.Select(c => c.Row.Total)));
            if (hSig == _chartSignature) return;
            _chartSignature = hSig;

            Chart.Mode = StatsChartMode.Bars;
            Chart.Smooth = false;
            Chart.ValueFormatter = v => Format.Volume((long)v, unit);
            int peakIdx = 0;
            for (int i = 1; i < _chartRows.Count; i++)
                if (_chartRows[i].Row.Total > _chartRows[peakIdx].Row.Total) peakIdx = i;
            Chart.SetData(_chartRows.Select(c => new ChartPoint(c.Label, c.Row.Total)).ToList(), peakIdx);
            return;
        }

        IEnumerable<UsageRow> source = _period switch
        {
            Period.Weeks => store.Weekly().Take(12),
            Period.Months => store.Monthly().Take(12),
            _ => store.Daily().Take(14)
        };
        var rows = source.Reverse().ToList();

        _chartRows = rows.Select(r =>
        {
            string label, title, sub;
            switch (_period)
            {
                case Period.Weeks:
                    label = "W" + ISOWeek.GetWeekOfYear(r.Start).ToString(CultureInfo.InvariantCulture);
                    title = string.Format(Loc.T("week_fmt"), ISOWeek.GetWeekOfYear(r.Start));
                    sub = r.Start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " – " + r.Start.AddDays(6).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    break;
                case Period.Months:
                    label = Loc.Month(r.Start.Month).Substring(0, Math.Min(3, Loc.Month(r.Start.Month).Length));
                    title = Loc.Month(r.Start.Month);
                    sub = r.Start.Year.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    label = r.Start.ToString("dd.MM", CultureInfo.InvariantCulture);
                    title = r.Start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    sub = Loc.Weekday(r.Start.DayOfWeek);
                    break;
            }
            return (label, title, sub, r);
        }).ToList();

        int sig = HashCode.Combine(_period, _visualMode, _app.Settings.SmoothGraphs, unit,
            _app.Settings.Style, _app.Settings.Theme,
            string.Join("|", _chartRows.Select(c => c.Label + ":" + c.Row.Total)));
        if (sig == _chartSignature) return;
        _chartSignature = sig;

        Chart.Smooth = _app.Settings.SmoothGraphs;
        Chart.Mode = _visualMode == VisualMode.Bars ? StatsChartMode.Bars : StatsChartMode.Line;
        Chart.ValueFormatter = v => Format.Volume((long)v, unit);
        bool periodChanged = _chartPeriod != _period;
        _chartPeriod = _period;
        int keep = !periodChanged && Chart.SelectedIndex >= 0 && Chart.SelectedIndex < _chartRows.Count ? Chart.SelectedIndex : -1;
        Chart.SetData(_chartRows.Select(c => new ChartPoint(c.Label, c.Row.Total)).ToList(), keep >= 0 ? keep : null);
    }

    private void OnChartActive(int index)
    {
        if (index < 0 || index >= _chartRows.Count)
        {
            InfoTitle.Text = InfoSub.Text = InfoTotal.Text = InfoDown.Text = InfoUp.Text = "";
            return;
        }
        var unit = _app.Settings.StatsUnit;
        var c = _chartRows[index];
        InfoTitle.Text = c.Title;
        InfoSub.Text = c.Sub;
        InfoTotal.Text = Format.Volume(c.Row.Total, unit);
        InfoDown.Text = "▼ " + Format.Volume(c.Row.Down, unit);
        InfoUp.Text = "▲ " + Format.Volume(c.Row.Up, unit);
    }

    private static void SetSummary(TextBlock total, TextBlock detail, TextBlock shareText, ProgressBar shareBar, (long Down, long Up) v, StatsUnit unit)
    {
        long sum = v.Down + v.Up;
        total.Text = Format.Volume(sum, unit);
        detail.Text = $"▼ {Format.Volume(v.Down, unit)}  ▲ {Format.Volume(v.Up, unit)}";
        double ratio = sum > 0 ? (double)v.Down / sum : 0;
        shareBar.Value = ratio;
        shareText.Text = sum > 0 ? $"▼ {Math.Round(ratio * 100):0}%" : "—";
    }

    private List<StatRow> BuildRows(UsageStore store, StatsUnit unit, DateTime today)
    {
        IEnumerable<UsageRow> source = _period switch
        {
            Period.Weeks => store.Weekly(),
            Period.Months => store.Monthly(),
            _ => store.Daily()
        };

        var list = new List<StatRow>();
        foreach (var r in source)
        {
            string title, subtitle;
            switch (_period)
            {
                case Period.Weeks:
                    title = string.Format(Loc.T("week_fmt"), ISOWeek.GetWeekOfYear(r.Start));
                    subtitle = r.Start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) + " – " +
                               r.Start.AddDays(6).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    break;
                case Period.Months:
                    title = Loc.Month(r.Start.Month);
                    subtitle = r.Start.Year.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    title = r.Start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    subtitle = Loc.Weekday(r.Start.DayOfWeek);
                    if (r.Start.Date == today) subtitle = Loc.T("today") + " · " + subtitle;
                    break;
            }

            list.Add(new StatRow(r.Start, title, subtitle,
                Format.Volume(r.Down, unit), Format.Volume(r.Up, unit), Format.Volume(r.Total, unit)));
        }
        return list;
    }

    private void Sync(List<StatRow> src)
    {
        for (int i = 0; i < src.Count; i++)
        {
            if (i < _rows.Count)
            {
                if (!_rows[i].Equals(src[i])) _rows[i] = src[i];
            }
            else
            {
                _rows.Add(src[i]);
            }
        }
        while (_rows.Count > src.Count)
            _rows.RemoveAt(_rows.Count - 1);
    }

    private void OnTimeTravelChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateTimeTravel();

    private void UpdateTimeTravel()
    {
        if (TimeTravelSlider == null || ScrubberTimeText == null || ScrubberSpeedText == null) return;
        int idx = Math.Clamp((int)Math.Round(TimeTravelSlider.Value), 0, MinuteHistory.Capacity - 1);
        var (downArr, upArr) = _app.Minutes.Last(MinuteHistory.Capacity, DateTime.UtcNow);
        double d = idx < downArr.Length ? downArr[idx] : 0;
        double u = idx < upArr.Length ? upArr[idx] : 0;
        var dt = DateTime.Now.AddMinutes(-(MinuteHistory.Capacity - 1 - idx));
        ScrubberTimeText.Text = dt.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
        ScrubberSpeedText.Text = $"↓ {Format.Speed(d, _app.Settings.SpeedUnit)}  ·  ↑ {Format.Speed(u, _app.Settings.SpeedUnit)}";
    }
}
