using System.Buffers.Binary;
using System.Text;

namespace TrafficMonitor.Services.Net;

public readonly record struct DnsQueryInfo(
    ushort TransactionId,
    string Domain,
    ushort QueryType,
    ushort QueryClass,
    int QuestionEndOffset);

/// <summary>
/// Sof C# DNS paket parser va tezkor bloklash javob generatori (IPv4/IPv6 + UDP 53).
/// Bloklangan domenlar uchun brauzer 2-5 soniya kutib qolmasligi uchun 0ms da
/// 0.0.0.0 (A), :: (AAAA) yoki NXDOMAIN javob paketini yasab qaytaradi.
/// </summary>
public static class DnsPacketCodec
{
    public const ushort TypeA = 1;
    public const ushort TypeNs = 2;
    public const ushort TypeCname = 5;
    public const ushort TypeMx = 15;
    public const ushort TypeTxt = 16;
    public const ushort TypeAaaa = 28;
    public const ushort TypeSrv = 33;
    public const ushort TypeHttps = 65;

    public static string QueryTypeName(ushort qtype) => qtype switch
    {
        TypeA => "A",
        TypeAaaa => "AAAA",
        TypeHttps => "HTTPS",
        TypeCname => "CNAME",
        TypeTxt => "TXT",
        TypeMx => "MX",
        TypeSrv => "SRV",
        TypeNs => "NS",
        _ => $"T{qtype}"
    };

    /// <summary>UDP DNS payloadidan so'ralayotgan domen va turini ajratib oladi.</summary>
    public static bool TryExtractQuery(ReadOnlySpan<byte> dns, out DnsQueryInfo info)
    {
        info = default;
        if (dns.Length < 17) return false;

        ushort txId = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(0, 2));
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(2, 2));
        // QR bit (0x8000) == 0 bo'lishi shart (so'rov, javob emas)
        if ((flags & 0x8000) != 0) return false;

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(4, 2));
        if (qdCount < 1) return false;

        int pos = 12;
        var sb = new StringBuilder(64);
        int labels = 0;

        while (pos < dns.Length)
        {
            byte len = dns[pos++];
            if (len == 0) break;
            // Siqish pointeri yoki noto'g'ri uzunlik
            if ((len & 0xC0) != 0 || len > 63 || pos + len > dns.Length) return false;
            if (++labels > 127) return false;

            if (sb.Length > 0) sb.Append('.');
            for (int i = 0; i < len; i++)
            {
                byte c = dns[pos + i];
                if (c < 0x20 || c > 0x7E) return false;
                sb.Append((char)(c is >= (byte)'A' and <= (byte)'Z' ? c + 32 : c));
            }
            pos += len;
        }

        if (sb.Length == 0 || pos + 4 > dns.Length) return false;

        ushort qtype = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(pos, 2));
        ushort qclass = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(pos + 2, 2));
        int qEnd = pos + 4;

        info = new DnsQueryInfo(txId, sb.ToString(), qtype, qclass, qEnd);
        return true;
    }

    /// <summary>
    /// Sof UDP DNS payload (IP/UDP headersiz) uchun 0.0.0.0 / :: / NXDOMAIN yoki aniq IPv4 javobini yasaydi
    /// (LAN DNS Ad-Shield Server uchun: telefon va Smart TV so'rovlariga <0.1ms javob).
    /// </summary>
    public static bool TryBuildBlockedDnsPayload(ReadOnlySpan<byte> reqDns, out byte[] respDns) =>
        TryBuildFixedIpv4DnsPayload(reqDns, 0, 0, 0, 0, isBlockMode: true, out respDns);

    public static bool TryBuildFixedIpv4DnsPayload(ReadOnlySpan<byte> reqDns, byte ipA, byte ipB, byte ipC, byte ipD, bool isBlockMode, out byte[] respDns)
    {
        respDns = Array.Empty<byte>();
        if (!TryExtractQuery(reqDns, out var q)) return false;

        int questionBytesLen = q.QuestionEndOffset - 12;
        bool answerA = q.QueryType == TypeA && q.QueryClass == 1;
        bool answerAaaa = isBlockMode && q.QueryType == TypeAaaa && q.QueryClass == 1;
        int answerLen = answerA ? 16 : answerAaaa ? 28 : 0;
        int dnsRespLen = 12 + questionBytesLen + answerLen;

        byte[] buf = new byte[dnsRespLen];
        Span<byte> dnsSpan = buf;
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(0, 2), q.TransactionId);
        ushort rd = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(reqDns.Slice(2, 2)) & 0x0100);
        ushort rcode = (answerA || answerAaaa || !isBlockMode) ? (ushort)0x0000 : (ushort)0x0003;
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(2, 2), (ushort)(0x8080 | rd | rcode));
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(6, 2), (ushort)(answerLen > 0 ? 1 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(8, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(10, 2), 0);

        reqDns.Slice(12, questionBytesLen).CopyTo(dnsSpan.Slice(12, questionBytesLen));

        if (answerLen > 0)
        {
            int aOff = 12 + questionBytesLen;
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff, 2), 0xC00C);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 2, 2), q.QueryType);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 4, 2), 1);
            BinaryPrimitives.WriteUInt32BigEndian(dnsSpan.Slice(aOff + 6, 4), isBlockMode ? 30u : 120u);
            ushort rdLen = (ushort)(answerA ? 4 : 16);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 10, 2), rdLen);
            if (answerA)
            {
                dnsSpan[aOff + 12] = ipA;
                dnsSpan[aOff + 13] = ipB;
                dnsSpan[aOff + 14] = ipC;
                dnsSpan[aOff + 15] = ipD;
            }
        }

        respDns = buf;
        return true;
    }

    /// <summary>
    /// Chiquvchi IPv4/IPv6 UDP:53 DNS so'rov paketidan kiruvchi blok-javob paketini yasaydi
    /// (A -> 0.0.0.0, AAAA -> ::, boshqalar -> NXDOMAIN) va IPv4/UDP checksumlarini hisoblaydi.
    /// </summary>
    public static bool TryBuildBlockedResponse(ReadOnlySpan<byte> requestPacket, out byte[] responsePacket) =>
        TryBuildFixedIpv4Response(requestPacket, 0, 0, 0, 0, isBlockMode: true, out responsePacket);

    /// <summary>
    /// Enforced SafeSearch (Google/Bing/DuckDuckGo) uchun aniq IPv4 javob paketini yasaydi
    /// (A -> a.b.c.d, AAAA -> NODATA shunda brauzer xavfsiz IPv4 SafeSearch VIP ga ulanadi).
    /// </summary>
    public static bool TryBuildSafeSearchResponse(ReadOnlySpan<byte> requestPacket, byte a, byte b, byte c, byte d, out byte[] responsePacket) =>
        TryBuildFixedIpv4Response(requestPacket, a, b, c, d, isBlockMode: false, out responsePacket);

    private static bool TryBuildFixedIpv4Response(ReadOnlySpan<byte> requestPacket, byte ipA, byte ipB, byte ipC, byte ipD, bool isBlockMode, out byte[] responsePacket)
    {
        responsePacket = Array.Empty<byte>();
        if (!TlsSniParser.TryParsePacket(requestPacket, out var pkt)) return false;
        if (pkt.Protocol != TlsSniParser.ProtoUdp || pkt.PayloadLength < 17) return false;

        var reqDns = requestPacket.Slice(pkt.PayloadOffset, pkt.PayloadLength);
        if (!TryExtractQuery(reqDns, out var q)) return false;

        int ipHdrLen = pkt.IpVersion == 4 ? 20 : 40;
        int questionBytesLen = q.QuestionEndOffset - 12;

        // BlockMode: A -> 0.0.0.0, AAAA -> ::, boshqalar -> NXDOMAIN
        // SafeSearchMode: A -> a.b.c.d, boshqalar (AAAA/HTTPS) -> NOERROR empty (NODATA)
        bool answerA = q.QueryType == TypeA && q.QueryClass == 1;
        bool answerAaaa = isBlockMode && q.QueryType == TypeAaaa && q.QueryClass == 1;
        int answerLen = answerA ? 16 : answerAaaa ? 28 : 0;
        int dnsRespLen = 12 + questionBytesLen + answerLen;
        int udpLen = 8 + dnsRespLen;
        int totalLen = ipHdrLen + udpLen;

        byte[] resp = new byte[totalLen];
        Span<byte> span = resp;

        if (pkt.IpVersion == 4)
        {
            span[0] = 0x45;
            span[1] = 0x00;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2, 2), (ushort)totalLen);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), (ushort)(q.TransactionId ^ 0x5A5A));
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 0x4000);
            span[8] = 64;
            span[9] = TlsSniParser.ProtoUdp;
            requestPacket.Slice(16, 4).CopyTo(span.Slice(12, 4));
            requestPacket.Slice(12, 4).CopyTo(span.Slice(16, 4));

            ushort ipCsum = ComputeChecksum(span.Slice(0, 20));
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(10, 2), ipCsum);
        }
        else if (pkt.IpVersion == 6)
        {
            span[0] = 0x60;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), (ushort)udpLen);
            span[6] = TlsSniParser.ProtoUdp;
            span[7] = 64;
            requestPacket.Slice(24, 16).CopyTo(span.Slice(8, 16));
            requestPacket.Slice(8, 16).CopyTo(span.Slice(24, 16));
        }
        else
        {
            return false;
        }

        var udpSpan = span.Slice(ipHdrLen, udpLen);
        BinaryPrimitives.WriteUInt16BigEndian(udpSpan.Slice(0, 2), (ushort)pkt.DstPort);
        BinaryPrimitives.WriteUInt16BigEndian(udpSpan.Slice(2, 2), (ushort)pkt.SrcPort);
        BinaryPrimitives.WriteUInt16BigEndian(udpSpan.Slice(4, 2), (ushort)udpLen);
        BinaryPrimitives.WriteUInt16BigEndian(udpSpan.Slice(6, 2), 0);

        var dnsSpan = udpSpan.Slice(8, dnsRespLen);
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(0, 2), q.TransactionId);
        ushort rd = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(reqDns.Slice(2, 2)) & 0x0100);
        ushort rcode = (answerA || answerAaaa || !isBlockMode) ? (ushort)0x0000 : (ushort)0x0003;
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(2, 2), (ushort)(0x8080 | rd | rcode));
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(6, 2), (ushort)(answerLen > 0 ? 1 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(8, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(10, 2), 0);

        reqDns.Slice(12, questionBytesLen).CopyTo(dnsSpan.Slice(12, questionBytesLen));

        if (answerLen > 0)
        {
            int aOff = 12 + questionBytesLen;
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff, 2), 0xC00C);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 2, 2), q.QueryType);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 4, 2), 1);
            BinaryPrimitives.WriteUInt32BigEndian(dnsSpan.Slice(aOff + 6, 4), isBlockMode ? 30u : 120u);
            ushort rdLen = (ushort)(answerA ? 4 : 16);
            BinaryPrimitives.WriteUInt16BigEndian(dnsSpan.Slice(aOff + 10, 2), rdLen);
            if (answerA)
            {
                dnsSpan[aOff + 12] = ipA;
                dnsSpan[aOff + 13] = ipB;
                dnsSpan[aOff + 14] = ipC;
                dnsSpan[aOff + 15] = ipD;
            }
        }

        ushort udpCsum = pkt.IpVersion == 4
            ? ComputeUdpChecksumV4(span.Slice(12, 4), span.Slice(16, 4), udpSpan)
            : ComputeUdpChecksumV6(span.Slice(8, 16), span.Slice(24, 16), udpSpan);
        BinaryPrimitives.WriteUInt16BigEndian(udpSpan.Slice(6, 2), udpCsum == 0 ? (ushort)0xFFFF : udpCsum);

        responsePacket = resp;
        return true;
    }

    /// <summary>
    /// Bloklangan HTTPS (TCP:443 TLS ClientHello) paketiga 0.1ms da brauzerga TCP RST+ACK javobini yasaydi,
    /// shunda brauzer 3-5 soniya kutmasdan reklama ulanishini darhol yopadi.
    /// </summary>
    public static bool TryBuildTcpReset(ReadOnlySpan<byte> requestPacket, out byte[] rstPacket)
    {
        rstPacket = Array.Empty<byte>();
        if (!TlsSniParser.TryParsePacket(requestPacket, out var pkt)) return false;
        if (pkt.Protocol != TlsSniParser.ProtoTcp) return false;

        int reqIpLen = pkt.IpVersion == 4 ? (requestPacket[0] & 0x0F) * 4 : 40;
        if (requestPacket.Length < reqIpLen + 20) return false;

        uint reqSeq = BinaryPrimitives.ReadUInt32BigEndian(requestPacket.Slice(reqIpLen + 4, 4));
        uint reqAck = BinaryPrimitives.ReadUInt32BigEndian(requestPacket.Slice(reqIpLen + 8, 4));

        int ipHdrLen = pkt.IpVersion == 4 ? 20 : 40;
        const int tcpLen = 20;
        int totalLen = ipHdrLen + tcpLen;
        byte[] resp = new byte[totalLen];
        Span<byte> span = resp;

        if (pkt.IpVersion == 4)
        {
            span[0] = 0x45;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2, 2), (ushort)totalLen);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), (ushort)(reqSeq & 0xFFFF));
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 0x4000);
            span[8] = 64;
            span[9] = TlsSniParser.ProtoTcp;
            requestPacket.Slice(16, 4).CopyTo(span.Slice(12, 4));
            requestPacket.Slice(12, 4).CopyTo(span.Slice(16, 4));
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(10, 2), ComputeChecksum(span.Slice(0, 20)));
        }
        else if (pkt.IpVersion == 6)
        {
            span[0] = 0x60;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), tcpLen);
            span[6] = TlsSniParser.ProtoTcp;
            span[7] = 64;
            requestPacket.Slice(24, 16).CopyTo(span.Slice(8, 16));
            requestPacket.Slice(8, 16).CopyTo(span.Slice(24, 16));
        }
        else return false;

        var tcp = span.Slice(ipHdrLen, tcpLen);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(0, 2), (ushort)pkt.DstPort);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(2, 2), (ushort)pkt.SrcPort);
        BinaryPrimitives.WriteUInt32BigEndian(tcp.Slice(4, 4), reqAck);
        BinaryPrimitives.WriteUInt32BigEndian(tcp.Slice(8, 4), reqSeq + (uint)Math.Max(1, pkt.PayloadLength));
        tcp[12] = 0x50; // Data offset = 5 (20 bytes)
        tcp[13] = 0x14; // RST | ACK

        ushort tcpCsum = pkt.IpVersion == 4
            ? ComputeTransportChecksumV4(span.Slice(12, 4), span.Slice(16, 4), TlsSniParser.ProtoTcp, tcp)
            : ComputeTransportChecksumV6(span.Slice(8, 16), span.Slice(24, 16), TlsSniParser.ProtoTcp, tcp);
        BinaryPrimitives.WriteUInt16BigEndian(tcp.Slice(16, 2), tcpCsum);

        rstPacket = resp;
        return true;
    }

    /// <summary>
    /// Kiruvchi UDP:53 DNS javobidan so'ralgan domenni va barcha CNAME (TYPE=5) yo'naltirishlarini ajratib oladi
    /// (CNAME Cloaking yashirin treker/reklamalarni fosh qilish uchun).
    /// </summary>
    public static bool TryExtractResponseCnames(ReadOnlySpan<byte> dns, out string queryDomain, out List<string> cnames)
    {
        queryDomain = "";
        cnames = new List<string>();
        if (dns.Length < 17) return false;

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(2, 2));
        if ((flags & 0x8000) == 0) return false; // Javob bo'lishi shart (QR=1)

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(4, 2));
        ushort anCount = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(6, 2));
        if (qdCount < 1 || anCount < 1 || anCount > 64) return false;

        int pos = 12;
        if (!TryReadDnsName(dns, ref pos, out queryDomain) || pos + 4 > dns.Length) return false;
        pos += 4; // QTYPE + QCLASS

        for (int q = 1; q < qdCount; q++)
        {
            if (!TryReadDnsName(dns, ref pos, out _) || pos + 4 > dns.Length) return false;
            pos += 4;
        }

        for (int i = 0; i < anCount && pos < dns.Length; i++)
        {
            if (!TryReadDnsName(dns, ref pos, out _) || pos + 10 > dns.Length) break;
            ushort rtype = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(pos, 2));
            ushort rdlen = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(pos + 8, 2));
            pos += 10;
            if (pos + rdlen > dns.Length) break;

            if (rtype == TypeCname && rdlen > 0)
            {
                int rPos = pos;
                if (TryReadDnsName(dns, ref rPos, out string target) && !string.IsNullOrEmpty(target))
                    cnames.Add(target);
            }
            pos += rdlen;
        }

        return cnames.Count > 0;
    }

    /// <summary>
    /// CNAME Cloaking topilgan kiruvchi DNS javob paketini xuddi o'sha IP/portlar bilan
    /// NXDOMAIN blok-javob paketiga aylantirib qaytaradi.
    /// </summary>
    public static bool TryRewriteInboundResponseToBlocked(ReadOnlySpan<byte> inboundPacket, out byte[] blockedPacket)
    {
        blockedPacket = Array.Empty<byte>();
        if (!TlsSniParser.TryParsePacket(inboundPacket, out var pkt)) return false;
        if (pkt.Protocol != TlsSniParser.ProtoUdp || pkt.PayloadLength < 17) return false;

        var dns = inboundPacket.Slice(pkt.PayloadOffset, pkt.PayloadLength);
        ushort txId = BinaryPrimitives.ReadUInt16BigEndian(dns.Slice(0, 2));
        int pos = 12;
        if (!TryReadDnsName(dns, ref pos, out _) || pos + 4 > dns.Length) return false;
        int qEnd = pos + 4;
        int qLen = qEnd - 12;

        int ipHdrLen = pkt.IpVersion == 4 ? 20 : 40;
        int dnsLen = 12 + qLen;
        int udpLen = 8 + dnsLen;
        int totalLen = ipHdrLen + udpLen;

        byte[] resp = new byte[totalLen];
        Span<byte> span = resp;

        if (pkt.IpVersion == 4)
        {
            span[0] = 0x45;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2, 2), (ushort)totalLen);
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), (ushort)(txId ^ 0x3C3C));
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 0x4000);
            span[8] = 64;
            span[9] = TlsSniParser.ProtoUdp;
            inboundPacket.Slice(12, 8).CopyTo(span.Slice(12, 8)); // Kiruvchi Src/Dst o'zgarmaydi
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(10, 2), ComputeChecksum(span.Slice(0, 20)));
        }
        else if (pkt.IpVersion == 6)
        {
            span[0] = 0x60;
            BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), (ushort)udpLen);
            span[6] = TlsSniParser.ProtoUdp;
            span[7] = 64;
            inboundPacket.Slice(8, 32).CopyTo(span.Slice(8, 32));
        }
        else return false;

        var udp = span.Slice(ipHdrLen, udpLen);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(0, 2), (ushort)pkt.SrcPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(2, 2), (ushort)pkt.DstPort);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(4, 2), (ushort)udpLen);

        var outDns = udp.Slice(8, dnsLen);
        BinaryPrimitives.WriteUInt16BigEndian(outDns.Slice(0, 2), txId);
        BinaryPrimitives.WriteUInt16BigEndian(outDns.Slice(2, 2), 0x8183); // QR=1, RD=1, RA=1, NXDOMAIN
        BinaryPrimitives.WriteUInt16BigEndian(outDns.Slice(4, 2), 1);
        dns.Slice(12, qLen).CopyTo(outDns.Slice(12, qLen));

        ushort udpCsum = pkt.IpVersion == 4
            ? ComputeUdpChecksumV4(span.Slice(12, 4), span.Slice(16, 4), udp)
            : ComputeUdpChecksumV6(span.Slice(8, 16), span.Slice(24, 16), udp);
        BinaryPrimitives.WriteUInt16BigEndian(udp.Slice(6, 2), udpCsum == 0 ? (ushort)0xFFFF : udpCsum);

        blockedPacket = resp;
        return true;
    }

    private static bool TryReadDnsName(ReadOnlySpan<byte> dns, ref int pos, out string name)
    {
        name = "";
        var sb = new StringBuilder(64);
        int cur = pos;
        bool jumped = false;
        int jumps = 0;

        while (cur < dns.Length)
        {
            byte len = dns[cur];
            if (len == 0)
            {
                if (!jumped) pos = cur + 1;
                name = sb.ToString();
                return true;
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (cur + 1 >= dns.Length || ++jumps > 12) return false;
                int ptr = ((len & 0x3F) << 8) | dns[cur + 1];
                if (ptr >= dns.Length) return false;
                if (!jumped) pos = cur + 2;
                cur = ptr;
                jumped = true;
                continue;
            }
            if (len > 63 || cur + 1 + len > dns.Length) return false;
            cur++;
            if (sb.Length > 0) sb.Append('.');
            for (int i = 0; i < len; i++)
            {
                byte c = dns[cur + i];
                if (c < 0x20 || c > 0x7E) return false;
                sb.Append((char)(c is >= (byte)'A' and <= (byte)'Z' ? c + 32 : c));
            }
            cur += len;
        }
        return false;
    }

    /// <summary>Oddiy HTTP (TCP:80) so'rov sarlavhasidan Host domenini ajratib oladi.</summary>
    public static bool TryExtractHttpHost(ReadOnlySpan<byte> payload, out string host) =>
        TryExtractHttpRequest(payload, out host, out _);

    /// <summary>Oddiy HTTP (TCP:80) so'rovidan ham Host domenini, ham aniq URL yo'lini (/ads/banner.js) ajratib oladi.</summary>
    public static bool TryExtractHttpRequest(ReadOnlySpan<byte> payload, out string host, out string path)
    {
        host = "";
        path = "/";
        if (payload.Length < 16) return false;
        byte b0 = payload[0];
        if (b0 is not ((byte)'G' or (byte)'P' or (byte)'H' or (byte)'O')) return false;

        int scanLen = Math.Min(payload.Length, 1024);
        string text = Encoding.ASCII.GetString(payload.Slice(0, scanLen));

        int sp1 = text.IndexOf(' ');
        if (sp1 > 0 && sp1 < 10)
        {
            int sp2 = text.IndexOf(' ', sp1 + 1);
            int eol = text.IndexOf('\r', sp1 + 1);
            int endPath = sp2 > sp1 && (eol < 0 || sp2 < eol) ? sp2 : eol;
            if (endPath > sp1 + 1) path = text[(sp1 + 1)..endPath].Trim();
        }

        int idx = text.IndexOf("\r\nHost:", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return false;
        int start = idx + 7;
        int end = text.IndexOf('\r', start);
        if (end < 0) end = text.Length;
        string raw = text[start..end].Trim();
        int colon = raw.IndexOf(':');
        if (colon >= 0) raw = raw[..colon];
        raw = raw.Trim('.').ToLowerInvariant();
        if (raw.Length < 4 || !raw.Contains('.')) return false;
        host = raw;
        return true;
    }

    /// <summary>Benchmark uchun oddiy DNS A-so'rov payloadini yasaydi.</summary>
    public static byte[] BuildSimpleQuery(string domain, ushort txId = 0x1234)
    {
        var parts = domain.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        int qLen = parts.Sum(p => 1 + p.Length) + 1 + 4;
        byte[] buf = new byte[12 + qLen];
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(0, 2), txId);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2, 2), 0x0100); // RD=1
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(4, 2), 1); // QDCOUNT=1
        int pos = 12;
        foreach (string label in parts)
        {
            buf[pos++] = (byte)label.Length;
            Encoding.ASCII.GetBytes(label, buf.AsSpan(pos, label.Length));
            pos += label.Length;
        }
        buf[pos++] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(pos, 2), TypeA);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(pos + 2, 2), 1);
        return buf;
    }

    public static ushort ComputeChecksum(ReadOnlySpan<byte> data)
    {
        uint sum = SumWords(data);
        return FoldChecksum(sum);
    }

    private static ushort ComputeUdpChecksumV4(ReadOnlySpan<byte> srcIp, ReadOnlySpan<byte> dstIp, ReadOnlySpan<byte> udp) =>
        ComputeTransportChecksumV4(srcIp, dstIp, TlsSniParser.ProtoUdp, udp);

    private static ushort ComputeUdpChecksumV6(ReadOnlySpan<byte> srcIp, ReadOnlySpan<byte> dstIp, ReadOnlySpan<byte> udp) =>
        ComputeTransportChecksumV6(srcIp, dstIp, TlsSniParser.ProtoUdp, udp);

    private static ushort ComputeTransportChecksumV4(ReadOnlySpan<byte> srcIp, ReadOnlySpan<byte> dstIp, byte proto, ReadOnlySpan<byte> l4)
    {
        uint sum = 0;
        sum += SumWords(srcIp);
        sum += SumWords(dstIp);
        sum += proto;
        sum += (uint)l4.Length;
        sum += SumWords(l4);
        return FoldChecksum(sum);
    }

    private static ushort ComputeTransportChecksumV6(ReadOnlySpan<byte> srcIp, ReadOnlySpan<byte> dstIp, byte proto, ReadOnlySpan<byte> l4)
    {
        uint sum = 0;
        sum += SumWords(srcIp);
        sum += SumWords(dstIp);
        sum += (uint)l4.Length;
        sum += proto;
        sum += SumWords(l4);
        return FoldChecksum(sum);
    }

    private static uint SumWords(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        for (; i + 1 < data.Length; i += 2)
            sum += (uint)((data[i] << 8) | data[i + 1]);
        if (i < data.Length)
            sum += (uint)(data[i] << 8);
        return sum;
    }

    private static ushort FoldChecksum(uint sum)
    {
        while ((sum >> 16) != 0)
            sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }
}
