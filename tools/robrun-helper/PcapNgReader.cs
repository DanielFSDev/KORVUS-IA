using System.Buffers.Binary;
using System.Net;

namespace RobRunHelper;

public sealed record CapturedUdpPacket(
    DateTime Timestamp,
    IPAddress Source,
    int SourcePort,
    IPAddress Destination,
    int DestinationPort,
    byte[] Payload);

public static class PcapNgReader
{
    public static IReadOnlyList<CapturedUdpPacket> ReadUdpPackets(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        var packets = new List<RawPacket>();
        var interfaces = new List<InterfaceInfo>();

        int position = 0;
        while (position + 12 <= file.Length)
        {
            uint blockType = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(position, 4));
            uint blockLength = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(position + 4, 4));
            if (blockLength < 12 || position + blockLength > file.Length)
                break;

            int bodyStart = position + 8;
            int bodyLength = (int)blockLength - 12;

            if (blockType == 0x00000001)
            {
                interfaces.Add(ParseInterface(file.AsSpan(bodyStart, bodyLength)));
            }
            else if (blockType == 0x00000006 && bodyLength >= 20)
            {
                uint interfaceId = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(bodyStart, 4));
                uint timestampHigh = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(bodyStart + 4, 4));
                uint timestampLow = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(bodyStart + 8, 4));
                uint capturedLength = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(bodyStart + 12, 4));
                if (capturedLength <= (uint)(bodyLength - 20))
                {
                    ulong rawTimestamp = ((ulong)timestampHigh << 32) | timestampLow;
                    double resolution = interfaceId < interfaces.Count ? interfaces[(int)interfaceId].TimestampResolution : 1e-6;
                    DateTime timestamp = DateTime.UnixEpoch.AddSeconds(rawTimestamp * resolution);
                    byte[] data = file.AsSpan(bodyStart + 20, (int)capturedLength).ToArray();
                    packets.Add(new RawPacket(interfaceId, timestamp, data));
                }
            }
            else if (blockType == 0x00000003 && bodyLength >= 4)
            {
                uint originalLength = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(bodyStart, 4));
                int dataLength = (int)Math.Min(originalLength, (uint)(bodyLength - 4));
                byte[] data = file.AsSpan(bodyStart + 4, dataLength).ToArray();
                packets.Add(new RawPacket(0, DateTime.MinValue, data));
            }

            position += (int)blockLength;
        }

        var result = new List<CapturedUdpPacket>();
        foreach (RawPacket packet in packets)
        {
            InterfaceInfo iface = (int)packet.InterfaceId < interfaces.Count
                ? interfaces[(int)packet.InterfaceId]
                : new InterfaceInfo(1, 1e-6);

            if (TryParseUdpPacket(packet.Timestamp, iface.LinkType, packet.Data, out CapturedUdpPacket? udp) && udp != null)
                result.Add(udp);
        }

        return result;
    }

    private static InterfaceInfo ParseInterface(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8)
            return new InterfaceInfo(1, 1e-6);

        int linkType = BinaryPrimitives.ReadUInt16LittleEndian(body);
        double resolution = 1e-6;
        int optionOffset = 8;

        while (optionOffset + 4 <= body.Length)
        {
            int code = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(optionOffset, 2));
            int length = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(optionOffset + 2, 2));
            optionOffset += 4;

            if (code == 0)
                break;

            if (optionOffset + length > body.Length)
                break;

            if (code == 9 && length >= 1)
            {
                byte value = body[optionOffset];
                resolution = (value & 0x80) != 0
                    ? Math.Pow(2, -(value & 0x7F))
                    : Math.Pow(10, -value);
            }

            optionOffset += (length + 3) & ~3;
        }

        return new InterfaceInfo(linkType, resolution);
    }

    private static bool TryParseUdpPacket(DateTime timestamp, int linkType, ReadOnlySpan<byte> data, out CapturedUdpPacket? packet)
    {
        packet = null;

        int ipOffset;
        if (linkType == 1)
        {
            if (data.Length < 14)
                return false;

            int etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(12, 2));
            ipOffset = 14;
            if (etherType == 0x8100 || etherType == 0x88A8)
            {
                if (data.Length < 18)
                    return false;
                etherType = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(16, 2));
                ipOffset = 18;
            }

            if (etherType != 0x0800)
                return false;
        }
        else if (linkType == 101)
        {
            ipOffset = 0;
        }
        else
        {
            return false;
        }

        if (data.Length < ipOffset + 20)
            return false;

        ReadOnlySpan<byte> ip = data.Slice(ipOffset);
        if ((ip[0] >> 4) != 4)
            return false;

        int headerLength = (ip[0] & 0x0F) * 4;
        if (headerLength < 20 || ip.Length < headerLength + 8 || ip[9] != 17)
            return false;

        int totalLength = BinaryPrimitives.ReadUInt16BigEndian(ip.Slice(2, 2));
        int ipLimit = totalLength >= headerLength + 8 && totalLength <= ip.Length ? totalLength : ip.Length;
        if (ipLimit < headerLength + 8)
            return false;

        ReadOnlySpan<byte> udp = ip.Slice(headerLength, ipLimit - headerLength);
        int sourcePort = BinaryPrimitives.ReadUInt16BigEndian(udp.Slice(0, 2));
        int destinationPort = BinaryPrimitives.ReadUInt16BigEndian(udp.Slice(2, 2));
        int udpLength = BinaryPrimitives.ReadUInt16BigEndian(udp.Slice(4, 2));
        if (udpLength < 8)
            return false;

        int payloadLength = Math.Min(udpLength - 8, udp.Length - 8);
        if (payloadLength <= 0)
            return false;

        IPAddress source = new(ip.Slice(12, 4));
        IPAddress destination = new(ip.Slice(16, 4));
        byte[] payload = udp.Slice(8, payloadLength).ToArray();
        packet = new CapturedUdpPacket(timestamp, source, sourcePort, destination, destinationPort, payload);
        return true;
    }

    private readonly record struct RawPacket(uint InterfaceId, DateTime Timestamp, byte[] Data);
    private readonly record struct InterfaceInfo(int LinkType, double TimestampResolution);
}
