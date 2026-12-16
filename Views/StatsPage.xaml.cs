using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

public sealed record StatRow(string Title, string Subtitle, string Down, string Up, string Total);

public partial class StatsPage : UserControl
{
    private enum Period { Days, Weeks, Months }

    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<StatRow> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Period _period = Period.Days;
    private StatsChartMode _chartMode = StatsChartMode.Line;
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
        _chartMode = (string)((RadioButton)sender).Tag == "Bars" ? StatsChartMode.Bars : StatsChartMode.Line;
        Refresh();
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
        DateTime weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)); // dushanba
        DateTime monthStart = new(today.Year, today.Month, 1);

        var vToday = store.Range(today, today);
        var vWeek = store.Range(weekStart, today);
        var vMonth = store.Range(monthStart, today);

        SetSummary(TodayTotal, TodayDetail, TodayShareText, TodayShareBar, vToday, unit);
        SetSummary(WeekTotal, WeekDetail, WeekShareText, WeekShareBar, vWeek, unit);
        SetSummary(MonthTotal, MonthDetail, MonthShareText, MonthShareBar, vMonth, unit);

        // Konsentrik 3 halqa: Oy / Hafta / Bugun yuklab olish ulushi va davr nisbati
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

        Sync(BuildRows(store, unit, today));
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateChart(store);
    }

    // ---------- Chizig'li statistika ----------

    private List<(string Label, string Title, string Sub, UsageRow Row)> _chartRows = new();
    private int _chartSignature;
    private Period? _chartPeriod;

    /// <summary>Tanlangan davr (kun/hafta/oy) bo'yicha oxirgi nuqtalar: chapdan o'ngga eskidan yangiga.</summary>
    private void UpdateChart(UsageStore store)
    {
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

        // Qayta chizishni faqat ma'lumot, uslub, mavzu, grafik turi yoki birlik o'zgarganda (hover holati saqlansin)
        int sig = HashCode.Combine(_period, _chartMode, _app.Settings.SmoothGraphs, _app.Settings.StatsUnit,
            _app.Settings.Style, _app.Settings.Theme,
            string.Join("|", _chartRows.Select(c => c.Label + ":" + c.Row.Total)));
        if (sig == _chartSignature) return;
        _chartSignature = sig;

        var unit = _app.Settings.StatsUnit;
        Chart.Smooth = _app.Settings.SmoothGraphs;
        Chart.Mode = _chartMode;
        Chart.ValueFormatter = v => Format.Volume((long)v, unit);
        bool periodChanged = _chartPeriod != _period; // davr almashsa, oxirgi nuqta tanlanadi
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

            list.Add(new StatRow(title, subtitle,
                Format.Volume(r.Down, unit), Format.Volume(r.Up, unit), Format.Volume(r.Total, unit)));
        }
        return list;
    }

    /// <summary>Faqat o'zgargan qatorlarni almashtiradi, shunda scroll holati saqlanadi.</summary>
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
}
