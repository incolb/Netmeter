using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>Domen nomini "platforma"ga (YouTube, Telegram...) va asosiy domenga (youtube.com) keltiradi.</summary>
public static class PlatformCatalog
{
    private static readonly (string Suffix, string Platform)[] Map =
    {
        ("youtube.com", "YouTube"), ("googlevideo.com", "YouTube"), ("ytimg.com", "YouTube"), ("youtu.be", "YouTube"),
        ("facebook.com", "Facebook"), ("fbcdn.net", "Facebook"), ("fb.com", "Facebook"), ("facebook.net", "Facebook"),
        ("instagram.com", "Instagram"), ("cdninstagram.com", "Instagram"),
        ("whatsapp.com", "WhatsApp"), ("whatsapp.net", "WhatsApp"),
        ("tiktok.com", "TikTok"), ("tiktokcdn.com", "TikTok"), ("tiktokv.com", "TikTok"), ("byteoversea.com", "TikTok"),
        ("ibytedtos.com", "TikTok"), ("musical.ly", "TikTok"),
        ("telegram.org", "Telegram"), ("t.me", "Telegram"), ("telegra.ph", "Telegram"), ("telesco.pe", "Telegram"),
        ("cdn-telegram.org", "Telegram"),
        ("netflix.com", "Netflix"), ("nflxvideo.net", "Netflix"), ("nflximg.net", "Netflix"), ("nflxso.net", "Netflix"),
        ("spotify.com", "Spotify"), ("scdn.co", "Spotify"), ("spotifycdn.com", "Spotify"),
        ("twitter.com", "X (Twitter)"), ("x.com", "X (Twitter)"), ("twimg.com", "X (Twitter)"),
        ("google.com", "Google"), ("googleapis.com", "Google"), ("gstatic.com", "Google"),
        ("googleusercontent.com", "Google"), ("ggpht.com", "Google"), ("gvt1.com", "Google"), ("gvt2.com", "Google"),
        ("doubleclick.net", "Google"), ("googlesyndication.com", "Google"),
        ("microsoft.com", "Microsoft"), ("windowsupdate.com", "Microsoft"), ("live.com", "Microsoft"),
        ("office.com", "Microsoft"), ("office365.com", "Microsoft"), ("msftconnecttest.com", "Microsoft"),
        ("msedge.net", "Microsoft"), ("azureedge.net", "Microsoft"), ("bing.com", "Microsoft"),
        ("microsoftonline.com", "Microsoft"), ("sharepoint.com", "Microsoft"), ("windows.net", "Microsoft"),
        ("skype.com", "Skype"), ("onedrive.com", "OneDrive"),
        ("steampowered.com", "Steam"), ("steamstatic.com", "Steam"), ("steamcontent.com", "Steam"),
        ("steamserver.net", "Steam"), ("valvesoftware.com", "Steam"),
        ("epicgames.com", "Epic Games"), ("twitch.tv", "Twitch"), ("ttvnw.net", "Twitch"),
        ("discord.com", "Discord"), ("discordapp.com", "Discord"), ("discord.gg", "Discord"), ("discord.media", "Discord"),
        ("zoom.us", "Zoom"), ("apple.com", "Apple"), ("icloud.com", "Apple"), ("mzstatic.com", "Apple"),
        ("amazon.com", "Amazon"), ("amazonaws.com", "Amazon AWS"), ("cloudfront.net", "Amazon CloudFront"),
        ("yandex.ru", "Yandex"), ("yandex.net", "Yandex"), ("yandex.com", "Yandex"), ("mail.ru", "Mail.ru"),
        ("vk.com", "VK"), ("userapi.com", "VK"), ("ok.ru", "OK.ru"),
        ("wikipedia.org", "Wikipedia"), ("wikimedia.org", "Wikipedia"),
        ("github.com", "GitHub"), ("githubusercontent.com", "GitHub"), ("githubassets.com", "GitHub"),
        ("cloudflare.com", "Cloudflare"), ("cloudflare-dns.com", "Cloudflare"),
        ("akamaiedge.net", "Akamai"), ("akamaized.net", "Akamai"), ("akamai.net", "Akamai"), ("fastly.net", "Fastly"),
        ("openai.com", "OpenAI"), ("chatgpt.com", "OpenAI"), ("anthropic.com", "Anthropic"), ("claude.ai", "Anthropic"),
        ("linkedin.com", "LinkedIn"), ("licdn.com", "LinkedIn"), ("reddit.com", "Reddit"), ("redd.it", "Reddit"),
        ("redditmedia.com", "Reddit"), ("pinterest.com", "Pinterest"), ("pinimg.com", "Pinterest"),
        ("dropbox.com", "Dropbox"), ("mega.nz", "MEGA"), ("mega.io", "MEGA"),
        ("uzum.uz", "Uzum"), ("olx.uz", "OLX"), ("kun.uz", "Kun.uz"), ("gov.uz", "gov.uz")
    };

    private static readonly HashSet<string> SecondLevel = new(StringComparer.OrdinalIgnoreCase)
        { "co", "com", "org", "net", "gov", "edu", "ac", "ne", "or" };

    public static bool IsIp(string host) => IPAddress.TryParse(host, out _);

    /// <summary>"cdn.i.ytimg.com" -> "ytimg.com"; "a.b.co.uk" -> "b.co.uk"; IP manzil o'zgarishsiz.</summary>
    public static string RegistrableDomain(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || IsIp(host)) return host;

        string[] parts = host.Split('.');
        if (parts.Length <= 2) return host;

        int take = (parts[^1].Length == 2 && SecondLevel.Contains(parts[^2])) ? 3 : 2;
        return string.Join('.', parts.Skip(parts.Length - take));
    }

    /// <summary>Platformaning asosiy domeni (ikonka olish uchun): "YouTube" -> "youtube.com". Noma'lum nom domen bo'lsa, o'zi qaytariladi.</summary>
    public static string? DomainOf(string platformOrDomain)
    {
        foreach (var (suffix, platform) in Map)
            if (string.Equals(platform, platformOrDomain, StringComparison.OrdinalIgnoreCase)) return suffix;
        return platformOrDomain.Contains('.') && !IsIp(platformOrDomain) ? platformOrDomain.ToLowerInvariant() : null;
    }

    /// <summary>Platforma nomi (YouTube...) yoki ro'yxatda bo'lmasa asosiy domen.</summary>
    public static string Platform(string host)
    {
        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0) return "?";
        if (IsIp(host)) return host;

        string? best = null;
        int bestLen = -1;
        foreach (var (suffix, platform) in Map)
        {
            if ((host == suffix || host.EndsWith("." + suffix, StringComparison.Ordinal)) && suffix.Length > bestLen)
            {
                best = platform;
                bestLen = suffix.Length;
            }
        }
        return best ?? RegistrableDomain(host);
    }
}
