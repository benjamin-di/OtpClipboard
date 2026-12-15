using System.Buffers.Binary;

namespace OtpClipboard.Transport;

/// <summary>读取 Windows 提供的 SDP ServiceClassIDList（0x0001）。不把属性值中的任意两字节当成协议编号。</summary>
public static class ServiceClasses
{
    public static bool TryRead(ReadOnlySpan<byte> record, out ushort[] ids)
    {
        ids = [];
        if (!Element(ref record, out var type, out var attributes) || type != 6 || !record.IsEmpty) return false;
        while (!attributes.IsEmpty)
        {
            if (!Element(ref attributes, out type, out var key) || type != 1 || key.Length != 2 ||
                !Element(ref attributes, out type, out var value)) return false;
            if (BinaryPrimitives.ReadUInt16BigEndian(key) != 1) continue;
            if (type != 6) return false;
            var classes = new List<ushort>();
            while (!value.IsEmpty)
            {
                if (!Element(ref value, out type, out var uuid) || type != 3) return false;
                if (uuid.Length == 2) classes.Add(BinaryPrimitives.ReadUInt16BigEndian(uuid));
                else if (uuid.Length is 4 or 16)
                {
                    if (uuid.Length == 16 && !uuid[4..].SequenceEqual(
                        new byte[] { 0, 0, 0x10, 0, 0x80, 0, 0, 0x80, 0x5f, 0x9b, 0x34, 0xfb })) continue;
                    uint number = BinaryPrimitives.ReadUInt32BigEndian(uuid);
                    if (number <= ushort.MaxValue) classes.Add((ushort)number);
                }
                else return false;
            }
            ids = classes.ToArray();
            return true;
        }
        return false;
    }

    private static bool Element(ref ReadOnlySpan<byte> data, out int type, out ReadOnlySpan<byte> value)
    {
        value = default;
        type = 0;
        if (data.IsEmpty) return false;
        type = data[0] >> 3;
        int size = data[0] & 7;
        data = data[1..];
        int length = type == 0 ? 0 : 1 << size;
        if (size >= 5)
        {
            int bytes = 1 << (size - 5);
            if (data.Length < bytes) return false;
            uint n = bytes == 1 ? data[0] : bytes == 2 ? BinaryPrimitives.ReadUInt16BigEndian(data) :
                BinaryPrimitives.ReadUInt32BigEndian(data);
            if (n > int.MaxValue) return false;
            length = (int)n;
            data = data[bytes..];
        }
        if (length > data.Length) return false;
        value = data[..length];
        data = data[length..];
        return true;
    }
}
