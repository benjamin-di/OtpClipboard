using System.Buffers.Binary;
using System.Text;

namespace OtpClipboard.Drivers;

public readonly record struct AncsEvent(uint Uid, NotificationChange Change, byte Category, long Revision)
{
    public NotificationCategory Classify(string appId) => appId switch
    {
        "com.apple.MobileSMS" => NotificationCategory.Sms,
        "com.apple.mobilemail" => NotificationCategory.Email,
        _ => Category switch
        {
            1 or 2 or 3 => NotificationCategory.Call,
            4 => NotificationCategory.Messaging,
            6 => NotificationCategory.Email,
            _ => NotificationCategory.Other,
        }
    };
}

/// <summary>只跟踪本次连接后新增的 UID。更新或移除可使排队中的旧版本失效。</summary>
public sealed class AncsEvents
{
    private readonly Dictionary<uint, long> _active = [];
    private readonly Queue<(uint Uid, long Revision)> _order = new();
    private long _revision;

    public bool IsCurrent(AncsEvent item) => _active.GetValueOrDefault(item.Uid) == item.Revision;

    public bool TryRead(ReadOnlySpan<byte> packet, out AncsEvent item)
    {
        item = default;
        if (packet.Length != 8 || packet[0] > 2 || (packet[1] & 4) != 0) return false;
        uint uid = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
        var change = (NotificationChange)packet[0];
        if ((change == NotificationChange.Added) == _active.ContainsKey(uid)) return false;
        item = new(uid, change, packet[2], ++_revision);
        if (change == NotificationChange.Removed) _active.Remove(uid);
        else
        {
            _active[uid] = item.Revision;
            _order.Enqueue((uid, item.Revision));
            if (_order.Count > 512)
            {
                var old = _order.Dequeue();
                if (_active.GetValueOrDefault(old.Uid) == old.Revision) _active.Remove(old.Uid);
            }
        }
        return true;
    }
}

/// <summary>ANCS Get Notification Attributes。串行请求，一次只组装一个 UID 的响应。</summary>
public sealed class AncsResponse(uint uid)
{
    private const byte GetAttributes = 0, AppIdentifier = 0, Title = 1, Subtitle = 2, Message = 3;
    private const ushort TitleLimit = 256, MessageLimit = 2048;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly byte[] _buffer = new byte[5 + 4 * 3 + 2 * TitleLimit + MessageLimit + 512];
    private int _count;

    public byte[] CreateRequest()
    {
        byte[] request = [GetAttributes, 0, 0, 0, 0, Title, 0, 0, Message, 0, 0, AppIdentifier, Subtitle, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(1), uid);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(6), TitleLimit);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(9), MessageLimit);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(13), TitleLimit);
        return request;
    }

    public bool Append(ReadOnlySpan<byte> fragment, out NotificationText text)
    {
        text = default;
        if (fragment.IsEmpty || fragment.Length > _buffer.Length - _count)
            throw new InvalidDataException("ANCS 分片长度无效。");
        fragment.CopyTo(_buffer.AsSpan(_count));
        _count += fragment.Length;
        if (_count < 5) return false;
        if (_buffer[0] != GetAttributes || BinaryPrimitives.ReadUInt32LittleEndian(_buffer.AsSpan(1)) != uid)
            throw new InvalidDataException("ANCS 响应与当前请求不符。");

        int offset = 5;
        if (!ReadField(ref offset, Title, TitleLimit, out var title) ||
            !ReadField(ref offset, Message, MessageLimit, out var message) ||
            !ReadField(ref offset, AppIdentifier, 512, out var app) ||
            !ReadField(ref offset, Subtitle, TitleLimit, out var subtitle)) return false;
        if (offset != _count) throw new InvalidDataException("ANCS 响应包含多余数据。");

        // 达到请求上限的字段可能被截断，不向下游传递不完整文本。
        string body = message.Length == MessageLimit ? "" : Utf8.GetString(message);
        string heading = title.Length == TitleLimit ? "" : Utf8.GetString(title);
        text = new(heading, body, subtitle.Length == TitleLimit ? "" : Utf8.GetString(subtitle), Utf8.GetString(app));
        return true;
    }

    private bool ReadField(ref int offset, byte id, int limit, out ReadOnlySpan<byte> value)
    {
        value = default;
        if (_count - offset < 3) return false;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(_buffer.AsSpan(offset + 1));
        if (_buffer[offset] != id || length > limit)
            throw new InvalidDataException("ANCS 属性或长度无效。");
        offset += 3;
        if (_count - offset < length) return false;
        value = _buffer.AsSpan(offset, length);
        offset += length;
        return true;
    }
}
