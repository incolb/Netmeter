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
}
