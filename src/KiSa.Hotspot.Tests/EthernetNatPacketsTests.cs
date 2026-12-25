using System;
using System.Buffers.Binary;
using KiSa.Hotspot.Core;

namespace KiSa.Hotspot.Tests;

public sealed class EthernetNatPacketsTests
{
    [Fact]
    public void UdpRewrite_UpdatesAddressPortAndChecksums()
    {
        var frame = BuildFrame("10.20.30.40", "198.51.100.8", EthernetNatPackets.ProtocolUdp, 61684, 53, new byte[] { 1, 2, 3, 4, 5 });
        Assert.True(EthernetNatPackets.TryParse(frame, out var info));
        EthernetNatPackets.Rewrite(frame, info, EthernetNatPackets.IpToUInt32("203.0.113.58"), info.DstIp, newSrcPort: 35001);
        Assert.True(EthernetNatPackets.TryParse(frame, out var rewritten));
        Assert.Equal(EthernetNatPackets.IpToUInt32("203.0.113.58"), rewritten.SrcIp);
        Assert.Equal((ushort)35001, EthernetNatPackets.ReadUInt16(frame, rewritten.IpOffset, rewritten.HeaderLength));
        Assert.Equal(0, EthernetNatPackets.ComputeChecksum(frame.AsSpan(rewritten.IpOffset, rewritten.HeaderLength)));
        Assert.Equal(0, EthernetNatPackets.ComputeTransportChecksum(frame.AsSpan(rewritten.IpOffset), rewritten.HeaderLength, rewritten.TotalLength, EthernetNatPackets.ProtocolUdp));
    }

    [Fact]
    public void TcpRewrite_UpdatesChecksums()
    {
        var frame = BuildFrame("192.168.50.246", "198.51.100.1", EthernetNatPackets.ProtocolTcp, 50500, 443, new byte[20]);
        Assert.True(EthernetNatPackets.TryParse(frame, out var info));
        EthernetNatPackets.Rewrite(frame, info, EthernetNatPackets.IpToUInt32("203.0.113.58"), info.DstIp, newSrcPort: 35002);
        Assert.True(EthernetNatPackets.TryParse(frame, out var rewritten));
        Assert.Equal(EthernetNatPackets.IpToUInt32("203.0.113.58"), rewritten.SrcIp);
        Assert.Equal(0, EthernetNatPackets.ComputeChecksum(frame.AsSpan(rewritten.IpOffset, rewritten.HeaderLength)));
        Assert.Equal(0, EthernetNatPackets.ComputeTransportChecksum(frame.AsSpan(rewritten.IpOffset), rewritten.HeaderLength, rewritten.TotalLength, EthernetNatPackets.ProtocolTcp));
    }

    [Fact]
    public void IcmpRewrite_UpdatesIdAndChecksums()
    {
        var icmp = new byte[] { 8, 0, 0, 0, 1, 0, 0, 1, 0xAA, 0xBB };
        var frame = BuildFrame("192.168.50.246", "198.51.100.8", EthernetNatPackets.ProtocolIcmp, 0, 0, icmp);
        Assert.True(EthernetNatPackets.TryParse(frame, out var info));
        EthernetNatPackets.Rewrite(frame, info, EthernetNatPackets.IpToUInt32("203.0.113.58"), info.DstIp, newIcmpId: 35003);
        Assert.True(EthernetNatPackets.TryParse(frame, out var rewritten));
        Assert.Equal((ushort)35003, EthernetNatPackets.ReadUInt16(frame, rewritten.IpOffset, rewritten.HeaderLength + 4));
        Assert.Equal(0, EthernetNatPackets.ComputeChecksum(frame.AsSpan(rewritten.IpOffset, rewritten.HeaderLength)));
        Assert.Equal(0, EthernetNatPackets.ComputeChecksum(frame.AsSpan(rewritten.IpOffset + rewritten.HeaderLength, rewritten.TotalLength - rewritten.HeaderLength)));
    }

    [Fact]
    public void Parse_RejectsArpAndShortFrames()
    {
        var arp = new byte[60];
        arp[12] = 0x08;
        arp[13] = 0x06;
        Assert.False(EthernetNatPackets.TryParse(arp, out _));
        Assert.False(EthernetNatPackets.TryParse(new byte[10], out _));
    }

    [Fact]
    public void Parse_DetectsFragments()
    {
        var frame = BuildFrame("10.20.30.40", "198.51.100.8", EthernetNatPackets.ProtocolUdp, 40000, 53, new byte[] { 1, 2, 3 });
        frame[14 + 6] |= 0x20;
        Assert.True(EthernetNatPackets.TryParse(frame, out var info));
        Assert.True(info.IsFragment);
    }

    private static byte[] BuildFrame(string src, string dst, byte protocol, ushort srcPort, ushort dstPort, byte[] payload)
    {
        var l4Length = protocol switch
        {
            EthernetNatPackets.ProtocolTcp => 20 + payload.Length,
            EthernetNatPackets.ProtocolUdp => 8 + payload.Length,
            EthernetNatPackets.ProtocolIcmp => payload.Length,
            _ => 0,
        };
        var frame = new byte[14 + 20 + l4Length];
        frame[12] = 0x08;
        frame[13] = 0x00;
        var ip = frame.AsSpan(14);
        ip[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(2, 2), (ushort)(20 + l4Length));
        BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(6, 2), 0x4000);
        ip[8] = 64;
        ip[9] = protocol;
        BinaryPrimitives.WriteUInt32BigEndian(ip.Slice(12, 4), EthernetNatPackets.IpToUInt32(src));
        BinaryPrimitives.WriteUInt32BigEndian(ip.Slice(16, 4), EthernetNatPackets.IpToUInt32(dst));

        if (protocol == EthernetNatPackets.ProtocolTcp)
        {
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(20, 2), srcPort);
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(22, 2), dstPort);
            ip[32] = 0x50;
            ip[33] = 0x02;
            payload.CopyTo(ip.Slice(40));
        }
        else if (protocol == EthernetNatPackets.ProtocolUdp)
        {
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(20, 2), srcPort);
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(22, 2), dstPort);
            BinaryPrimitives.WriteUInt16BigEndian(ip.Slice(24, 2), (ushort)(8 + payload.Length));
            payload.CopyTo(ip.Slice(28));
        }
        else
        {
            payload.CopyTo(ip.Slice(20));
        }

        EthernetNatPackets.RecalculateChecksums(frame, new EthernetIpv4Info(14, 20, 20 + l4Length, protocol,
            EthernetNatPackets.IpToUInt32(src), EthernetNatPackets.IpToUInt32(dst), false));
        return frame;
    }
}
