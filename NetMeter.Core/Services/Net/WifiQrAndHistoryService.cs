using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

public sealed record WifiSignalPoint(DateTime TimestampUtc, int SignalPercent, string Ssid, bool Connected);

/// <summary>
/// NetMeter 7.0 — Wi-Fi QR Ulashish (ISO/IEC Wi-Fi URI) &amp; 24 soatlik Signal Tarixi.
/// </summary>
public static class WifiQrService
{
    public static string BuildWifiQrPayload(string ssid, string password, string auth = "WPA", bool hidden = false)
    {
        static string Esc(string s) => (s ?? "")
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace(":", "\\:")
            .Replace("\"", "\\\"");

        string t = string.IsNullOrWhiteSpace(password) ? "nopass" : auth.Trim().ToUpperInvariant();
        if (t is not ("WPA" or "WEP" or "nopass")) t = "WPA";
        return $"WIFI:T:{t};S:{Esc(ssid)};P:{Esc(password)};H:{(hidden ? "true" : "false")};;";
    }

    public static (string Ssid, string Password, string Error) ReadCurrentWifiCredentials()
    {
        try
        {
            string ifaceOut = RunNetshUtf8("wlan show interfaces");
            var ssidMatch = Regex.Match(ifaceOut, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
            if (!ssidMatch.Success) return ("", "", "Faol Wi-Fi ulanish topilmadi.");
            string ssid = ssidMatch.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(ssid)) return ("", "", "SSID aniqlanmadi.");

            string safeSsid = ssid.Replace("\"", "").Replace("&", "").Replace("|", "").Replace("^", "");
            string profOut = RunNetshUtf8($"wlan show profile name=\"{safeSsid}\" key=clear");
            var keyMatch = Regex.Match(profOut, @"(?:Key Content|Содержимое ключа|Schlüsselinhalt|Contenu de la clé|Clave|Kalit tarkibi)\s*:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            string pass = keyMatch.Success ? keyMatch.Groups[1].Value.Trim() : "";
            return (ssid, pass, "");
        }
        catch (Exception ex)
        {
            return ("", "", ex.Message);
        }
    }

    public static (bool Connected, string Ssid, int SignalPercent) ReadCurrentWifiSignal()
    {
        try
        {
            string ifaceOut = RunNetshUtf8("wlan show interfaces");
            var stateMatch = Regex.Match(ifaceOut, @"^\s*(?:State|Состояние|Status|État)\s*:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            bool connected = stateMatch.Success &&
                (stateMatch.Groups[1].Value.Contains("connected", StringComparison.OrdinalIgnoreCase)
                 || stateMatch.Groups[1].Value.Contains("подключено", StringComparison.OrdinalIgnoreCase)
                 || stateMatch.Groups[1].Value.Contains("verbunden", StringComparison.OrdinalIgnoreCase)
                 || stateMatch.Groups[1].Value.Contains("connecté", StringComparison.OrdinalIgnoreCase));
            var ssidMatch = Regex.Match(ifaceOut, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
            string ssid = ssidMatch.Success ? ssidMatch.Groups[1].Value.Trim() : "";
            var sigMatch = Regex.Match(ifaceOut, @"^\s*(?:Signal|Сигнал)\s*:\s*(\d+)\s*%", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            int sig = sigMatch.Success && int.TryParse(sigMatch.Groups[1].Value, out int v) ? Math.Clamp(v, 0, 100) : 0;
            if (!connected && !string.IsNullOrEmpty(ssid) && sig > 0) connected = true;
            return (connected, ssid, connected ? sig : 0);
        }
        catch
        {
            return (false, "", 0);
        }
    }

    private static string RunNetshUtf8(string args)
    {
        // chcp 65001 majburlash orqali Rus/Nemis/Ingliz Windows OEM kodirovkalarida ham toza UTF-8 olamiz
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c chcp 65001>nul && netsh {args}")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        });
        if (p == null) return "";
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(3500);
        return output;
    }
}

public sealed class WifiSignalHistory
{
    private readonly NetMeterDb? _db;
    private readonly object _lock = new();
    private readonly List<WifiSignalPoint> _points = new();

    public WifiSignalHistory(NetMeterDb? db = null) => _db = db;

    public void Load()
    {
        if (_db == null) return;
        try
        {
            string cutoff = DateTime.UtcNow.AddHours(-24).ToString("O");
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT ts_utc, signal_pct, ssid, connected FROM wifi_signal_history WHERE ts_utc >= $c ORDER BY ts_utc ASC LIMIT 360;";
                cmd.Parameters.AddWithValue("$c", cutoff);
                using var r = cmd.ExecuteReader();
                lock (_lock)
                {
                    _points.Clear();
                    while (r.Read())
                    {
                        var dt = DateTime.TryParse(r.GetString(0), out var d) ? d : DateTime.UtcNow;
                        _points.Add(new WifiSignalPoint(dt, r.GetInt32(1), r.GetString(2), r.GetInt32(3) == 1));
                    }
                }
                return 0;
            });
        }
        catch { }
    }

    public void Record(int signalPercent, string ssid, bool connected, DateTime? utcNow = null)
    {
        var pt = new WifiSignalPoint(utcNow ?? DateTime.UtcNow, Math.Clamp(signalPercent, 0, 100), ssid ?? "", connected);
        lock (_lock)
        {
            _points.Add(pt);
            while (_points.Count > 360) _points.RemoveAt(0);
        }
        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT INTO wifi_signal_history (ts_utc, signal_pct, ssid, connected) VALUES ($t, $s, $n, $c);";
                    cmd.Parameters.AddWithValue("$t", pt.TimestampUtc.ToString("O"));
                    cmd.Parameters.AddWithValue("$s", pt.SignalPercent);
                    cmd.Parameters.AddWithValue("$n", pt.Ssid);
                    cmd.Parameters.AddWithValue("$c", pt.Connected ? 1 : 0);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
    }

    public List<WifiSignalPoint> Recent(int max = 120)
    {
        lock (_lock) return _points.TakeLast(max).ToList();
    }

    public int PruneOlderThan(int days = 30)
    {
        if (_db == null) return 0;
        try
        {
            string cutoff = DateTime.UtcNow.AddDays(-Math.Clamp(days, 1, 365)).ToString("O");
            int removed = 0;
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM wifi_signal_history WHERE ts_utc < $c;";
                cmd.Parameters.AddWithValue("$c", cutoff);
                removed = cmd.ExecuteNonQuery();
            });
            return removed;
        }
        catch { return 0; }
    }
}
