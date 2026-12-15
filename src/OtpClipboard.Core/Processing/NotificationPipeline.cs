using System.Globalization;

namespace OtpClipboard.Core;

/// <summary>组合默认的展示和验证码订阅者，其他订阅者可以单独注册到总线。</summary>
public sealed class NotificationPipeline
{
    private readonly OtpNotificationProcessor _otp;
    public NotificationBus Bus { get; } = new();
    public bool KeepNotifications { get; set; }
    public OtpMatcher Matcher { get; set; } = OtpMatcher.Default;

    public event Action<MonitorRecord>? Recorded;
    public event Action<string>? CodeCopied;

    public NotificationPipeline(Func<string, CancellationToken, Task<ClipboardResult>> copy, TimeProvider clock)
    {
        _otp = new(copy, clock);
        Bus.Recorded += item => Recorded?.Invoke(item);
        _otp.Recorded += item => Recorded?.Invoke(item);
        _otp.CodeCopied += code => CodeCopied?.Invoke(code);
        Bus.Withdrawn += _otp.Withdraw;
        Bus.Subscribe(OnNotificationAsync);
    }

    public void SetAllowList(IEnumerable<string> ids) =>
        Bus.Global = (Bus.Global with { Apps = ids.ToArray() }).Validate();

    public void ClearRecent()
    {
        Bus.Clear();
        _otp.ClearRecent();
    }

    public Task ProcessAsync(IncomingNotification item, CancellationToken token) => Bus.PublishAsync(item, token);
    public Task<bool> RecopyAsync(MonitorRecord item, CancellationToken token) => _otp.RecopyAsync(item, token);

    private Task OnNotificationAsync(NotificationDelivery delivery, CancellationToken stop)
    {
        var item = delivery.Item;
        if (item.Change == NotificationChange.Removed || stop.IsCancellationRequested) return Task.CompletedTask;
        string time = item.Created.LocalDateTime.ToString(HistoryArchive.TimeFormat, CultureInfo.InvariantCulture);
        string context = NotificationBus.Describe(item, time);
        var match = delivery.Codes == CodeHandling.Off ? null : Matcher.Find(item.Text, item.DriverId);
        if (match != null) context += $"\n匹配规则：{match.RuleName}";
        if (KeepNotifications)
        {
            var (title, body, subtitle, _) = item.Text;
            string content = string.Join("\n", title, subtitle, body);
            // 自定义规则也可能提取字母或短码，先遮挡命中的值，再进行常规数字脱敏。
            if (match != null) content = content.Replace(match.Code, OtpParser.Mask(match.Code), StringComparison.Ordinal);
            string preview = OtpParser.Preview(content, 160);
            context += preview.Length > 0 ? $"\n内容：{preview}" : "\n内容：（通知没有可读取的文本）";
        }
        if (delivery.Codes != CodeHandling.Off) return _otp.ProcessAsync(delivery, time, context, match?.Code, stop);

        Recorded?.Invoke(new(nameof(EventKind.Info), "通知", item.Change == NotificationChange.Modified ?
            "通知已更新" : "收到新通知", context, null, time, delivery.RecordId));
        return Task.CompletedTask;
    }
}
