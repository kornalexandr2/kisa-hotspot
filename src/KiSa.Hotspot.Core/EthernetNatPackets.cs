#nullable enable
using System;
using System.Buffers.Binary;

namespace KiSa.Hotspot.Core;

public readonly record struct EthernetIpv4Info(
    int IpOffset,
    int HeaderLength,
    int TotalLength,
    byte Protocol,
    uint SrcIp,
    uint DstIp,
    bool IsFragment);

public static class EthernetNatPackets
{
    public const byte ProtocolIcmp = 1;
    public const byte ProtocolTcp = 6;
    public const byte ProtocolUdp = 17;

    public static bool TryParse(ReadOnlySpan<byte> frame, out EthernetIpv4Info info)
    {
        info = default;
        if (frame.Length < 14)
        {
            return false;
        }

        var offset = 14;
        var etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(12, 2));
        if (etherType == 0x8100)
        {
            if (frame.Length < 18)
            {
                return false;
            }

            offset = 18;
            etherType = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(16, 2));
        }

        if (etherType != 0x0800 || frame.Length < offset + 20)
        {
            return false;
        }

        var ip = frame.Slice(offset);
        if ((ip[0] >> 4) != 4)
        {
            return false;
        }

        var ihl = (ip[0] & 0x0F) * 4;
        if (ihl < 20 || ip.Length < ihl)
        {
            return false;
        }

        var totalLength = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(2, 2));
        if (totalLength < ihl || totalLength > ip.Length)
        {
            return false;
        }

        var flagsAndOffset = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(6, 2));
        var fragment = (flagsAndOffset & 0x3FFF) != 0;
        var protocol = ip[9];
        var src = BinaryPrimitives.ReadUInt32BigEndian(ip.Slice(12, 4));
        var dst = BinaryPrimitives.ReadUInt32BigEndian(ip.Slice(16, 4));
        info = new EthernetIpv4Info(offset, ihl, totalLength, protocol, src, dst, fragment);
        return true;
    }

    public static ushort ReadUInt16(ReadOnlySpan<byte> frame, int ipOffset, int relativeOffset)
        => BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(ipOffset + relativeOffset, 2));

    public static uint ReadUInt32(ReadOnlySpan<byte> frame, int ipOffset, int relativeOffset)
        => BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(ipOffset + relativeOffset, 4));

    public static uint IpToUInt32(string text)
    {
        var bytes = System.Net.IPAddress.Parse(text).GetAddressBytes();
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    public static string UInt32ToIp(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
    }

    /// <summary>Rewrites IPv4 addresses, L4 ports/ICMP id and recalculates IPv4 + TCP/UDP/ICMP checksums in place.</summary>
    public static void Rewrite(
        Span<byte> frame,
        in EthernetIpv4Info info,
        uint newSrcIp,
        uint newDstIp,
        ushort? newSrcPort = null,
        ushort? newDstPort = null,
        ushort? newIcmpId = null)
    {
        var ipOffset = info.IpOffset;
        var ip = frame.Slice(ipOffset);
        BinaryPrimitives.WriteUInt32BigEndian(ip.Slice(12, 4), newSrcIp);
        BinaryPrimitives.WriteUInt32BigEndian(ip.Slice(16, 4), newDstIp);

        var ihl = info.HeaderLength;
        if (info.Protocol is ProtocolTcp or ProtocolUdp)
        {
            if (newSrcPort is { } srcPort)
            {
                BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl, 2), srcPort);
            }

            if (newDstPort is { } dstPort)
            {
                BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl + 2, 2), dstPort);
            }
        }
        else if (info.Protocol == ProtocolIcmp && newIcmpId is { } icmpId)
        {
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl + 4, 2), icmpId);
        }

        RecalculateChecksums(frame, info);
    }

    public static void RecalculateChecksums(Span<byte> frame, in EthernetIpv4Info info)
    {
        var ip = frame.Slice(info.IpOffset);
        var ihl = info.HeaderLength;
        var totalLength = info.TotalLength;

        switch (info.Protocol)
        {
            case ProtocolTcp:
                ip[ihl + 16] = 0;
                ip[ihl + 17] = 0;
                var tcpChecksum = ComputeTransportChecksum(ip, ihl, totalLength, ProtocolTcp);
                BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl + 16, 2), tcpChecksum);
                break;

            case ProtocolUdp:
                ip[ihl + 6] = 0;
                ip[ihl + 7] = 0;
                var udpChecksum = ComputeTransportChecksum(ip, ihl, totalLength, ProtocolUdp);
                if (udpChecksum == 0)
                {
                    udpChecksum = 0xFFFF;
                }

                BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl + 6, 2), udpChecksum);
                break;

            case ProtocolIcmp:
                ip[ihl + 2] = 0;
                ip[ihl + 3] = 0;
                var icmpChecksum = ComputeChecksum(ip.Slice(ihl, totalLength - ihl));
                BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(ihl + 2, 2), icmpChecksum);
                break;
        }

        ip[10] = 0;
        ip[11] = 0;
        var ipChecksum = ComputeChecksum(ip.Slice(0, ihl));
        BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(10, 2), ipChecksum);
    }

    public static ushort ComputeChecksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        SumBytes(data, ref sum);
        return Fold(sum);
    }

    public static ushort ComputeTransportChecksum(ReadOnlySpan<byte> ip, int ihl, int totalLength, byte protocol)
    {
        uint sum = 0;
        AddUInt32(ip.Slice(12, 4), ref sum);
        AddUInt32(ip.Slice(16, 4), ref sum);
        sum += protocol;
        sum += (uint)(totalLength - ihl);
        SumBytes(ip.Slice(ihl, totalLength - ihl), ref sum);
        return Fold(sum);
    }

    private static void AddUInt32(ReadOnlySpan<byte> bytes, ref uint sum)
    {
        sum += (uint)((bytes[0] << 8) | bytes[1]);
        sum += (uint)((bytes[2] << 8) | bytes[3]);
    }

    private static void SumBytes(ReadOnlySpan<byte> data, ref uint sum)
    {
        var i = 0;
        for (; i + 1 < data.Length; i += 2)
        {
            sum += (uint)((data[i] << 8) | data[i + 1]);
        }

        if (i < data.Length)
        {
            sum += (uint)(data[i] << 8);
        }
    }

    private static ushort Fold(uint sum)
    {
        while ((sum >> 16) != 0)
        {
            sum = (sum & 0xFFFF) + (sum >> 16);
        }

        return (ushort)~sum;
    }
}
