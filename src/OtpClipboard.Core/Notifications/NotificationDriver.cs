namespace OtpClipboard.Core;

public sealed record SubscriptionOptions(string DriverId, string? DeviceId = null, bool Enabled = true, string Alias = "")
{
    public bool SameDevice(SubscriptionOptions other) => !string.IsNullOrEmpty(DeviceId) &&
        string.Equals(DeviceId, other.DeviceId, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeAlias(string? value)
    {
        var alias = value?.Trim() ?? "";
        if (alias.Length > 32 || alias.Any(char.IsControl)) throw new ArgumentException("备注最多 32 个字符，不能包含换行。");
        return alias;
    }

    public static SubscriptionOptions[] Rename(SubscriptionOptions[] list, SubscriptionOptions target)
    {
        var alias = NormalizeAlias(target.Alias);
        if (!list.Any(target.SameDevice)) throw new InvalidOperationException("设备已移除。");
        return list.Select(o => target.SameDevice(o) ? o with { Alias = alias } : o).ToArray();
    }

    // 端点 ID 只用于连接和路由。界面和记录仅使用地址尾号。
    [System.Text.Json.Serialization.JsonIgnore]
    public string Key => DeviceId is null ? DriverId : DriverId + "|" + DeviceId.ToUpperInvariant();

    [System.Text.Json.Serialization.JsonIgnore]
    public string Suffix => DeviceId is { Length: >= 5 } id && id[^3] == ':' ? id[^5..].ToUpperInvariant() : "";
}

public sealed record SubscriptionStatus(
    bool Running, bool Connected, bool Authorized, bool CanScan, string Message = "", DeviceDetails? Device = null);

/// <summary>协议解码只返回文本。标题与正文分开，避免将发送方号码与正文关键词拼接。</summary>
public readonly record struct NotificationText(string Title, string Body, string Subtitle = "", string AppId = "");

public sealed record IncomingNotification(
    string Source, DateTimeOffset Created, NotificationText Text,
    string? FilterReason = null, string DriverId = "",
    string? DeviceId = null, string? NotificationId = null,
    NotificationChange Change = NotificationChange.Added,
    NotificationCategory Category = NotificationCategory.Other, CallState? Call = null);

/// <summary>驱动在订阅上下文上发布。取消后，迟到的消息、状态和错误会被丢弃。</summary>
public sealed record NotificationSink(
    Func<IncomingNotification, Task> PublishAsync,
    Action<bool, string> ReportStatus,
    Action<string> ReportError,
    Action<DeviceDetails> ReportDevice);

public interface INotificationDriver : IDeviceDriver
{
    ServiceKind IDeviceDriver.Kind => ServiceKind.Notifications;
    // 任务覆盖整个订阅生命周期。取消时解除事件和设备订阅。
    Task SubscribeAsync(NotificationSink sink, CancellationToken stop);
}

public interface INotificationAuthorization
{
    bool HasAccess { get; }
    Task RequestAccessAsync();
}

public readonly record struct ScanResult(int Total, int Handled);

public interface INotificationScanner
{
    Task<ScanResult> ScanAsync(Func<IncomingNotification, Task> publish, CancellationToken stop);
    void ResetSeen();
}
