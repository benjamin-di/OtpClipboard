using System.Buffers.Binary;
using System.Text;

namespace OtpClipboard.Transport;

/// <summary>只读 OBEX 会话，负责连接、目录切换、连续 GET 和报文长度校验。</summary>
public sealed class ObexReader(Stream input, Stream output)
{
    private byte[] _connection = [];

    public async Task ConnectAsync(byte[] target, IEnumerable<string> pathSegments, CancellationToken token)
    {
        var packet = await ExchangeAsync(0x80, [0x10, 0, 0x20, 0, .. Header(0x46, target)], token);
        if (packet.Code != 0xA0 || packet.Data.Length < 4)
            throw new IOException("手机拒绝了蓝牙访问请求。");
        foreach (var field in Headers(packet.Data, 4))
            if (field.Id == 0xCB) _connection = [0xCB, .. field.Value];

        foreach (var folder in pathSegments)
        {
            var path = await ExchangeAsync(0x85, [2, 0, .. _connection, .. Name(folder)], token);
            if (path.Code != 0xA0) throw new IOException("无法打开蓝牙服务目录。");
        }
    }

    public async Task<byte[]> GetAsync(string type, string name, byte[] args, CancellationToken token)
    {
        byte[] request = [.. _connection, .. Header(0x42, Encoding.ASCII.GetBytes(type + "\0")),
            .. Name(name), .. Header(0x4C, args)];
        using var body = new MemoryStream();
        for (int i = 0; i < 64; i++)
        {
            var packet = await ExchangeAsync(0x83, request, token);
            if (packet.Code is not (0x90 or 0xA0)) throw new IOException($"OBEX 读取失败（{packet.Code:X2}）。");
            foreach (var field in Headers(packet.Data, 0))
            {
                if (field.Id is not (0x48 or 0x49)) continue;
                if (body.Length + field.Value.Length > 65536) throw new InvalidDataException("OBEX 内容过长。");
                body.Write(field.Value);
            }
            if (packet.Code == 0xA0) return body.ToArray();
            request = _connection;
        }
        throw new InvalidDataException("OBEX 分片过多。");
    }

    private static byte[] Name(string name) => Header(1, Encoding.BigEndianUnicode.GetBytes(name + "\0"));

    private static byte[] Header(byte id, byte[] data) =>
        [id, (byte)((data.Length + 3) >> 8), (byte)(data.Length + 3), .. data];

    private async Task<(byte Code, byte[] Data)> ExchangeAsync(byte op, byte[] data, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await output.WriteAsync(Header(op, data), deadline.Token);
        await output.FlushAsync(deadline.Token);
        var header = new byte[3];
        await input.ReadExactlyAsync(header, deadline.Token);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(1)) - 3;
        if (length is < 0 or > 8189) throw new InvalidDataException("OBEX 数据包长度异常。");
        var payload = new byte[length];
        await input.ReadExactlyAsync(payload, deadline.Token);
        return (header[0], payload);
    }

    private static IEnumerable<(byte Id, byte[] Value)> Headers(byte[] data, int offset)
    {
        while (offset < data.Length)
        {
            byte id = data[offset++];
            int size;
            if (id >= 0x80) size = id < 0xC0 ? 1 : 4;
            else
            {
                if (offset + 2 > data.Length) throw new InvalidDataException("OBEX 头部不完整。");
                size = data[offset] * 256 + data[offset + 1] - 3;
                offset += 2;
            }
            if (size < 0 || offset + size > data.Length) throw new InvalidDataException("OBEX 头部长度异常。");
            yield return (id, data[offset..(offset + size)]);
            offset += size;
        }
    }
}
