using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace TrafficMonitor.Services;

public sealed record UpdateInfo(string Version, string Url, string Notes, string? DownloadUrl = null);

/// <summary>GitHub Releases orqali yangi versiyani tekshiradi, installerni yuklaydi va avtomatik yangilaydi (SemVer).</summary>
public static class UpdateChecker
{
    public static string CurrentVersion
    {
        get
        {
            var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var v = asm.GetName().Version;
            return v == null ? "2.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        return Version.TryParse(s, out version!);
    }

    public static bool IsNewer(string currentRaw, string latestRaw) =>
        TryParseVersion(currentRaw, out var cur) &&
        TryParseVersion(latestRaw, out var lat) &&
        lat > cur;

    public static UpdateInfo? ParseReleaseJson(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            if (!IsNewer(currentVersion, tag)) return null;

            string? downloadUrl = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    string dl = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(dl)) continue;
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = dl;
                        if (name.Contains("Installer", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }
            }

            return new UpdateInfo(tag.TrimStart('v', 'V'), url, body, downloadUrl);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<UpdateInfo?> CheckAsync(string repo, string currentVersion, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/')) return null;
        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo.Trim()}/releases/latest");
            req.Headers.UserAgent.ParseAdd("NetMeter/2.0");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleaseJson(json, currentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (own) http.Dispose();
        }
    }

    /// <summary>Installer faylini atomar tarzda yuklab oladi (.tmp -> yakuniy fayl).</summary>
    public static async Task<bool> DownloadInstallerAsync(string downloadUrl, string destPath, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl)) return false;
        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        string tmp = destPath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            req.Headers.UserAgent.ParseAdd("NetMeter/2.0");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(tmp))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            if (new FileInfo(tmp).Length < 1024 * 1024) // noto'g'ri/bo'sh HTML javobdan himoya
            {
                try { File.Delete(tmp); } catch { }
                return false;
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmp, destPath);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or OperationCanceledException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
        finally
        {
            if (own) http.Dispose();
        }
    }

    /// <summary>Installerni alohida detach jarayonda silent rejimda ishga tushiradi (xizmat to'xtaganda ham davom etadi).</summary>
    public static bool LaunchInstallerSilent(string installerPath)
    {
        if (!File.Exists(installerPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c start \"\" \"{installerPath}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
