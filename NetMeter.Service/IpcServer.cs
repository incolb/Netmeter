using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace NetMeter.Service;

/// <summary>
/// Named Pipe ("NetMeter.Service.Pipe") serveri: LocalSystem xizmatidan asInvoker UI mijozlarga xizmat ko'rsatadi.
/// </summary>
public sealed class IpcServer : IDisposable
{
    private readonly ITrafficBackend _backend;
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public IpcServer(ITrafficBackend backend, string? pipeName = null)
    {
        _backend = backend;
        _pipeName = pipeName ?? IpcProtocol.PipeName;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
    }

    private PipeSecurity CreatePipeSecurity()
    {
        var ps = new PipeSecurity();
        using var cur = WindowsIdentity.GetCurrent();
        if (cur.User != null)
            ps.AddAccessRule(new PipeAccessRule(cur.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        return ps;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var security = CreatePipeSecurity();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    0, 0,
                    security);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var client = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using (pipe)
        using (var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true))
        using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
        {
            try
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(line)) return;

                var req = JsonSerializer.Deserialize<IpcRequest>(line, IpcProtocol.Json);
                IpcResponse resp = req == null
                    ? new IpcResponse(false, Error: "Invalid request")
                    : Dispatch(req);

                await writer.WriteLineAsync(JsonSerializer.Serialize(resp, IpcProtocol.Json)).ConfigureAwait(false);
            }
            catch { }
        }
    }

    private IpcResponse Dispatch(IpcRequest req)
    {
        try
        {
            switch (req.Method)
            {
                case "ping":
                    return new IpcResponse(true, "pong");
                case "snapshot":
                    return Ok(_backend.GetSnapshot());
                case "connections":
                    return Ok(_backend.GetConnections());
                case "close_connection":
                    var conn = Deserialize<ActiveConnection>(req.Payload);
                    return Ok(conn != null && _backend.CloseConnection(conn));
                case "upsert_rule":
                    var rule = Deserialize<LimitRule>(req.Payload);
                    if (rule != null) _backend.UpsertRule(rule);
                    return new IpcResponse(true);
                case "remove_rule":
                    var app = Deserialize<string>(req.Payload);
                    if (app != null) _backend.RemoveRule(app);
                    return new IpcResponse(true);
                case "manual_unblock":
                    var uapp = Deserialize<string>(req.Payload);
                    if (uapp != null) _backend.ManualUnblock(uapp);
                    return new IpcResponse(true);
                case "apply_profile":
                    var prof = Deserialize<ApplyProfileCmd>(req.Payload);
                    if (prof != null) _backend.ApplyProfile(prof.Profile);
                    return new IpcResponse(true);
                case "set_kill_switch":
                    var ks = Deserialize<SetKillSwitchCmd>(req.Payload);
                    if (ks != null) _backend.SetKillSwitch(ks.Enabled);
                    return new IpcResponse(true);
                case "set_ask_to_connect":
                    var ask = Deserialize<SetAskToConnectCmd>(req.Payload);
                    if (ask != null) _backend.SetAskToConnect(ask.Enabled);
                    return new IpcResponse(true);
                case "resolve_ask":
                    var ra = Deserialize<ResolveAskCmd>(req.Payload);
                    if (ra != null) _backend.ResolveAsk(ra.App, ra.Allow, ra.Remember);
                    return new IpcResponse(true);
                case "upsert_filter":
                    var f = Deserialize<NetworkFilterRule>(req.Payload);
                    if (f != null) _backend.UpsertFilter(f);
                    return new IpcResponse(true);
                case "remove_filter":
                    var fid = Deserialize<string>(req.Payload);
                    if (fid != null) _backend.RemoveFilter(fid);
                    return new IpcResponse(true);
                case "upsert_schedule":
                    var sr = Deserialize<ScheduleRule>(req.Payload);
                    if (sr != null) _backend.UpsertSchedule(sr);
                    return new IpcResponse(true);
                case "remove_schedule":
                    var sid = Deserialize<string>(req.Payload);
                    if (sid != null) _backend.RemoveSchedule(sid);
                    return new IpcResponse(true);
                case "ack_alerts":
                    _backend.AcknowledgeAlerts();
                    return new IpcResponse(true);
                case "apply_settings":
                    var rs = Deserialize<ReloadSettingsCmd>(req.Payload);
                    if (rs?.Settings != null) _backend.ApplySettings(rs.Settings);
                    return new IpcResponse(true);
                case "clear_limits":
                    _backend.ClearAllLimitsFromSystem();
                    return new IpcResponse(true);
                case "clear_usage_stats":
                    _backend.ClearUsageStats();
                    return new IpcResponse(true);
                case "clear_app_stats":
                    _backend.ClearAppStats();
                    return new IpcResponse(true);
                case "check_update":
                    return Ok(_backend.CheckUpdateNow());
                case "apply_update":
                    return Ok(_backend.ApplyUpdateNow());
                case "shield_snapshot":
                    return Ok(_backend.GetShieldSnapshot());
                case "shield_config":
                    var scfg = Deserialize<ShieldConfig>(req.Payload);
                    if (scfg != null) _backend.UpdateShieldConfig(scfg);
                    return new IpcResponse(true);
                case "shield_add_rule":
                    var srule = Deserialize<ShieldCustomRuleCmd>(req.Payload);
                    if (srule != null) _backend.AddShieldCustomRule(srule.Domain, srule.IsAllow);
                    return new IpcResponse(true);
                case "shield_remove_rule":
                    var sdom = Deserialize<string>(req.Payload);
                    if (sdom != null) _backend.RemoveShieldCustomRule(sdom);
                    return new IpcResponse(true);
                case "shield_update_lists":
                    return Ok(_backend.UpdateShieldLists());
                case "shield_clear_stats":
                    _backend.ClearShieldStats();
                    return new IpcResponse(true);
                case "dns_apply_preset":
                    var dpid = Deserialize<string>(req.Payload);
                    return Ok(dpid != null ? _backend.ApplyDnsPreset(dpid) : new DnsApplyResult(false, "Invalid preset"));
                case "shield_test_domain":
                    var tdom = Deserialize<string>(req.Payload);
                    return Ok(_backend.TestShieldDomain(tdom ?? ""));
                case "shield_upsert_url":
                    var ur = Deserialize<UrlFilterRule>(req.Payload);
                    if (ur != null) _backend.UpsertUrlFilterRule(ur);
                    return new IpcResponse(true);
                case "shield_remove_url":
                    var uid = Deserialize<string>(req.Payload);
                    if (uid != null) _backend.RemoveUrlFilterRule(uid);
                    return new IpcResponse(true);
                case "shield_add_filter_url":
                    var af = Deserialize<AddCustomFilterUrlCmd>(req.Payload);
                    return Ok(af != null ? _backend.AddCustomFilterUrl(af.Name, af.Url, af.Category) : null);
                case "shield_remove_filter_url":
                    var rfid = Deserialize<string>(req.Payload);
                    if (rfid != null) _backend.RemoveCustomFilterUrl(rfid);
                    return new IpcResponse(true);
                case "shield_toggle_filter_url":
                    var tf = Deserialize<ToggleCustomFilterUrlCmd>(req.Payload);
                    if (tf != null) _backend.ToggleCustomFilterUrl(tf.Id, tf.Enabled);
                    return new IpcResponse(true);
                case "lan_scan":
                    return Ok(_backend.ScanLanDevices());
                case "lan_get":
                    return Ok(_backend.GetLanDevices());
                case "lan_trust":
                    var lt = Deserialize<SetLanTrustCmd>(req.Payload);
                    if (lt != null) _backend.SetLanDeviceTrust(lt.Mac, lt.CustomName, lt.Trusted);
                    return new IpcResponse(true);
                case "lan_wol":
                    var wolMac = Deserialize<string>(req.Payload);
                    return Ok(!string.IsNullOrEmpty(wolMac) && _backend.SendWakeOnLan(wolMac));
                case "wifi_scan":
                    return Ok(_backend.ScanWifiChannels());
                case "geo_map":
                    return Ok(_backend.GetGeoMapPoints());
                case "geo_block":
                    var gb = Deserialize<SetCountryBlockedCmd>(req.Payload);
                    if (gb != null) _backend.SetCountryBlocked(gb.Code, gb.Blocked);
                    return new IpcResponse(true);
                case "anomalies_get":
                    return Ok(_backend.GetAnomalies());
                case "anomalies_clear":
                    _backend.ClearAnomalies();
                    return new IpcResponse(true);
                case "auto_rules":
                    return Ok(_backend.GetAutomationRules());
                case "auto_upsert":
                    var ar = Deserialize<AutomationRule>(req.Payload);
                    if (ar != null) _backend.UpsertAutomationRule(ar);
                    return new IpcResponse(true);
                case "auto_remove":
                    var arid = Deserialize<string>(req.Payload);
                    if (arid != null) _backend.RemoveAutomationRule(arid);
                    return new IpcResponse(true);
                case "autopilot_get":
                    return Ok(_backend.GetAutopilotStatus());
                case "autopilot_set":
                    var ap = Deserialize<ConfigureAutopilotCmd>(req.Payload);
                    if (ap != null) _backend.ConfigureAutopilot(ap.GamingAutopilot, ap.SsidAutoProfile, ap.VpnKillSwitch);
                    return new IpcResponse(true);
                case "webhub_status":
                    return Ok(_backend.GetWebHubStatus());
                case "webhub_run":
                    bool wr = Deserialize<bool>(req.Payload);
                    return Ok(_backend.SetWebHubRunning(wr));
                case "webhub_add_file":
                    var wfp = Deserialize<string>(req.Payload);
                    return Ok(_backend.AddWebHubSharedFile(wfp ?? ""));
                case "webhub_remove_file":
                    var wfid = Deserialize<string>(req.Payload);
                    return Ok(_backend.RemoveWebHubSharedFile(wfid ?? ""));
                case "paranoia_set":
                    _backend.SetParanoiaMode(Deserialize<bool>(req.Payload));
                    return new IpcResponse(true);
                case "quota_upsert":
                    var q = Deserialize<AppQuotaRule>(req.Payload);
                    if (q != null) _backend.UpsertAppQuota(q);
                    return new IpcResponse(true);
                case "quota_remove":
                    var qapp = Deserialize<string>(req.Payload);
                    if (qapp != null) _backend.RemoveAppQuota(qapp);
                    return new IpcResponse(true);
                case "arp_check":
                    return Ok(_backend.CheckArpGuardNow());
                case "landns_status":
                    return Ok(_backend.GetLanDnsStatus());
                case "landns_run":
                    return Ok(_backend.SetLanDnsRunning(Deserialize<bool>(req.Payload)));
                case "shield_sync_ext":
                    return Ok(_backend.SyncBrowserExtension());
                case "maint_scan":
                    return Ok(_backend.ScanMaintenance());
                case "maint_clean_logs":
                    return Ok(_backend.CleanLegacyLogs());
                case "maint_optimize_db":
                    return Ok(_backend.OptimizeAndPruneDb(Deserialize<int>(req.Payload)));
                case "maint_self_check":
                    return Ok(_backend.RunSelfCheck());
                case "preset_apply":
                    return Ok(_backend.ApplyPresetPack(Deserialize<string>(req.Payload) ?? ""));
                case "preset_clear":
                    return Ok(_backend.ClearPresetPacks());
                case "snap_list":
                    return Ok(_backend.ListNetworkSnapshots());
                case "snap_create":
                    return Ok(_backend.CreateNetworkSnapshot(Deserialize<string>(req.Payload) ?? ""));
                case "snap_restore":
                    return Ok(_backend.RestoreNetworkSnapshot(Deserialize<string>(req.Payload) ?? ""));
                case "snap_delete":
                    var sdel = Deserialize<string>(req.Payload);
                    if (sdel != null) _backend.DeleteNetworkSnapshot(sdel);
                    return new IpcResponse(true);
                case "proxy_list":
                    return Ok(_backend.GetProxyRoutes());
                case "proxy_upsert":
                    var pr = Deserialize<ProxyRouteRule>(req.Payload);
                    if (pr != null) _backend.UpsertProxyRoute(pr);
                    return new IpcResponse(true);
                case "proxy_remove":
                    var prid = Deserialize<string>(req.Payload);
                    if (prid != null) _backend.RemoveProxyRoute(prid);
                    return new IpcResponse(true);
                case "proxy_pac_status":
                    return Ok(_backend.GetProxyPacStatus());
                case "proxy_pac_run":
                    return Ok(_backend.SetProxyPacRunning(Deserialize<bool>(req.Payload)));
                case "proxy_launch":
                    return Ok(_backend.LaunchProxyApp(Deserialize<string>(req.Payload) ?? ""));
                case "landns_upstream":
                    var ldu = Deserialize<SetLanDnsUpstreamCmd>(req.Payload);
                    return Ok(ldu != null ? _backend.SetLanDnsUpstream(ldu.Mode, ldu.DohUrl) : _backend.GetLanDnsStatus());
                case "wifi_signal_hist":
                    return Ok(_backend.GetWifiSignalHistory());
                case "fleet_get":
                    return Ok(_backend.GetLanFleetSnapshot());
                case "fleet_scan":
                    return Ok(_backend.TriggerLanFleetScan());
                case "fleet_export":
                    return Ok(_backend.ExportLanFleetSummary(Deserialize<string>(req.Payload) ?? ""));
                case "fleet_import_dir":
                    return Ok(_backend.ImportLanFleetDirectory(Deserialize<string>(req.Payload) ?? ""));
                default:
                    return new IpcResponse(false, Error: $"Unknown method: {req.Method}");
            }
        }
        catch (Exception ex)
        {
            return new IpcResponse(false, Error: ex.Message);
        }
    }

    private static IpcResponse Ok<T>(T value) =>
        new(true, JsonSerializer.Serialize(value, IpcProtocol.Json));

    private static T? Deserialize<T>(string? json) =>
        string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json, IpcProtocol.Json);

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _acceptTask?.Wait(1000); } catch { }
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();
}
