namespace OtpClipboard.Core;

/// <summary>
/// 后台处理记录。此类型不引用 WinUI 对象，可在通知线程和后台消息循环之间安全传递。
/// </summary>
public sealed record MonitorRecord(
    string Kind,
    string StatusText,
    string Title,
    string Detail,
    string? Code,
    string Time,
    Guid RecordId = default)
{
    // 通知更新沿用 RecordId，但旧界面的复制操作不能命中新内容。
    public Guid CopyId { get; init; } = Code == null ? Guid.Empty : Guid.NewGuid();
    public string Source { get; init; } = "";
}
