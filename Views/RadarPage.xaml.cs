using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

public partial class RadarPage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private List<LanDeviceInfo> _allDevices = new();
    private LanDeviceInfo? _selected;
    private WebHubStatus? _webStatus;
    private bool _syncing;

    public RadarPage()
    {
        InitializeComponent();
        LanMap.DeviceSelected += SelectDevice;
        DeviceLabelBox.TextChanged += (_, _) =>
            DeviceLabelPh.Visibility = string.IsNullOrEmpty(DeviceLabelBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        Loaded += (_, _) =>
        {
            _ = LoadInitialAsync();
        };
    }

    private async Task LoadInitialAsync()
    {
        var devs = await Task.Run(() => _app.Backend.GetLanDevices());
        if (devs.Count == 0) devs = await Task.Run(() => _app.Backend.ScanLanDevices());
        ApplyDevices(devs);
        if (FleetPeersBox != null) FleetPeersBox.Text = _app.Settings.LanFleetPeers;
        await RefreshWebHubAsync();
        _ = LoadRouterInfoAsync();
    }

    // #29 Router / Modem UPnP Gateway
    private async Task LoadRouterInfoAsync()
    {
        try
        {
            var gw = await GatewayInfoService.QueryAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                string upText = gw.UptimeSeconds > 0 ? TimeSpan.FromSeconds(gw.UptimeSeconds).ToString(@"d\d\ hh\:mm") : "—";
                RouterSummaryText.Text = gw.Found
                    ? $"{gw.ModelName}  ·  Gateway: {gw.GatewayIp}  ·  Tashqi IP: {(string.IsNullOrEmpty(gw.ExternalIp) ? "—" : gw.ExternalIp)}  ·  Holat: {gw.ConnectionStatus}  ·  Uptime: {upText}"
                    : gw.Note;
                RouterPortsText.Text = gw.PortMappings.Count > 0
                    ? "Ochiq UPnP portlar: " + string.Join(" · ", gw.PortMappings.Select(m => $"{m.Protocol}:{m.ExternalPort}->{m.InternalClient}:{m.InternalPort} ({m.Description})"))
                    : gw.Note;
            });
        }
        catch { }
    }

    private async void OnQueryRouterClick(object sender, RoutedEventArgs e)
    {
        QueryRouterBtn.IsEnabled = false;
        RouterSummaryText.Text = "UPnP IGD so'ralmoqda...";
        try { await LoadRouterInfoAsync(); }
        finally { QueryRouterBtn.IsEnabled = true; }
    }

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (PanelLan == null) return;
        PanelLan.Visibility = TabLan.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelAirDrop.Visibility = TabAirDrop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRemote.Visibility = TabRemote.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabAirDrop.IsChecked == true || TabRemote.IsChecked == true)
            _ = EnsureWebHubOnIfRequestedAsync();
    }

    private async Task EnsureWebHubOnIfRequestedAsync()
    {
        await RefreshWebHubAsync();
    }

    private void ApplyDevices(List<LanDeviceInfo> devs)
    {
        _allDevices = devs ?? new();
        LanMap.SetDevices(_allDevices);
        int trusted = _allDevices.Count(d => d.Trusted);
        int unknown = _allDevices.Count - trusted;
        var pings = _allDevices.Where(d => d.PingMs > 0).Select(d => d.PingMs).ToList();
        KpiLanTotal.Text = _allDevices.Count.ToString();
        KpiLanTrusted.Text = trusted.ToString();
        KpiLanUnknown.Text = unknown.ToString();
        KpiLanPing.Text = pings.Count > 0 ? $"{pings.Average():0.#} ms" : "—";

        LanSummaryText.Text = $"{_allDevices.Count} {Loc.T("radar_found")} • {(unknown > 0 ? $"⚠ {unknown} {Loc.T("radar_unknown")}" : "✓ " + Loc.T("radar_all_trusted"))} · G'ildirak: Zoom";
        FilterLanList();
        if (_selected == null && _allDevices.Count > 0) SelectDevice(_allDevices[0]);
    }

    private void FilterLanList()
    {
        if (LanList == null) return;
        string q = (LanSearchBox?.Text ?? "").Trim();
        IEnumerable<LanDeviceInfo> src = _allDevices;
        if (LanFilterPc?.IsChecked == true) src = src.Where(d => d.DeviceType == "PC");
        else if (LanFilterPhone?.IsChecked == true) src = src.Where(d => d.DeviceType == "Telefon");
        else if (LanFilterUnk?.IsChecked == true) src = src.Where(d => !d.Trusted);

        if (!string.IsNullOrEmpty(q))
            src = src.Where(d => d.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || d.Ip.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || d.Vendor.Contains(q, StringComparison.OrdinalIgnoreCase)
                              || d.Mac.Contains(q, StringComparison.OrdinalIgnoreCase));
        LanList.ItemsSource = src.ToList();
    }

    private void OnLanFilterChanged(object sender, RoutedEventArgs e) => FilterLanList();
    private void OnLanSearchChanged(object sender, TextChangedEventArgs e) => FilterLanList();

    private void SelectDevice(LanDeviceInfo dev)
    {
        _selected = dev;
        LanMap.SetSelectedIp(dev.Ip);
        SelNameText.Text = dev.DisplayName;
        SelTypeText.Text = string.IsNullOrEmpty(dev.OsGuess) ? dev.DeviceType : $"{dev.DeviceType} · {dev.OsGuess}";
        SelIpMacText.Text = $"IP: {dev.Ip}  •  MAC: {dev.Mac}  •  {dev.Vendor}" + (dev.PingMs >= 0 ? $"  •  Ping: {dev.PingMs} ms" : "");
        DeviceLabelBox.Text = dev.CustomName;
        DeviceActionOut.Text = dev.Trusted ? "✓ Ishonchli qurilma" : "⚠ Noma'lum / Tekshirilmagan qurilma";
    }

    private async void OnPingDeviceClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        DeviceActionOut.Text = $"Ping yuborilmoqda: {_selected.Ip}...";
        try
        {
            using var p = new System.Net.NetworkInformation.Ping();
            var r = await p.SendPingAsync(_selected.Ip, 1200);
            DeviceActionOut.Text = r.Status == System.Net.NetworkInformation.IPStatus.Success
                ? $"✓ {_selected.Ip} javob berdi: {r.RoundtripTime} ms (TTL={r.Options?.Ttl})"
                : $"✕ {_selected.Ip} pingga javob bermadi ({r.Status})";
        }
        catch (Exception ex) { DeviceActionOut.Text = "Xato: " + ex.Message; }
    }

    private void OnOpenDeviceHttpClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        try { Process.Start(new ProcessStartInfo($"http://{_selected.Ip}") { UseShellExecute = true }); }
        catch { }
    }

    private void OnDeviceRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LanDeviceInfo dev }) SelectDevice(dev);
    }

    private async void OnScanLanClick(object sender, RoutedEventArgs e)
    {
        ScanLanBtn.IsEnabled = false;
        LanSummaryText.Text = Loc.T("radar_scanning");
        try
        {
            var devs = await Task.Run(() => _app.Backend.ScanLanDevices());
            ApplyDevices(devs);
        }
        finally { ScanLanBtn.IsEnabled = true; }
    }

    private async void OnTrustDeviceClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        string name = (DeviceLabelBox.Text ?? "").Trim();
        await Task.Run(() => _app.Backend.SetLanDeviceTrust(_selected.Mac, name, true));
        var devs = await Task.Run(() => _app.Backend.GetLanDevices());
        ApplyDevices(devs);
        DeviceActionOut.Text = "✓ " + Loc.T("radar_trusted_ok");
    }

    private async void OnWolClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        bool ok = await Task.Run(() => _app.Backend.SendWakeOnLan(_selected.Mac));
        DeviceActionOut.Text = ok ? $"⚡ Wake-on-LAN sent → {_selected.Mac}" : "⚠ Invalid MAC";
    }

    private async void OnPortScanClick(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        PortScanBtn.IsEnabled = false;
        DeviceActionOut.Text = "Scanning ports...";
        try
        {
            var open = await LanRadarService.QuickPortScanAsync(_selected.Ip);
            DeviceActionOut.Text = open.Count > 0
                ? $"Open TCP ports: {string.Join(", ", open)}"
                : "No common TCP ports open (22,53,80,443,445,3389,5900,8080)";
        }
        finally { PortScanBtn.IsEnabled = true; }
    }

    private async void OnScanWifiClick(object sender, RoutedEventArgs e)
    {
        ScanWifiBtn.IsEnabled = false;
        WifiRecText.Text = "...";
        try
        {
            var summary = await Task.Run(() => _app.Backend.ScanWifiChannels());
            WifiList.ItemsSource = summary.Networks;
            WifiRecText.Text = string.IsNullOrEmpty(summary.CurrentSsid)
                ? $"Recommended: {summary.RecommendedChannel} ({summary.Networks.Count} AP)"
                : $"Current: {summary.CurrentSsid} (Ch {summary.CurrentChannel})  •  Recommended: {summary.RecommendedChannel}";
        }
        finally { ScanWifiBtn.IsEnabled = true; }
    }

    // ---- LAN AirDrop & Phone Web Remote ----

    private async Task RefreshWebHubAsync()
    {
        var st = await Task.Run(() => _app.Backend.GetWebHubStatus());
        ApplyWebHub(st);
    }

    private void ApplyWebHub(WebHubStatus st)
    {
        _webStatus = st;
        _syncing = true;
        try
        {
            WebHubToggle.IsChecked = st.Running;
            SharedFilesList.ItemsSource = st.SharedFiles;
            if (st.Running)
            {
                AirDropQr.SetPayload(st.AirDropUrl);
                AirDropUrlText.Text = st.AirDropUrl;
                RemoteQr.SetPayload(st.RemoteUrl);
                RemoteUrlText.Text = st.RemoteUrl;
            }
            else
            {
                AirDropQr.SetPayload("");
                AirDropUrlText.Text = Loc.T("remote_off_hint");
                RemoteQr.SetPayload("");
                RemoteUrlText.Text = string.IsNullOrEmpty(st.LastError) ? Loc.T("remote_off_hint") : st.LastError;
            }
        }
        finally { _syncing = false; }
    }

    private async void OnWebHubToggleClick(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        bool run = WebHubToggle.IsChecked == true;
        var st = await Task.Run(() => _app.Backend.SetWebHubRunning(run));
        ApplyWebHub(st);
    }

    private void OnDropZoneDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDropZoneDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            WebHubStatus? st = null;
            foreach (string f in files)
                st = await Task.Run(() => _app.Backend.AddWebHubSharedFile(f));
            if (st != null) ApplyWebHub(st);
        }
    }

    private async void OnBrowseDropFileClick(object sender, MouseButtonEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true };
        if (dlg.ShowDialog() != true) return;
        WebHubStatus? st = null;
        foreach (string f in dlg.FileNames)
            st = await Task.Run(() => _app.Backend.AddWebHubSharedFile(f));
        if (st != null) ApplyWebHub(st);
    }

    private async void OnRemoveSharedFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var st = await Task.Run(() => _app.Backend.RemoveWebHubSharedFile(id));
        ApplyWebHub(st);
    }

    private void OnOpenDownloadsClick(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "NetMeter-AirDrop");
        Directory.CreateDirectory(dir);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); } catch { }
    }

    private void OnCopyRemoteUrlClick(object sender, RoutedEventArgs e)
    {
        if (_webStatus != null && !string.IsNullOrEmpty(_webStatus.RemoteUrl))
            try { Clipboard.SetText(_webStatus.RemoteUrl); } catch { }
    }

    // #70 LAN Fleet — Ko'p kompyuterli monitor
    private async void OnPollFleetClick(object sender, RoutedEventArgs e)
    {
        string peers = (FleetPeersBox?.Text ?? "").Trim();
        _app.Settings.LanFleetPeers = peers;
        _app.Settings.LanFleetEnabled = !string.IsNullOrWhiteSpace(peers);
        _app.Settings.Commit();
        if (string.IsNullOrWhiteSpace(peers))
        {
            FleetSummaryText.Text = "Hech qanday peer kiritilmagan.";
            return;
        }
        PollFleetBtn.IsEnabled = false;
        FleetSummaryText.Text = "LAN kompyuterlari tekshirilmoqda...";
        try
        {
            var res = await LanFleetService.PollPeersAsync(peers);
            FleetSummaryText.Text = string.Join("\n", res.Select(p => p.Online
                ? $"🟢 {p.PeerUrl}  |  ↓ {p.Down}  ↑ {p.Up}  |  Profil: {p.Profile}  |  🛡 {p.ShieldBlocked:N0}"
                : $"🔴 {p.PeerUrl}  |  Offline ({p.Error})"));
        }
        finally { PollFleetBtn.IsEnabled = true; }
    }
}
