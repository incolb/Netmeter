using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace TrafficMonitor.Services.Net;

public readonly record struct ParsedPacket(
    int IpVersion,
    byte Protocol,
    string SrcIp,
    string DstIp,
    int SrcPort,
    int DstPort,
    int PayloadOffset,
    int PayloadLength);

/// <summary>IPv4/IPv6 + TCP/UDP sarlavhalarini va TLS ClientHello SNI domen nomini ajratib oladi.</summary>
public static class TlsSniParser
{
    public const byte ProtoTcp = 6;
    public const byte ProtoUdp = 17;

    public static bool TryParsePacket(ReadOnlySpan<byte> pkt, out ParsedPacket parsed)
    {
        parsed = default;
        if (pkt.Length < 20) return false;
        int ver = pkt[0] >> 4;
        byte proto;
        int ipHeaderLen;
        string srcIp, dstIp;

        if (ver == 4)
        {
            ipHeaderLen = (pkt[0] & 0x0F) * 4;
            if (ipHeaderLen < 20 || pkt.Length < ipHeaderLen) return false;
            proto = pkt[9];
            srcIp = new IPAddress(pkt.Slice(12, 4)).ToString();
            dstIp = new IPAddress(pkt.Slice(16, 4)).ToString();
        }
        else if (ver == 6)
        {
            if (pkt.Length < 40) return false;
            ipHeaderLen = 40;
            proto = pkt[6];
            srcIp = new IPAddress(pkt.Slice(8, 16)).ToString();
            dstIp = new IPAddress(pkt.Slice(24, 16)).ToString();
        }
        else
        {
            return false;
        }

        int srcPort = 0, dstPort = 0, l4Len = 0;
        if (proto == ProtoTcp)
        {
            if (pkt.Length < ipHeaderLen + 20) return false;
            srcPort = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(ipHeaderLen, 2));
            dstPort = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(ipHeaderLen + 2, 2));
            l4Len = (pkt[ipHeaderLen + 12] >> 4) * 4;
            if (l4Len < 20 || pkt.Length < ipHeaderLen + l4Len) return false;
        }
        else if (proto == ProtoUdp)
        {
            if (pkt.Length < ipHeaderLen + 8) return false;
            srcPort = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(ipHeaderLen, 2));
            dstPort = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(ipHeaderLen + 2, 2));
            l4Len = 8;
        }

        int payloadOff = ipHeaderLen + l4Len;
        int payloadLen = Math.Max(0, pkt.Length - payloadOff);
        parsed = new ParsedPacket(ver, proto, srcIp, dstIp, srcPort, dstPort, payloadOff, payloadLen);
        return true;
    }

    public static bool TryExtractSni(ReadOnlySpan<byte> payload, out string sni)
    {
        sni = "";
        // TLS Record: ContentType=22 (Handshake), Version >= 3.0, Length
        if (payload.Length < 43 || payload[0] != 0x16 || payload[1] != 0x03) return false;
        int recLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3, 2));
        if (payload.Length < 5 + Math.Min(recLen, 1)) return false;

        int pos = 5;
        // HandshakeType=1 (ClientHello)
        if (pos + 4 > payload.Length || payload[pos] != 0x01) return false;
        pos += 4; // type (1) + length (3)
        pos += 2 + 32; // client_version (2) + random (32)
        if (pos >= payload.Length) return false;

        // Session ID
        int sessLen = payload[pos++];
        pos += sessLen;
        if (pos + 2 > payload.Length) return false;

        // Cipher Suites
        int csLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
        pos += 2 + csLen;
        if (pos >= payload.Length) return false;

        // Compression Methods
        int compLen = payload[pos++];
        pos += compLen;
        if (pos + 2 > payload.Length) return false;

        // Extensions
        int extTotal = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
        pos += 2;
        int extEnd = Math.Min(payload.Length, pos + extTotal);

        while (pos + 4 <= extEnd)
        {
            ushort extType = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
            ushort extLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 2, 2));
            pos += 4;
            if (pos + extLen > extEnd) break;

            if (extType == 0x0000 && extLen >= 5) // server_name
            {
                int listLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
                int p = pos + 2;
                int listEnd = Math.Min(pos + 2 + listLen, pos + extLen);
                while (p + 3 <= listEnd)
                {
                    byte nameType = payload[p];
                    int nameLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(p + 1, 2));
                    p += 3;
                    if (p + nameLen > listEnd) break;
                    if (nameType == 0x00 && nameLen > 0 && nameLen <= 253)
                    {
                        string host = Encoding.ASCII.GetString(payload.Slice(p, nameLen)).Trim().ToLowerInvariant();
                        if (host.Contains('.') && !host.Any(char.IsControl))
                        {
                            sni = host;
                            return true;
                        }
                    }
                    p += nameLen;
                }
            }
            pos += extLen;
        }
        return false;
    }
}
