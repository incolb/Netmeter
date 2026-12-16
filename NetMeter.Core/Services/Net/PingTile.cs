namespace TrafficMonitor.Services.Net;

/// <summary>Ping bo'limidagi bitta katak: ko'rsatiladigan nom, ping yuboriladigan manzil va ikonka olinadigan domen.</summary>
public sealed class PingTile
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    /// <summary>Ikonka (favicon) olinadigan domen; bo'sh bo'lsa Host ishlatiladi (IP bo'lsa, ikonka yo'q).</summary>
    public string Domain { get; set; } = "";

    /// <summary>Foydalanuvchi o'zi to'ldiradigan katak (manzil bo'sh bo'lishi mumkin).</summary>
    public bool Custom { get; set; }

    public bool IsEmptySlot => Custom && string.IsNullOrWhiteSpace(Host);

    public string IconDomain => string.IsNullOrWhiteSpace(Domain) ? Host : Domain;

    public PingTile() { }

    public PingTile(string name, string host, string domain = "")
    {
        Name = name;
        Host = host;
        Domain = domain;
    }

    public PingTile Clone() => new(Name, Host, Domain) { Custom = Custom };

    public const int CustomSlots = 3;

    /// <summary>12 ta mashhur platforma. Foydalanuvchi har birining joyini va manzilini o'zgartira oladi.</summary>
    public static List<PingTile> Defaults() => new()
    {
        new("Telegram", "web.telegram.org", "telegram.org"),
        new("Counter-Strike 2", "store.steampowered.com", "counter-strike.net"),
        new("Google", "www.google.com", "google.com"),
        new("YouTube", "www.youtube.com", "youtube.com"),
        new("Instagram", "www.instagram.com", "instagram.com"),
        new("Facebook", "www.facebook.com", "facebook.com"),
        new("TikTok", "www.tiktok.com", "tiktok.com"),
        new("Netflix", "www.netflix.com", "netflix.com"),
        new("Discord", "discord.com", "discord.com"),
        new("X (Twitter)", "x.com", "x.com"),
        new("Cloudflare", "1.1.1.1", "cloudflare.com"),
        new("Twitch", "www.twitch.tv", "twitch.tv"),
        new("Kun.uz", "kun.uz", "kun.uz"),
        new("Custom 1", "", "") { Custom = true },
        new("Custom 2", "", "") { Custom = true },
        new("Custom 3", "", "") { Custom = true },
    };

    /// <summary>
    /// Eski sozlamalarni yangilaydi: yaroqsiz manzillar olib tashlanadi, Kun.uz yo'q bo'lsa qo'shiladi,
    /// kamida 3 ta bo'sh "custom" katak ta'minlanadi.
    /// </summary>
    public static List<PingTile> Migrate(IEnumerable<PingTile>? tiles)
    {
        var list = (tiles ?? Enumerable.Empty<PingTile>())
            .Where(t => t.IsEmptySlot || IsValidHost(t.Host)).Take(32).ToList();
        if (list.Count(t => !t.IsEmptySlot) == 0) return Defaults();

        if (!list.Any(t => string.Equals(t.IconDomain, "kun.uz", StringComparison.OrdinalIgnoreCase)))
        {
            int firstCustom = list.FindIndex(t => t.Custom);
            var kun = new PingTile("Kun.uz", "kun.uz", "kun.uz");
            if (firstCustom >= 0) list.Insert(firstCustom, kun); else list.Add(kun);
        }
        int customs = list.Count(t => t.Custom);
        for (int i = customs; i < CustomSlots; i++) list.Add(new PingTile("Custom " + (i + 1), "", "") { Custom = true });
        return list;
    }

    /// <summary>Foydalanuvchi kiritgan manzildan sxema, yo'l va bo'sh joylarni olib tashlaydi: "https://a.b/c" -> "a.b".</summary>
    public static string CleanHost(string input)
    {
        string s = input.Trim();
        int i = s.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) s = s.Substring(i + 3);
        int cut = s.IndexOfAny(new[] { '/', '?', '#' });
        if (cut >= 0) s = s.Substring(0, cut);
        int at = s.LastIndexOf('@');
        if (at >= 0) s = s.Substring(at + 1);
        if (!s.StartsWith('[') && s.Count(c => c == ':') == 1) s = s.Substring(0, s.IndexOf(':')); // port
        return s.Trim().TrimEnd('.');
    }

    public static bool IsValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253) return false;
        if (System.Net.IPAddress.TryParse(host, out _)) return true;
        return host.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '.') && host.Contains('.') &&
               !host.StartsWith('.') && !host.StartsWith('-');
    }
}
