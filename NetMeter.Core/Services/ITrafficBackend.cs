using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

public interface ITrafficBackend : IDisposable
{
    bool IsRemote { get; }
    BackendSnapshot GetSnapshot();
    List<ActiveConnection> GetConnections();
    bool CloseConnection(ActiveConnection conn);
    void UpsertRule(LimitRule rule);
    void RemoveRule(string app);
    void ManualUnblock(string app);
    void ApplyProfile(LimiterProfile profile);
    void SetKillSwitch(bool enabled);
    void SetAskToConnect(bool enabled);
    void ResolveAsk(string app, bool allow, bool remember = true);
    void UpsertFilter(NetworkFilterRule rule);
    void RemoveFilter(string id);
    void UpsertSchedule(ScheduleRule rule);
    void RemoveSchedule(string id);
    void AcknowledgeAlerts();
    void ApplySettings(AppSettings settings);
    void ClearAllLimitsFromSystem();
    void ClearUsageStats();
    void ClearAppStats();
    UpdateStatusDto CheckUpdateNow();
    bool ApplyUpdateNow();
    ShieldSnapshot GetShieldSnapshot();
    void UpdateShieldConfig(ShieldConfig config);
    void AddShieldCustomRule(string domain, bool isAllow);
    void RemoveShieldCustomRule(string domain);
    ShieldListUpdateResult UpdateShieldLists();
    void ClearShieldStats();
    DnsApplyResult ApplyDnsPreset(string presetId);
    ShieldDomainTestResult TestShieldDomain(string domain);
    void UpsertUrlFilterRule(UrlFilterRule rule);
    void RemoveUrlFilterRule(string id);
    CustomFilterSource? AddCustomFilterUrl(string name, string url, string category);
    void RemoveCustomFilterUrl(string id);
    void ToggleCustomFilterUrl(string id, bool enabled);

    // 4.0: LAN Radar, GeoFirewall, Night Watch, Automation & WebHub (AirDrop/Remote)
    List<LanDeviceInfo> ScanLanDevices();
    List<LanDeviceInfo> GetLanDevices();
    void SetLanDeviceTrust(string mac, string customName, bool trusted);
    bool SendWakeOnLan(string mac);
    WifiScanSummary ScanWifiChannels();

    List<GeoCountryPoint> GetGeoMapPoints();
    void SetCountryBlocked(string code, bool blocked);

    List<AnomalyEvent> GetAnomalies();
    void ClearAnomalies();

    List<AutomationRule> GetAutomationRules();
    void UpsertAutomationRule(AutomationRule rule);
    void RemoveAutomationRule(string id);
    AutopilotStatus GetAutopilotStatus();
    void ConfigureAutopilot(bool gamingAutopilot, bool ssidAutoProfile, bool vpnKillSwitch);

    WebHubStatus GetWebHubStatus();
    WebHubStatus SetWebHubRunning(bool running);
    WebHubStatus AddWebHubSharedFile(string path);
    WebHubStatus RemoveWebHubSharedFile(string id);

    // 4.2+: Paranoia Mode, Per-App Daily Quotas, ARP/Evil-Twin Guard
    void SetParanoiaMode(bool enabled);
    void UpsertAppQuota(AppQuotaRule rule);
    void RemoveAppQuota(string app);
    ArpGuardStatus CheckArpGuardNow();

    // 6.4+: Whole-Home LAN DNS Ad-Shield Server & Ad-Terminator v4 Extension Sync
    LanDnsServerStatus GetLanDnsStatus();
    LanDnsServerStatus SetLanDnsRunning(bool running);
    int SyncBrowserExtension();

    // 7.0 / 7.1: Maintenance, Presets, Network Snapshots, Split-Tunnel Proxy, DoH/DoT, Wi-Fi History & LAN Fleet
    MaintenanceScanReport ScanMaintenance();
    MaintenanceCleanReport CleanLegacyLogs();
    MaintenanceCleanReport OptimizeAndPruneDb(int retentionDays = 180);
    SelfCheckReport RunSelfCheck();
    PresetApplyResult ApplyPresetPack(string packId);
    int ClearPresetPacks();
    List<NetworkSnapshotSummary> ListNetworkSnapshots();
    NetworkSnapshotOpResult CreateNetworkSnapshot(string label);
    NetworkSnapshotOpResult RestoreNetworkSnapshot(string id);
    void DeleteNetworkSnapshot(string id);
    List<ProxyRouteRule> GetProxyRoutes();
    void UpsertProxyRoute(ProxyRouteRule rule);
    void RemoveProxyRoute(string id);
    ProxyPacStatus GetProxyPacStatus();
    ProxyPacStatus SetProxyPacRunning(bool running);
    ProxyLaunchResult LaunchProxyApp(string ruleId);
    LanDnsServerStatus SetLanDnsUpstream(string mode, string dohUrl);
    List<WifiSignalPoint> GetWifiSignalHistory();
    FleetAggregateSnapshot GetLanFleetSnapshot();
    FleetAggregateSnapshot TriggerLanFleetScan();
    bool ExportLanFleetSummary(string filePath);
    FleetAggregateSnapshot ImportLanFleetDirectory(string dirPath);
}
