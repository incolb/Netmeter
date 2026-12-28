namespace TrafficMonitor.Services.Net;

public enum PacketActionKind
{
    Pass,
    Drop,
    InjectReply
}

public readonly record struct PacketAction(
    PacketActionKind Kind,
    byte[]? ReplyPacket = null,
    bool FlipDirection = true)
{
    public static readonly PacketAction Pass = new(PacketActionKind.Pass);
    public static readonly PacketAction Drop = new(PacketActionKind.Drop);

    public static PacketAction Reply(byte[] packet, bool flipDirection = true) =>
        new(PacketActionKind.InjectReply, packet, flipDirection);
}

/// <summary>
/// WinDivert yadro paketi konteksti — barcha kelajakdagi modullar (DNS Shield, Pre-Roll Killer,
/// GeoIP Bloker, Anomaly Detektor, QoS) shu yagona tuzilma orqali ishlaydi.
/// </summary>
public readonly ref struct PacketContext
{
    public ReadOnlySpan<byte> RawPacket { get; init; }
    public ParsedPacket Parsed { get; init; }
    public ReadOnlySpan<byte> Payload { get; init; }
    public bool Outbound { get; init; }
    public string App { get; init; }
}

/// <summary>
/// Kelajakdagi yirik modullar uchun plagin interfeysi.
/// Har bir inspektor ustuvorlik (Priority) tartibida ishlaydi; Pass qaytarsa keyingisiga o'tadi.
/// </summary>
public interface IPacketInspector
{
    string Name { get; }
    int Priority { get; }
    bool IsActive { get; }
    PacketAction Inspect(in PacketContext ctx);
}

/// <summary>
/// Lock-free (volatile massiv) paket tekshirish konveyeri (Pipeline).
/// Yuqori tezlikda (0 lock contention) barcha faol inspektorlarni ketma-ket ishga tushiradi.
/// </summary>
public sealed class PacketPipeline
{
    private readonly object _regLock = new();
    private volatile IPacketInspector[] _inspectors = Array.Empty<IPacketInspector>();
    private long _inspectedCount;
    private long _droppedCount;
    private long _repliedCount;

    public long InspectedCount => Volatile.Read(ref _inspectedCount);
    public long DroppedCount => Volatile.Read(ref _droppedCount);
    public long RepliedCount => Volatile.Read(ref _repliedCount);

    public void Register(IPacketInspector inspector)
    {
        lock (_regLock)
        {
            var list = _inspectors.Where(i => i.Name != inspector.Name).ToList();
            list.Add(inspector);
            list.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            _inspectors = list.ToArray();
        }
    }

    public PacketAction Execute(in PacketContext ctx)
    {
        Interlocked.Increment(ref _inspectedCount);
        var chain = _inspectors;
        for (int i = 0; i < chain.Length; i++)
        {
            var insp = chain[i];
            if (!insp.IsActive) continue;
            var act = insp.Inspect(in ctx);
            if (act.Kind == PacketActionKind.Pass) continue;

            if (act.Kind == PacketActionKind.Drop) Interlocked.Increment(ref _droppedCount);
            else if (act.Kind == PacketActionKind.InjectReply) Interlocked.Increment(ref _repliedCount);
            return act;
        }
        return PacketAction.Pass;
    }
}

/// <summary>
/// 1-inspektor: DNS UDP:53 (0ms bloklash, Aqlli Anti-Porn SafeSearch VIP, kiruvchi CNAME Cloaking).
/// </summary>
public sealed class DnsShieldPacketInspector : IPacketInspector
{
    private readonly DnsShieldEngine _shield;

    public string Name => "DnsShield";
    public int Priority => 10;
    public bool IsActive => _shield.IsEnabled;

    public DnsShieldPacketInspector(DnsShieldEngine shield) => _shield = shield;

    public PacketAction Inspect(in PacketContext ctx)
    {
        if (ctx.Parsed.Protocol != TlsSniParser.ProtoUdp) return PacketAction.Pass;

        // Kiruvchi UDP:53 javobida CNAME Cloaking tekshiruvi
        if (!ctx.Outbound && ctx.Parsed.SrcPort == 53)
        {
            if (_shield.BlockCnameCloaking &&
                DnsPacketCodec.TryExtractResponseCnames(ctx.Payload, out string qDom, out var cnames))
            {
                // Rasmiy platformalar (youtube.com -> youtube-ui.l.google.com kabi) HECH QACHON CNAME-cloaking deb bloklanmaydi!
                if (DnsShieldEngine.IsOfficialProtectedDomain(DnsShieldEngine.NormalizeDomain(qDom)))
                    return PacketAction.Pass;

                foreach (string cn in cnames)
                {
                    if (_shield.CheckOnly(cn).Blocked)
                    {
                        _shield.RecordCnameCloakBlock(qDom, cn, ctx.App);
                        if (DnsPacketCodec.TryRewriteInboundResponseToBlocked(ctx.RawPacket, out byte[] rewritten))
                            return PacketAction.Reply(rewritten, flipDirection: false);
                        return PacketAction.Drop;
                    }
                }
            }
            return PacketAction.Pass;
        }

        // Chiquvchi UDP:53 DNS so'rovi
        if (ctx.Outbound && ctx.Parsed.DstPort == 53 &&
            DnsPacketCodec.TryExtractQuery(ctx.Payload, out var q))
        {
            if (_shield.TryGetSafeSearchIp(q.Domain, out var vip) &&
                DnsPacketCodec.TryBuildSafeSearchResponse(ctx.RawPacket, vip.A, vip.B, vip.C, vip.D, out byte[] ssResp))
            {
                return PacketAction.Reply(ssResp, flipDirection: true);
            }

            var dec = _shield.Evaluate(q.Domain, ctx.App, DnsPacketCodec.QueryTypeName(q.QueryType), "DNS");
            if (dec.Blocked)
            {
                if (DnsPacketCodec.TryBuildBlockedResponse(ctx.RawPacket, out byte[] resp))
                    return PacketAction.Reply(resp, flipDirection: true);
                return PacketAction.Drop;
            }
        }

        return PacketAction.Pass;
    }
}

/// <summary>
/// 2-inspektor: HTTPS TLS SNI (0.1ms TCP RST), QUIC (UDP:443) Killer, DoH/DoT/DoQ Bypass Killer,
/// hamda HTTP:80 Host + URL-Filtr (Pre-Roll VAST/VPAID & Banner Killer).
/// </summary>
public sealed class WebAdTerminatorInspector : IPacketInspector
{
    private readonly DnsShieldEngine _shield;
    private readonly DnsMap _dns;

    public string Name => "WebAdTerminator";
    public int Priority => 20;
    public bool IsActive => _shield.IsEnabled;

    public WebAdTerminatorInspector(DnsShieldEngine shield, DnsMap dns)
    {
        _shield = shield;
        _dns = dns;
    }

    public PacketAction Inspect(in PacketContext ctx)
    {
        if (!ctx.Outbound) return PacketAction.Pass;

        byte proto = ctx.Parsed.Protocol;
        int dstPort = ctx.Parsed.DstPort;

        // 1) QUIC (UDP:443) -> brauzerlar 1ms da TCP:443 SNI ga o'tadi
        if (proto == TlsSniParser.ProtoUdp && dstPort == 443 && _shield.BlockQuic)
            return PacketAction.Drop;

        // 2) DoT / DoQ (853-port) shifrlangan DNS bypass ni yopish
        if ((proto == TlsSniParser.ProtoTcp || proto == TlsSniParser.ProtoUdp) && dstPort == 853 && _shield.BlockDohBypass)
        {
            if (proto == TlsSniParser.ProtoTcp && DnsPacketCodec.TryBuildTcpReset(ctx.RawPacket, out byte[] rst))
                return PacketAction.Reply(rst, flipDirection: true);
            return PacketAction.Drop;
        }

        // 3) HTTPS TCP:443: Direct DoH IP + TLS ClientHello SNI
        if (proto == TlsSniParser.ProtoTcp && dstPort == 443)
        {
            if (_shield.BlockDohBypass && DnsShieldEngine.IsDirectDohIp(ctx.Parsed.DstIp))
            {
                _shield.Evaluate(ctx.Parsed.DstIp, ctx.App, "DoH", "DoH-IP");
                if (DnsPacketCodec.TryBuildTcpReset(ctx.RawPacket, out byte[] rst))
                    return PacketAction.Reply(rst, flipDirection: true);
                return PacketAction.Drop;
            }
            if (TlsSniParser.TryExtractSni(ctx.Payload, out string sni))
            {
                _dns.Add(ctx.Parsed.DstIp, sni);
                if (_shield.BlockTlsSni && _shield.CheckOnly(sni).Blocked)
                {
                    _shield.Evaluate(sni, ctx.App, "HTTPS", "SNI");
                    if (DnsPacketCodec.TryBuildTcpReset(ctx.RawPacket, out byte[] rst))
                        return PacketAction.Reply(rst, flipDirection: true);
                    return PacketAction.Drop;
                }
            }
        }

        // 4) Oddiy HTTP TCP:80 Host + URL-Filtr (Pre-Roll VAST/VPAID, banner, redirect)
        if (proto == TlsSniParser.ProtoTcp && dstPort == 80 && _shield.BlockHttpAds &&
            DnsPacketCodec.TryExtractHttpRequest(ctx.Payload, out string httpHost, out string httpPath))
        {
            if (_shield.EvaluateUrl(httpHost, httpPath, ctx.App).Blocked)
            {
                if (DnsPacketCodec.TryBuildTcpReset(ctx.RawPacket, out byte[] rst))
                    return PacketAction.Reply(rst, flipDirection: true);
                return PacketAction.Drop;
            }
        }

        return PacketAction.Pass;
    }
}
