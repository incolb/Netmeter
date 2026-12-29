using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed record StatRow(DateTime Start, string Title, string Subtitle, string Down, string Up, string Total);
public sealed record DayBreakdownItem(string Label, string VolText);

public partial class StatsPage : UserControl
{
    private enum Period { Days, Weeks, Months }
    private enum VisualMode { Line, Bars, Hourly, Calendar, Matrix7x24 }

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
    // #62 Ish sessiyasi trafik taymeri
    private string? _activeSessionName;
    private DateTime _activeSessionStartUtc;
    private long _activeSessionStartDown, _activeSessionStartUp;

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
            "Matrix7x24" => VisualMode.Matrix7x24,
            _ => VisualMode.Line
        };
        _chartSignature = 0;
        Refresh();
    }

    private void OnCompareToggleClick(object sender, RoutedEventArgs e)
    {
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
            // #59 Aqlli Kunlik Tarif Byudjeti + Xarajat prognozi
            var budget = ProAnalyticsExtras.ComputeDailyBudget(s, store, DateTime.Now);
            string cost = TrafficCostCalculator.FormatCost(used, s.PricePerGb, s.CurrencySymbol);
            PlanDaysText.Text = string.IsNullOrEmpty(cost) ? budget.Summary : $"{budget.Summary} · {cost}";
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
        UpdateInfoCostAndTopBreakdown(day, day, d + u);
    }

    private void UpdateInfoCostAndTopBreakdown(DateTime from, DateTime to, long totalBytes)
    {
        var unit = _app.Settings.StatsUnit;
        string cost = TrafficCostCalculator.FormatCost(totalBytes, _app.Settings.PricePerGb, _app.Settings.CurrencySymbol);
        if (InfoCostText != null)
        {
            InfoCostText.Text = string.IsNullOrEmpty(cost) ? "" : $"💰 Taxminiy xarajat: {cost}";
            InfoCostText.Visibility = string.IsNullOrEmpty(cost) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (InfoTopAppsList == null) return;

        try
        {
            var (apps, sites) = _app.Hub.Usage.Range(from.Date, to.Date);
            var list = new List<DayBreakdownItem>();
            foreach (var a in apps.Take(5))
            {
                string disp = AppInfoCache.Instance.Display(a.Name, _app.Hub.Usage.GetPath(a.Name));
                list.Add(new DayBreakdownItem($"📦 {disp}", Format.Volume(a.Total, unit)));
            }
            foreach (var s in sites.Where(x => !GeoFirewallService.IsPrivateIp(x.Name)).Take(3))
                list.Add(new DayBreakdownItem($"🌐 {s.Name}", Format.Volume(s.Total, unit)));
            if (list.Count == 0)
                list.Add(new DayBreakdownItem("Ilova ma'lumoti yo'q", "—"));
            InfoTopAppsList.ItemsSource = list;
        }
        catch { }
    }

    private void UpdateChart(UsageStore store)
    {
        bool adv = _app.Settings.IsAdvanced;
        var proV = adv ? Visibility.Visible : Visibility.Collapsed;
        if (StatsProButtons != null) StatsProButtons.Visibility = proV;
        if (ComparePanel != null) ComparePanel.Visibility = proV;
        if (ModeMatrix7x24 != null) ModeMatrix7x24.Visibility = proV;
        if (TimeTravelBar != null) TimeTravelBar.Visibility = proV;
        if (!adv && _visualMode == VisualMode.Matrix7x24) { _visualMode = VisualMode.Line; ModeLine.IsChecked = true; }

        bool isCal = _visualMode == VisualMode.Calendar;
        bool isMat = _visualMode == VisualMode.Matrix7x24;
        Chart.Visibility = (isCal || isMat) ? Visibility.Collapsed : Visibility.Visible;
        CalHeatmap.Visibility = isCal ? Visibility.Visible : Visibility.Collapsed;
        WeeklyMatrix.Visibility = isMat ? Visibility.Visible : Visibility.Collapsed;

        var unit = _app.Settings.StatsUnit;
        if (isMat)
        {
            WeeklyMatrix.SetData(store.WeeklyHourMatrix(28), unit);
            InfoTitle.Text = "7×24 Issiqlik Matritsasi";
            InfoSub.Text = "Oxirgi 28 kun · Kun × Soat";
            InfoTotal.Text = "24 soat";
            InfoDown.Text = "Sichqonchani katak ustiga olib boring";
            InfoUp.Text = "";
            return;
        }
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
            CompareToggle?.IsChecked == true,
            _app.Settings.Style, _app.Settings.Theme,
            string.Join("|", _chartRows.Select(c => c.Label + ":" + c.Row.Total)));
        if (sig == _chartSignature) return;
        _chartSignature = sig;

        Chart.Smooth = _app.Settings.SmoothGraphs;
        Chart.Mode = _visualMode == VisualMode.Bars ? StatsChartMode.Bars : StatsChartMode.Line;
        Chart.ValueFormatter = v => Format.Volume((long)v, unit);
        // #10 Taqqoslash (Compare Mode): oldingi davrni ustma-ust shaffof chizish
        if (CompareToggle?.IsChecked == true && _visualMode == VisualMode.Line)
        {
            var prev = _period switch
            {
                Period.Weeks => store.Weekly().Skip(12).Take(12).Reverse().Select(r => (double)r.Total).ToList(),
                Period.Months => store.Monthly().Skip(12).Take(12).Reverse().Select(r => (double)r.Total).ToList(),
                _ => store.Daily().Skip(14).Take(14).Reverse().Select(r => (double)r.Total).ToList()
            };
            Chart.SetCompareData(prev);
        }
        else
        {
            Chart.SetCompareData(null);
        }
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

        DateTime from = _visualMode == VisualMode.Hourly ? _selectedDay : c.Row.Start.Date;
        DateTime to = _visualMode == VisualMode.Hourly ? _selectedDay
            : _period == Period.Weeks ? from.AddDays(6)
            : _period == Period.Months ? from.AddMonths(1).AddDays(-1)
            : from;
        UpdateInfoCostAndTopBreakdown(from, to, c.Row.Total);
    }

    private void SetSummary(TextBlock total, TextBlock detail, TextBlock shareText, ProgressBar shareBar, (long Down, long Up) v, StatsUnit unit)
    {
        long sum = v.Down + v.Up;
        string cost = TrafficCostCalculator.FormatCost(sum, _app.Settings.PricePerGb, _app.Settings.CurrencySymbol);
        total.Text = Format.Volume(sum, unit);
        detail.Text = string.IsNullOrEmpty(cost)
            ? $"▼ {Format.Volume(v.Down, unit)}  ▲ {Format.Volume(v.Up, unit)}"
            : $"▼ {Format.Volume(v.Down, unit)}  ▲ {Format.Volume(v.Up, unit)}  ·  {cost}";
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

    // #13 Katta yuklamalar (50 MB+) jurnali
    private void OnShowDownloadsClick(object sender, RoutedEventArgs e)
    {
        var items = new DownloadHistoryStore(NetMeterDb.Default).GetRecent(30);
        var u = _app.Settings.StatsUnit;
        var su = _app.Settings.SpeedUnit;
        var sb = new StringBuilder();
        if (items.Count == 0)
            sb.AppendLine("Hali 50 MB+ katta yuklab olishlar qayd etilmagan. Katta fayl yuklaganingizda avtomatik shu yerda paydo bo'ladi.");
        else
            foreach (var it in items)
                sb.AppendLine($"• {it.FinishedUtc.ToLocalTime():dd.MM HH:mm}  |  {it.App} ({it.Site})  —  {Format.Volume(it.Bytes, u)}  ({it.DurationSec:0}s, o'rt. {Format.Speed(it.AvgBps, su)})");
        MessageBox.Show(sb.ToString(), "Katta yuklamalar jurnali (50 MB+)", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // #15 Qarovsiz holat auditi (Idle Drain)
    private void OnShowIdleAuditClick(object sender, RoutedEventArgs e)
    {
        var items = new IdleUsageStore(NetMeterDb.Default).GetRange(DateTime.Today.AddDays(-7), DateTime.Today);
        var u = _app.Settings.StatsUnit;
        var sb = new StringBuilder();
        sb.AppendLine("Oxirgi 7 kunda kompyuter 5+ daqiqa qarovsiz qolganda sarflangan fon trafik:\n");
        if (items.Count == 0)
            sb.AppendLine("Qarovsiz holatda ortiqcha trafik qayd etilmagan.");
        else
            foreach (var it in items.Take(15))
                sb.AppendLine($"• {it.App,-22}  Jami: {Format.Volume(it.Total, u)}  (↓ {Format.Volume(it.DownBytes, u)}  ↑ {Format.Volume(it.UpBytes, u)})");
        MessageBox.Show(sb.ToString(), "Qarovsiz holat auditi (Idle Drain)", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // #16 Oylik "NetMeter Wrapped" xulosa kartasi
    private void OnShowWrappedClick(object sender, RoutedEventArgs e)
    {
        var u = _app.Settings.StatsUnit;
        long ads = _app.LatestSnapshot?.Shield?.BlockedToday ?? 0;
        var w = AdvancedAnalyticsService.BuildMonthlyWrapped(_app.Store, _app.Hub.Usage, ads, DateTime.Now);
        var sb = new StringBuilder();
        sb.AppendLine($"✨ NETMETER WRAPPED — {w.MonthLabel}\n");
        sb.AppendLine($"Jami trafik: {Format.Volume(w.TotalBytes, u)} (↓ {Format.Volume(w.DownBytes, u)} / ↑ {Format.Volume(w.UpBytes, u)})");
        sb.AppendLine($"Eng faol kun: {w.PeakDay} ({Format.Volume(w.PeakDayBytes, u)})");
        sb.AppendLine($"Bloklangan reklamalar: {w.AdsBlocked:N0} ta (~{w.SavedMb:0.#} MB va ~{w.SavedMinutes:0.#} daq tejaldi)\n");
        sb.AppendLine("Top 3 ilovalar:");
        int rank = 1;
        foreach (var (name, bytes) in w.Top3Apps)
            sb.AppendLine($"  {rank++}. {name} — {Format.Volume(bytes, u)}");
        MessageBox.Show(sb.ToString(), "NetMeter Wrapped", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // #36 Interaktiv HTML / PDF hisobot eksporti
    private void OnExportHtmlReportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "HTML Hisobot (*.html)|*.html",
            FileName = $"NetMeter-Hisobot-{DateTime.Now:yyyyMMdd}.html"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var days = _app.Store.Daily(30);
            var apps = _app.Hub.Usage.Range(DateTime.Today.AddDays(-30), DateTime.Today).Apps;
            var snap = _app.LatestSnapshot;
            var savings = AdvancedAnalyticsService.EstimateShieldSavings(snap?.Shield?.BlockedToday ?? 0);
            var speedStore = new SpeedHistoryStore(NetMeterDb.Default);
            var tests = speedStore.Recent(30);
            var isp = AdvancedAnalyticsService.BuildIspPassport(
                _app.Settings.IspName, _app.Settings.IspPromisedDownMbps, _app.Settings.IspPromisedUpMbps,
                tests, snap?.TodayUptimePercent ?? 100, snap?.RecentOutages?.Count ?? 0);
            string html = AdvancedAnalyticsService.GenerateHtmlReport(
                DateTime.Now, days, apps, snap?.TodayUptimePercent ?? 100,
                snap?.RecentOutages ?? new(), savings, isp, _app.Settings);
            File.WriteAllText(dlg.FileName, html, new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // #61 Eng tez vaqt tavsiyasi
    private void OnBestTimeClick(object sender, RoutedEventArgs e)
    {
        var tests = new SpeedHistoryStore(NetMeterDb.Default).Recent(40);
        var adv = ProAnalyticsExtras.RecommendBestSpeedWindow(tests, _app.Store);
        MessageBox.Show($"⏰ ENG YAXSHI TEZLIK VAQTI: {adv.BestWindow}\n\n{adv.Detail}", "Best Speed Time", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // #62 Ish sessiyasi trafik taymeri (Session Traffic Tagging)
    private void OnSessionTagClick(object sender, RoutedEventArgs e)
    {
        var store = new SessionTagStore(NetMeterDb.Default);
        if (_activeSessionName == null)
        {
            string? name = PromptWindow.Ask(Window.GetWindow(this), "Ish sessiyasini boshlash", "Sessiya nomini kiriting (masalan: Revit yuklash, Zoom majlis):");
            if (string.IsNullOrWhiteSpace(name))
            {
                // Bo'sh qoldirilsa oxirgi sessiyalar tarixini ko'rsatamiz
                var hist = store.Recent(12);
                var sb = new StringBuilder("Oxirgi saqlangan sessiyalar:\n\n");
                if (hist.Count == 0) sb.AppendLine("Hali sessiya yozilmagan.");
                foreach (var h in hist)
                    sb.AppendLine($"• {h.StartedUtc.ToLocalTime():dd.MM HH:mm}  {h.Name} — {Format.Volume(h.Total, _app.Settings.StatsUnit)} ({(h.EndedUtc - h.StartedUtc).TotalMinutes:0.#} daq)");
                MessageBox.Show(sb.ToString(), "Sessiyalar tarixi", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var (td, tu) = _app.Store.Range(DateTime.Today, DateTime.Today);
            _activeSessionName = name.Trim();
            _activeSessionStartUtc = DateTime.UtcNow;
            _activeSessionStartDown = td;
            _activeSessionStartUp = tu;
            SessionTagBtn.Content = $"⏹ {_activeSessionName}";
        }
        else
        {
            var (td, tu) = _app.Store.Range(DateTime.Today, DateTime.Today);
            long dd = Math.Max(0, td - _activeSessionStartDown);
            long du = Math.Max(0, tu - _activeSessionStartUp);
            var top = _app.Hub.Rows.OrderByDescending(r => r.DownBps + r.UpBps).Take(3).Select(r => r.Display);
            store.Save(_activeSessionName, _activeSessionStartUtc, DateTime.UtcNow, dd, du, string.Join(", ", top));
            string doneMsg = $"✓ Sessiya saqlandi: {_activeSessionName}\nDavomiyligi: {(DateTime.UtcNow - _activeSessionStartUtc).TotalMinutes:0.#} daq\nTrafik: {Format.Volume(dd + du, _app.Settings.StatsUnit)} (↓ {Format.Volume(dd, _app.Settings.StatsUnit)} / ↑ {Format.Volume(du, _app.Settings.StatsUnit)})";
            _activeSessionName = null;
            SessionTagBtn.Content = "▶ Sessiya";
            MessageBox.Show(doneMsg, "Sessiya yakunlandi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
