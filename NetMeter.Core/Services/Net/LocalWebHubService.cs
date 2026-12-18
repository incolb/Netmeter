using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record SharedDropFile(string Id, string FileName, string FullPath, long SizeBytes, DateTime AddedUtc);
public sealed record WebHubStatus(bool Running, string BaseUrl, string RemoteUrl, string AirDropUrl, string Token, int Port, List<SharedDropFile> SharedFiles, string LastError);

/// <summary>
/// Lokal Web & Mobil Masofaviy Boshqaruv + LAN AirDrop (PC <-> Telefon):
/// - Telefondan QR skaner qilib jonli tezlik, Shield, Kill Switch va Profillarni boshqarish.
/// - Wi-Fi orqali cheksiz hajmda fayl ulashish (PC -> Telefon va Telefon -> PC).
/// </summary>
public sealed class LocalWebHubService : IDisposable
{
    public const int DefaultPort = 47821;

    private readonly Func<BackendSnapshot> _getSnapshot;
    private readonly Action<bool> _setKillSwitch;
    private readonly Action<LimiterProfile> _applyProfile;
    private readonly Action<ProtectionLevel> _applyShieldLevel;
    private readonly Action<string, bool>? _blockApp;
    private readonly Action<string, long>? _limitApp;
    private readonly ConcurrentDictionary<string, SharedDropFile> _shared = new(StringComparer.OrdinalIgnoreCase);

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _token = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    private string _lastError = "";
    private string _boundHost = "127.0.0.1";

    public bool IsRunning => _listener?.IsListening == true;

    public LocalWebHubService(
        Func<BackendSnapshot> getSnapshot,
        Action<bool> setKillSwitch,
        Action<LimiterProfile> applyProfile,
        Action<ProtectionLevel> applyShieldLevel,
        Action<string, bool>? blockApp = null,
        Action<string, long>? limitApp = null)
    {
        _getSnapshot = getSnapshot;
        _setKillSwitch = setKillSwitch;
        _applyProfile = applyProfile;
        _applyShieldLevel = applyShieldLevel;
        _blockApp = blockApp;
        _limitApp = limitApp;
    }

    public WebHubStatus GetStatus()
    {
        string lanIp = GetLanIpv4() ?? _boundHost;
        string baseUrl = $"http://{lanIp}:{DefaultPort}";
        return new WebHubStatus(
            IsRunning,
            baseUrl,
            $"{baseUrl}/?t={_token}",
            $"{baseUrl}/drop?t={_token}",
            _token,
            DefaultPort,
            _shared.Values.OrderByDescending(f => f.AddedUtc).ToList(),
            _lastError);
    }

    public bool Start()
    {
        if (IsRunning) return true;
        _lastError = "";
        _token = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        string? lanIp = GetLanIpv4();
        string[] prefixes = lanIp != null
            ? new[] { $"http://+:{DefaultPort}/", $"http://{lanIp}:{DefaultPort}/", $"http://127.0.0.1:{DefaultPort}/" }
            : new[] { $"http://127.0.0.1:{DefaultPort}/" };

        foreach (string pref in prefixes)
        {
            var l = new HttpListener();
            try
            {
                l.Prefixes.Add(pref);
                l.Start();
                _listener = l;
                _boundHost = lanIp ?? "127.0.0.1";
                _cts = new CancellationTokenSource();
                _ = Task.Run(() => AcceptLoopAsync(l, _cts.Token));
                return true;
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                try { l.Close(); } catch { }
            }
        }
        return false;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    public SharedDropFile? AddSharedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var fi = new FileInfo(path);
        var item = new SharedDropFile(Guid.NewGuid().ToString("N")[..8], fi.Name, fi.FullName, fi.Length, DateTime.UtcNow);
        _shared[item.Id] = item;
        if (!IsRunning) Start();
        return item;
    }

    public void RemoveSharedFile(string id) => _shared.TryRemove(id, out _);

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(() => HandleRequestAsync(ctx), ct);
            }
            catch { break; }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var resp = ctx.Response;
        try
        {
            string tok = req.QueryString["t"] ?? req.Headers["X-NetMeter-Token"] ?? "";
            if (!string.Equals(tok, _token, StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 403;
                await WriteTextAsync(resp, "Forbidden — scan QR code in NetMeter", "text/plain");
                return;
            }

            string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path == "") path = "/";

            if (path == "/manifest.json")
            {
                string manifest = JsonSerializer.Serialize(new
                {
                    name = "NetMeter Remote",
                    short_name = "NetMeter",
                    display = "standalone",
                    background_color = "#090d16",
                    theme_color = "#090d16",
                    start_url = "/?t=" + _token
                });
                await WriteTextAsync(resp, manifest, "application/manifest+json; charset=utf-8");
            }
            else if (path == "/")
            {
                await WriteTextAsync(resp, BuildMobileDashboardHtml(_token), "text/html; charset=utf-8");
            }
            else if (path == "/drop")
            {
                await WriteTextAsync(resp, BuildAirDropHtml(_token, _shared.Values.ToList()), "text/html; charset=utf-8");
            }
            else if (path == "/api/status")
            {
                var snap = _getSnapshot();
                var dto = new
                {
                    down = Format.Speed(snap.DownBps, SpeedUnit.MBps),
                    up = Format.Speed(snap.UpBps, SpeedUnit.MBps),
                    downBps = snap.DownBps,
                    upBps = snap.UpBps,
                    todayDown = Format.Volume(snap.TodayDown, StatsUnit.GB),
                    todayUp = Format.Volume(snap.TodayUp, StatsUnit.GB),
                    killSwitch = snap.KillSwitch,
                    profile = snap.ActiveProfile.ToString(),
                    online = snap.IsOnline,
                    shieldOn = snap.Shield?.Enabled ?? false,
                    shieldBlocked = snap.Shield?.BlockedToday ?? 0,
                    liveApps = (snap.LiveApps ?? new()).Take(12).Select(a => new
                    {
                        name = a.Name,
                        related = a.Related ?? "",
                        down = Format.Speed(a.DownBps, SpeedUnit.MBps),
                        up = Format.Speed(a.UpBps, SpeedUnit.MBps),
                        blocked = a.Blocked,
                        limit = a.LimitText
                    }).ToList()
                };
                await WriteTextAsync(resp, JsonSerializer.Serialize(dto), "application/json; charset=utf-8");
            }
            else if (path == "/api/app/block" && req.HttpMethod == "POST")
            {
                string app = req.QueryString["app"] ?? "";
                bool on = req.QueryString["on"] == "1";
                if (!string.IsNullOrWhiteSpace(app)) _blockApp?.Invoke(app, on);
                await WriteTextAsync(resp, "{\"ok\":true}", "application/json");
            }
            else if (path == "/api/app/limit" && req.HttpMethod == "POST")
            {
                string app = req.QueryString["app"] ?? "";
                long.TryParse(req.QueryString["bps"], out long bps);
                if (!string.IsNullOrWhiteSpace(app)) _limitApp?.Invoke(app, bps);
                await WriteTextAsync(resp, "{\"ok\":true}", "application/json");
            }
            else if (path == "/api/killswitch" && req.HttpMethod == "POST")
            {
                bool on = req.QueryString["on"] == "1";
                _setKillSwitch(on);
                await WriteTextAsync(resp, "{\"ok\":true}", "application/json");
            }
            else if (path == "/api/profile" && req.HttpMethod == "POST")
            {
                if (Enum.TryParse<LimiterProfile>(req.QueryString["p"], true, out var prof))
                    _applyProfile(prof);
                await WriteTextAsync(resp, "{\"ok\":true}", "application/json");
            }
            else if (path == "/api/shield" && req.HttpMethod == "POST")
            {
                if (Enum.TryParse<ProtectionLevel>(req.QueryString["lvl"], true, out var lvl))
                    _applyShieldLevel(lvl);
                await WriteTextAsync(resp, "{\"ok\":true}", "application/json");
            }
            else if (path.StartsWith("/dl/"))
            {
                string id = path[4..];
                if (_shared.TryGetValue(id, out var item) && File.Exists(item.FullPath))
                {
                    resp.ContentType = "application/octet-stream";
                    resp.AddHeader("Content-Disposition", $"attachment; filename=\"{Uri.EscapeDataString(item.FileName)}\"");
                    resp.ContentLength64 = new FileInfo(item.FullPath).Length;
                    await using var fs = File.OpenRead(item.FullPath);
                    await fs.CopyToAsync(resp.OutputStream).ConfigureAwait(false);
                }
                else
                {
                    resp.StatusCode = 404;
                    await WriteTextAsync(resp, "File not found", "text/plain");
                }
            }
            else if (path == "/api/upload" && req.HttpMethod == "POST")
            {
                string rawName = Path.GetFileName(req.QueryString["name"] ?? $"phone-{DateTime.Now:HHmmss}.bin");
                string safeName = string.Join("_", rawName.Split(Path.GetInvalidFileNameChars()));
                string dlDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "NetMeter-AirDrop");
                Directory.CreateDirectory(dlDir);
                string dst = Path.Combine(dlDir, safeName);
                await using (var fs = File.Create(dst))
                    await req.InputStream.CopyToAsync(fs).ConfigureAwait(false);
                await WriteTextAsync(resp, JsonSerializer.Serialize(new { ok = true, saved = safeName }), "application/json");
            }
            else
            {
                resp.StatusCode = 404;
                await WriteTextAsync(resp, "Not found", "text/plain");
            }
        }
        catch { }
        finally { try { resp.OutputStream.Close(); } catch { } }
    }

    private static async Task WriteTextAsync(HttpListenerResponse resp, string text, string contentType)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        resp.ContentType = contentType;
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    public static string? GetLanIpv4()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var ip = ni.GetIPProperties().UnicastAddresses
                .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(u.Address))?.Address;
            if (ip != null) return ip.ToString();
        }
        return null;
    }

    private static string BuildMobileDashboardHtml(string t) => $$"""
<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<meta name="apple-mobile-web-app-capable" content="yes"><meta name="theme-color" content="#090d16">
<link rel="manifest" href="/manifest.json?t={{t}}">
<title>NetMeter Remote v2</title>
<style>
body{margin:0;font-family:-apple-system,Segoe UI,sans-serif;background:#090d16;color:#f8fafc;padding:16px}
.card{background:rgba(30,41,59,.65);border:1px solid rgba(148,163,184,.2);border-radius:16px;padding:14px;margin-bottom:12px}
.row{display:flex;justify-content:space-between;align-items:center;gap:8px}
.big{font-size:24px;font-weight:800}.down{color:#38bdf8}.up{color:#fb923c}.red{color:#f43f5e}.grn{color:#34d399}
.btn{border:1px solid rgba(148,163,184,.3);background:#1e293b;color:#fff;padding:9px 12px;border-radius:11px;font-weight:600;font-size:13px;cursor:pointer;flex:1}
.btn.sm{padding:5px 8px;font-size:11px;flex:none}.btn.danger{background:#991b1b;border-color:#ef4444}
.grid{display:grid;grid-template-columns:1fr 1fr;gap:8px;margin-top:8px}
.approw{display:flex;justify-content:space-between;align-items:center;padding:8px 0;border-bottom:1px solid rgba(148,163,184,.12);gap:6px}
canvas{width:100%;height:70px;display:block;margin-top:8px}
</style></head><body>
<div class="row" style="margin-bottom:12px"><h2 style="margin:0">⚡ NetMeter v2 PWA</h2><a href="/drop?t={{t}}" style="color:#38bdf8;text-decoration:none;font-weight:700">📁 AirDrop →</a></div>
<div class="card"><div class="row"><div><small>Download</small><div id="d" class="big down">0</div></div><div style="text-align:right"><small>Upload</small><div id="u" class="big up">0</div></div></div><canvas id="cv" width="320" height="70"></canvas></div>
<div class="card"><div class="row"><div><small>DNS Shield Blocked</small><div id="sh" class="big red">0</div></div><div style="text-align:right"><small>Profile</small><div id="pr" class="big grn">Normal</div></div></div></div>
<div class="card"><b>Quick Controls</b>
<div class="grid">
<button class="btn danger" onclick="cmd('/api/killswitch?on=1')">⛔ Kill Switch ON</button>
<button class="btn" onclick="cmd('/api/killswitch?on=0')">✅ Kill Switch OFF</button>
<button class="btn" onclick="cmd('/api/profile?p=Gaming')">🎮 Gaming</button>
<button class="btn" onclick="cmd('/api/profile?p=Normal')">⚡ Normal</button>
<button class="btn" onclick="cmd('/api/shield?lvl=Terminator')">🔴 Terminator</button>
<button class="btn" onclick="cmd('/api/shield?lvl=Family')">🟣 Anti-Porn</button>
</div></div>
<div class="card"><b>📊 Jonli jadval (Ilovalar)</b><div id="apps" style="margin-top:6px"><small>Yuklanmoqda...</small></div></div>
<script>
const T="{{t}}",hist=[];
function draw(){const c=cv.getContext('2d');c.clearRect(0,0,320,70);if(hist.length<2)return;const mx=Math.max(100000,...hist);c.beginPath();c.strokeStyle='#38bdf8';c.lineWidth=2;hist.forEach((v,i)=>{const x=i/(hist.length-1)*320,y=66-(v/mx)*60;i?c.lineTo(x,y):c.moveTo(x,y)});c.stroke();}
async function poll(){try{const r=await fetch('/api/status?t='+T);const j=await r.json();d.textContent=j.down;u.textContent=j.up;sh.textContent=j.shieldBlocked;pr.textContent=j.killSwitch?'KILL SWITCH':j.profile;hist.push(j.downBps||0);if(hist.length>40)hist.shift();draw();apps.innerHTML=(j.liveApps||[]).map(a=>`<div class="approw"><div><b>${a.name}</b><br><small style="color:#94a3b8">${a.related||''} · ↓${a.down} ↑${a.up}</small></div><div class="row"><button class="btn sm" onclick="cmd('/api/app/limit?app='+encodeURIComponent('${a.name}')+'&bps=1048576')">1M</button><button class="btn sm ${a.blocked?'':'danger'}" onclick="cmd('/api/app/block?app='+encodeURIComponent('${a.name}')+'&on=${a.blocked?0:1}')">${a.blocked?'Ochish':'Blok'}</button></div></div>`).join('')||'<small>Faol ilova yoq</small>';}catch(e){ } }
async function cmd(u){await fetch(u+'&t='+T,{method:'POST'});poll();}
poll();setInterval(poll,1500);
</script></body></html>
""";

    private static string BuildAirDropHtml(string t, List<SharedDropFile> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files)
        {
            string safe = WebUtility.HtmlEncode(f.FileName);
            sb.Append($"<div class='card row'><div><b>{safe}</b><br><small>{Format.Volume(f.SizeBytes, StatsUnit.MB)}</small></div><a class='btn' style='flex:none;text-decoration:none' href='/dl/{f.Id}?t={t}'>⬇ Download</a></div>");
        }
        if (files.Count == 0) sb.Append("<div class='card'><small>PC da fayl tashlang — shu yerda paydo bo'ladi.</small></div>");

        return $$"""
<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>NetMeter LAN AirDrop</title>
<style>
body{margin:0;font-family:-apple-system,Segoe UI,sans-serif;background:#090d16;color:#f8fafc;padding:18px}
.card{background:rgba(30,41,59,.65);border:1px solid rgba(148,163,184,.2);border-radius:16px;padding:16px;margin-bottom:12px}
.row{display:flex;justify-content:space-between;align-items:center;gap:10px}
.btn{border:1px solid #38bdf8;background:#0284c7;color:#fff;padding:10px 14px;border-radius:12px;font-weight:700;cursor:pointer}
</style></head><body>
<div class="row" style="margin-bottom:14px"><h2 style="margin:0">📁 LAN AirDrop</h2><a href="/?t={{t}}" style="color:#38bdf8;text-decoration:none;font-weight:700">← Remote</a></div>
<div class="card"><b>Telefondan PC ga yuborish:</b><br><br><input type="file" id="fi" style="width:100%;margin-bottom:10px"><button class="btn" onclick="up()" style="width:100%">⬆ PC ga yuklash</button><div id="st" style="margin-top:8px;color:#34d399"></div></div>
<h3>PC dan yuklab olish:</h3>
{{sb}}
<script>
async function up(){const f=fi.files[0];if(!f)return;st.textContent='Yuklanmoqda...';const r=await fetch('/api/upload?t={{t}}&name='+encodeURIComponent(f.name),{method:'POST',body:f});const j=await r.json();st.textContent=j.ok?'✓ Saqlandi: Downloads/NetMeter-AirDrop/'+j.saved:'Xato';}
</script></body></html>
""";
    }

    public void Dispose() => Stop();
}
