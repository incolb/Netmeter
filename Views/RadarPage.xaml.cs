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
    private readonly RouterManagerService _routerMgr = new();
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
        var savedCred = RouterManagerService.LoadCredentials();
        if (!string.IsNullOrEmpty(savedCred.Ip) && RouterIpBox != null) RouterIpBox.Text = savedCred.Ip;
        if (!string.IsNullOrEmpty(savedCred.User) && RouterUserBox != null) RouterUserBox.Text = savedCred.User;
        if (!string.IsNullOrEmpty(savedCred.Pass) && RouterPassBox != null) RouterPassBox.Password = savedCred.Pass;
        await RefreshWebHubAsync();
        _ = LoadRouterInfoAsync();
        RefreshWifiSignalChart();
    }

    // Router To'laqonli Boshqaruv Markazi (UPnP + Parol bilan kirish)
    private async Task LoadRouterInfoAsync()
    {
        try
        {
            string rip = RouterIpBox?.Text?.Trim() ?? "";
            string ruser = RouterUserBox?.Text?.Trim() ?? "admin";
            string rpass = RouterPassBox?.Password ?? "";
            if (!string.IsNullOrEmpty(rpass)) RouterManagerService.SaveCredentials(rip, ruser, rpass);

            var info = await _routerMgr.ConnectAndQueryAsync(rip, ruser, rpass);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!string.IsNullOrEmpty(info.GatewayIp) && RouterIpBox != null && string.IsNullOrWhiteSpace(RouterIpBox.Text))
                    RouterIpBox.Text = info.GatewayIp;
                string upText = info.UptimeSeconds > 0 ? TimeSpan.FromSeconds(info.UptimeSeconds).ToString(@"d\d\ hh\:mm") : "—";
                RouterSummaryText.Text = $"{info.Model} ({info.Brand})  ·  Gateway: {info.GatewayIp}  ·  Tashqi IP: {(string.IsNullOrEmpty(info.ExternalIp) ? "—" : info.ExternalIp)}  ·  Holat: {info.ConnectionStatus}  ·  Uptime: {upText}";

                string wanRx = info.WanTotalRxBytes > 0 ? Format.Volume(info.WanTotalRxBytes, StatsUnit.GB) : "—";
                string wanTx = info.WanTotalTxBytes > 0 ? Format.Volume(info.WanTotalTxBytes, StatsUnit.GB) : "—";
                string linkStr = info.WanLinkDownMbps > 0 ? $" · Link: {info.WanLinkDownMbps}↓ / {info.WanLinkUpMbps}↑ Mbps" : "";
                string clientsStr = info.RouterClients.Count > 0 ? $" · Router mijozlari: {info.RouterClients.Count} ta" : "";
                RouterWanStatsText.Text = $"WAN Jami Trafik: ↓ {wanRx} / ↑ {wanTx}{linkStr}{clientsStr}  ·  {info.StatusMessage}";

                RouterPortsText.Text = info.PortMappings.Count > 0
                    ? "Ochiq UPnP portlar: " + string.Join(" · ", info.PortMappings.Select(m => $"{m.Protocol}:{m.ExternalPort}->{m.InternalClient}:{m.InternalPort} ({m.Description})"))
                    : "Ochiq UPnP port forwarding qoidalari yo'q.";

                // Routerdan kelgan mijoz trafiklarini LAN qurilmalarga ulaymiz
                if (info.RouterClients.Count > 0 && _allDevices.Count > 0)
                {
                    foreach (var rc in info.RouterClients)
                    {
                        var dev = _allDevices.FirstOrDefault(d => d.Mac.Equals(rc.Mac, StringComparison.OrdinalIgnoreCase) || d.Ip == rc.Ip);
                        if (dev != null)
                        {
                            dev.RouterRxBytes = rc.RxBytes;
                            dev.RouterTxBytes = rc.TxBytes;
                            if (string.IsNullOrEmpty(dev.Hostname) && !string.IsNullOrEmpty(rc.Name)) dev.Hostname = rc.Name;
                        }
                    }
                    FilterLanList();
                }
            });
        }
        catch { }
    }

    private async void OnQueryRouterClick(object sender, RoutedEventArgs e)
    {
        QueryRouterBtn.IsEnabled = false;
        RouterSummaryText.Text = "Routerga ulanilmoqda (UPnP + Auth)...";
        try { await LoadRouterInfoAsync(); }
        finally { QueryRouterBtn.IsEnabled = true; }
    }

    private void OnOpenRouterWebClick(object sender, RoutedEventArgs e)
    {
        string ip = (RouterIpBox?.Text ?? "192.168.1.1").Trim();
        if (!string.IsNullOrEmpty(RouterPassBox?.Password))
            try { Clipboard.SetText(RouterPassBox.Password); RouterActionFeedback.Text = "✓ Parol buferga (Clipboard) nusxalandi — brauzerda Ctrl+V bosing."; } catch { }
        try { Process.Start(new ProcessStartInfo($"http://{ip}") { UseShellExecute = true }); } catch { }
    }

    private async void OnRebootRouterClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Routerni qayta yuklashni tasdiqlaysizmi? Internet 1-2 daqiqaga uziladi.", "Router Boshqaruv", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var res = await _routerMgr.TryRebootRouterAsync(RouterIpBox.Text.Trim(), RouterUserBox.Text.Trim(), RouterPassBox.Password);
        RouterActionFeedback.Text = res.Message;
    }

    private async void OnAddUpnpPortClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PfExtPortBox.Text, out int ep) || !int.TryParse(PfIntPortBox.Text, out int ipPort))
        { RouterActionFeedback.Text = "⚠ To'g'ri port raqamini kiriting (1..65535)."; return; }
        string proto = (PfProtoBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "TCP";
        var res = await _routerMgr.AddUpnpPortMappingAsync(ep, ipPort, PfIntIpBox.Text.Trim(), proto, "NetMeter");
        RouterActionFeedback.Text = res.Message;
        if (res.Ok) await LoadRouterInfoAsync();
    }

    private async void OnDelUpnpPortClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PfExtPortBox.Text, out int ep))
        { RouterActionFeedback.Text = "⚠ O'chiriladigan tashqi port raqamini kiriting."; return; }
        string proto = (PfProtoBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "TCP";
        var res = await _routerMgr.DeleteUpnpPortMappingAsync(ep, proto);
        RouterActionFeedback.Text = res.Message;
        if (res.Ok) await LoadRouterInfoAsync();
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
        int hidden = _allDevices.Count(d => d.IsStealthHidden);
        var pings = _allDevices.Where(d => d.PingMs > 0).Select(d => d.PingMs).ToList();
        KpiLanTotal.Text = _allDevices.Count.ToString();
        KpiLanTrusted.Text = trusted.ToString();
        KpiLanUnknown.Text = unknown.ToString();
        if (KpiLanHidden != null) KpiLanHidden.Text = hidden.ToString();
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
        string portsStr = dev.OpenPorts.Count > 0 ? $"  •  Portlar: {string.Join(", ", dev.OpenPorts)}" : "";
        string routerTraf = (dev.RouterRxBytes + dev.RouterTxBytes) > 0
            ? $"\nRouter trafiki: ↓ {Format.Volume(dev.RouterRxBytes, StatsUnit.MB)} / ↑ {Format.Volume(dev.RouterTxBytes, StatsUnit.MB)}"
            : "";
        SelIpMacText.Text = $"IP: {dev.Ip}  •  MAC: {dev.Mac}  •  {dev.Vendor}  •  {dev.DiscoveryMethod}" +
                            (dev.PingMs >= 0 ? $"  •  Ping: {dev.PingMs} ms" : "") + portsStr + routerTraf;
        DeviceLabelBox.Text = dev.CustomName;
        if (PfIntIpBox != null && !dev.IsGateway) PfIntIpBox.Text = dev.Ip;
        DeviceActionOut.Text = dev.Trusted ? "✓ Ishonchli qurilma" : (dev.IsStealthHidden ? "🔒 Yashirin (Ping bloklangan) — Layer-2 ARP orqali topildi!" : "⚠ Noma'lum / Tekshirilmagan qurilma");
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
            RefreshWifiSignalChart(summary);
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

    // #70 / 7.1 LAN Fleet — Avtomatik UDP Discovery + JSON Cross-PC Sync + HTTP Poll
    private sealed record FleetPeerRowVm(string TitleLine, string SubLine, string StatsLine);

    private void RenderFleetSnapshot(FleetAggregateSnapshot snap)
    {
        if (FleetAggregateKpiText == null || FleetPeersList == null) return;
        FleetAggregateKpiText.Text = $"🖥 {snap.PeerCount} PC  ·  Bugun jami: {Format.Volume(snap.TotalToday, _app.Settings.StatsUnit)}  ·  Oy jami: {Format.Volume(snap.TotalMonth, StatsUnit.GB)}  ·  🛡 Blok: {snap.TotalBlocked:N0}  ·  UDP Discovery: {(snap.DiscoveryRunning ? "Faol" : "O'chiq")}";
        FleetPeersList.ItemsSource = snap.Peers.Select(p => new FleetPeerRowVm(
            $"💻 {p.MachineName}  ({(string.IsNullOrEmpty(p.IpAddress) ? "Imported" : p.IpAddress)})",
            $"Profil: {p.Profile}  ·  Yangilandi: {p.UpdatedUtc.ToLocalTime():HH:mm:ss}  ·  ↓ {Format.Speed(p.DownBps, _app.Settings.SpeedUnit)} ↑ {Format.Speed(p.UpBps, _app.Settings.SpeedUnit)}",
            $"Bugun: {Format.Volume(p.TodayDownBytes + p.TodayUpBytes, _app.Settings.StatsUnit)}  |  Oy: {Format.Volume(p.MonthDownBytes + p.MonthUpBytes, StatsUnit.GB)}  |  🛡 {p.ShieldBlockedToday:N0}"
        )).ToList();
    }

    private async void OnDiscoverFleetClick(object sender, RoutedEventArgs e)
    {
        FleetDiscoverBtn.IsEnabled = false;
        try
        {
            var snap = await Task.Run(() => _app.Backend.TriggerLanFleetScan());
            RenderFleetSnapshot(snap);
        }
        finally { FleetDiscoverBtn.IsEnabled = true; }
    }

    private async void OnExportFleetJsonClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "NetMeter Fleet Summary (*.nmfleet.json)|*.nmfleet.json",
            FileName = $"{Environment.MachineName}.nmfleet.json"
        };
        if (dlg.ShowDialog() != true) return;
        bool ok = await Task.Run(() => _app.Backend.ExportLanFleetSummary(dlg.FileName));
        FleetSummaryText.Text = ok ? $"✓ Eksport qilindi: {dlg.FileName}" : "⚠ Eksport xatosi.";
    }

    private async void OnImportFleetDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Boshqa PC ning .nmfleet.json faylini tanlang (papkadagi barchasi import qilinadi)",
            Filter = "NetMeter Fleet (*.nmfleet.json)|*.nmfleet.json"
        };
        if (dlg.ShowDialog() != true) return;
        string? dir = Path.GetDirectoryName(dlg.FileName);
        if (string.IsNullOrEmpty(dir)) return;
        var snap = await Task.Run(() => _app.Backend.ImportLanFleetDirectory(dir));
        RenderFleetSnapshot(snap);
        FleetSummaryText.Text = $"✓ Papkadan import qilindi ({snap.PeerCount} PC jami).";
    }

    private async void OnPollFleetClick(object sender, RoutedEventArgs e)
    {
        string peers = (FleetPeersBox?.Text ?? "").Trim();
        _app.Settings.LanFleetPeers = peers;
        _app.Settings.LanFleetEnabled = !string.IsNullOrWhiteSpace(peers);
        _app.Settings.Commit();
        if (string.IsNullOrWhiteSpace(peers))
        {
            var snap = await Task.Run(() => _app.Backend.GetLanFleetSnapshot());
            RenderFleetSnapshot(snap);
            FleetSummaryText.Text = "UDP Discovery orqali joriy LAN Fleet yangilandi.";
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

    // ---- 7.0 / 7.1: Wi-Fi QR Ulashish & Fon Signal Tarixi ----
    private readonly WifiSignalHistory _wifiHist = new(NetMeterDb.Default);

    private void OnGenerateWifiQrClick(object sender, RoutedEventArgs e)
    {
        var (ssid, pass, err) = WifiQrService.ReadCurrentWifiCredentials();
        if (!string.IsNullOrEmpty(err) || string.IsNullOrEmpty(ssid))
        {
            WifiQrInfoText.Text = string.IsNullOrEmpty(err) ? "Wi-Fi topilmadi." : err;
            return;
        }
        string payload = WifiQrService.BuildWifiQrPayload(ssid, pass);
        WifiQr.SetPayload(payload);
        WifiQrInfoText.Text = $"SSID: {ssid}\n{(string.IsNullOrEmpty(pass) ? "(Ochiq)" : "WPA2/3 parol QR ga joylandi")}";
    }

    private async void RefreshWifiSignalChart(WifiScanSummary? scan = null)
    {
        if (WifiSignalChart == null) return;
        if (scan != null && !string.IsNullOrEmpty(scan.CurrentSsid))
        {
            var best = scan.Networks.FirstOrDefault(n => string.Equals(n.Ssid, scan.CurrentSsid, StringComparison.OrdinalIgnoreCase));
            await Task.Run(() => _wifiHist.Record(best?.SignalPercent ?? 70, scan.CurrentSsid, true));
        }
        var pts = await Task.Run(() => _app.Backend.GetWifiSignalHistory());
        WifiSignalChart.SetPoints(pts);
        var fleet = await Task.Run(() => _app.Backend.GetLanFleetSnapshot());
        RenderFleetSnapshot(fleet);
    }
}
