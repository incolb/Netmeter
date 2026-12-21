using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ShieldMode
{
    Standard,
    Strict,
    Terminator
}

public readonly record struct HunterVerdict(bool IsThreat, int Score, string Reason);

/// <summary>
/// NetMeter Ad-Hunter Evristik Dvigateli:
/// Hech qanday statik ro'yxatda yo'q "zero-day", aylanuvchi (rotating) va tasodifiy subdomenli
/// reklama, RTB/SSP/DSP, popunder va treker domenlarini real vaqtda aniqlaydi va bloklaydi.
/// </summary>
public static class AdHunterHeuristics
{
    // Oddiy ishonchli xizmatlar uchun noto'g'ri bloklanishni (false-positive) oldini oluvchi himoya ro'yxati
    private static readonly HashSet<string> SafeParents = new(StringComparer.OrdinalIgnoreCase)
    {
        "google.com", "google.uz", "google.ru", "googleapis.com", "gstatic.com", "googleusercontent.com",
        "youtube.com", "youtu.be", "youtube-nocookie.com", "ytimg.com", "googlevideo.com", "ggpht.com",
        "github.com", "githubusercontent.com", "githubassets.com", "gitlab.com",
        "microsoft.com", "windowsupdate.com", "windows.com", "live.com", "office.com", "office365.com",
        "msftconnecttest.com", "msedge.net", "bing.com", "apple.com", "icloud.com", "mzstatic.com",
        "telegram.org", "t.me", "telesco.pe", "tdesktop.com", "whatsapp.com", "whatsapp.net", "discord.com",
        "discordapp.com", "discordapp.net", "discord.gg", "cloudflare.com", "chatgpt.com", "openai.com",
        "oaistatic.com", "anthropic.com", "claude.ai", "wikipedia.org", "wikimedia.org",
        "stackoverflow.com", "stackexchange.com", "steamcommunity.com", "steampowered.com",
        "steamstatic.com", "epicgames.com", "riotgames.com", "ea.com", "ubisoft.com", "battle.net",
        "yandex.ru", "yandex.com", "yandex.uz", "ya.ru", "yastatic.net", "mds.yandex.net",
        "mail.ru", "vk.com", "vk.me", "userapi.com", "mycdn.me", "ok.ru", "zoom.us", "spotify.com",
        "scdn.co", "netflix.com", "nflxvideo.net", "twitch.tv", "ttvnw.net", "jtvnw.net",
        "autodesk.com", "adobe.com", "figma.com", "notion.so", "canva.com", "dropbox.com", "linkedin.com",
        "amazonaws.com", "cloudfront.net", "akamaized.net", "fastly.net", "azureedge.net",
        "nuget.org", "npmjs.org", "pypi.org", "python.org", "dotnet.microsoft.com",
        "gov.uz", "edu.uz", "payme.uz", "click.uz", "uzum.uz", "uzum.market", "uztelecom.uz",
        "beeline.uz", "ucell.uz", "mobi.uz", "humo.uz", "uzcard.uz", "my.gov.uz", "soliq.uz",
        "kun.uz", "daryo.uz", "gazeta.uz", "olx.uz"
    };

    // Strict va Terminator rejimlarida aniq reklama/RTB/SSP subdomen nomlari
    private static readonly HashSet<string> StrongAdLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "ad", "ads", "adserver", "adservice", "adsystem", "adtech", "adclick", "adtrack", "adframe",
        "adfox", "adx", "adnxs", "adexchange", "adroll", "adcash", "adsterra", "adbetnet", "adhigh",
        "admon", "admatic", "adsp", "advert", "advertising", "adverts", "adv", "banners", "banner",
        "popunder", "popads", "popcash", "prebid", "pubads", "pagead", "pagead2", "rtb", "ssp", "dsp",
        "dmp", "clickunder", "teaser", "teasers", "tizer", "tizers", "outstream", "vast", "vpaid",
        "retarget", "retargeting", "telemetry", "pixel", "pixels", "px", "px1", "px2", "px3", "px4",
        "px5", "beacon", "beacons", "beacons2", "beacons3", "beacons4", "beacons5", "yabs", "awaps",
        "admanager", "adserving", "addelivery", "admedia", "adnetwork", "adzone", "adslot", "adunit"
    };

    // Faqat Terminator rejimida qo'shimcha qattiq kuzatuv/reklama subdomenlari
    private static readonly HashSet<string> TerminatorLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "sync", "track", "tracker", "tracking", "metrics", "metrica", "counter", "analytics",
        "bid", "bidder", "bids", "monetize", "aff", "affiliate", "clicks", "clicktrack", "imp",
        "impression", "impressions", "stat", "stats", "promo", "sponsored", "partner", "partners",
        "dmp-sync", "ad-sync", "cookie-sync", "cm", "match", "matchid", "usermatch", "pixel-sync"
    };

    private static readonly string[] StrongLabelPrefixes =
    {
        "rtb-", "ssp-", "dsp-", "dmp-", "ad-", "ads-", "banner-", "pop-", "popunder-",
        "adserver-", "adtrack-", "tracker-", "telemetry-", "clicktrack-", "pixel-",
        "beacons", "prebid-", "sync-", "yandex-dmp", "yandex-sync", "ssp_", "rtb_"
    };

    private static readonly string[] AdRootTokens =
    {
        "doubleclick", "googlesyndication", "googleadservices", "adbet", "popunder", "clickunder",
        "adsterra", "propellerads", "exoclick", "trafficjunky", "juicyads", "betweendigital",
        "rutarget", "onetarget", "ttarget", "gonet-ads", "linkssp", "rtbwave", "admatic",
        "adhigh", "admon", "weborama", "bumlam", "upravel", "aidata", "pugovka", "smartcallback",
        "otm-r", "mgid", "marketgid", "taboola", "outbrain", "criteo", "pubmatic", "rubiconproject",
        "smartadserver", "buzzoola", "nativeroll", "soloway", "segmento", "rtmark", "pushprofit",
        "tovarro", "idealmedia", "adfox", "adriver", "tizerlady", "directadvert", "adcash",
        "clickadu", "hilltopads", "plugrush", "richpush", "evadav", "pushground", "zeropark",
        "voluum", "al-adtech", "dynotech", "uuidksinc", "adcolony", "applovin", "unityads",
        "moatads", "adsafeprotected", "doubleverify", "scorecardresearch", "quantserve", "demdex"
    };

    private static readonly HashSet<string> ThrowawayAdTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cc", "top", "xyz", "pw", "club", "click", "bid", "cam", "icu", "buzz", "monster",
        "fun", "site", "online", "space", "pro", "cfd", "sbs", "cyou", "quest", "rest",
        "vip", "win", "loan", "men", "work", "date", "faith", "review", "stream", "trade",
        "racing", "gdn", "kim", "party", "science", "xin", "bar", "casa", "surf", "uno"
    };

    public static bool IsSafeParent(string domain)
    {
        if (SafeParents.Contains(domain)) return true;
        int dot = domain.IndexOf('.');
        while (dot > 0 && dot + 1 < domain.Length)
        {
            string parent = domain[(dot + 1)..];
            if (!parent.Contains('.')) break;
            if (SafeParents.Contains(parent)) return true;
            dot = domain.IndexOf('.', dot + 1);
        }
        return false;
    }

    /// <summary>Domenni tanlangan himoya rejimiga (Standard / Strict / Terminator) qarab evristik baholaydi.</summary>
    public static HunterVerdict Analyze(string normalizedDomain, ShieldMode mode)
    {
        if (mode == ShieldMode.Standard || string.IsNullOrEmpty(normalizedDomain))
            return new HunterVerdict(false, 0, "");

        string[] labels = normalizedDomain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2)
            return new HunterVerdict(false, 0, "");

        bool safeParent = IsSafeParent(normalizedDomain);
        string tld = labels[^1];
        string sld = labels[^2]; // Asosiy domen nomi (masalan "pugovka")
        int score = 0;
        string reason = "";

        // 1. Subdomen yorliqlari (oxirgi 2 ta qism — root/TLD dan oldingilari)
        for (int i = 0; i < labels.Length - 2; i++)
        {
            string lbl = labels[i];
            if (StrongAdLabels.Contains(lbl))
            {
                // Google/Yandex/Microsoft ichidagi aniq ads/telemetry/yabs/beacons subdomenlari ham tutiladi
                score = Math.Max(score, 85);
                reason = $"Hunter:AdLabel({lbl})";
                break;
            }
            foreach (string pref in StrongLabelPrefixes)
            {
                if (lbl.StartsWith(pref, StringComparison.OrdinalIgnoreCase))
                {
                    score = Math.Max(score, 80);
                    reason = $"Hunter:AdPrefix({pref.TrimEnd('-')})";
                    break;
                }
            }
            if (!safeParent && mode == ShieldMode.Terminator && TerminatorLabels.Contains(lbl))
            {
                score = Math.Max(score, 68);
                if (string.IsNullOrEmpty(reason)) reason = $"Hunter:Tracker({lbl})";
            }
        }

        // 2. Asosiy domen (SLD) ichida aniq reklama/RTB/popunder tokenlari
        if (!safeParent)
        {
            foreach (string tok in AdRootTokens)
            {
                if (sld.Contains(tok, StringComparison.OrdinalIgnoreCase))
                {
                    score = Math.Max(score, 90);
                    reason = $"Hunter:AdNet({tok})";
                    break;
                }
            }

            // Terminator: asosiy domen nomida aniq RTB/SSP/DSP/Ad/Popunder birikmalari
            if (mode == ShieldMode.Terminator && score < 60)
            {
                if ((sld.StartsWith("ad", StringComparison.OrdinalIgnoreCase) && (sld.EndsWith("net", StringComparison.OrdinalIgnoreCase) || sld.EndsWith("srv", StringComparison.OrdinalIgnoreCase) || sld.EndsWith("tech", StringComparison.OrdinalIgnoreCase) || sld.EndsWith("server", StringComparison.OrdinalIgnoreCase) || sld.EndsWith("click", StringComparison.OrdinalIgnoreCase)))
                    || sld.EndsWith("-ads", StringComparison.OrdinalIgnoreCase)
                    || sld.EndsWith("ads", StringComparison.OrdinalIgnoreCase) && sld.Length >= 6 && sld != "downloads" && sld != "uploads" && sld != "nomads" && sld != "threads" && sld != "spreads" && sld != "ballads" && sld != "salads" && sld != "keypads" && sld != "ipads"
                    || sld.Contains("popunder", StringComparison.OrdinalIgnoreCase)
                    || sld.Contains("clickunder", StringComparison.OrdinalIgnoreCase)
                    || sld.Contains("adserver", StringComparison.OrdinalIgnoreCase)
                    || sld.Contains("banner", StringComparison.OrdinalIgnoreCase))
                {
                    score = Math.Max(score, 65);
                    if (string.IsNullOrEmpty(reason)) reason = $"Hunter:AdRoot({sld})";
                }
            }

            // 3. Terminator DGA / Tasodifiy Popunder Subdomen Detektori (masalan: e56q9hur.pugovka.cc)
            if (mode == ShieldMode.Terminator && labels.Length >= 3 && score < 60)
            {
                string sub = labels[0];
                if (LooksLikeDgaSubdomain(sub))
                {
                    if (ThrowawayAdTlds.Contains(tld))
                    {
                        score = Math.Max(score, 76);
                        reason = $"Hunter:PopunderDGA(.{tld})";
                    }
                    else if (sub.Length >= 8 && DigitCount(sub) >= 3 && LetterCount(sub) >= 3 && !sub.StartsWith("cdn", StringComparison.OrdinalIgnoreCase) && !sub.StartsWith("img", StringComparison.OrdinalIgnoreCase) && !sub.StartsWith("static", StringComparison.OrdinalIgnoreCase))
                    {
                        score = Math.Max(score, 62);
                        reason = "Hunter:RandomSub";
                    }
                }
            }
        }

        int threshold = mode == ShieldMode.Terminator ? 60 : 75;
        return score >= threshold
            ? new HunterVerdict(true, score, reason)
            : new HunterVerdict(false, score, "");
    }

    private static bool LooksLikeDgaSubdomain(string sub)
    {
        if (sub.Length < 6 || sub.Length > 20) return false;
        int digits = 0, letters = 0, transitions = 0;
        bool prevDigit = char.IsDigit(sub[0]);
        foreach (char c in sub)
        {
            if (char.IsDigit(c)) { digits++; if (!prevDigit) { transitions++; prevDigit = true; } }
            else if (c is >= 'a' and <= 'z') { letters++; if (prevDigit) { transitions++; prevDigit = false; } }
            else return false; // chiziqcha bo'lsa odatda oddiy nom (masalan web-1)
        }
        // Raqam + harf aralash va kamida 2 marta almashgan (masalan e56q9hur: e->56->q->9->hur = 4 almashish)
        return digits >= 2 && letters >= 3 && transitions >= 2;
    }

    private static int DigitCount(string s) { int n = 0; foreach (char c in s) if (char.IsDigit(c)) n++; return n; }
    private static int LetterCount(string s) { int n = 0; foreach (char c in s) if (c is >= 'a' and <= 'z') n++; return n; }

    // -------- Aqlli Anti-Porn Evristikasi (Zero-day Adult / Porn / Cam / Hentai) --------

    private static readonly HashSet<string> AdultTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "xxx", "porn", "sex", "adult", "sexy", "cams"
    };

    private static readonly string[] AdultTokens =
    {
        "porn", "porno", "xvideo", "xnxx", "xhamster", "redtube", "youporn", "spankbang",
        "chaturbate", "stripchat", "bongacams", "livejasmin", "eporner", "brazzers", "bangbros",
        "naughtyamerica", "onlyfans", "hentai", "rule34", "nhentai", "hanime", "fakku", "javhd",
        "javmost", "milf", "bdsm", "fetish", "camgirl", "camsex", "sexcam", "livecam", "erotic",
        "erotica", "nudevista", "nudist", "playboy", "penthouse", "fakehub", "porntrex", "pornone",
        "txxx", "hclips", "upornia", "tubegalore", "gotporn", "sunporno", "drtuber", "nuvid",
        "fapello", "motherless", "sexvideo", "sexfilm", "sextube", "xxxvideo", "xxxtube",
        "escort", "cam4", "beeg", "tube8", "realitykings", "mofos", "tushy", "blacked", "vixen"
    };

    private static readonly string[] AdultSafeWords =
    {
        "essex", "sussex", "middlesex", "sextant", "sexton", "camera", "campus", "campaign", "cambridge"
    };

    /// <summary>Aqlli Anti-Porn: ro'yxatda yo'q yangi 18+/porno/cam/hentai domenlarini TLD va token orqali aniqlaydi.</summary>
    public static HunterVerdict AnalyzeAdult(string normalizedDomain)
    {
        if (string.IsNullOrEmpty(normalizedDomain) || IsSafeParent(normalizedDomain))
            return new HunterVerdict(false, 0, "");

        string[] labels = normalizedDomain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2) return new HunterVerdict(false, 0, "");

        string tld = labels[^1];
        if (AdultTlds.Contains(tld))
            return new HunterVerdict(true, 98, $"AntiPorn:TLD(.{tld})");

        foreach (string safe in AdultSafeWords)
            if (normalizedDomain.Contains(safe, StringComparison.OrdinalIgnoreCase))
                return new HunterVerdict(false, 0, "");

        for (int i = 0; i < labels.Length - 1; i++)
        {
            string lbl = labels[i];
            if (lbl is "xxx" or "sex" or "nsfw" or "r18" or "18plus")
                return new HunterVerdict(true, 95, $"AntiPorn:Label({lbl})");

            foreach (string tok in AdultTokens)
            {
                if (lbl.Contains(tok, StringComparison.OrdinalIgnoreCase))
                    return new HunterVerdict(true, 92, $"AntiPorn:Token({tok})");
            }
        }
        return new HunterVerdict(false, 0, "");
    }

    // -------- Qimor, Bukmeker, Kazino & Firibgarlik (Gambling & Scam) Zero-Day Evristikasi --------

    private static readonly HashSet<string> GamblingTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "bet", "casino", "poker", "lotto", "bingo"
    };

    private static readonly string[] GamblingAndScamTokens =
    {
        "1xbet", "mostbet", "melbet", "linebet", "pin-up", "pinup", "parimatch", "fonbet",
        "winline", "betwinner", "bet365", "betboom", "olimpbet", "ligastavok", "marathonbet",
        "betcity", "favbet", "leonbet", "1win", "vavada", "azino777", "azino888", "vulkan",
        "vulcan", "joycasino", "casinox", "casino-x", "roxcasino", "freshcasino", "solcasino",
        "jetcasino", "playfortuna", "booi", "pokerstars", "ggpoker", "partypoker", "pokerdom",
        "888casino", "888sport", "unibet", "bwin", "williamhill", "ladbrokes", "paddypower",
        "draftkings", "fanduel", "bcgame", "roobet", "rollbit", "duelbits", "csgoroll",
        "csgoempire", "hellcase", "forcedrop", "casedrop", "skinclub", "key-drop",
        "kazino", "casino", "bukmeker", "stavka", "stavki", "jackpot", "roulette", "ruletka",
        "freespins", "superslot", "vulkanslot", "slots777", "gambling", "sportsbook",
        "phishing", "freerobux", "free-vbucks", "claim-airdrop", "wallet-verify", "seedphrase"
    };

    /// <summary>Qimor, bukmeker, kazino va firibgar/shubhali saytlarni zero-day (ko'zgu domenlar) bo'yicha aniqlaydi.</summary>
    public static HunterVerdict AnalyzeGamblingAndScam(string normalizedDomain)
    {
        if (string.IsNullOrEmpty(normalizedDomain) || IsSafeParent(normalizedDomain))
            return new HunterVerdict(false, 0, "");

        string[] labels = normalizedDomain.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2) return new HunterVerdict(false, 0, "");

        string tld = labels[^1];
        if (GamblingTlds.Contains(tld))
            return new HunterVerdict(true, 96, $"Gambling:TLD(.{tld})");

        for (int i = 0; i < labels.Length - 1; i++)
        {
            string lbl = labels[i];
            foreach (string tok in GamblingAndScamTokens)
            {
                if (lbl.Contains(tok, StringComparison.OrdinalIgnoreCase))
                    return new HunterVerdict(true, 94, $"GamblingScam:{tok}");
            }
        }
        return new HunterVerdict(false, 0, "");
    }

    /// <summary>Tezkor wildcard URL/Path pattern tekshiruvchi (masalan: */ads/*, *banner*, yandex.ru/clck/*).</summary>
    public static bool MatchesUrlPattern(string urlOrPath, string pattern)
    {
        if (string.IsNullOrWhiteSpace(urlOrPath) || string.IsNullOrWhiteSpace(pattern)) return false;
        string s = urlOrPath.ToLowerInvariant();
        string p = pattern.Trim().ToLowerInvariant();
        if (!p.Contains('*')) return s.Contains(p, StringComparison.Ordinal);

        int si = 0, pi = 0, starIdx = -1, matchIdx = 0;
        while (si < s.Length)
        {
            if (pi < p.Length && p[pi] == s[si]) { si++; pi++; }
            else if (pi < p.Length && p[pi] == '*') { starIdx = pi++; matchIdx = si; }
            else if (starIdx >= 0) { pi = starIdx + 1; si = ++matchIdx; }
            else return false;
        }
        while (pi < p.Length && p[pi] == '*') pi++;
        return pi == p.Length;
    }
}
