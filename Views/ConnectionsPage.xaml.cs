using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public sealed class ConnectionRowView
{
    public ActiveConnection Raw { get; }
    public string Protocol => Raw.Protocol;
    public string ProcessName => Raw.ProcessName;
    public int Pid => Raw.Pid;
    public string LocalEndpoint => $"{Raw.LocalAddress}:{Raw.LocalPort}";
    public string RemoteEndpoint => Raw.RemotePort > 0 ? $"{Raw.RemoteAddress}:{Raw.RemotePort}" : Raw.RemoteAddress;
    public string State => Raw.State;

    public ConnectionRowView(ActiveConnection raw) => Raw = raw;
}

public partial class ConnectionsPage : UserControl
{
    private readonly DispatcherTimer _timer;
    private List<ActiveConnection> _all = new();

    public ConnectionsPage()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => RefreshConnections();
        Loaded += (_, _) => { RefreshConnections(); _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void RefreshConnections()
    {
        var app = Application.Current as App;
        _all = app?.Backend?.GetConnections() ?? ActiveConnectionsService.GetActiveConnections();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (SearchBox == null || ConnsList == null) return;

        string q = (SearchBox.Text ?? "").Trim();
        bool tcpOnly = FilterTcp?.IsChecked == true;
        bool udpOnly = FilterUdp?.IsChecked == true;

        var filtered = _all.Where(c =>
        {
            if (tcpOnly && !c.Protocol.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) return false;
            if (udpOnly && !c.Protocol.StartsWith("UDP", StringComparison.OrdinalIgnoreCase)) return false;
            if (q.Length > 0)
            {
                bool match = c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.LocalAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.RemoteAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                          || c.LocalPort.ToString().Contains(q, StringComparison.Ordinal)
                          || c.RemotePort.ToString().Contains(q, StringComparison.Ordinal);
                if (!match) return false;
            }
            return true;
        }).Select(c => new ConnectionRowView(c)).ToList();

        ConnsList.ItemsSource = filtered;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void OnFilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();
    private void OnRefreshClick(object sender, RoutedEventArgs e) => RefreshConnections();

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"netmeter-connections-{DateTime.Now:yyyyMMdd-HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
            File.WriteAllText(dlg.FileName, ExportService.ConnectionsToCsv(_all));
    }

    private void OnCloseConnectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConnectionRowView row })
        {
            var app = Application.Current as App;
            if (app?.Backend != null) app.Backend.CloseConnection(row.Raw);
            else ActiveConnectionsService.CloseTcpConnection(row.Raw);
            RefreshConnections();
        }
    }
}
