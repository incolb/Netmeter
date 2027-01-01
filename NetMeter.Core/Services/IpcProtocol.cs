using System.Text.Json;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

public static class IpcProtocol
{
    public const string PipeName = "NetMeter.Service.Pipe";
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
}

public sealed record IpcRequest(string Method, string? Payload = null);
public sealed record IpcResponse(bool Ok, string? Payload = null, string? Error = null);

public sealed record AppRowDto(string Name, string? Path, double DownBps, double UpBps, long TodayDown, long TodayUp, string LimitText, bool Blocked);

public sealed record LiveEntityRowDto(
    string Kind,
    string Name,
    string? Path,
    string? Related,
    double DownBps,
    double UpBps,
    double PeakBps,
    long SessionDown,
    long SessionUp,
    long TodayDown,
    long TodayUp,
    bool Blocked,
    string LimitText,
    DateTime LastActiveUtc,
    List<string>? Children = null);

public sealed record LivePacketEventDto(
    DateTime Utc,
    string App,
    string Protocol,
    string Remote,
    string Domain,
    int Port,
    long Bytes,
    string Direction,
    string Action);

public sealed record ShieldSummaryDto(bool Enabled, long BlockedToday, long QueriesToday, long SavedBytesToday, int TotalRules);
public sealed record ShieldCustomRuleCmd(string Domain, bool IsAllow);
public sealed record ShieldListUpdateResult(bool Ok, int AddedDomains, string Message);
public sealed record DnsApplyResult(bool Ok, string Message);
public sealed record AddCustomFilterUrlCmd(string Name, string Url, string Category);
public sealed record ToggleCustomFilterUrlCmd(string Id, bool Enabled);
public sealed record SetLanTrustCmd(string Mac, string CustomName, bool Trusted);
public sealed record SetCountryBlockedCmd(string Code, bool Blocked);
public sealed record ConfigureAutopilotCmd(bool GamingAutopilot, bool SsidAutoProfile, bool VpnKillSwitch);
public sealed record SetLanDnsUpstreamCmd(string Mode, string DohUrl);

public sealed record BackendSnapshot(
    double DownBps,
    double UpBps,
    long TodayDown,
    long TodayUp,
    bool EtwActive,
    bool WinDivertActive,
    bool Elevated,
    string? Error,
    bool KillSwitch,
    bool AskToConnect,
    LimiterProfile ActiveProfile,
    bool IsOnline,
    double TodayUptimePercent,
    List<AppRowDto> Apps,
    List<LimitRule> Rules,
    List<NetworkFilterRule> Filters,
    List<AskPendingItem> PendingAsks,
    List<AlertItem> Alerts,
    UpdateStatusDto? Update = null,
    List<ScheduleRule>? Schedules = null,
    List<OutageRecord>? RecentOutages = null,
    ShieldSummaryDto? Shield = null,
    List<LiveEntityRowDto>? LiveApps = null,
    List<LiveEntityRowDto>? LivePlatforms = null,
    List<LiveEntityRowDto>? LiveSites = null,
    List<LivePacketEventDto>? RecentPackets = null,
    List<AppQuotaRule>? Quotas = null,
    ArpGuardStatus? ArpGuard = null,
    bool ParanoiaMode = false,
    bool AntiBufferbloatActive = false);

public sealed record ResolveAskCmd(string App, bool Allow, bool Remember);
public sealed record SetKillSwitchCmd(bool Enabled);
public sealed record SetAskToConnectCmd(bool Enabled);
public sealed record ApplyProfileCmd(LimiterProfile Profile);
public sealed record ReloadSettingsCmd(AppSettings Settings);
