using System.Diagnostics;
using System.IO;
using System.Text;

namespace TrafficMonitor.Services.Net;

public sealed record InstalledBrowserInfo(string Name, string ExePath, string ExtensionsUrl);

/// <summary>
/// NetMeter Ad-Terminator v4.0 Browser Companion (Manifest V3 — Dual-Layer MAIN + ISOLATED + Service Worker + Popup):
/// - MAIN world (main_hunter.js):
///   1) YouTube SSAI / ytInitialPlayerResponse / youtubei/v1/player reklama kesuvchi + Anti-Adblock qotili.
///   2) HLS (.m3u8) & DASH (.mpd) server-side stitched unskippable video-reklama segment tozalagichi.
///   3) 0ms Scriptlet Defusers: google.ima (instant ALL_ADS_COMPLETED), PlayerJS/JWPlayer ad-config tozalagich,
///      Ya.Context.AdvManager (Yandex РСЯ), adsbygoogle, googletag, adfox, Prebid, FuckAdBlock/BlockAdBlock.
///   4) VAST/VPAID/VMAP 0ms empty XML javobi va window.open popunder/bukmeker blokeri.
/// - ISOLATED world (cosmetic.css + hunter.js):
///   1) Seek-Lock yoruvchi unskippable video-reklama 16x tezlatkich + auto-mute + auto-skip.
///   2) YouTube SponsorBlock (video ichidagi sponsor/promo/intro qismlarini avtomatik o'tkazish).
///   3) Shadow-DOM skaner (Yandex РСЯ / Direct), Anti-Adblock Wall Killer (blur/scroll qulfini ochish).
///   4) Interaktiv Element Zapper (istalgan bannerni 1 klik bilan doimiy yashirish) + sayt pauza rejimi.
/// - DNR rules.json: 5,000+ gacha avtomatik kompilyatsiya qilingan Global + MDH/RU + Video Pre-Roll qoidalari.
/// </summary>
public static class BrowserTerminatorService
{
    public const string ExtensionVersion = "4.0.0";
    public static string ExtensionDir => Path.Combine(AppPaths.DataDir, "terminator-extension");

    public static string EnsureExtensionGenerated(
        string? targetDir = null,
        ShieldConfig? config = null,
        List<UrlFilterRule>? urlRules = null,
        List<string>? customBlockedDomains = null,
        IEnumerable<string>? extraAdDomains = null)
    {
        string dir = targetDir ?? ExtensionDir;
        Directory.CreateDirectory(dir);
        var utf8NoBom = new UTF8Encoding(false);

        bool shieldEnabled = config?.Enabled ?? true;
        bool antiBanner = shieldEnabled && (config?.AntiBanner ?? true);
        bool sponsorBlock = shieldEnabled && (config?.SponsorBlockEnabled ?? true);
        bool safeSearch = shieldEnabled && (config?.SmartAntiPorn == true || config?.BlockAdult == true) && (config?.EnforceSafeSearch ?? true);

        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson, utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "rules.json"), shieldEnabled ? BuildDynamicRulesJson(urlRules, customBlockedDomains, extraAdDomains) : "[]\n", utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "bg.js"), BackgroundJs, utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "popup.html"), PopupHtml, utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "popup.js"), PopupJs, utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "cosmetic.css"), antiBanner ? CosmeticCss : "/* Anti-Banner paused */\n", utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "main_hunter.js"), BuildDynamicMainHunterJs(antiBanner), utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "hunter.js"), BuildDynamicHunterJs(antiBanner, safeSearch, sponsorBlock), utf8NoBom);
        return dir;
    }

    public static int CountGeneratedRules(string? targetDir = null)
    {
        try
        {
            string path = Path.Combine(targetDir ?? ExtensionDir, "rules.json");
            if (!File.Exists(path)) return 0;
            int cnt = 0;
            foreach (string line in File.ReadLines(path))
                if (line.Contains("\"urlFilter\"", StringComparison.Ordinal)) cnt++;
            return cnt;
        }
        catch { return 0; }
    }

    public static (bool Exists, string InstalledVersion, bool UpdateAvailable, string Path) CheckExtensionStatus(string? targetDir = null)
    {
        string dir = targetDir ?? ExtensionDir;
        string manifest = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifest)) return (false, "", true, dir);
        try
        {
            string json = File.ReadAllText(manifest);
            var m = System.Text.RegularExpressions.Regex.Match(json, "\"version\"\\s*:\\s*\"([^\"]+)\"");
            string ver = m.Success ? m.Groups[1].Value : "0.0.0";
            bool outdated = !string.Equals(ver, ExtensionVersion, StringComparison.OrdinalIgnoreCase);
            return (true, ver, outdated, dir);
        }
        catch { return (true, "?", true, dir); }
    }

    private static bool IsValidAsciiUrlFilter(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 220) return false;
        foreach (char c in s)
            if (c <= 0x20 || c >= 0x7F) return false;
        return true;
    }

    private static string BuildDynamicRulesJson(
        List<UrlFilterRule>? urlRules,
        List<string>? customBlockedDomains,
        IEnumerable<string>? extraAdDomains)
    {
        const int MaxStaticRules = 5000;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filters = new List<string>(512);

        void TryAdd(string raw)
        {
            if (filters.Count >= MaxStaticRules) return;
            string p = (raw ?? "").Trim();
            if (IsValidAsciiUrlFilter(p) && seen.Add(p))
                filters.Add(p);
        }

        string[] builtIn =
        {
            // Google / YouTube Ads & IMA
            "||doubleclick.net^", "||googlesyndication.com^", "||googleadservices.com^",
            "||imasdk.googleapis.com^", "||pubads.g.doubleclick.net^", "||securepubads.g.doubleclick.net^",
            "||pagead2.googlesyndication.com^", "||tpc.googlesyndication.com^", "||fundingchoicesmessages.google.com^",
            "||youtube.com/api/stats/ads", "||youtube.com/pagead/", "||youtube.com/ptracking",
            "||youtube.com/get_midroll_info", "||youtube.com/youtubei/v1/ad_break",
            "||youtube.com/api/stats/qoe?adformat=", "||ads.youtube.com^",
            // Yandex Direct / РСЯ / AdFox / Kinopoisk / Dzen Ads
            "||an.yandex.ru^", "||an.yandex.com^", "||an.yandex.uz^", "||an.yandex.kz^",
            "||yabs.yandex.ru^", "||yabs.yandex.com^", "||yabs.yandex.uz^", "||yabs.yandex.kz^",
            "||mc.yandex.ru^", "||mc.yandex.com^", "||mc.yandex.uz^", "||strm-rad.yandex.ru^",
            "||adfox.yandex.ru^", "||adfox.ru^", "||ads.adfox.ru^", "||awaps.yandex.ru^",
            "||awaps.yandex.net^", "||bs.yandex.ru^", "||bs-meta.yandex.ru^", "||kiks.yandex.ru^",
            "||yandexadexchange.net^", "||yandex.ru/clck/", "||yandex.ru/ads/", "||yandex.uz/ads/",
            "||yandex.ru/an/", "||yastatic.net/pcode/adfox/", "||yastatic.net/safeframe-bundles/",
            // VK / Mail.ru / MyTarget / Rambler / Rutube / Sber / CIS Ads
            "||vk.com/rtrg", "||ads.vk.com^", "||ad.mail.ru^", "||target.my.com^", "||r.mradx.net^",
            "||rs.mail.ru^", "||gpt.mail.ru^", "||top-fwz1.mail.ru^", "||ad.rambler.ru^",
            "||dsp-rambler.ru^", "||kraken.rambler.ru^", "||sync.rambler.ru^", "||sberads.ru^",
            "||ads.ozon.ru^", "||rtb.mts.ru^", "||ad.rutube.ru^", "||ads.rutube.ru^",
            "||relap.io^", "||smi2.ru^", "||24smi.info^", "||lentainform.com^", "||gnezdo.ru^",
            "||trafmag.com^", "||hybrid.ai^", "||directadvert.ru^", "||tizerlady.ru^",
            // Global Ad Networks & Teasers
            "||pugovka.cc^", "||mgid.com^", "||marketgid.com^", "||taboola.com^", "||outbrain.com^",
            "||criteo.com^", "||criteo.net^", "||adnxs.com^", "||pubmatic.com^", "||rubiconproject.com^",
            "||openx.net^", "||amazon-adsystem.com^", "||adform.net^", "||smartadserver.com^",
            "||rtbhouse.com^", "||teads.tv^", "||revcontent.com^", "||media.net^",
            // Popunder / Clickunder / Betting / Streaming Pre-Roll VAST/VPAID
            "||adsterra.com^", "||popads.net^", "||popcash.net^", "||propellerads.com^",
            "||exoclick.com^", "||exosrv.com^", "||realsrv.com^", "||magsrv.com^", "||tsyndicate.com^",
            "||adspyglass.com^", "||asg.vid^", "||clickadu.com^", "||hilltopads.net^", "||adcash.com^",
            "||rutarget.ru^", "||onetarget.ru^", "||ttarget.ru^", "||otm-r.com^", "||linkssp.ru^",
            "||adhigh.net^", "||admon.pro^", "||gonet-ads.com^", "||upravel.com^", "||bumlam.com^",
            "||adriver.ru^", "||weborama-tech.ru^", "||betweendigital.com^", "||betweenx.com^",
            "||buzzoola.com^", "||nativeroll.tv^", "||viqeo.tv^", "||videonow.ru^",
            "||uniontraff.com^", "||beseed.ru^", "||boeseed.com^", "||viboom.com^", "||seedr.com^",
            "||moevideo.biz^", "||videoroll.net^", "||vidigital.ru^", "||pladform.ru^",
            "||playstream.media^", "||adbetnet.com^", "||kcdn.click^", "||advombat.ru^",
            "||mixadvert.com^", "||advertur.ru^", "||redtram.com^", "||actionteaser.ru^",
            "||rtb-media.ru^", "||al-adtech.com^", "||soloway.ru^", "||segmento.ru^",
            // Anti-Adblock Detection Scripts
            "||getadmiral.com^", "||blockadblock.com^", "||fuckadblock.com^", "||adblockanalytics.com^",
            "||btloader.com^", "||error-report.com^",
            // URL Pattern Killers (VAST / VPAID / Pre-Roll / Mid-Roll / IMA)
            "*popunder*", "*clickunder*", "*/vast*", "*/vpaid*", "*/vmap*",
            "*/preroll*", "*/pre-roll*", "*/midroll*", "*/postroll*", "*/ima3.js*",
            "*/adtag*", "*/ad_tag*", "*/video_ad*", "*/videoad*", "*/prebid*"
        };

        foreach (string b in builtIn) TryAdd(b);

        if (urlRules != null)
        {
            foreach (var r in urlRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Pattern)))
                TryAdd(r.Pattern);
        }

        if (customBlockedDomains != null)
        {
            foreach (string dom in customBlockedDomains.Take(400))
            {
                string clean = DnsShieldEngine.NormalizeDomain(dom);
                // Rasmiy platformalar (youtube.com, google.com, telegram.org...) tasodifan brauzer DNR da butunlay bloklanib qolmasin
                if (!string.IsNullOrEmpty(clean) && !DnsShieldEngine.IsOfficialProtectedDomain(clean))
                    TryAdd($"||{clean}^");
            }
        }

        if (extraAdDomains != null)
        {
            foreach (string dom in extraAdDomains)
            {
                if (filters.Count >= MaxStaticRules) break;
                string clean = DnsShieldEngine.NormalizeDomain(dom);
                if (!string.IsNullOrEmpty(clean) && !DnsShieldEngine.IsOfficialProtectedDomain(clean))
                    TryAdd($"||{clean}^");
            }
        }

        var sb = new StringBuilder(filters.Count * 110);
        sb.AppendLine("[");
        for (int i = 0; i < filters.Count; i++)
        {
            string esc = filters[i].Replace("\\", "\\\\").Replace("\"", "\\\"");
            string comma = i + 1 < filters.Count ? "," : "";
            sb.AppendLine($"  {{ \"id\": {i + 1}, \"priority\": 2, \"action\": {{ \"type\": \"block\" }}, \"condition\": {{ \"urlFilter\": \"{esc}\" }} }}{comma}");
        }
        sb.AppendLine("]");
        return sb.ToString();
    }

    private static string BuildDynamicMainHunterJs(bool antiBanner) =>
        $"const NM_MAIN_ACTIVE = {(antiBanner ? "true" : "false")};\n" + MainHunterJs;

    private static string BuildDynamicHunterJs(bool antiBanner, bool safeSearch, bool sponsorBlock) =>
        $"const NM_ANTI_BANNER = {(antiBanner ? "true" : "false")};\n" +
        $"const NM_SAFE_SEARCH = {(safeSearch ? "true" : "false")};\n" +
        $"const NM_SPONSOR_BLOCK_DEFAULT = {(sponsorBlock ? "true" : "false")};\n" +
        HunterJs;

    public static List<InstalledBrowserInfo> DetectInstalledBrowsers()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        var candidates = new (string Name, string ExtUrl, string[] Paths)[]
        {
            ("Yandex Browser", "browser://extensions", new[]
            {
                Path.Combine(local, "Yandex", "YandexBrowser", "Application", "browser.exe"),
                Path.Combine(pf86, "Yandex", "YandexBrowser", "Application", "browser.exe"),
                Path.Combine(pf, "Yandex", "YandexBrowser", "Application", "browser.exe"),
            }),
            ("Google Chrome", "chrome://extensions", new[]
            {
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            }),
            ("Microsoft Edge", "edge://extensions", new[]
            {
                Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
            }),
            ("Brave", "brave://extensions", new[]
            {
                Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            }),
            ("Opera", "opera://extensions", new[]
            {
                Path.Combine(local, "Programs", "Opera", "opera.exe"),
                Path.Combine(local, "Programs", "Opera GX", "opera.exe"),
            }),
            ("Vivaldi", "vivaldi://extensions", new[]
            {
                Path.Combine(local, "Vivaldi", "Application", "vivaldi.exe"),
                Path.Combine(pf, "Vivaldi", "Application", "vivaldi.exe"),
            }),
        };

        var found = new List<InstalledBrowserInfo>();
        foreach (var c in candidates)
        {
            string? exe = c.Paths.FirstOrDefault(File.Exists);
            if (!string.IsNullOrEmpty(exe))
                found.Add(new InstalledBrowserInfo(c.Name, exe, c.ExtUrl));
        }
        return found;
    }

    public static void OpenExtensionFolder()
    {
        string dir = EnsureExtensionGenerated();
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
        catch { }
    }

    public static void OpenBrowserExtensionsPage(InstalledBrowserInfo browser)
    {
        EnsureExtensionGenerated();
        try
        {
            Process.Start(new ProcessStartInfo(browser.ExePath, browser.ExtensionsUrl) { UseShellExecute = false });
        }
        catch { }
    }

    private const string ManifestJson = """
{
  "manifest_version": 3,
  "name": "NetMeter Ad-Terminator v4",
  "version": "4.0.0",
  "description": "YouTube SSAI & SponsorBlock, HLS/M3U8 & VAST/IMA Pre-Roll Killer, Yandex Direct Shadow-DOM Blocker, Anti-Adblock Killer & Element Zapper.",
  "permissions": ["declarativeNetRequest", "storage", "activeTab"],
  "host_permissions": ["<all_urls>"],
  "background": {
    "service_worker": "bg.js"
  },
  "action": {
    "default_title": "NetMeter Ad-Terminator v4",
    "default_popup": "popup.html"
  },
  "declarative_net_request": {
    "rule_resources": [
      {
        "id": "terminator_rules",
        "enabled": true,
        "path": "rules.json"
      }
    ]
  },
  "content_scripts": [
    {
      "matches": ["<all_urls>"],
      "js": ["main_hunter.js"],
      "run_at": "document_start",
      "world": "MAIN",
      "all_frames": true
    },
    {
      "matches": ["<all_urls>"],
      "css": ["cosmetic.css"],
      "js": ["hunter.js"],
      "run_at": "document_start",
      "all_frames": true
    }
  ]
}
""";

    private const string BackgroundJs = """
'use strict';

const tabCounts = new Map();
const sponsorCache = new Map();

async function getTotalBlocked() {
  try {
    const res = await chrome.storage.local.get(['nmTotalBlocked']);
    return Number(res.nmTotalBlocked || 0);
  } catch {
    return 0;
  }
}

async function addBlocked(tabId, delta) {
  const d = Math.max(1, Number(delta || 1));
  if (typeof tabId === 'number' && tabId >= 0) {
    const next = (tabCounts.get(tabId) || 0) + d;
    tabCounts.set(tabId, next);
    try {
      chrome.action.setBadgeText({ tabId, text: next > 999 ? '999+' : String(next) });
      chrome.action.setBadgeBackgroundColor({ tabId, color: '#F43F5E' });
    } catch {}
  }
  try {
    const cur = await getTotalBlocked();
    await chrome.storage.local.set({ nmTotalBlocked: cur + d });
  } catch {}
}

chrome.tabs.onRemoved.addListener(tabId => tabCounts.delete(tabId));
chrome.tabs.onUpdated.addListener((tabId, info) => {
  if (info.status === 'loading') {
    tabCounts.set(tabId, 0);
    try { chrome.action.setBadgeText({ tabId, text: '' }); } catch {}
  }
});

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  if (!msg || typeof msg !== 'object') return false;

  if (msg.type === 'NM_AD_BLOCKED') {
    addBlocked(sender?.tab?.id ?? -1, msg.count || 1);
    sendResponse({ ok: true });
    return false;
  }

  if (msg.type === 'NM_GET_STATS') {
    const tabId = typeof msg.tabId === 'number' ? msg.tabId : (sender?.tab?.id ?? -1);
    getTotalBlocked().then(total => {
      sendResponse({ tabBlocked: tabCounts.get(tabId) || 0, totalBlocked: total });
    });
    return true;
  }

  if (msg.type === 'NM_SPONSOR_QUERY' && typeof msg.videoId === 'string') {
    const vid = msg.videoId.replace(/[^a-zA-Z0-9_-]/g, '');
    if (vid.length < 6 || vid.length > 20) {
      sendResponse({ segments: [] });
      return false;
    }
    if (sponsorCache.has(vid)) {
      sendResponse({ segments: sponsorCache.get(vid) });
      return false;
    }
    const url = `https://sponsor.ajay.app/api/skipSegments?videoID=${encodeURIComponent(vid)}&categories=${encodeURIComponent('["sponsor","selfpromo","interaction","intro"]')}`;
    fetch(url)
      .then(r => (r.ok ? r.json() : []))
      .then(arr => {
        const segs = Array.isArray(arr)
          ? arr
              .filter(s => Array.isArray(s.segment) && s.segment.length === 2)
              .map(s => ({ start: Number(s.segment[0]), end: Number(s.segment[1]), cat: String(s.category || 'sponsor') }))
          : [];
        if (sponsorCache.size > 120) sponsorCache.clear();
        sponsorCache.set(vid, segs);
        sendResponse({ segments: segs });
      })
      .catch(() => sendResponse({ segments: [] }));
    return true;
  }

  return false;
});
""";

    private const string PopupHtml = """
<!doctype html>
<html lang="uz">
<head>
<meta charset="utf-8" />
<title>NetMeter Ad-Terminator v4</title>
<style>
  * { box-sizing: border-box; margin: 0; padding: 0; font-family: 'Segoe UI', system-ui, sans-serif; }
  body { width: 310px; background: #0B0F19; color: #F1F5F9; padding: 14px; }
  .head { display: flex; align-items: center; justify-content: space-between; margin-bottom: 12px; }
  .brand { font-size: 14px; font-weight: 800; letter-spacing: 0.2px; }
  .ver { font-size: 10px; font-weight: 700; color: #FB7185; background: rgba(244,63,94,.16); padding: 2px 7px; border-radius: 6px; }
  .host { font-size: 11px; color: #94A3B8; margin-bottom: 10px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; margin-bottom: 10px; }
  .card { background: #141B2D; border: 1px solid rgba(148,163,184,.16); border-radius: 10px; padding: 10px; }
  .lbl { font-size: 10px; color: #94A3B8; margin-bottom: 3px; }
  .val { font-size: 20px; font-weight: 800; color: #F43F5E; font-variant-numeric: tabular-nums; }
  .val.ok { color: #34D399; }
  .pills { display: flex; flex-wrap: wrap; gap: 4px; margin-bottom: 11px; }
  .pill { font-size: 10px; font-weight: 600; color: #38BDF8; background: rgba(56,189,248,.12); padding: 2px 6px; border-radius: 5px; }
  .btn { width: 100%; padding: 8px 10px; border-radius: 8px; border: 1px solid rgba(148,163,184,.2); background: #1E293B; color: #F8FAFC; font-size: 12px; font-weight: 600; cursor: pointer; margin-bottom: 7px; text-align: left; display: flex; align-items: center; justify-content: space-between; }
  .btn:hover { background: #26354C; }
  .btn.primary { background: linear-gradient(135deg, #F43F5E, #E11D48); border-color: transparent; }
  .btn.primary:hover { filter: brightness(1.08); }
  .btn.paused { background: rgba(16,185,129,.16); border-color: #10B981; color: #34D399; }
  .row { display: flex; align-items: center; justify-content: space-between; padding: 7px 9px; background: #141B2D; border-radius: 8px; margin-bottom: 7px; font-size: 12px; }
  .note { font-size: 10.5px; color: #94A3B8; text-align: center; margin-top: 4px; min-height: 14px; }
</style>
</head>
<body>
  <div class="head">
    <div class="brand">🛡 NetMeter Ad-Terminator</div>
    <div class="ver">v4.0</div>
  </div>
  <div class="host" id="hostText">Sahifa aniqlanmoqda...</div>
  <div class="grid">
    <div class="card"><div class="lbl">Bu sahifada</div><div class="val" id="tabCnt">0</div></div>
    <div class="card"><div class="lbl">Jami bloklandi</div><div class="val ok" id="totCnt">0</div></div>
  </div>
  <div class="pills">
    <span class="pill">YouTube SSAI</span>
    <span class="pill">HLS/M3U8</span>
    <span class="pill">VAST/IMA 0ms</span>
    <span class="pill">Yandex РСЯ</span>
    <span class="pill">Anti-Adblock</span>
  </div>
  <button class="btn primary" id="zapperBtn"><span>🎯 Element Zapper (Bannerni yo‘q qilish)</span><span>›</span></button>
  <button class="btn" id="pauseBtn"><span id="pauseLbl">⏸ Ushbu saytda pauza</span><span id="pauseState">Faol</span></button>
  <div class="row">
    <span>⏭ YouTube SponsorBlock</span>
    <input type="checkbox" id="sbToggle" checked />
  </div>
  <button class="btn" id="clearZapBtn"><span>↩ Sayt Zapper qoidalarini tozalash</span><span id="zapCnt">0</span></button>
  <div class="note" id="note"></div>
  <script src="popup.js"></script>
</body>
</html>
""";

    private const string PopupJs = """
'use strict';

let activeTabId = -1;
let activeHost = '';

function setNote(t) {
  const el = document.getElementById('note');
  if (el) el.textContent = t;
}

async function init() {
  const tabs = await chrome.tabs.query({ active: true, currentWindow: true });
  const tab = tabs && tabs[0];
  activeTabId = tab?.id ?? -1;
  try {
    activeHost = tab?.url ? new URL(tab.url).hostname.toLowerCase() : '';
  } catch {
    activeHost = '';
  }
  document.getElementById('hostText').textContent = activeHost || 'Lokal / tizim sahifasi';

  chrome.runtime.sendMessage({ type: 'NM_GET_STATS', tabId: activeTabId }, res => {
    if (res) {
      document.getElementById('tabCnt').textContent = String(res.tabBlocked || 0);
      document.getElementById('totCnt').textContent = Number(res.totalBlocked || 0).toLocaleString();
    }
  });

  const st = await chrome.storage.local.get(['nmPausedHosts', 'nmZapperRules', 'nmSponsorBlock']);
  const paused = Array.isArray(st.nmPausedHosts) ? st.nmPausedHosts : [];
  const rules = (st.nmZapperRules && typeof st.nmZapperRules === 'object') ? st.nmZapperRules : {};
  const isPaused = activeHost && paused.includes(activeHost);
  updatePauseBtn(isPaused);

  const hostRules = activeHost && Array.isArray(rules[activeHost]) ? rules[activeHost] : [];
  document.getElementById('zapCnt').textContent = String(hostRules.length);

  const sb = document.getElementById('sbToggle');
  sb.checked = st.nmSponsorBlock !== false;
  sb.addEventListener('change', async () => {
    await chrome.storage.local.set({ nmSponsorBlock: sb.checked });
    setNote(sb.checked ? 'SponsorBlock yoqildi' : 'SponsorBlock o‘chirildi');
  });

  document.getElementById('zapperBtn').addEventListener('click', () => {
    if (activeTabId < 0) return;
    chrome.tabs.sendMessage(activeTabId, { type: 'NM_START_ZAPPER' }, () => {
      if (chrome.runtime.lastError) {
        setNote('Sahifani yangilab qayta urining');
      } else {
        window.close();
      }
    });
  });

  document.getElementById('pauseBtn').addEventListener('click', async () => {
    if (!activeHost) return;
    const cur = await chrome.storage.local.get(['nmPausedHosts']);
    let list = Array.isArray(cur.nmPausedHosts) ? cur.nmPausedHosts : [];
    const nowPaused = !list.includes(activeHost);
    if (nowPaused) list.push(activeHost);
    else list = list.filter(h => h !== activeHost);
    await chrome.storage.local.set({ nmPausedHosts: list });
    updatePauseBtn(nowPaused);
    if (activeTabId >= 0) chrome.tabs.reload(activeTabId);
  });

  document.getElementById('clearZapBtn').addEventListener('click', async () => {
    if (!activeHost) return;
    const cur = await chrome.storage.local.get(['nmZapperRules']);
    const map = (cur.nmZapperRules && typeof cur.nmZapperRules === 'object') ? cur.nmZapperRules : {};
    delete map[activeHost];
    await chrome.storage.local.set({ nmZapperRules: map });
    document.getElementById('zapCnt').textContent = '0';
    setNote('Qoidalar tozalandi');
    if (activeTabId >= 0) chrome.tabs.reload(activeTabId);
  });
}

function updatePauseBtn(isPaused) {
  const btn = document.getElementById('pauseBtn');
  const lbl = document.getElementById('pauseLbl');
  const state = document.getElementById('pauseState');
  if (isPaused) {
    btn.classList.add('paused');
    lbl.textContent = '▶ Saytda himoyani yoqish';
    state.textContent = 'Pauza';
  } else {
    btn.classList.remove('paused');
    lbl.textContent = '⏸ Ushbu saytda pauza';
    state.textContent = 'Faol';
  }
}

init();
""";

    private const string CosmeticCss = """
/* NetMeter Ad-Terminator v4 Cosmetic, Banner, Yandex РСЯ, Pre-Roll & Anti-Adblock Shield */
ins.adsbygoogle,
[id^="google_ads_"],
[id^="div-gpt-ad"],
[data-ad-slot],
[data-google-query-id],
[id*="yandex_rtb"],
[class*="yandex_rtb"],
[id*="adfox_"],
[class*="adfox"],
[id*="mgid_"],
[class*="mgid"],
[id*="begun_"],
.AdvBanner,
.serp-adv,
.direct-banner,
.yap-layout,
.ya-partner,
yatag,
[data-fast-name="direct"],
[data-bem*="direct"],
[class*="DirectBanner"],
[class*="ad-banner"],
[class*="ads-banner"],
[class*="banner-ad"],
[class*="bet-banner"],
[class*="teaser-block"],
[class*="tizer-block"],
[class*="ad-container"]:not(body):not(main),
[class*="ad-wrapper"]:not(body):not(main),
[class*="sticky-ad"],
[id*="sticky-ad"],
.adsbygoogle,
/* Streaming Pre-Roll / VAST / IMA / PlayerJS / JWPlayer Overlays */
.ima-ad-container,
#ima-ad-container,
.vjs-ad-overlay,
.jw-ad-media-container,
.jw-flag-ads .jw-media,
[class*="vast-blocker"],
[class*="preroll-overlay"],
[id*="preroll-ad"],
[class*="pjs_ad"],
iframe[src*="doubleclick.net"],
iframe[src*="googlesyndication.com"],
iframe[src*="adfox"],
iframe[src*="yabs.yandex"],
iframe[src*="an.yandex"],
iframe[src*="pugovka"],
iframe[src*="mgid.com"],
iframe[src*="popads"],
iframe[src*="exoclick"],
iframe[src*="adsterra"],
iframe[src*="videonow"],
iframe[src*="buzzoola"],
iframe[src*="nativeroll"],
iframe[src*="1xbet"],
iframe[src*="mostbet"],
iframe[src*="melbet"],
iframe[src*="pinup"],
/* YouTube Ads, Sponsored Cards & Anti-Adblock Walls */
ytd-ad-slot-renderer,
ytd-in-feed-ad-layout-renderer,
ytd-promoted-sparkles-web-renderer,
ytd-promoted-sparkles-text-search-renderer,
ytd-promoted-video-renderer,
ytd-banner-promo-renderer,
ytd-statement-banner-renderer,
ytd-display-ad-renderer,
ytd-compact-promoted-video-renderer,
ytd-action-companion-ad-renderer,
ytd-enforcement-message-view-model,
yt-mealbar-promo-renderer,
#masthead-ad,
#player-ads,
#offer-module,
.ytp-ad-overlay-container,
.ytp-ad-text-overlay,
.ytp-ad-module,
.ytp-ad-player-overlay-layout,
.ytp-suggested-action,
.video-ads {
  display: none !important;
  visibility: hidden !important;
  height: 0 !important;
  min-height: 0 !important;
  max-height: 0 !important;
  pointer-events: none !important;
}
""";

    private const string MainHunterJs = """
(() => {
  'use strict';
  if (typeof NM_MAIN_ACTIVE !== 'undefined' && !NM_MAIN_ACTIVE) return;

  const EMPTY_VAST = '<?xml version="1.0" encoding="UTF-8"?><VAST version="3.0"></VAST>';
  const isYouTube = /(^|\.)youtube\.com$/i.test(location.hostname);
  const vastUrlRx = /(\/vast|\/vpaid|\/vmap|preroll|pre-roll|midroll|postroll|ima3\.js|adtag|ad_tag|video_ad|videoad|yabs\.yandex|an\.yandex|strm-rad\.yandex|adfox|pubads\.g\.doubleclick|imasdk\.googleapis|buzzoola|nativeroll|videonow|viqeo|uniontraff|beseed|boeseed|viboom|moevideo|videoroll|vidigital|adbetnet|pugovka|exosrv|tsyndicate|adspyglass)/i;
  const badPopupRx = /(yabs\.yandex|an\.yandex|adfox|doubleclick|pugovka|1xbet|mostbet|melbet|pin-?up|betwinner|fonbet|parimatch|linebet|clickunder|popunder|mgid\.com|propellerads|adsterra|exoclick|popads|clickadu|hilltopads|adcash)/i;
  const hlsAdSegRx = /(doubleclick|googlesyndication|yabs\.yandex|an\.yandex|strm-rad\.yandex|adfox|buzzoola|nativeroll|videonow|pladform|stitched[-_]?ad|ad[-_]?segment|preroll|pre-roll|midroll|\/ads\/|\/ad_|1xbet|mostbet|melbet|betwinner|promo\.ts|advert)/i;

  function notifyBlocked(kind, count) {
    try { window.postMessage({ __nmAdBlocked: true, kind: kind || 'script', count: count || 1 }, '*'); } catch {}
  }

  // ---- 1) YouTube Deep SSAI & Anti-Adblock Object Scrubber ----
  function stripYouTubeAds(obj, depth) {
    if (!obj || typeof obj !== 'object' || (depth || 0) > 6) return obj;
    let hits = 0;
    if (Array.isArray(obj.adPlacements) && obj.adPlacements.length > 0) { obj.adPlacements = []; hits++; }
    if (Array.isArray(obj.playerAds) && obj.playerAds.length > 0) { obj.playerAds = []; hits++; }
    if (Array.isArray(obj.adSlots) && obj.adSlots.length > 0) { obj.adSlots = []; hits++; }
    if (obj.adBreakHeartbeatParams) { delete obj.adBreakHeartbeatParams; hits++; }
    if (obj.adThrottlingEnabled) { obj.adThrottlingEnabled = false; }
    if (obj.auxiliaryUi && obj.auxiliaryUi.messageRenderers && obj.auxiliaryUi.messageRenderers.enforcementMessageViewModel) {
      delete obj.auxiliaryUi.messageRenderers.enforcementMessageViewModel;
      hits++;
    }
    if (obj.playerResponse && typeof obj.playerResponse === 'object') {
      stripYouTubeAds(obj.playerResponse, (depth || 0) + 1);
    }
    if (hits > 0) notifyBlocked('yt-ssai', hits);
    return obj;
  }

  if (isYouTube) {
    try {
      let ytPlayerResp = window.ytInitialPlayerResponse;
      if (ytPlayerResp) stripYouTubeAds(ytPlayerResp, 0);
      Object.defineProperty(window, 'ytInitialPlayerResponse', {
        configurable: true,
        get() { return ytPlayerResp; },
        set(val) { ytPlayerResp = stripYouTubeAds(val, 0); }
      });
    } catch {}

    const origParse = JSON.parse;
    JSON.parse = function() {
      const data = origParse.apply(this, arguments);
      if (data && typeof data === 'object') stripYouTubeAds(data, 0);
      return data;
    };

    const origRespJson = Response.prototype.json;
    Response.prototype.json = function() {
      return origRespJson.apply(this, arguments).then(data => {
        if (data && typeof data === 'object') stripYouTubeAds(data, 0);
        return data;
      });
    };
  }

  // ---- 2) HLS (.m3u8) & DASH (.mpd) Server-Side Stitched Video-Ad Scrubber ----
  function scrubHlsPlaylist(text) {
    if (!text || !text.includes('#EXTM3U')) return text;
    const lines = text.split(/\r?\n/);
    const out = [];
    let inCueAd = false;
    let removed = 0;

    // 1-qadam: #EXT-X-CUE-OUT .. #EXT-X-CUE-IN va SCTE35 / Twitch / Yandex DATERANGE ad bloklari
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      const trim = line.trim();
      if (/^#EXT-X-CUE-OUT/i.test(trim) || (/^#EXT-X-DATERANGE:/i.test(trim) && /(SCTE35-OUT|twitch-stitched-ad|CLASS="[^"]*ad[^"]*"|X-TV-AD|YANDEX)/i.test(trim))) {
        inCueAd = true;
        removed++;
        continue;
      }
      if (/^#EXT-X-CUE-IN/i.test(trim)) {
        inCueAd = false;
        continue;
      }
      if (inCueAd) {
        if (/^#EXT-X-DISCONTINUITY/i.test(trim)) inCueAd = false;
        continue;
      }
      // 2-qadam: Yakka ad-CDN segmentini kesish (#EXTINF + keyingi ad-URI)
      if (/^#EXTINF:/i.test(trim) && i + 1 < lines.length && hlsAdSegRx.test(lines[i + 1])) {
        removed++;
        i++;
        continue;
      }
      if (!trim.startsWith('#') && hlsAdSegRx.test(trim)) {
        removed++;
        continue;
      }
      out.push(line);
    }

    if (removed > 0) notifyBlocked('hls-ad', removed);
    return removed > 0 ? out.join('\n') : text;
  }

  function scrubDashManifest(xml) {
    if (!xml || !xml.includes('<MPD')) return xml;
    let hits = 0;
    const cleaned = xml.replace(/<Period\b[^>]*\b(?:id|class)=["'][^"']*(?:ad|preroll|midroll|vast|sponsor|bumper)[^"']*["'][^>]*>[\s\S]*?<\/Period>/gi, () => {
      hits++;
      return '';
    });
    if (hits > 0) notifyBlocked('dash-ad', hits);
    return cleaned;
  }

  // ---- 3) 0ms Scriptlet Defusers (Google IMA, PlayerJS, JWPlayer, Yandex РСЯ, AdSense, Anti-Adblock) ----
  // 3a) Google IMA SDK instant-complete stub -> pleyer 0ms da asosiy videoni boshlaydi!
  function createImaStub() {
    const AdEventType = {
      ALL_ADS_COMPLETED: 'allAdsCompleted', CONTENT_RESUME_REQUESTED: 'contentResumeRequested',
      CONTENT_PAUSE_REQUESTED: 'contentPauseRequested', COMPLETE: 'complete', LOADED: 'loaded',
      STARTED: 'started', SKIPPED: 'skipped', USER_CLOSE: 'userClose'
    };
    const AdErrorEventType = { AD_ERROR: 'adError' };
    class FakeAdsManager {
      constructor() { this._ev = {}; }
      addEventListener(t, fn) { (this._ev[t] = this._ev[t] || []).push(fn); }
      removeEventListener() {}
      init() {}
      resize() {}
      setVolume() {}
      getVolume() { return 0; }
      destroy() {}
      stop() {}
      pause() {}
      resume() {}
      start() {
        notifyBlocked('ima-preroll', 1);
        const fire = t => (this._ev[t] || []).forEach(fn => { try { fn({ type: t, getAd: () => null }); } catch {} });
        setTimeout(() => { fire(AdEventType.CONTENT_RESUME_REQUESTED); fire(AdEventType.ALL_ADS_COMPLETED); }, 0);
      }
    }
    class FakeAdsLoader {
      constructor() { this._ev = {}; }
      addEventListener(t, fn) { (this._ev[t] = this._ev[t] || []).push(fn); }
      removeEventListener() {}
      contentComplete() {}
      destroy() {}
      getSettings() { return { setVpaidMode() {}, setLocale() {}, setAutoPlayAdBreaks() {}, setPlayerType() {}, setPlayerVersion() {} }; }
      requestAds() {
        notifyBlocked('ima-request', 1);
        const mgr = new FakeAdsManager();
        const ev = { getAdsManager: () => mgr };
        setTimeout(() => {
          (this._ev['adsManagerLoaded'] || []).forEach(fn => { try { fn(ev); } catch {} });
        }, 0);
      }
    }
    return {
      AdDisplayContainer: class { initialize() {} destroy() {} },
      AdsLoader: FakeAdsLoader,
      AdsRequest: class {},
      AdsRenderingSettings: class {},
      AdsManagerLoadedEvent: { Type: { ADS_MANAGER_LOADED: 'adsManagerLoaded' } },
      AdEvent: { Type: AdEventType },
      AdErrorEvent: { Type: AdErrorEventType },
      ViewMode: { NORMAL: 'normal', FULLSCREEN: 'fullscreen' },
      ImaSdkSettings: { VpaidMode: { DISABLED: 0, ENABLED: 1, INSECURE: 2 } },
      settings: { setVpaidMode() {}, setLocale() {}, setAutoPlayAdBreaks() {}, setDisableCustomPlaybackForIOS10Plus() {} }
    };
  }

  try {
    window.google = window.google || {};
    if (!window.google.ima) {
      const imaStub = createImaStub();
      Object.defineProperty(window.google, 'ima', {
        configurable: true,
        get() { return imaStub; },
        set() { notifyBlocked('ima-blocked', 1); }
      });
    }
  } catch {}

  // 3b) Yandex Direct / РСЯ (Ya.Context.AdvManager) & AdFox stub — Shadow-DOM bannerlar tug'ilmasdan o'ladi!
  try {
    const noopAdvMgr = {
      render() { notifyBlocked('yandex-rsy', 1); },
      renderWidget() { notifyBlocked('yandex-rsy', 1); },
      renderFeed() { notifyBlocked('yandex-rsy', 1); },
      destroy() {}
    };
    const yaCtx = { AdvManager: noopAdvMgr };
    window.Ya = window.Ya || {};
    Object.defineProperty(window.Ya, 'Context', {
      configurable: true,
      get() { return yaCtx; },
      set() { notifyBlocked('yandex-rsy', 1); }
    });
    window.Ya.adfoxCode = { create() { notifyBlocked('adfox', 1); }, createAdaptive() { notifyBlocked('adfox', 1); }, createScroll() { notifyBlocked('adfox', 1); } };
    window.yaContextCb = { push() { notifyBlocked('yandex-rsy', 1); return 0; } };
    window.yandexContextAsyncCallbacks = { push() { notifyBlocked('yandex-rsy', 1); return 0; } };
  } catch {}

  // 3c) PlayerJS & JWPlayer constructor config ad-scrubber (preroll/midroll/vast ni 0ms da olib tashlaydi)
  function stripPlayerAdConfig(cfg) {
    if (!cfg || typeof cfg !== 'object') return cfg;
    const keys = ['preroll', 'midroll', 'postroll', 'pauseroll', 'vast', 'vpaid', 'ad', 'ads', 'advertising', 'adtag', 'vast_url', 'preroll_url'];
    let hit = 0;
    for (const k of keys) {
      if (cfg[k]) { delete cfg[k]; hit++; }
    }
    if (hit > 0) notifyBlocked('player-cfg', hit);
    return cfg;
  }

  try {
    let realPlayerjs;
    Object.defineProperty(window, 'Playerjs', {
      configurable: true,
      get() { return realPlayerjs; },
      set(ctor) {
        if (typeof ctor === 'function') {
          realPlayerjs = function(cfg) { return new ctor(stripPlayerAdConfig(cfg)); };
          realPlayerjs.prototype = ctor.prototype;
        } else {
          realPlayerjs = ctor;
        }
      }
    });
  } catch {}

  // 3d) Anti-Adblock detector defusers
  try {
    window.canRunAds = true;
    window.isAdBlockActive = false;
    window.adblock = false;
    window.adBlockDetected = false;
    window.adsbygoogle = window.adsbygoogle || { loaded: true, push() { notifyBlocked('adsense', 1); } };
    const noopFab = { on() { return this; }, onDetected() { return this; }, onNotDetected(fn) { try { if (typeof fn === 'function') fn(); } catch {} return this; }, check() { return false; }, setOption() { return this; } };
    window.fuckAdBlock = noopFab;
    window.blockAdBlock = noopFab;
    window.sniffAdBlock = noopFab;
  } catch {}

  // ---- 4) MAIN-world fetch() VAST / YouTube / HLS / DASH Interceptor ----
  const origFetch = window.fetch;
  if (typeof origFetch === 'function') {
    window.fetch = function(input, init) {
      let url = '';
      try { url = typeof input === 'string' ? input : (input && input.url ? input.url : ''); } catch {}

      if (url && vastUrlRx.test(url)) {
        notifyBlocked('vast-fetch', 1);
        return Promise.resolve(new Response(EMPTY_VAST, {
          status: 200,
          headers: { 'Content-Type': 'application/xml; charset=utf-8' }
        }));
      }

      if (isYouTube && /\/youtubei\/v1\/ad_break/i.test(url)) {
        notifyBlocked('yt-adbreak', 1);
        return Promise.resolve(new Response('{}', {
          status: 200,
          headers: { 'Content-Type': 'application/json; charset=utf-8' }
        }));
      }

      return origFetch.apply(this, arguments).then(async resp => {
        try {
          const rUrl = resp.url || url || '';
          const ct = (resp.headers && resp.headers.get('content-type') || '').toLowerCase();

          const makeHeaders = () => {
            const h = new Headers(resp.headers);
            h.delete('content-length');
            h.delete('content-encoding');
            return h;
          };

          // HLS (.m3u8) stitched ad scrubber
          if (ct.includes('mpegurl') || /\.m3u8(\?|$)/i.test(rUrl)) {
            const txt = await resp.clone().text();
            const clean = scrubHlsPlaylist(txt);
            if (clean !== txt) {
              return new Response(clean, { status: resp.status, statusText: resp.statusText, headers: makeHeaders() });
            }
          }
          // DASH (.mpd) ad period scrubber
          else if (ct.includes('dash+xml') || /\.mpd(\?|$)/i.test(rUrl)) {
            const xml = await resp.clone().text();
            const clean = scrubDashManifest(xml);
            if (clean !== xml) {
              return new Response(clean, { status: resp.status, statusText: resp.statusText, headers: makeHeaders() });
            }
          }
          // VAST XML fallback
          else if (ct.includes('xml') && /ad|vast|vmap|roll/i.test(rUrl)) {
            notifyBlocked('vast-xml', 1);
            return new Response(EMPTY_VAST, { status: 200, headers: { 'Content-Type': 'application/xml' } });
          }
          // YouTube player API JSON scrubber
          else if (isYouTube && /\/youtubei\/v1\/(player|next)/i.test(rUrl) && ct.includes('json')) {
            const data = await resp.clone().json();
            stripYouTubeAds(data, 0);
            return new Response(JSON.stringify(data), { status: resp.status, statusText: resp.statusText, headers: makeHeaders() });
          }
        } catch {}
        return resp;
      });
    };
  }

  // ---- 5) MAIN-world XMLHttpRequest VAST + HLS/DASH Interceptor ----
  const origOpen = XMLHttpRequest.prototype.open;
  const origSend = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.open = function(method, url) {
    this.__nmUrl = typeof url === 'string' ? url : String(url || '');
    return origOpen.apply(this, arguments);
  };
  XMLHttpRequest.prototype.send = function() {
    const u = this.__nmUrl || '';
    if (u && vastUrlRx.test(u)) {
      notifyBlocked('vast-xhr', 1);
      try {
        Object.defineProperty(this, 'status', { get: () => 200 });
        Object.defineProperty(this, 'readyState', { get: () => 4 });
        Object.defineProperty(this, 'responseText', { get: () => EMPTY_VAST });
        Object.defineProperty(this, 'response', { get: () => EMPTY_VAST });
        Object.defineProperty(this, 'responseXML', {
          get: () => new DOMParser().parseFromString(EMPTY_VAST, 'application/xml')
        });
        setTimeout(() => {
          try { this.onreadystatechange && this.onreadystatechange(); } catch {}
          try { this.onload && this.onload(); } catch {}
          try { this.dispatchEvent(new Event('load')); } catch {}
        }, 0);
        return;
      } catch {}
    }

    if (u && (/\.m3u8(\?|$)/i.test(u) || /\.mpd(\?|$)/i.test(u))) {
      this.addEventListener('readystatechange', () => {
        if (this.readyState === 4 && this.status === 200 && typeof this.responseText === 'string') {
          const orig = this.responseText;
          const clean = /\.m3u8(\?|$)/i.test(u) ? scrubHlsPlaylist(orig) : scrubDashManifest(orig);
          if (clean !== orig) {
            try {
              Object.defineProperty(this, 'responseText', { configurable: true, get: () => clean });
              Object.defineProperty(this, 'response', { configurable: true, get: () => clean });
            } catch {}
          }
        }
      });
    }
    return origSend.apply(this, arguments);
  };

  // ---- 6) MAIN-world window.open Popunder / Betting Tab-Hijack Killer ----
  const origWinOpen = window.open;
  window.open = function(url) {
    if (typeof url === 'string' && badPopupRx.test(url)) {
      notifyBlocked('popunder', 1);
      return null;
    }
    return origWinOpen.apply(this, arguments);
  };
})();
""";

    private const string HunterJs = """
(() => {
  'use strict';

  const host = (location.hostname || '').toLowerCase();

  // 0) Aqlli Anti-Porn: Google / Yandex / Bing SafeSearch majburiy qidiruv rejimi
  if (typeof NM_SAFE_SEARCH !== 'undefined' && NM_SAFE_SEARCH) {
    try {
      const u = new URL(location.href);
      if ((host.endsWith('google.com') || host.endsWith('google.ru') || host.endsWith('google.uz')) && u.pathname.startsWith('/search') && u.searchParams.get('safe') !== 'active') {
        u.searchParams.set('safe', 'active');
        location.replace(u.toString());
        return;
      }
      if ((host.endsWith('yandex.ru') || host.endsWith('yandex.com') || host.endsWith('yandex.uz') || host === 'ya.ru') && u.pathname.startsWith('/search') && u.searchParams.get('family') !== 'yes') {
        u.searchParams.set('family', 'yes');
        location.replace(u.toString());
        return;
      }
      if (host.endsWith('bing.com') && u.pathname.startsWith('/search') && u.searchParams.get('adlt') !== 'strict') {
        u.searchParams.set('adlt', 'strict');
        location.replace(u.toString());
        return;
      }
    } catch {}
  }

  if (typeof NM_ANTI_BANNER !== 'undefined' && !NM_ANTI_BANNER) return;

  // Native HTMLMediaElement currentTime setterini saqlab qolamiz (Seek-Lock aylanib o'tish uchun!)
  const nativeTimeDesc = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'currentTime');
  const setMediaTime = (v, t) => {
    try {
      if (nativeTimeDesc && nativeTimeDesc.set) nativeTimeDesc.set.call(v, t);
      else v.currentTime = t;
    } catch {}
  };

  let sitePaused = false;
  let sponsorBlockOn = typeof NM_SPONSOR_BLOCK_DEFAULT !== 'undefined' ? NM_SPONSOR_BLOCK_DEFAULT : true;

  function reportBlocked(count) {
    try { chrome.runtime.sendMessage({ type: 'NM_AD_BLOCKED', count: count || 1 }); } catch {}
  }

  window.addEventListener('message', ev => {
    if (ev.source === window && ev.data && ev.data.__nmAdBlocked) {
      reportBlocked(ev.data.count || 1);
    }
  });

  function showMiniToast(text) {
    try {
      let box = document.getElementById('__nm_toast');
      if (!box) {
        box = document.createElement('div');
        box.id = '__nm_toast';
        box.style.cssText = 'position:fixed;bottom:18px;right:18px;z-index:2147483646;background:rgba(11,15,25,.9);color:#F8FAFC;border:1px solid rgba(244,63,94,.55);padding:7px 12px;border-radius:10px;font:600 12px/1.3 Segoe UI,sans-serif;box-shadow:0 8px 24px rgba(0,0,0,.45);pointer-events:none;transition:opacity .25s';
        (document.body || document.documentElement).appendChild(box);
      }
      box.textContent = text;
      box.style.opacity = '1';
      clearTimeout(box.__tm);
      box.__tm = setTimeout(() => { box.style.opacity = '0'; }, 2200);
    } catch {}
  }

  function applyZapperCss(selectors) {
    if (!Array.isArray(selectors) || selectors.length === 0) return;
    let st = document.getElementById('__nm_zapper_style');
    if (!st) {
      st = document.createElement('style');
      st.id = '__nm_zapper_style';
      (document.head || document.documentElement).appendChild(st);
    }
    st.textContent = selectors.join(',\n') + ' { display: none !important; visibility: hidden !important; pointer-events: none !important; }';
  }

  // Storage dan sayt pauza + Zapper qoidalari + SponsorBlock sozlamalarini olish
  try {
    chrome.storage.local.get(['nmPausedHosts', 'nmZapperRules', 'nmSponsorBlock'], st => {
      if (st && Array.isArray(st.nmPausedHosts) && st.nmPausedHosts.includes(host)) {
        sitePaused = true;
        return;
      }
      if (st && typeof st.nmSponsorBlock === 'boolean') sponsorBlockOn = st.nmSponsorBlock;
      if (st && st.nmZapperRules && Array.isArray(st.nmZapperRules[host])) {
        applyZapperCss(st.nmZapperRules[host]);
      }
    });
  } catch {}

  const isYouTube = /(^|\.)youtube\.com$/i.test(host);
  const adVideoUrlRx = /(\/ad[s_/-]|preroll|pre-roll|midroll|vast|vpaid|promo\.mp4|bet|casino|1xbet|mostbet|melbet|pinup|yabs\.yandex|adfox|doubleclick|videonow|buzzoola|nativeroll|pladform)/i;
  const skipTextRx = /^(пропустить|пропустить рекламу|закрыть рекламу|skip|skip ad|skip ads|close ad|перейти к видео|o'tkazib yuborish)/i;
  const adBadgeRx = /^(реклама|промо|яндекс\s*директ|sponsored|advertisement|рекламный блок)$/i;
  const badHrefRx = /(yabs\.yandex|an\.yandex|adfox|doubleclick|pugovka|1xbet|mostbet|melbet|pin-?up|betwinner|clickunder|popunder|mgid\.com|propellerads|adsterra|exoclick)/i;
  const antiAdblockTextRx = /(отключите\s+блокировщик|disable\s+(your\s+)?ad\s*block|adblock\s+detected|ad\s*blocker\s+detected|turn\s+off\s+ad\s*block|рекламный\s+блокировщик|reklama\s+bloker)/i;

  // ---- 1) YouTube SponsorBlock (video ichidagi reklama/promo qismlarni avtomatik o'tkazish) ----
  let lastYtVid = '';
  let activeSponsorSegs = [];
  let lastSkippedKey = '';

  function checkYouTubeSponsorBlock(video) {
    if (!isYouTube || !sponsorBlockOn || !video) return;
    try {
      const vid = new URL(location.href).searchParams.get('v') || '';
      if (!vid) return;
      if (vid !== lastYtVid) {
        lastYtVid = vid;
        activeSponsorSegs = [];
        lastSkippedKey = '';
        chrome.runtime.sendMessage({ type: 'NM_SPONSOR_QUERY', videoId: vid }, res => {
          if (vid === lastYtVid && res && Array.isArray(res.segments)) {
            activeSponsorSegs = res.segments;
          }
        });
      }
      if (activeSponsorSegs.length === 0 || video.paused) return;
      const t = video.currentTime;
      for (const s of activeSponsorSegs) {
        if (t >= s.start && t < s.end - 0.4) {
          const key = `${vid}:${s.start}`;
          if (lastSkippedKey !== key) {
            lastSkippedKey = key;
            setMediaTime(video, s.end);
            reportBlocked(1);
            showMiniToast(`⏭ SponsorBlock (${s.cat}) o‘tkazildi`);
          }
          break;
        }
      }
    } catch {}
  }

  // ---- 2) YouTube + Universal Unskippable Pre-Roll Video Ad Terminator ----
  function huntVideoAds() {
    if (sitePaused) return;

    if (isYouTube) {
      const player = document.querySelector('.html5-video-player');
      const video = player ? player.querySelector('video') : document.querySelector('video');
      if (player && (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting'))) {
        if (video) {
          video.muted = true;
          if (isFinite(video.duration) && video.duration > 0) setMediaTime(video, video.duration);
          video.playbackRate = 16;
          reportBlocked(1);
        }
        const skip = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button-slot button');
        if (skip) skip.click();
      } else if (video) {
        checkYouTubeSponsorBlock(video);
      }

      const wall = document.querySelector('ytd-enforcement-message-view-model');
      if (wall) {
        (wall.closest('tp-yt-paper-dialog') || wall).remove();
        const backdrop = document.querySelector('tp-yt-iron-overlay-backdrop');
        if (backdrop) backdrop.remove();
        if (video && video.paused) video.play().catch(() => {});
        reportBlocked(1);
      }
      return;
    }

    // Barcha striming/kino/sport pleyerlaridagi (PlayerJS, Kodik, VideoJS, JWPlayer, VK, Rutube) unskippable reklamalarni yanchish
    const videos = document.querySelectorAll('video');
    for (let i = 0; i < videos.length; i++) {
      const v = videos[i];
      const src = (v.currentSrc || v.src || '');
      const inAdBox = !!v.closest('[class*="vast"], [class*="preroll"], [id*="preroll"], [class*="vjs-ad"], [class*="ad-player"], [class*="pjs_ad"], .ima-ad-container, .jw-flag-ads');
      const isShortAdMp4 = src && !src.startsWith('blob:') && !src.includes('.m3u8') && adVideoUrlRx.test(src);
      if ((inAdBox || isShortAdMp4) && !v.ended) {
        v.muted = true;
        try {
          if (isFinite(v.duration) && v.duration > 0 && v.duration < 180) {
            setMediaTime(v, v.duration);
          }
          v.playbackRate = 16;
          v.dispatchEvent(new Event('ended'));
          reportBlocked(1);
          showMiniToast('⚡ Video-reklama o‘tkazib yuborildi');
        } catch {}
      }
    }

    // "Пропустить через N сек" / "Skip Ad" tugmalarini blokdan ochib bosish
    const btns = document.querySelectorAll('button, [role="button"], [class*="skip"], [id*="skip"], [class*="vast"] div, [class*="preroll"] div');
    for (let i = 0; i < btns.length; i++) {
      const b = btns[i];
      const cls = (b.className || '').toString().toLowerCase();
      const txt = (b.textContent || '').trim();
      if (cls.includes('skip-ad') || cls.includes('ad-skip') || cls.includes('vast-skip') || (txt.length > 0 && txt.length <= 30 && skipTextRx.test(txt))) {
        try {
          b.disabled = false;
          b.style.pointerEvents = 'auto';
          b.style.display = 'block';
          b.click();
        } catch {}
      }
    }
  }

  // ---- 3) Shadow-DOM Piercing Scanner + Yandex РСЯ + Anti-Adblock Wall Killer ----
  function hideCard(el) {
    if (!el || el.__nmHidden) return;
    el.__nmHidden = true;
    el.style.setProperty('display', 'none', 'important');
    el.style.setProperty('height', '0', 'important');
    reportBlocked(1);
  }

  function scanRoot(root) {
    if (!root || !root.querySelectorAll) return;

    // 3a) "Реклама" / "Яндекс Директ" / "Sponsored" badge bilan kelgan kartalar
    const spans = root.querySelectorAll('span, div, a, small, yatag');
    for (let i = 0; i < spans.length; i++) {
      const el = spans[i];
      if (el.tagName === 'YATAG') { hideCard(el); continue; }
      if (el.childElementCount > 0) continue;
      const txt = (el.textContent || '').trim();
      if (txt.length >= 4 && txt.length <= 24 && adBadgeRx.test(txt)) {
        const card = el.closest('li.serp-item, article, [data-cid], [class*="Adv"], [class*="Banner"], [class*="Direct"], [class*="yandex_rtb"], [id*="yandex_rtb"]');
        if (card && card.offsetHeight < 560) hideCard(card);
      }
    }

    // 3b) Shadow-DOM ichidagi Yandex РСЯ bannerlarni tozalash
    const all = root.querySelectorAll('div, section, aside');
    for (let i = 0; i < Math.min(all.length, 260); i++) {
      const hostEl = all[i];
      if (hostEl.shadowRoot) {
        const stxt = (hostEl.shadowRoot.textContent || '');
        if (/(Яндекс\s*Директ|Реклама|erid:|direct\.yandex)/i.test(stxt) && hostEl.offsetHeight < 600) {
          hideCard(hostEl);
        } else {
          scanRoot(hostEl.shadowRoot);
        }
      }
    }
  }

  function sweepDom() {
    if (sitePaused) return;
    huntVideoAds();
    scanRoot(document);

    // Popunder havolalari va ko'rinmas ekran yopuvchi qopqonlar + Anti-Adblock devorlari
    const vw = window.innerWidth || 1280;
    const vh = window.innerHeight || 720;
    const els = document.querySelectorAll('a[target="_blank"], div[style*="z-index"], [class*="adblock"], [id*="adblock"], [class*="modal"], [role="dialog"]');
    let unlockedScroll = false;

    for (let i = 0; i < els.length; i++) {
      const el = els[i];
      if (el.id === '__nm_toast' || el.id === '__nm_zapper_bar') continue;
      if (el.tagName === 'A' && badHrefRx.test(el.href || '')) {
        const box = el.closest('div, section, aside');
        if (box && box.offsetHeight > 0 && box.offsetHeight < 420 && (box.innerText || '').trim().length < 180)
          hideCard(box);
        else
          hideCard(el);
        continue;
      }

      const cs = getComputedStyle(el);
      const z = parseInt(cs.zIndex, 10) || 0;
      const isOverlay = (cs.position === 'fixed' || cs.position === 'absolute') && z >= 900;
      if (!isOverlay) continue;

      const r = el.getBoundingClientRect();
      const coversScreen = r.width >= vw * 0.55 && r.height >= vh * 0.45;
      const text = (el.innerText || '').trim();

      // Ko'rinmas clickjacking qatlami
      if (coversScreen && z >= 9999 && text.length === 0 && (cs.opacity === '0' || cs.backgroundColor === 'rgba(0, 0, 0, 0)')) {
        el.remove();
        reportBlocked(1);
        continue;
      }

      // Anti-Adblock oynasi ("Отключите блокировщик" / "Disable AdBlock")
      if (text.length > 10 && text.length < 700 && antiAdblockTextRx.test(text)) {
        el.remove();
        unlockedScroll = true;
        reportBlocked(1);
      }
    }

    if (unlockedScroll) {
      document.documentElement.style.setProperty('overflow', 'auto', 'important');
      if (document.body) {
        document.body.style.setProperty('overflow', 'auto', 'important');
        document.body.style.setProperty('filter', 'none', 'important');
      }
      showMiniToast('🛡 Anti-Adblock oynasi olib tashlandi');
    }
  }

  // ---- 4) Interaktiv Element Zapper (Bannerni sichqoncha bilan ko'rsatib doimiy yo'q qilish) ----
  function buildCssSelector(el) {
    if (!el || el.nodeType !== 1) return '';
    if (el.id && /^[a-zA-Z][\w-]{1,50}$/.test(el.id)) return `#${CSS.escape(el.id)}`;
    const parts = [];
    let cur = el;
    for (let depth = 0; cur && cur.nodeType === 1 && cur !== document.body && depth < 4; depth++) {
      let part = cur.tagName.toLowerCase();
      if (cur.classList && cur.classList.length > 0) {
        const safeCls = Array.from(cur.classList).filter(c => /^[a-zA-Z][\w-]{1,40}$/.test(c)).slice(0, 2);
        if (safeCls.length > 0) part += '.' + safeCls.map(c => CSS.escape(c)).join('.');
      }
      parts.unshift(part);
      cur = cur.parentElement;
    }
    return parts.join(' > ');
  }

  let zapperActive = false;
  function startZapper() {
    if (zapperActive) return;
    zapperActive = true;

    const bar = document.createElement('div');
    bar.id = '__nm_zapper_bar';
    bar.textContent = '🎯 NetMeter Element Zapper: Yo‘q qilmoqchi bo‘lgan bannerni bosing (bekor qilish: ESC)';
    bar.style.cssText = 'position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:2147483647;background:#F43F5E;color:#fff;padding:8px 16px;border-radius:10px;font:700 12.5px/1.3 Segoe UI,sans-serif;box-shadow:0 10px 30px rgba(0,0,0,.5);pointer-events:none';
    document.documentElement.appendChild(bar);

    let prevEl = null;
    let prevOutline = '';

    function cleanup() {
      zapperActive = false;
      if (prevEl) prevEl.style.outline = prevOutline;
      bar.remove();
      document.removeEventListener('mousemove', onMove, true);
      document.removeEventListener('click', onClick, true);
      document.removeEventListener('keydown', onKey, true);
    }

    function onMove(e) {
      const target = e.target;
      if (!target || target === bar || target === document.body || target === document.documentElement) return;
      if (prevEl && prevEl !== target) prevEl.style.outline = prevOutline;
      prevEl = target;
      prevOutline = target.style.outline;
      target.style.outline = '3px solid #F43F5E';
    }

    function onClick(e) {
      e.preventDefault();
      e.stopPropagation();
      const target = e.target;
      if (target && target !== bar && target !== document.body && target !== document.documentElement) {
        const sel = buildCssSelector(target);
        target.style.setProperty('display', 'none', 'important');
        if (sel) {
          chrome.storage.local.get(['nmZapperRules'], st => {
            const map = (st && st.nmZapperRules && typeof st.nmZapperRules === 'object') ? st.nmZapperRules : {};
            const list = Array.isArray(map[host]) ? map[host] : [];
            if (!list.includes(sel)) list.push(sel);
            map[host] = list.slice(-50);
            chrome.storage.local.set({ nmZapperRules: map });
            applyZapperCss(map[host]);
          });
          reportBlocked(1);
          showMiniToast(`🎯 Banner doimiy yashirildi (${sel.slice(0, 32)})`);
        }
      }
      cleanup();
    }

    function onKey(e) {
      if (e.key === 'Escape') cleanup();
    }

    document.addEventListener('mousemove', onMove, true);
    document.addEventListener('click', onClick, true);
    document.addEventListener('keydown', onKey, true);
  }

  try {
    chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
      if (msg && msg.type === 'NM_START_ZAPPER') {
        startZapper();
        sendResponse({ ok: true });
      }
    });
  } catch {}

  let scheduled = false;
  const scheduleSweep = () => {
    if (scheduled || sitePaused) return;
    scheduled = true;
    requestAnimationFrame(() => {
      scheduled = false;
      try { sweepDom(); } catch {}
    });
  };

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', scheduleSweep, { once: true });
  } else {
    scheduleSweep();
  }

  const mo = new MutationObserver(scheduleSweep);
  mo.observe(document.documentElement, { childList: true, subtree: true });
  setInterval(huntVideoAds, 350);
})();
""";
}
