using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationTrigger
{
    DownloadFinished, // Tezlik Threshold (KB/s) dan past tushib 3 daqiqa tursa
    HighPing,         // Ping > Threshold (ms)
    DataPlanPercent,  // Oylik tarif >= Threshold (%)
    VpnDropped,       // VPN kutilmaganda uzilsa
    MeteredHotspot    // Telefon hotspotiga ulansa
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AutomationAction
{
    Notify,
    ProfileGaming,
    ProfileWork,
    ProfileStrict,
    ProfileNormal,
    EnableKillSwitch,
    SleepPc,
    ShutdownPc
}

public sealed class AutomationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public AutomationTrigger Trigger { get; set; } = AutomationTrigger.VpnDropped;
    public double Threshold { get; set; } = 80;
    public AutomationAction Action { get; set; } = AutomationAction.EnableKillSwitch;
    public bool Enabled { get; set; } = true;
    public DateTime? LastTriggeredUtc { get; set; }
}

public sealed class AutopilotStatus
{
    public bool GamingAutopilotEnabled { get; set; }
    public bool SsidAutoProfileEnabled { get; set; } = true;
    public bool VpnKillSwitchEnabled { get; set; }
    public string ActiveDetectedGameOrCall { get; set; } = "";
    public VpnStatusInfo Vpn { get; set; } = new(false, "", "", false, "");
}

/// <summary>
/// Aqlli Avtomatlashtirish (IF -> THEN), Gaming/Call Autopilot, SSID Auto-Profile va VPN Guard.
/// </summary>
public sealed class AutomationEngine
{
    private static readonly HashSet<string> GameAndCallProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "dota2", "VALORANT-Win64-Shipping", "TslGame", "FortniteClient-Win64-Shipping",
        "r5apex", "GTA5", "eldenring", "Overwatch", "League of Legends", "RainbowSix", "cod",
        "Zoom", "ms-teams", "Teams", "Discord"
    };

    private readonly NetMeterDb? _db;
    private readonly object _lock = new();
    private readonly List<AutomationRule> _rules = new();

    private bool _gamingAutopilot;
    private bool _ssidAutoProfile = true;
    private bool _vpnKillSwitch;
    private bool _wasVpnConnected;
    private bool _wasActiveDownload;
    private DateTime? _lowSpeedSinceUtc;
    private string _activeDetected = "";
    private VpnStatusInfo _lastVpn = new(false, "", "", false, "");

    public AutomationEngine(NetMeterDb? db = null) => _db = db;

    public List<AutomationRule> Rules { get { lock (_lock) return _rules.ToList(); } }

    public AutopilotStatus GetStatus()
    {
        lock (_lock)
        {
            return new AutopilotStatus
            {
                GamingAutopilotEnabled = _gamingAutopilot,
                SsidAutoProfileEnabled = _ssidAutoProfile,
                VpnKillSwitchEnabled = _vpnKillSwitch,
                ActiveDetectedGameOrCall = _activeDetected,
                Vpn = _lastVpn
            };
        }
    }

    public void ConfigureAutopilot(bool gamingAutopilot, bool ssidAutoProfile, bool vpnKillSwitch)
    {
        lock (_lock)
        {
            _gamingAutopilot = gamingAutopilot;
            _ssidAutoProfile = ssidAutoProfile;
            _vpnKillSwitch = vpnKillSwitch;
        }
        SaveMeta();
    }

    public void Load()
    {
        if (_db == null) return;
        try
        {
            _db.Query(conn =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT json FROM automation_rules;";
                    using var r = cmd.ExecuteReader();
                    lock (_lock)
                    {
                        _rules.Clear();
                        while (r.Read())
                        {
                            var rule = JsonSerializer.Deserialize<AutomationRule>(r.GetString(0), IpcProtocol.Json);
                            if (rule != null) _rules.Add(rule);
                        }
                    }
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT value FROM shield_meta WHERE key = 'autopilot';";
                    if (cmd.ExecuteScalar() is string j && !string.IsNullOrEmpty(j))
                    {
                        var st = JsonSerializer.Deserialize<AutopilotStatus>(j, IpcProtocol.Json);
                        if (st != null)
                        {
                            lock (_lock)
                            {
                                _gamingAutopilot = st.GamingAutopilotEnabled;
                                _ssidAutoProfile = st.SsidAutoProfileEnabled;
                                _vpnKillSwitch = st.VpnKillSwitchEnabled;
                            }
                        }
                    }
                }
                return 0;
            });
        }
        catch { }
    }

    public void Upsert(AutomationRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N")[..8];
        lock (_lock)
        {
            int idx = _rules.FindIndex(r => r.Id == rule.Id);
            if (idx >= 0) _rules[idx] = rule;
            else _rules.Add(rule);
        }
        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR REPLACE INTO automation_rules (id, json) VALUES ($i, $j);";
                    cmd.Parameters.AddWithValue("$i", rule.Id);
                    cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(rule, IpcProtocol.Json));
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
    }

    public void Remove(string id)
    {
        lock (_lock) _rules.RemoveAll(r => r.Id == id);
        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM automation_rules WHERE id = $i;";
                    cmd.Parameters.AddWithValue("$i", id);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
    }

    /// <summary>Har 5-10 soniyada shartlarni tekshirib bajarilishi kerak bo'lgan amallarni qaytaradi.</summary>
    public List<(AutomationRule Rule, AutomationAction Action, string Message)> Evaluate(
        double downBps, double planPercent, VpnStatusInfo vpn, DateTime utcNow)
    {
        var fired = new List<(AutomationRule, AutomationAction, string)>();
        bool vpnDropped;
        List<AutomationRule> snapshot;
        bool gamingOn, ssidOn, vpnKsOn;

        lock (_lock)
        {
            vpnDropped = _wasVpnConnected && !vpn.IsConnected;
            _wasVpnConnected = vpn.IsConnected;
            _lastVpn = vpn;

            if (downBps > 500 * 1024) { _wasActiveDownload = true; _lowSpeedSinceUtc = null; }
            else if (_wasActiveDownload && downBps < 50 * 1024)
            {
                _lowSpeedSinceUtc ??= utcNow;
            }

            gamingOn = _gamingAutopilot;
            ssidOn = _ssidAutoProfile;
            vpnKsOn = _vpnKillSwitch;
            snapshot = _rules.Where(r => r.Enabled).ToList();
        }

        // O'rnatilgan VPN Kill Switch himoyasi
        if (vpnKsOn && vpnDropped)
        {
            var r = new AutomationRule { Id = "vpn-ks", Name = "VPN Kill Switch", Trigger = AutomationTrigger.VpnDropped, Action = AutomationAction.EnableKillSwitch };
            fired.Add((r, AutomationAction.EnableKillSwitch, "VPN disconnected — Kill Switch activated"));
        }

        // O'rnatilgan Gaming/Call Autopilot
        if (gamingOn)
        {
            string detected = DetectRunningGameOrCall();
            string prev;
            lock (_lock) { prev = _activeDetected; _activeDetected = detected; }
            if (!string.IsNullOrEmpty(detected) && prev != detected)
            {
                var r = new AutomationRule { Id = "autopilot-game", Name = $"Autopilot ({detected})", Action = AutomationAction.ProfileGaming };
                fired.Add((r, AutomationAction.ProfileGaming, $"Gaming/Call detected: {detected}"));
            }
            else if (string.IsNullOrEmpty(detected) && !string.IsNullOrEmpty(prev))
            {
                var r = new AutomationRule { Id = "autopilot-norm", Name = "Autopilot Normal", Action = AutomationAction.ProfileNormal };
                fired.Add((r, AutomationAction.ProfileNormal, "Game/Call closed -> Normal profile"));
            }
        }

        // O'rnatilgan Hotspot Data Saver
        if (ssidOn && vpn.IsMetered)
        {
            var existing = snapshot.FirstOrDefault(x => x.Trigger == AutomationTrigger.MeteredHotspot);
            if (existing == null)
            {
                var r = new AutomationRule { Id = "ssid-saver", Name = "Hotspot Data Saver", Trigger = AutomationTrigger.MeteredHotspot, Action = AutomationAction.ProfileStrict };
                if (CanFire(r, utcNow, 30))
                    fired.Add((r, AutomationAction.ProfileStrict, $"Metered hotspot ({vpn.WifiSsid}) -> Strict Data Saver"));
            }
        }

        foreach (var rule in snapshot)
        {
            if (!CanFire(rule, utcNow, 15)) continue;
            bool match = rule.Trigger switch
            {
                AutomationTrigger.VpnDropped => vpnDropped,
                AutomationTrigger.MeteredHotspot => vpn.IsMetered,
                AutomationTrigger.DataPlanPercent => planPercent >= Math.Max(10, rule.Threshold),
                AutomationTrigger.DownloadFinished => _wasActiveDownload && _lowSpeedSinceUtc.HasValue && (utcNow - _lowSpeedSinceUtc.Value).TotalMinutes >= Math.Max(1, rule.Threshold),
                _ => false
            };

            if (match)
            {
                rule.LastTriggeredUtc = utcNow;
                if (rule.Trigger == AutomationTrigger.DownloadFinished) { _wasActiveDownload = false; _lowSpeedSinceUtc = null; }
                fired.Add((rule, rule.Action, $"Rule triggered: {rule.Name}"));
            }
        }

        return fired;
    }

    private static bool CanFire(AutomationRule r, DateTime utcNow, double cooldownMinutes) =>
        !r.LastTriggeredUtc.HasValue || (utcNow - r.LastTriggeredUtc.Value).TotalMinutes >= cooldownMinutes;

    public static string DetectRunningGameOrCall()
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (GameAndCallProcesses.Contains(p.ProcessName))
                        return p.ProcessName;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return "";
    }

    public static void ExecutePowerAction(AutomationAction action)
    {
        try
        {
            if (action == AutomationAction.SleepPc)
                Process.Start(new ProcessStartInfo("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0") { CreateNoWindow = true, UseShellExecute = false });
            else if (action == AutomationAction.ShutdownPc)
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 30 /c \"NetMeter Automation: Download finished\"") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch { }
    }

    private void SaveMeta()
    {
        if (_db == null) return;
        try
        {
            var st = GetStatus();
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO shield_meta (key, value) VALUES ('autopilot', $v);";
                cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(st, IpcProtocol.Json));
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }
}
