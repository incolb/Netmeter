using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class ConnectionRowView : System.ComponentModel.INotifyPropertyChanged
{
    private static readonly Brush EstablishedBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
    private static readonly Brush WaitingBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly Brush ClosingBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly Brush NeutralBrush = Freeze(Color.FromRgb(0x94, 0xA3, 0xB8));

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private ImageSource? _icon;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ActiveConnection Raw { get; }
    public string Protocol => Raw.Protocol;
    public string ProcessName => Raw.ProcessName;
    public int Pid => Raw.Pid;
    public string LocalEndpoint => $"{Raw.LocalAddress}:{Raw.LocalPort}";
    public string RemoteEndpoint => Raw.RemotePort > 0 ? $"{Raw.RemoteAddress}:{Raw.RemotePort}" : Raw.RemoteAddress;
    public string State => Raw.State;
    public bool CanClose => Raw.Protocol == "TCP" && !string.Equals(Raw.State, "LISTEN", StringComparison.OrdinalIgnoreCase);
    public string Letter => ProcessName.Length > 0 ? ProcessName[..1].ToUpperInvariant() : "?";
    public string AvatarColor => AvatarPalette.ColorFor(ProcessName);
    public bool NoIcon => _icon == null;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); PropertyChanged?.Invoke(this, new(nameof(NoIcon))); }
    }

    public Brush StateBrush => Raw.State switch
    {
        "ESTABLISHED" => EstablishedBrush,
        "SYN_SENT" or "SYN_RCVD" or "TIME_WAIT" or "CLOSE_WAIT" => WaitingBrush,
        "FIN_WAIT1" or "FIN_WAIT2" or "CLOSING" or "LAST_ACK" => ClosingBrush,
        _ => NeutralBrush
    };

    public ConnectionRowView(ActiveConnection raw)
    {
        Raw = raw;
        var ic = AppInfoCache.Instance.Icon(raw.ProcessName, null);
        if (ic != null) _icon = ic;
        else
        {
            string? dom = IconRules.ResolveDomainForEntity(raw.ProcessName);
            _icon = SiteIconService.Instance.TryGet(dom);
            if (_icon == null && !string.IsNullOrEmpty(dom))
            {
                _ = Task.Run(async () =>
                {
                    var fetched = await SiteIconService.Instance.GetAsync(dom, allowNetwork: true).ConfigureAwait(false);
                    if (fetched != null) Application.Current?.Dispatcher.BeginInvoke(() => Icon = fetched);
                });
            }
        }
    }
}

public partial class ConnectionsPage : UserControl
{
    private readonly DispatcherTimer _timer;
    private readonly ObservableCollection<ConnectionRowView> _rows = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private List<ActiveConnection> _all = new();
    private int _refreshBusy;
    private string _sortBy = "State";
    private bool _sortAsc = true;

    public ConnectionsPage()
    {
        InitializeComponent();
        ConnsList.ItemsSource = _rows;
        FlowCanvas.NodeClicked += name =>
        {
            SearchBox.Text = name;
            ViewTable.IsChecked = true;
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => _ = RefreshConnectionsAsync();
        Loaded += (_, _) => { _ = RefreshConnectionsAsync(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private async Task RefreshConnectionsAsync()
    {
        if (Interlocked.Exchange(ref _refreshBusy, 1) != 0) return;
        try
        {
            var app = Application.Current as App;
            var fetched = await Task.Run(() =>
                app?.Backend?.GetConnections() ?? ActiveConnectionsService.GetActiveConnections()).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                _all = fetched;
                ApplyFilter();
            });
        }
        catch { }
        finally
        {
            Volatile.Write(ref _refreshBusy, 0);
        }
    }

    private static int StatePriority(string state) => state switch
    {
        "ESTABLISHED" => 0,
        "SYN_SENT" or "SYN_RCVD" => 1,
        "CLOSE_WAIT" or "FIN_WAIT1" or "FIN_WAIT2" or "TIME_WAIT" => 2,
        "LISTEN" => 3,
        _ => 4
    };

    private void ApplyFilter()
    {
        if (SearchBox == null || ConnsList == null) return;

        string q = (SearchBox.Text ?? "").Trim();
        if (SearchPlaceholder != null)
            SearchPlaceholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool tcpOnly = FilterTcp?.IsChecked == true;
        bool udpOnly = FilterUdp?.IsChecked == true;

        IEnumerable<ActiveConnection> query = _all.Where(c =>
        {
            if (tcpOnly && !c.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) return false;
            if (udpOnly && !c.Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase)) return false;
            if (q.Length > 0)
            {
                bool match = c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.LocalAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.RemoteAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.State.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.Pid.ToString().Contains(q, StringComparison.Ordinal)
                          || c.LocalPort.ToString().Contains(q, StringComparison.Ordinal)
                          || c.RemotePort.ToString().Contains(q, StringComparison.Ordinal);
                if (!match) return false;
            }
            return true;
        });

        query = (_sortBy, _sortAsc) switch
        {
            ("Proto", true) => query.OrderBy(c => c.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase),
            ("Proto", false) => query.OrderByDescending(c => c.Protocol, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase),
            ("App", true) => query.OrderBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.LocalPort),
            ("App", false) => query.OrderByDescending(c => c.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.LocalPort),
            ("Pid", true) => query.OrderBy(c => c.Pid).ThenBy(c => c.LocalPort),
            ("Pid", false) => query.OrderByDescending(c => c.Pid).ThenBy(c => c.LocalPort),
            ("Local", true) => query.OrderBy(c => c.LocalAddress, StringComparer.Ordinal).ThenBy(c => c.LocalPort),
            ("Local", false) => query.OrderByDescending(c => c.LocalAddress, StringComparer.Ordinal).ThenByDescending(c => c.LocalPort),
            ("Remote", true) => query.OrderBy(c => c.RemoteAddress, StringComparer.Ordinal).ThenBy(c => c.RemotePort),
            ("Remote", false) => query.OrderByDescending(c => c.RemoteAddress, StringComparer.Ordinal).ThenByDescending(c => c.RemotePort),
            ("State", false) => query.OrderByDescending(c => StatePriority(c.State)).ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(c => StatePriority(c.State)).ThenBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.LocalPort)
        };

        var filtered = query.Select(c => new ConnectionRowView(c)).ToList();

        // Scroll pozitsiyasini saqlagan holda faqat farq qilgan elementlarni yangilaymiz
        for (int i = 0; i < filtered.Count; i++)
        {
            if (i < _rows.Count)
            {
                if (!Equals(_rows[i].Raw, filtered[i].Raw))
                    _rows[i] = filtered[i];
            }
            else
            {
                _rows.Add(filtered[i]);
            }
        }
        while (_rows.Count > filtered.Count)
            _rows.RemoveAt(_rows.Count - 1);

        if (CountText != null) CountText.Text = filtered.Count.ToString();
        bool flowMode = ViewFlow?.IsChecked == true;
        if (FlowCanvas != null)
        {
            FlowCanvas.Visibility = flowMode ? Visibility.Visible : Visibility.Collapsed;
            if (flowMode) FlowCanvas.UpdateConnections(filtered.Select(r => r.Raw).ToList());
        }
        if (ConnsList != null) ConnsList.Visibility = flowMode ? Visibility.Collapsed : Visibility.Visible;
        if (EmptyText != null) EmptyText.Visibility = (!flowMode && filtered.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnViewModeChanged(object sender, RoutedEventArgs e) => ApplyFilter();

    private void OnColumnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string col } || col == "Action") return;
        if (_sortBy == col) _sortAsc = !_sortAsc;
        else { _sortBy = col; _sortAsc = true; }
        ApplyFilter();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void OnFilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshConnectionsAsync();

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"netmeter-connections-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, ExportService.ConnectionsToCsv(_all));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnCloseConnectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ConnectionRowView row } btn) return;
        btn.IsEnabled = false;
        try
        {
            var app = Application.Current as App;
            await Task.Run(() =>
            {
                if (app?.Backend != null) app.Backend.CloseConnection(row.Raw);
                else ActiveConnectionsService.CloseTcpConnection(row.Raw);
            });
            await RefreshConnectionsAsync();
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private void OnOpenLimiterClick(object sender, RoutedEventArgs e)
    {
        if (ConnsList.SelectedItem is not ConnectionRowView row) return;
        if (Window.GetWindow(this) is AppWindow win)
            win.NavigateToLimiterApp(row.ProcessName);
    }

    private async void OnBlockAppClick(object sender, RoutedEventArgs e)
    {
        if (ConnsList.SelectedItem is not ConnectionRowView row) return;
        var app = Application.Current as App;
        if (app == null) return;
        string? path = app.Hub.Usage.GetPath(row.ProcessName);
        await Task.Run(() => app.Backend.UpsertRule(new LimitRule
        {
            App = row.ProcessName,
            ExePath = path ?? "",
            ManualBlock = true,
            Enabled = true
        }));
        await app.RefreshSnapshotAsync();
        GeoBannerText.Text = $"{row.ProcessName} — {Loc.T("limiter_blocked")}";
        GeoBanner.Visibility = Visibility.Visible;
    }

    private async void OnLookupGeoClick(object sender, RoutedEventArgs e)
    {
        if (ConnsList.SelectedItem is not ConnectionRowView row) return;
        string ip = row.Raw.RemoteAddress;
        if (string.IsNullOrWhiteSpace(ip) || ip == "*" || NetInfo.IsLanOrLoopback(ip))
        {
            GeoBannerText.Text = $"{row.ProcessName} ({ip}) — {Loc.T("conn_geoip_lan")}";
            GeoBanner.Visibility = Visibility.Visible;
            return;
        }

        GeoBannerText.Text = $"{ip} — {Loc.T("ip_loading")}";
        GeoBanner.Visibility = Visibility.Visible;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var info = await NetInfo.LookupAsync(_http, ip, cts.Token);
        if (info == null)
        {
            GeoBannerText.Text = $"{ip} — {Loc.T("ip_unknown")}";
            return;
        }
        string place = string.Join(", ", new[] { info.City, info.Country, info.Isp }.Where(s => !string.IsNullOrWhiteSpace(s)));
        GeoBannerText.Text = $"{row.ProcessName} → {ip}  ·  {place}";
    }

    private void OnCloseGeoBanner(object sender, RoutedEventArgs e) => GeoBanner.Visibility = Visibility.Collapsed;
}
