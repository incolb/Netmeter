using System.Diagnostics;
using System.IO;
using System.Text;

namespace TrafficMonitor.Services.Net;

public sealed record InstalledBrowserInfo(string Name, string ExePath, string ExtensionsUrl);

/// <summary>
/// NetMeter Ad-Terminator Browser Companion (Manifest V3):
/// Yandex Browser, Chrome, Edge, Brave, Opera va Vivaldi uchun
/// YouTube video-reklama, Yandex Direct, Popunder click-hijack va bo'sh reklama bloklarini
/// tozalaydigan lokal kengaytmani avtomatik yaratadi va boshqaradi.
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
        File.WriteAllText(Path.Combine(dir, "hunter.js"), BuildDynamicHunterJs(antiBanner, safeSearch), utf8NoBom);
        return dir;
    }

    private static string BuildDynamicRulesJson(List<UrlFilterRule>? urlRules, List<string>? customBlockedDomains)
    {
        var filters = new List<string>
        {
            "||doubleclick.net^", "||googlesyndication.com^", "||googleadservices.com^",
            "||an.yandex.ru^", "||yabs.yandex.ru^", "||mc.yandex.ru^",
            "||adfox.yandex.ru^", "||adfox.ru^", "||yandex.ru/clck/", "||yandex.ru/ads/",
            "||youtube.com/api/stats/ads", "||youtube.com/pagead/", "||youtube.com/ptracking",
            "||vk.com/rtrg", "||ad.mail.ru^", "||target.my.com^", "||pugovka.cc^",
            "||mgid.com^", "||taboola.com^", "||outbrain.com^", "||criteo.com^",
            "||adsterra.com^", "||popads.net^", "||propellerads.com^", "||exoclick.com^",
            "||rutarget.ru^", "||onetarget.ru^", "||otm-r.com^", "||adhigh.net^",
            "||admon.pro^", "||gonet-ads.com^", "||upravel.com^", "||adriver.ru^",
            "||weborama-tech.ru^", "||betweendigital.com^", "||buzzoola.com^",
            "*popunder*", "*clickunder*"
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

    private static string BuildDynamicHunterJs(bool antiBanner, bool safeSearch)
    {
        string header = $"const NM_ANTI_BANNER = {(antiBanner ? "true" : "false")};\nconst NM_SAFE_SEARCH = {(safeSearch ? "true" : "false")};\n";
        return header + HunterJs;
    }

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
  "version": "3.1.0",
  "description": "Ultra-strict cosmetic ad cleaner, YouTube Ad-Skipper, Yandex Direct remover, popunder & anti-adblock killer powered by NetMeter.",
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
      "css": ["cosmetic.css"],
      "js": ["hunter.js"],
      "run_at": "document_start",
      "all_frames": true
    }
  ]
}
""";

    private const string CosmeticCss = """
/* NetMeter Ad-Terminator Cosmetic Shield */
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

  // 1) YouTube Ad-Terminator: avtomatik reklama o'tkazish + anti-adblock tozalash
  const isYouTube = /(^|\.)youtube\.com$/i.test(location.hostname);
  function huntYouTube() {
    if (!isYouTube) return;
    const player = document.querySelector('.html5-video-player');
    if (player && (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting'))) {
      const video = player.querySelector('video');
      if (video) {
        video.muted = true;
        if (isFinite(video.duration) && video.duration > 0) {
          video.currentTime = video.duration;
        }
        video.playbackRate = 16;
      }
      const skip = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button-slot button');
      if (skip) skip.click();
    }
    const wall = document.querySelector('ytd-enforcement-message-view-model, tp-yt-paper-dialog ytd-enforcement-message-view-model');
    if (wall) {
      const dlg = wall.closest('tp-yt-paper-dialog') || wall;
      dlg.remove();
      const backdrop = document.querySelector('tp-yt-iron-overlay-backdrop');
      if (backdrop) backdrop.remove();
      const v = document.querySelector('video');
      if (v && v.paused) v.play().catch(() => {});
    }
  }

  // 2) Yandex Direct / First-Party Sponsored & Streaming Popunder Overlay Killer
  const adBadgeRx = /^(реклама|промо|яндекс\s*директ|sponsored|advertisement)$/i;
  const badHrefRx = /(yabs\.yandex|an\.yandex|adfox|doubleclick|pugovka|1xbet|mostbet|melbet|pin-?up|betwinner|clickunder|popunder|mgid\.com|propellerads|adsterra|exoclick)/i;

  function sweepDom() {
    huntYouTube();

    // Yandex qidiruv va sahifalaridagi "Реклама" yorliqli birinchi-tomon bloklari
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

    // Ko'rinmas to'liq ekranli click-hijack (popunder tuzoq) qoplamalarini yo'q qilish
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
        if (coversScreen && looksEmpty) {
          el.remove();
        }
      }
    }
  }

  // 3) Popunder window.open tuzoqlarini to'sish
  const origOpen = window.open;
  window.open = function(url, ...rest) {
    if (typeof url === 'string' && badHrefRx.test(url)) {
      return null;
    }
    return origOpen.call(this, url, ...rest);
  };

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
  if (isYouTube) setInterval(huntYouTube, 350);
})();
""";
}
