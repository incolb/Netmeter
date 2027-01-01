using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>
/// Named Pipe ("NetMeter.Service.Pipe") orqali NetMeter.Service xizmatiga ulanadigan mijoz backend.
/// </summary>
public sealed class RemotePipeBackend : ITrafficBackend
{
    private readonly string _pipeName;
    private readonly int _connectTimeoutMs;

    public bool IsRemote => true;

    public RemotePipeBackend(string? pipeName = null, int connectTimeoutMs = 500)
    {
        _pipeName = pipeName ?? IpcProtocol.PipeName;
        _connectTimeoutMs = connectTimeoutMs;
    }

    public bool TryPing()
    {
        try
        {
            var resp = Send(new IpcRequest("ping"));
            return resp.Ok;
        }
        catch { return false; }
    }

    private IpcResponse Send(IpcRequest req)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.None);
                pipe.Connect(_connectTimeoutMs);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);

                writer.WriteLine(JsonSerializer.Serialize(req, IpcProtocol.Json));
                string? line = reader.ReadLine();
                if (string.IsNullOrEmpty(line))
                    return new IpcResponse(false, Error: "Empty IPC response");

                return JsonSerializer.Deserialize<IpcResponse>(line, IpcProtocol.Json)
                       ?? new IpcResponse(false, Error: "Invalid IPC response");
            }
            catch (Exception ex) when ((ex is IOException or TimeoutException) && attempt == 0 && req.Method != "ping")
            {
                Thread.Sleep(100);
            }
        }
    }

    private T Call<T>(string method, object? payload = null, T fallback = default!)
    {
        try
        {
            string? json = payload == null ? null : JsonSerializer.Serialize(payload, IpcProtocol.Json);
            var resp = Send(new IpcRequest(method, json));
            if (!resp.Ok || string.IsNullOrEmpty(resp.Payload)) return fallback;
            return JsonSerializer.Deserialize<T>(resp.Payload, IpcProtocol.Json) ?? fallback;
        }
        catch { return fallback; }
    }

    private void CallVoid(string method, object? payload = null)
    {
        try
        {
            string? json = payload == null ? null : JsonSerializer.Serialize(payload, IpcProtocol.Json);
            Send(new IpcRequest(method, json));
        }
        catch { }
    }

    public BackendSnapshot GetSnapshot() =>
        Call<BackendSnapshot>("snapshot", fallback: new BackendSnapshot(
            0, 0, 0, 0, false, false, false, "Service disconnected",
            false, false, LimiterProfile.Normal, true, 100,
            new(), new(), new(), new(), new()));

    public List<ActiveConnection> GetConnections() => Call("connections", fallback: new List<ActiveConnection>());
    public bool CloseConnection(ActiveConnection conn) => Call("close_connection", conn, false);
    public void UpsertRule(LimitRule rule) => CallVoid("upsert_rule", rule);
    public void RemoveRule(string app) => CallVoid("remove_rule", app);
    public void ManualUnblock(string app) => CallVoid("manual_unblock", app);
    public void ApplyProfile(LimiterProfile profile) => CallVoid("apply_profile", new ApplyProfileCmd(profile));
    public void SetKillSwitch(bool enabled) => CallVoid("set_kill_switch", new SetKillSwitchCmd(enabled));
    public void SetAskToConnect(bool enabled) => CallVoid("set_ask_to_connect", new SetAskToConnectCmd(enabled));
    public void ResolveAsk(string app, bool allow, bool remember = true) => CallVoid("resolve_ask", new ResolveAskCmd(app, allow, remember));
    public void UpsertFilter(NetworkFilterRule rule) => CallVoid("upsert_filter", rule);
    public void RemoveFilter(string id) => CallVoid("remove_filter", id);
    public void UpsertSchedule(ScheduleRule rule) => CallVoid("upsert_schedule", rule);
    public void RemoveSchedule(string id) => CallVoid("remove_schedule", id);
    public void AcknowledgeAlerts() => CallVoid("ack_alerts");
    public void ApplySettings(AppSettings settings) => CallVoid("apply_settings", new ReloadSettingsCmd(settings));
    public void ClearAllLimitsFromSystem() => CallVoid("clear_limits");
    public void ClearUsageStats() => CallVoid("clear_usage_stats");
    public void ClearAppStats() => CallVoid("clear_app_stats");
    public UpdateStatusDto CheckUpdateNow() => Call("check_update", fallback: new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, Error: "Service unavailable"));
    public bool ApplyUpdateNow() => Call("apply_update", fallback: false);
    public ShieldSnapshot GetShieldSnapshot() =>
        Call("shield_snapshot", fallback: new ShieldSnapshot(
            new ShieldConfig(), 0, 0, 0, 0, null, false, "",
            new(), new(), new(), new(), new()));
    public void UpdateShieldConfig(ShieldConfig config) => CallVoid("shield_config", config);
    public void AddShieldCustomRule(string domain, bool isAllow) => CallVoid("shield_add_rule", new ShieldCustomRuleCmd(domain, isAllow));
    public void RemoveShieldCustomRule(string domain) => CallVoid("shield_remove_rule", domain);
    public ShieldListUpdateResult UpdateShieldLists() =>
        Call("shield_update_lists", fallback: new ShieldListUpdateResult(false, 0, "Service unavailable"));
    public void ClearShieldStats() => CallVoid("shield_clear_stats");
    public DnsApplyResult ApplyDnsPreset(string presetId) =>
        Call("dns_apply_preset", presetId, fallback: new DnsApplyResult(false, "Service unavailable"));
    public ShieldDomainTestResult TestShieldDomain(string domain) =>
        Call("shield_test_domain", domain, fallback: new ShieldDomainTestResult(domain, false, "Offline", 0, "Service unavailable"));
    public void UpsertUrlFilterRule(UrlFilterRule rule) => CallVoid("shield_upsert_url", rule);
    public void RemoveUrlFilterRule(string id) => CallVoid("shield_remove_url", id);
    public CustomFilterSource? AddCustomFilterUrl(string name, string url, string category) =>
        Call<CustomFilterSource?>("shield_add_filter_url", new AddCustomFilterUrlCmd(name, url, category), fallback: null);
    public void RemoveCustomFilterUrl(string id) => CallVoid("shield_remove_filter_url", id);
    public void ToggleCustomFilterUrl(string id, bool enabled) => CallVoid("shield_toggle_filter_url", new ToggleCustomFilterUrlCmd(id, enabled));

    public List<LanDeviceInfo> ScanLanDevices() => Call("lan_scan", fallback: new List<LanDeviceInfo>());
    public List<LanDeviceInfo> GetLanDevices() => Call("lan_get", fallback: new List<LanDeviceInfo>());
    public void SetLanDeviceTrust(string mac, string customName, bool trusted) => CallVoid("lan_trust", new SetLanTrustCmd(mac, customName, trusted));
    public bool SendWakeOnLan(string mac) => Call("lan_wol", mac, false);
    public WifiScanSummary ScanWifiChannels() => Call("wifi_scan", fallback: new WifiScanSummary("", 0, "", new()));

    public List<GeoCountryPoint> GetGeoMapPoints() => Call("geo_map", fallback: new List<GeoCountryPoint>());
    public void SetCountryBlocked(string code, bool blocked) => CallVoid("geo_block", new SetCountryBlockedCmd(code, blocked));

    public List<AnomalyEvent> GetAnomalies() => Call("anomalies_get", fallback: new List<AnomalyEvent>());
    public void ClearAnomalies() => CallVoid("anomalies_clear");

    public List<AutomationRule> GetAutomationRules() => Call("auto_rules", fallback: new List<AutomationRule>());
    public void UpsertAutomationRule(AutomationRule rule) => CallVoid("auto_upsert", rule);
    public void RemoveAutomationRule(string id) => CallVoid("auto_remove", id);
    public AutopilotStatus GetAutopilotStatus() => Call("autopilot_get", fallback: new AutopilotStatus());
    public void ConfigureAutopilot(bool gamingAutopilot, bool ssidAutoProfile, bool vpnKillSwitch) =>
        CallVoid("autopilot_set", new ConfigureAutopilotCmd(gamingAutopilot, ssidAutoProfile, vpnKillSwitch));

    public WebHubStatus GetWebHubStatus() => Call("webhub_status", fallback: new WebHubStatus(false, "", "", "", "", LocalWebHubService.DefaultPort, new(), ""));
    public WebHubStatus SetWebHubRunning(bool running) => Call("webhub_run", running, fallback: new WebHubStatus(false, "", "", "", "", LocalWebHubService.DefaultPort, new(), ""));
    public WebHubStatus AddWebHubSharedFile(string path) => Call("webhub_add_file", path, fallback: new WebHubStatus(false, "", "", "", "", LocalWebHubService.DefaultPort, new(), ""));
    public WebHubStatus RemoveWebHubSharedFile(string id) => Call("webhub_remove_file", id, fallback: new WebHubStatus(false, "", "", "", "", LocalWebHubService.DefaultPort, new(), ""));

    public void SetParanoiaMode(bool enabled) => CallVoid("paranoia_set", enabled);
    public void UpsertAppQuota(AppQuotaRule rule) => CallVoid("quota_upsert", rule);
    public void RemoveAppQuota(string app) => CallVoid("quota_remove", app);
    public ArpGuardStatus CheckArpGuardNow() => Call("arp_check", fallback: new ArpGuardStatus(true, "", "", "", "", "Servis ulanmadi", DateTime.UtcNow));

    public LanDnsServerStatus GetLanDnsStatus() =>
        Call("landns_status", fallback: new LanDnsServerStatus(false, LanDnsServerService.GetPrimaryLanIpv4() ?? "127.0.0.1", LanDnsServerService.DefaultPort, "1.1.1.1", 0, 0, 0, new(), ""));
    public LanDnsServerStatus SetLanDnsRunning(bool running) =>
        Call("landns_run", running, fallback: new LanDnsServerStatus(false, LanDnsServerService.GetPrimaryLanIpv4() ?? "127.0.0.1", LanDnsServerService.DefaultPort, "1.1.1.1", 0, 0, 0, new(), "Servis ulanmadi"));
    public int SyncBrowserExtension() => Call("shield_sync_ext", fallback: BrowserTerminatorService.CountGeneratedRules());

    public MaintenanceScanReport ScanMaintenance() =>
        Call("maint_scan", fallback: MaintenanceService.Scan());
    public MaintenanceCleanReport CleanLegacyLogs() =>
        Call("maint_clean_logs", fallback: MaintenanceService.CleanLegacyFiles());
    public MaintenanceCleanReport OptimizeAndPruneDb(int retentionDays = 180) =>
        Call("maint_optimize_db", retentionDays, fallback: new MaintenanceCleanReport(false, 0, 0, "Service unavailable"));
    public SelfCheckReport RunSelfCheck() =>
        Call("maint_self_check", fallback: MaintenanceService.RunSelfCheck());
    public PresetApplyResult ApplyPresetPack(string packId) =>
        Call("preset_apply", packId, fallback: new PresetApplyResult(false, packId, 0, "Service unavailable"));
    public int ClearPresetPacks() => Call("preset_clear", fallback: 0);
    public List<NetworkSnapshotSummary> ListNetworkSnapshots() =>
        Call("snap_list", fallback: new List<NetworkSnapshotSummary>());
    public NetworkSnapshotOpResult CreateNetworkSnapshot(string label) =>
        Call("snap_create", label, fallback: new NetworkSnapshotOpResult(false, "Service unavailable"));
    public NetworkSnapshotOpResult RestoreNetworkSnapshot(string id) =>
        Call("snap_restore", id, fallback: new NetworkSnapshotOpResult(false, "Service unavailable"));
    public void DeleteNetworkSnapshot(string id) => CallVoid("snap_delete", id);
    public List<ProxyRouteRule> GetProxyRoutes() =>
        Call("proxy_list", fallback: new List<ProxyRouteRule>());
    public void UpsertProxyRoute(ProxyRouteRule rule) => CallVoid("proxy_upsert", rule);
    public void RemoveProxyRoute(string id) => CallVoid("proxy_remove", id);
    public ProxyPacStatus GetProxyPacStatus() =>
        Call("proxy_pac_status", fallback: new ProxyPacStatus(false, $"http://127.0.0.1:{SplitTunnelProxyService.DefaultPacPort}/proxy.pac", 0, ""));
    public ProxyPacStatus SetProxyPacRunning(bool running) =>
        Call("proxy_pac_run", running, fallback: new ProxyPacStatus(false, $"http://127.0.0.1:{SplitTunnelProxyService.DefaultPacPort}/proxy.pac", 0, "Service unavailable"));
    public ProxyLaunchResult LaunchProxyApp(string ruleId) =>
        Call("proxy_launch", ruleId, fallback: new ProxyLaunchResult(false, "Service unavailable"));
    public LanDnsServerStatus SetLanDnsUpstream(string mode, string dohUrl) =>
        Call("landns_upstream", new SetLanDnsUpstreamCmd(mode, dohUrl), fallback: GetLanDnsStatus());
    public List<WifiSignalPoint> GetWifiSignalHistory() =>
        Call("wifi_signal_hist", fallback: new List<WifiSignalPoint>());
    public FleetAggregateSnapshot GetLanFleetSnapshot() =>
        Call("fleet_get", fallback: new FleetAggregateSnapshot(0, 0, 0, 0, false, new()));
    public FleetAggregateSnapshot TriggerLanFleetScan() =>
        Call("fleet_scan", fallback: new FleetAggregateSnapshot(0, 0, 0, 0, false, new()));
    public bool ExportLanFleetSummary(string filePath) =>
        Call("fleet_export", filePath, fallback: false);
    public FleetAggregateSnapshot ImportLanFleetDirectory(string dirPath) =>
        Call("fleet_import_dir", dirPath, fallback: new FleetAggregateSnapshot(0, 0, 0, 0, false, new()));

    public void Dispose() { }
}
