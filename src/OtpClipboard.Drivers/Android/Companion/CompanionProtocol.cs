using System.Buffers.Binary;
using System.Text.Json;

namespace OtpClipboard.Drivers;

public static class CompanionProtocol
{
    public const string ServiceUuid = "7e350598-7864-4c87-917b-60186c3818c4";

    private sealed record Frame(string? Package, string? Title, string? Body, DeviceDetails? Device,
        string? Id, string? Category, bool Removed);

    public static async Task<IncomingNotification?> ReadAsync(Stream input, CancellationToken token,
        Action<DeviceDetails>? reportDevice = null)
    {
        byte[] size = new byte[4];
        await input.ReadExactlyAsync(size, token);
        int count = BinaryPrimitives.ReadInt32BigEndian(size);
        if (count == 0) return null; // 心跳
        if (count is < 0 or > 32768) throw new InvalidDataException("伴侣数据长度异常。");
        var bytes = new byte[count];
        await input.ReadExactlyAsync(bytes, token);
        var frame = JsonSerializer.Deserialize<Frame>(bytes);
        if (frame?.Device is { } details && frame.Package is null && frame.Title is null && frame.Body is null &&
            frame.Id is null && !frame.Removed)
        {
            reportDevice?.Invoke(details.Clean());
            return null;
        }
        if (frame is null || string.IsNullOrWhiteSpace(frame.Package) || frame.Package.Length > 256 ||
            !frame.Package.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_') ||
            frame.Device is not null || (frame.Id != null && !Guid.TryParseExact(frame.Id, "D", out _)) ||
            frame.Title is null || frame.Body is null || frame.Title.Length > 1024 || frame.Body.Length > 8192)
            throw new InvalidDataException("伴侣数据无效。");
        if (frame.Removed)
        {
            if (frame.Id is null || frame.Title.Length != 0 || frame.Body.Length != 0)
                throw new InvalidDataException("伴侣撤销事件无效。");
            return new("安卓伴侣", DateTimeOffset.Now, new("", "", AppId: frame.Package),
                NotificationId: frame.Id, Change: NotificationChange.Removed);
        }
        var category = frame.Category switch
        {
            "sms" => NotificationCategory.Sms,
            "email" => NotificationCategory.Email,
            "msg" => NotificationCategory.Messaging,
            "call" or "missed_call" => NotificationCategory.Call,
            _ => NotificationCategory.Other,
        };
        return new("安卓伴侣", DateTimeOffset.Now, new(frame.Title, frame.Body, AppId: frame.Package),
            NotificationId: frame.Id, Category: category, Call: frame.Category switch
            {
                "missed_call" => CallState.Missed,
                "call" => CallState.Ringing,
                _ => null,
            });
    }
}
