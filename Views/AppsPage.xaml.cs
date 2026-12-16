using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Jadval qatori: ikonka, tushunarli nom, yuklab olish/yuborish, jami va ulush.</summary>
public sealed class UsageRowVm : INotifyPropertyChanged
{
    private string _down = "", _up = "", _total = "";
    private double _share;
    private object? _icon;

    public string Key { get; }
    public string Display { get; }
    public string Sub { get; }
    public bool HasSub => Sub.Length > 0;
    public string Letter { get; }
    public string AvatarColor { get; }

    public UsageRowVm(string key, string display, string sub)
    {
        Key = key;
        Display = display;
        Sub = sub;
        Letter = display.Length > 0 ? display.Substring(0, 1).ToUpperInvariant() : "?";
        AvatarColor = AvatarPalette.ColorFor(key);
    }

    public string Down { get => _down; private set => Set(ref _down, value, nameof(Down)); }
    public string Up { get => _up; private set => Set(ref _up, value, nameof(Up)); }
    public string Total { get => _total; private set => Set(ref _total, value, nameof(Total)); }
    public double Share { get => _share; private set => Set(ref _share, value, nameof(Share)); }
    public object? Icon { get => _icon; set => Set(ref _icon, value, nameof(Icon), nameof(NoIcon), nameof(IconSize)); }
    /// <summary>Katta ikonka 28 pikselda, kichik (16-32 px) favicon asl o'lchamiga yaqin ko'rsatiladi: xiralashmaydi.</summary>
    public double IconSize => _icon is System.Windows.Media.Imaging.BitmapSource b && b.PixelWidth < 48 ? 20 : 28;
    public bool NoIcon => _icon == null;

    public void Update(string down, string up, string total, double share)
    {
        Down = down;
        Up = up;
        Total = total;
        Share = share;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, params string[] names)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        foreach (string n in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

/// <summary>Kun/hafta/oy bo'yicha qaysi ilova, sayt va platforma qancha trafik sarflagani (ikonkalar bilan).</summary>
public partial class AppsPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly ObservableCollection<UsageRowVm> _rows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string _period = "today";
    private string _view = "apps";
    private int _reloadBusy;
    private int _ticks;

    public AppsPage()
    {
        InitializeComponent();
        RowsList.ItemsSource = _rows;
        PToday.IsChecked = true;
        VApps.IsChecked = true;

        _timer.Tick += (_, _) =>
        {
            if (_app.IsRemoteBackend && (++_ticks % 2 == 1)) _ = ReloadRemoteUsageAsync();
            else Refresh();
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            if (_app.IsRemoteBackend) _ = ReloadRemoteUsageAsync();
            else Refresh();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
        };
    }

    private void OnSettingsChanged() => Refresh();

    private async Task ReloadRemoteUsageAsync()
    {
        if (Interlocked.Exchange(ref _reloadBusy, 1) != 0) return;
        try
        {
            await Task.Run(() => _app.Hub.Usage.Load()).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(Refresh);
        }
        catch { }
        finally { Volatile.Write(ref _reloadBusy, 0); }
    }

    private void OnPeriodChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string t) { _period = t; Refresh(); }
    }

    private void OnViewChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string t) { _view = t; _rows.Clear(); Refresh(); }
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    private (DateTime From, DateTime To) Range()
    {
        DateTime today = DateTime.Today;
        return _period switch
        {
            "week" => (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
            "month" => (new DateTime(today.Year, today.Month, 1), today),
            _ => (today, today)
        };
    }

    private void Refresh()
    {
        var status = _app.MonitorStatus;
        AdminBanner.Visibility = status.Active ? Visibility.Collapsed : Visibility.Visible;
        BannerText.Text = status.Elevated && status.Error != null
            ? Loc.T("monitor_error") + ": " + status.Error
            : Loc.T("admin_needed_text");

        var (from, to) = Range();
        var (apps, sites) = _app.Hub.Usage.Range(from, to);
        List<UsageItem> items = _view switch
        {
            "sites" => sites.Take(200).ToList(),
            "platforms" => AppUsageStore.GroupByPlatform(sites).Take(100).ToList(),
            _ => apps.Take(100).ToList()
        };

        long max = items.Count > 0 ? items.Max(i => i.Total) : 0;
        var unit = _app.Settings.StatsUnit;

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            string down = Format.Volume(it.Down, unit), up = Format.Volume(it.Up, unit), total = Format.Volume(it.Total, unit);
            double share = max > 0 ? (double)it.Total / max : 0;

            if (i < _rows.Count && _rows[i].Key == it.Name)
            {
                _rows[i].Update(down, up, total, share);
                continue;
            }

            var vm = CreateRow(it);
            vm.Update(down, up, total, share);
            if (i < _rows.Count) _rows[i] = vm; else _rows.Add(vm);
        }
        while (_rows.Count > items.Count) _rows.RemoveAt(_rows.Count - 1);

        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private UsageRowVm CreateRow(UsageItem it)
    {
        if (_view == "apps")
        {
            string? path = _app.Hub.Usage.GetPath(it.Name);
            string display = AppInfoCache.Instance.Display(it.Name, path);
            var vm = new UsageRowVm(it.Name, display, string.Equals(display, it.Name, StringComparison.OrdinalIgnoreCase) ? "" : it.Name);
            vm.Icon = AppInfoCache.Instance.Icon(it.Name, path);
            return vm;
        }

        // Saytlar va platformalar: ikonka saytning o'zidan (sozlamada o'chirib qo'yish mumkin)
        var site = new UsageRowVm(it.Name, it.Name, "");
        string? domain = _view == "platforms" ? PlatformCatalog.DomainOf(it.Name) : it.Name;
        site.Icon = SiteIconService.Instance.TryGet(domain);
        if (site.Icon == null && _app.Settings.LoadSiteIcons) LoadSiteIcon(site, domain);
        return site;
    }

    private async void LoadSiteIcon(UsageRowVm vm, string? domain)
    {
        try
        {
            var icon = await SiteIconService.Instance.GetAsync(domain, allowNetwork: true);
            if (icon != null) vm.Icon = icon;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
    }
}
