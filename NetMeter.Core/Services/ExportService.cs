using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>Statistika, faol ulanishlar va sozlamalarni CSV / JSON formatda eksport/import qilish.</summary>
public static class ExportService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string DailyUsageToCsv(IEnumerable<UsageRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Date,DownloadBytes,UploadBytes,TotalBytes");
        foreach (var r in rows)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd},{1},{2},{3}",
                r.Start, r.Down, r.Up, r.Total));
        return sb.ToString();
    }

    public static string ItemsToCsv(IEnumerable<UsageItem> items, string headerName = "Name")
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Escape(headerName)},DownloadBytes,UploadBytes,TotalBytes");
        foreach (var it in items)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}",
                Escape(it.Name), it.Down, it.Up, it.Total));
        return sb.ToString();
    }

    public static string ConnectionsToCsv(IEnumerable<ActiveConnection> conns)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Protocol,Process,PID,LocalAddress,LocalPort,RemoteAddress,RemotePort,State");
        foreach (var c in conns)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7}",
                Escape(c.Protocol), Escape(c.ProcessName), c.Pid,
                Escape(c.LocalAddress), c.LocalPort, Escape(c.RemoteAddress), c.RemotePort, Escape(c.State)));
        }
        return sb.ToString();
    }

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, JsonOpts);

    public static void ExportSettings(AppSettings settings, string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(filePath, JsonSerializer.Serialize(settings, JsonOpts), Encoding.UTF8);
    }

    public static AppSettings? ImportSettings(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath, Encoding.UTF8), JsonOpts);
        s?.Normalize();
        return s;
    }

    private static string Escape(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.IndexOfAny([',', '"', '\r', '\n']) < 0) return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
