using System.Collections.Concurrent;
using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>IP -> domen xaritasi. DNS javoblaridan (ETW DNS-Client) to'ldiriladi.</summary>
public sealed class DnsMap
{
    private const int MaxEntries = 20000;
    private readonly ConcurrentDictionary<string, string> _map = new();

    public int Count => _map.Count;

    public void Add(string ip, string host)
    {
        if (string.IsNullOrWhiteSpace(ip) || string.IsNullOrWhiteSpace(host)) return;
        if (_map.Count > MaxEntries) _map.Clear(); // oddiy va xavfsiz: xotira cheksiz o'smasin
        _map[Normalize(ip)] = host.Trim().TrimEnd('.').ToLowerInvariant();
    }

    public string? TryGet(string? ip)
    {
        if (string.IsNullOrEmpty(ip)) return null;
        return _map.TryGetValue(Normalize(ip), out var host) ? host : null;
    }

    /// <summary>DNS-Client "QueryResults" qatoridan IP manzillarni ajratadi: "::ffff:1.2.3.4;2606:4700::1;type: 5 x.y;".</summary>
    public static IEnumerable<string> ParseAddresses(string? queryResults)
    {
        if (string.IsNullOrWhiteSpace(queryResults)) yield break;
        foreach (string token in queryResults.Split(new[] { ';', ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            // "5" kabi oddiy sonlar (DNS yozuv turi) IP emas: kamida bitta "." yoki ":" bo'lishi shart
            if ((token.Contains('.') || token.Contains(':')) && IPAddress.TryParse(token, out var ip))
                yield return Normalize(ip.ToString());
        }
    }

    public static string Normalize(string ip)
    {
        if (IPAddress.TryParse(ip, out var addr))
        {
            if (addr.IsIPv4MappedToIPv6) addr = addr.MapToIPv4();
            return addr.ToString();
        }
        return ip;
    }
}
