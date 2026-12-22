using System.Globalization;
using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>Ilova nomi va ikonka olish qoidalari (WPFga bog'liq emas).</summary>
public static class AppInfo
{
    /// <summary>
    /// Fayl tavsifi (FileDescription) odatda "Yandex", "Google Chrome" kabi tushunarli nom beradi; jarayon nomi esa "browser", "msedge".
    /// Tavsif bo'sh, juda uzun yoki shunchaki jarayon nomi bo'lsa, mahsulot nomi, u ham bo'lmasa jarayon nomi ishlatiladi.
    /// </summary>
    public static string PickDisplayName(string processName, string? description, string? product)
    {
        static bool Usable(string? s, string proc) =>
            !string.IsNullOrWhiteSpace(s) && s!.Trim().Length <= 40 &&
            !string.Equals(s.Trim(), proc, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(s.Trim(), proc + ".exe", StringComparison.OrdinalIgnoreCase);

        if (Usable(description, processName)) return description!.Trim();
        if (Usable(product, processName)) return product!.Trim();
        return processName;
    }
}

/// <summary>Sayt ikonkasi (favicon) olish qoidalari.</summary>
public static class IconRules
{
    /// <summary>Faqat oddiy ochiq domenlar uchun ikonka olinadi (IP, mahalliy va noto'g'ri nomlar uchun emas).</summary>
    public static bool IsFetchable(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > 253) return false;
        if (IPAddress.TryParse(domain, out _)) return false;
        if (!domain.Contains('.')) return false;
        if (domain.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || domain.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
            domain.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)) return false;
        return domain.All(c => char.IsLetterOrDigit(c) || c is '.' or '-') && !domain.StartsWith('.') && !domain.StartsWith('-');
    }

    /// <summary>Yuklangan baytlar haqiqatan rasmga o'xshaydimi (HTML xato sahifasi emasmi): ICO, PNG, GIF, JPEG, BMP, WebP.</summary>
    public static bool LooksLikeImage(byte[] b)
    {
        if (b.Length < 8) return false;
        return (b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0)                      // ICO
            || (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)           // PNG
            || (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46)                           // GIF
            || (b[0] == 0xFF && b[1] == 0xD8)                                           // JPEG
            || (b[0] == 0x42 && b[1] == 0x4D)                                           // BMP
            || (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46);          // RIFF (WebP)
    }

    /// <summary>
    /// Ikonka manzillari: useService yoqilgan bo'lsa avval tezkor Google S2 (64px PNG) va DuckDuckGo,
    /// so'ng saytning o'zidagi apple-touch-icon / favicon.ico dan yuklaydi.
    /// </summary>
    public static IEnumerable<string> Candidates(string domain, bool useService = false)
    {
        domain = domain.Trim().ToLowerInvariant();
        if (useService)
        {
            yield return $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(domain)}&sz=64";
            yield return $"https://icons.duckduckgo.com/ip3/{Uri.EscapeDataString(domain)}.ico";
        }
        bool www = domain.StartsWith("www.", StringComparison.Ordinal);
        yield return $"https://{domain}/apple-touch-icon.png";
        yield return $"https://{domain}/favicon.ico";
        if (!www)
        {
            yield return $"https://www.{domain}/apple-touch-icon.png";
            yield return $"https://www.{domain}/favicon.ico";
        }
    }

    /// <summary>Shu kenglikdan (piksel) katta ikonka yetarli: qidiruv to'xtatiladi.</summary>
    public const int GoodIconWidth = 48;

    private static readonly (string Keyword, string Domain)[] KnownEntityDomains =
    {
        ("youtube", "youtube.com"), ("googlevideo", "youtube.com"), ("ytimg", "youtube.com"),
        ("telegram", "telegram.org"), ("whatsapp", "whatsapp.com"), ("discord", "discord.com"),
        ("yandex", "yandex.ru"), ("browser", "yandex.ru"), ("chrome", "google.com"), ("google", "google.com"),
        ("msedge", "microsoft.com"), ("edge", "microsoft.com"), ("svchost", "microsoft.com"),
        ("searchapp", "microsoft.com"), ("system", "microsoft.com"), ("windows", "microsoft.com"),
        ("powershell", "microsoft.com"), ("dotnet", "microsoft.com"), ("onedrive", "onedrive.com"),
        ("microsoft", "microsoft.com"), ("office", "office.com"), ("azure", "azure.microsoft.com"),
        ("skype", "skype.com"), ("teams", "teams.microsoft.com"), ("code", "code.visualstudio.com"),
        ("revit", "autodesk.com"), ("adsk", "autodesk.com"), ("autodesk", "autodesk.com"), ("acad", "autodesk.com"),
        ("nvidia", "nvidia.com"), ("nvcontainer", "nvidia.com"),
        ("claude", "claude.ai"), ("anthropic", "anthropic.com"), ("openai", "openai.com"), ("chatgpt", "chatgpt.com"),
        ("gemini", "gemini.google.com"), ("agy", "google.com"), ("cursor", "cursor.com"),
        ("github", "github.com"), ("git", "git-scm.com"), ("docker", "docker.com"), ("java", "java.com"),
        ("steam", "steampowered.com"), ("epicgames", "epicgames.com"), ("riot", "riotgames.com"),
        ("valorant", "playvalorant.com"), ("battle.net", "battle.net"), ("ubisoft", "ubisoft.com"),
        ("spotify", "spotify.com"), ("netflix", "netflix.com"), ("twitch", "twitch.tv"),
        ("instagram", "instagram.com"), ("facebook", "facebook.com"), ("meta", "meta.com"),
        ("tiktok", "tiktok.com"), ("twitter", "x.com"), ("reddit", "reddit.com"), ("linkedin", "linkedin.com"),
        ("zoom", "zoom.us"), ("slack", "slack.com"), ("notion", "notion.so"), ("figma", "figma.com"),
        ("canva", "canva.com"), ("adobe", "adobe.com"), ("dropbox", "dropbox.com"), ("mega", "mega.nz"),
        ("firefox", "mozilla.org"), ("opera", "opera.com"), ("brave", "brave.com"), ("vivaldi", "vivaldi.com"),
        ("qbittorrent", "qbittorrent.org"), ("utorrent", "utorrent.com"), ("anydesk", "anydesk.com"),
        ("teamviewer", "teamviewer.com"), ("rustdesk", "rustdesk.com"), ("vlc", "videolan.org"),
        ("cloudflare", "cloudflare.com"), ("akamai", "akamai.com"), ("fastly", "fastly.com"),
        ("amazon", "amazon.com"), ("aws", "aws.amazon.com"), ("digicert", "digicert.com"),
        ("adguard", "adguard.com"), ("apple", "apple.com"), ("icloud", "icloud.com"),
        ("vk", "vk.com"), ("mail.ru", "mail.ru"), ("ok.ru", "ok.ru"), ("wikipedia", "wikipedia.org"),
        ("uztelecom", "uztelecom.uz"), ("uzum", "uzum.uz"), ("kun.uz", "kun.uz"), ("payme", "payme.uz"), ("click", "click.uz"),
        ("oracle", "oracle.com"), ("intel", "intel.com"), ("amd", "amd.com"), ("realtek", "realtek.com"),
        ("kaspersky", "kaspersky.com"), ("eset", "eset.com"), ("avast", "avast.com"), ("hetzner", "hetzner.com"),
        ("digitalocean", "digitalocean.com"), ("ovh", "ovhcloud.com"), ("linode", "linode.com"), ("vultr", "vultr.com"),
        ("selectel", "selectel.ru"), ("beget", "beget.com"), ("timeweb", "timeweb.com"), ("leaseweb", "leaseweb.com")
    };

    /// <summary>Har qanday ilova, platforma, tashkilot yoki xost nomidan ikonka olish uchun domen topadi.</summary>
    public static string? ResolveDomainForEntity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith("→ ", StringComparison.Ordinal)) s = s[2..].Trim();
        int paren = s.IndexOf('(');
        if (paren > 0)
        {
            string inside = s[(paren + 1)..].TrimEnd(')').Trim();
            if (IsFetchable(inside)) return PlatformCatalog.RegistrableDomain(inside);
            s = s[..paren].Trim();
        }
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];

        string? platDom = PlatformCatalog.DomainOf(s);
        if (IsFetchable(platDom)) return platDom;

        if (IsFetchable(s)) return PlatformCatalog.RegistrableDomain(s);

        string low = s.ToLowerInvariant();
        foreach (var (kw, dom) in KnownEntityDomains)
            if (low.Contains(kw, StringComparison.Ordinal)) return dom;

        // "example" kabi oddiy so'z bo'lsa va faqat harflardan iborat bo'lsa — .com urinish qilmaymiz (noto'g'ri logo chiqmasin)
        return null;
    }

    /// <summary>Diskdagi kesh fayl nomi (domen nomidan xavfsiz).</summary>
    public static string CacheFileName(string domain) =>
        new string(domain.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray()) + ".ico";
}

/// <summary>Ikonkasi bo'lmagan ilova/saytlar uchun nomga qarab barqaror rang (harfli avatar).</summary>
public static class AvatarPalette
{
    public static string ColorFor(string name)
    {
        unchecked
        {
            int h = 17;
            foreach (char c in name.ToLowerInvariant()) h = h * 31 + c;
            double hue = (uint)h % 360;
            return Hsl(hue, 0.55, 0.42);
        }
    }

    private static string Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x)
        };
        return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}",
            (int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
    }
}
