using System.Diagnostics;
using System.IO;
using System.Text;

namespace TrafficMonitor.Services.Net;

public sealed record InstalledBrowserInfo(string Name, string ExePath, string ExtensionsUrl);

/// <summary>
/// NetMeter Ad-Terminator Browser Companion (Manifest V3 — MAIN + ISOLATED dual-layer):
/// - MAIN world (main_hunter.js): Translyatsiya/Video Pre-Roll VAST/VPAID/VMAP/IMA XML larni 0ms da bo'sh VAST ga
///   almashtiradi, YouTube adPlacements ni kesadi va haqiqiy window.open popunder tuzoqlarini to'sadi.
/// - ISOLATED world (cosmetic.css + hunter.js): Hardcode qilingan pre-roll video-reklamalarni 16x tezlatib
///   skip tugmasini avtomatik bosadi, Yandex Direct, bannerlar va SafeSearch ni nazorat qiladi.
/// </summary>
public static class BrowserTerminatorService
{
    public static string ExtensionDir => Path.Combine(AppPaths.DataDir, "terminator-extension");

    public static string EnsureExtensionGenerated(
        string? targetDir = null,
        ShieldConfig? config = null,
        List<UrlFilterRule>? urlRules = null,
        List<string>? customBlockedDomains = null)
    {
        string dir = targetDir ?? ExtensionDir;
        Directory.CreateDirectory(dir);
        var utf8NoBom = new UTF8Encoding(false);

        bool antiBanner = config?.AntiBanner ?? true;
        bool safeSearch = (config?.SmartAntiPorn == true || config?.BlockAdult == true) && (config?.EnforceSafeSearch ?? true);

        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson, utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "rules.json"), BuildDynamicRulesJson(urlRules, customBlockedDomains), utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "cosmetic.css"), antiBanner ? CosmeticCss : "/* Anti-Banner paused */\n", utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "main_hunter.js"), BuildDynamicMainHunterJs(antiBanner), utf8NoBom);
        File.WriteAllText(Path.Combine(dir, "hunter.js"), BuildDynamicHunterJs(antiBanner, safeSearch), utf8NoBom);
        return dir;
    }

    private static string BuildDynamicRulesJson(List<UrlFilterRule>? urlRules, List<string>? customBlockedDomains)
    {
        var filters = new List<string>
        {
            "||doubleclick.net^", "||googlesyndication.com^", "||googleadservices.com^",
            "||imasdk.googleapis.com^", "||pubads.g.doubleclick.net^",
            "||an.yandex.ru^", "||yabs.yandex.ru^", "||mc.yandex.ru^", "||strm-rad.yandex.ru^",
            "||adfox.yandex.ru^", "||adfox.ru^", "||yandex.ru/clck/", "||yandex.ru/ads/",
            "||youtube.com/api/stats/ads", "||youtube.com/pagead/", "||youtube.com/ptracking",
            "||vk.com/rtrg", "||ad.mail.ru^", "||target.my.com^", "||r.mradx.net^",
            "||pugovka.cc^", "||mgid.com^", "||taboola.com^", "||outbrain.com^", "||criteo.com^",
            "||adsterra.com^", "||popads.net^", "||propellerads.com^", "||exoclick.com^",
            "||exosrv.com^", "||realsrv.com^", "||magsrv.com^", "||tsyndicate.com^",
            "||adspyglass.com^", "||rutarget.ru^", "||onetarget.ru^", "||otm-r.com^",
            "||adhigh.net^", "||admon.pro^", "||gonet-ads.com^", "||upravel.com^",
            "||adriver.ru^", "||weborama-tech.ru^", "||betweendigital.com^",
            "||buzzoola.com^", "||nativeroll.tv^", "||viqeo.tv^", "||videonow.ru^",
            "||uniontraff.com^", "||beseed.ru^", "||boeseed.com^", "||viboom.com^",
            "||moevideo.biz^", "||videoroll.net^", "||vidigital.ru^", "||pladform.ru^",
            "||adbetnet.com^", "*popunder*", "*clickunder*", "*/vast*", "*/vpaid*",
            "*/vmap*", "*/preroll*", "*/pre-roll*", "*/midroll*", "*/ima3.js*"
        };

        if (urlRules != null)
        {
            foreach (var r in urlRules.Where(x => x.Enabled && !string.IsNullOrWhiteSpace(x.Pattern)))
            {
                string pat = r.Pattern.Trim();
                if (!filters.Contains(pat, StringComparer.OrdinalIgnoreCase))
                    filters.Add(pat);
            }
        }
        if (customBlockedDomains != null)
        {
            foreach (string dom in customBlockedDomains.Take(200))
            {
                string f = $"||{dom}^";
                if (!filters.Contains(f, StringComparer.OrdinalIgnoreCase))
                    filters.Add(f);
            }
        }

        var sb = new StringBuilder();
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

    private static string BuildDynamicHunterJs(bool antiBanner, bool safeSearch) =>
        $"const NM_ANTI_BANNER = {(antiBanner ? "true" : "false")};\nconst NM_SAFE_SEARCH = {(safeSearch ? "true" : "false")};\n" + HunterJs;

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
  "name": "NetMeter Ad-Terminator",
  "version": "3.3.0",
  "description": "Terminator AdBlocker: Streaming Pre-Roll VAST/VPAID killer, YouTube Ad-Skipper, Yandex Direct remover, popunder & SafeSearch shield.",
  "permissions": ["declarativeNetRequest"],
  "host_permissions": ["<all_urls>"],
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

    private const string CosmeticCss = """
/* NetMeter Ad-Terminator Cosmetic & Pre-Roll Shield */
ins.adsbygoogle,
[id^="google_ads_"],
[id^="div-gpt-ad"],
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
[class*="DirectBanner"],
[class*="ad-banner"],
[class*="ads-banner"],
[class*="banner-ad"],
[class*="bet-banner"],
[class*="teaser-block"],
[class*="tizer-block"],
.adsbygoogle,
/* Streaming Pre-Roll / VAST / IMA Overlays */
.ima-ad-container,
#ima-ad-container,
.vjs-ad-overlay,
.jw-ad-media-container,
[class*="vast-blocker"],
[class*="preroll-overlay"],
[id*="preroll-ad"],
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
/* YouTube Ads & Anti-Adblock */
ytd-ad-slot-renderer,
ytd-in-feed-ad-layout-renderer,
ytd-promoted-sparkles-web-renderer,
ytd-promoted-video-renderer,
ytd-banner-promo-renderer,
ytd-statement-banner-renderer,
ytd-enforcement-message-view-model,
#masthead-ad,
#player-ads,
.ytp-ad-overlay-container,
.ytp-ad-text-overlay,
.ytp-ad-module,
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
  const vastUrlRx = /(\/vast|\/vpaid|\/vmap|preroll|pre-roll|midroll|ima3\.js|adtag|ad_tag|video_ad|videoad|yabs\.yandex|an\.yandex|strm-rad\.yandex|adfox|pubads\.g\.doubleclick|imasdk\.googleapis|buzzoola|nativeroll|videonow|viqeo|uniontraff|beseed|boeseed|viboom|moevideo|videoroll|vidigital|adbetnet|pugovka|exosrv|tsyndicate|adspyglass)/i;
  const badPopupRx = /(yabs\.yandex|an\.yandex|adfox|doubleclick|pugovka|1xbet|mostbet|melbet|pin-?up|betwinner|fonbet|parimatch|linebet|clickunder|popunder|mgid\.com|propellerads|adsterra|exoclick|popads|clickadu|hilltopads|adcash)/i;

  // 1) MAIN-world fetch() VAST / VPAID / Pre-Roll XML tutuvchi -> 0ms da bo'sh VAST qaytarib translyatsiyani darhol boshlaydi!
  const origFetch = window.fetch;
  if (typeof origFetch === 'function') {
    window.fetch = function(input, init) {
      try {
        const url = typeof input === 'string' ? input : (input && input.url ? input.url : '');
        if (url && vastUrlRx.test(url)) {
          return Promise.resolve(new Response(EMPTY_VAST, {
            status: 200,
            headers: { 'Content-Type': 'application/xml; charset=utf-8' }
          }));
        }
      } catch {}
      return origFetch.apply(this, arguments).then(resp => {
        try {
          const ct = (resp.headers && resp.headers.get('content-type')) || '';
          if (ct.includes('xml') && resp.url && /ad|vast|vmap|roll/i.test(resp.url)) {
            return new Response(EMPTY_VAST, { status: 200, headers: { 'Content-Type': 'application/xml' } });
          }
        } catch {}
        return resp;
      });
    };
  }

  // 2) MAIN-world XMLHttpRequest VAST / Pre-Roll interceptor (PlayerJS, Video.js, JWPlayer, Clappr)
  const origOpen = XMLHttpRequest.prototype.open;
  const origSend = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.open = function(method, url) {
    this.__nmUrl = typeof url === 'string' ? url : String(url || '');
    return origOpen.apply(this, arguments);
  };
  XMLHttpRequest.prototype.send = function() {
    if (this.__nmUrl && vastUrlRx.test(this.__nmUrl)) {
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
    return origSend.apply(this, arguments);
  };

  // 3) YouTube JSON.parse adPlacements / playerAds tozalash
  if (/(^|\.)youtube\.com$/i.test(location.hostname)) {
    const origParse = JSON.parse;
    JSON.parse = function() {
      const data = origParse.apply(this, arguments);
      if (data && typeof data === 'object') {
        if (Array.isArray(data.adPlacements)) data.adPlacements = [];
        if (Array.isArray(data.playerAds)) data.playerAds = [];
        if (Array.isArray(data.adSlots)) data.adSlots = [];
      }
      return data;
    };
  }

  // 4) MAIN-world window.open popunder / betting tab-hijack blokeri
  const origWinOpen = window.open;
  window.open = function(url) {
    if (typeof url === 'string' && badPopupRx.test(url)) return null;
    return origWinOpen.apply(this, arguments);
  };
})();
""";

    private const string HunterJs = """
(() => {
  'use strict';

  // 0) Aqlli Anti-Porn: Google / Yandex / Bing SafeSearch majburiy qidiruv rejimi
  if (typeof NM_SAFE_SEARCH !== 'undefined' && NM_SAFE_SEARCH) {
    try {
      const h = location.hostname.toLowerCase();
      const u = new URL(location.href);
      if ((h.endsWith('google.com') || h.endsWith('google.ru') || h.endsWith('google.uz')) && u.pathname.startsWith('/search') && u.searchParams.get('safe') !== 'active') {
        u.searchParams.set('safe', 'active');
        location.replace(u.toString());
        return;
      }
      if ((h.endsWith('yandex.ru') || h.endsWith('yandex.com') || h.endsWith('yandex.uz') || h === 'ya.ru') && u.pathname.startsWith('/search') && u.searchParams.get('family') !== 'yes') {
        u.searchParams.set('family', 'yes');
        location.replace(u.toString());
        return;
      }
      if (h.endsWith('bing.com') && u.pathname.startsWith('/search') && u.searchParams.get('adlt') !== 'strict') {
        u.searchParams.set('adlt', 'strict');
        location.replace(u.toString());
        return;
      }
    } catch {}
  }

  if (typeof NM_ANTI_BANNER !== 'undefined' && !NM_ANTI_BANNER) return;

  const isYouTube = /(^|\.)youtube\.com$/i.test(location.hostname);
  const adVideoUrlRx = /(\/ad[s_/-]|preroll|pre-roll|vast|vpaid|promo\.mp4|bet|casino|1xbet|mostbet|melbet|pinup|yabs\.yandex|adfox|doubleclick|videonow|buzzoola|nativeroll)/i;
  const skipTextRx = /^(пропустить|пропустить рекламу|закрыть рекламу|skip|skip ad|skip ads|close ad|перейти к видео)/i;
  const adBadgeRx = /^(реклама|промо|яндекс\s*директ|sponsored|advertisement)$/i;
  const badHrefRx = /(yabs\.yandex|an\.yandex|adfox|doubleclick|pugovka|1xbet|mostbet|melbet|pin-?up|betwinner|clickunder|popunder|mgid\.com|propellerads|adsterra|exoclick)/i;

  // 1) YouTube + Universal Translyatsiya Pre-Roll Video Ad Terminator
  function huntVideoAds() {
    if (isYouTube) {
      const player = document.querySelector('.html5-video-player');
      if (player && (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting'))) {
        const video = player.querySelector('video');
        if (video) {
          video.muted = true;
          if (isFinite(video.duration) && video.duration > 0) video.currentTime = video.duration;
          video.playbackRate = 16;
        }
        const skip = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button-slot button');
        if (skip) skip.click();
      }
      const wall = document.querySelector('ytd-enforcement-message-view-model');
      if (wall) {
        (wall.closest('tp-yt-paper-dialog') || wall).remove();
        const backdrop = document.querySelector('tp-yt-iron-overlay-backdrop');
        if (backdrop) backdrop.remove();
        const v = document.querySelector('video');
        if (v && v.paused) v.play().catch(() => {});
      }
      return;
    }

    // Barcha striming/translyatsiya pleyerlaridagi (PlayerJS, VideoJS, JWPlayer, iframe) hardcode pre-roll videolarni yanchish
    const videos = document.querySelectorAll('video');
    for (let i = 0; i < videos.length; i++) {
      const v = videos[i];
      const src = (v.currentSrc || v.src || '');
      const inAdBox = !!v.closest('[class*="vast"], [class*="preroll"], [id*="preroll"], [class*="vjs-ad"], [class*="ad-player"], [class*="pjs_ad"], .ima-ad-container');
      const isShortAdMp4 = src && !src.startsWith('blob:') && !src.includes('.m3u8') && adVideoUrlRx.test(src);
      if ((inAdBox || isShortAdMp4) && !v.ended) {
        v.muted = true;
        try {
          if (isFinite(v.duration) && v.duration > 0 && v.duration < 120) {
            v.currentTime = v.duration;
          }
          v.playbackRate = 16;
          v.dispatchEvent(new Event('ended'));
        } catch {}
      }
    }

    // "Пропустить через N сек" / "Skip Ad" tugmalarini blokdan ochib avtomatik bosish
    const btns = document.querySelectorAll('button, [role="button"], [class*="skip"], [id*="skip"], [class*="vast"] div, [class*="preroll"] div');
    for (let i = 0; i < btns.length; i++) {
      const b = btns[i];
      const cls = (b.className || '').toString().toLowerCase();
      const txt = (b.textContent || '').trim();
      if (cls.includes('skip-ad') || cls.includes('ad-skip') || cls.includes('vast-skip') || (txt.length > 0 && txt.length <= 28 && skipTextRx.test(txt))) {
        try {
          b.disabled = false;
          b.style.pointerEvents = 'auto';
          b.click();
        } catch {}
      }
    }
  }

  // 2) Yandex Direct + Bo'sh reklama bloklari + Ko'rinmas Popunder tuzoqlari
  function sweepDom() {
    huntVideoAds();

    const spans = document.querySelectorAll('span, div, a, small');
    for (let i = 0; i < spans.length; i++) {
      const el = spans[i];
      if (el.childElementCount > 0) continue;
      const txt = (el.textContent || '').trim();
      if (txt.length >= 4 && txt.length <= 20 && adBadgeRx.test(txt)) {
        const card = el.closest('li.serp-item, article, [data-cid], [class*="Adv"], [class*="Banner"], [class*="Direct"]');
        if (card && card.offsetHeight < 520) {
          card.style.setProperty('display', 'none', 'important');
        }
      }
    }

    const fixedEls = document.querySelectorAll('a[target="_blank"], div[style*="z-index"]');
    const vw = window.innerWidth || 1280;
    const vh = window.innerHeight || 720;
    for (let i = 0; i < fixedEls.length; i++) {
      const el = fixedEls[i];
      if (el.tagName === 'A' && badHrefRx.test(el.href || '')) {
        const box = el.closest('div, section, aside');
        if (box && box.offsetHeight > 0 && box.offsetHeight < 420 && box.innerText.trim().length < 180) {
          box.style.setProperty('display', 'none', 'important');
        } else {
          el.style.setProperty('display', 'none', 'important');
        }
        continue;
      }
      const cs = getComputedStyle(el);
      const z = parseInt(cs.zIndex, 10);
      if ((cs.position === 'fixed' || cs.position === 'absolute') && z >= 9999) {
        const r = el.getBoundingClientRect();
        const coversScreen = r.width >= vw * 0.65 && r.height >= vh * 0.65;
        const looksEmpty = (el.innerText || '').trim().length === 0 && (cs.opacity === '0' || cs.backgroundColor === 'rgba(0, 0, 0, 0)');
        if (coversScreen && looksEmpty) el.remove();
      }
    }
  }

  let scheduled = false;
  const scheduleSweep = () => {
    if (scheduled) return;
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
