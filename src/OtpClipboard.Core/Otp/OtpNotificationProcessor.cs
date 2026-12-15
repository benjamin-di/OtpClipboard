using System.Globalization;

namespace OtpClipboard.Core;

public readonly record struct ClipboardResult(bool Success, string? Error, string? FlushWarning);

/// <summary>只依赖统一通知和剪贴板写入委托。处理结果由外部记录，复制事件供浮窗使用。</summary>
public sealed class OtpNotificationProcessor(
    Func<string, CancellationToken, Task<ClipboardResult>> copy, TimeProvider clock)
{
    public event Action<MonitorRecord>? Recorded;
    public event Action<string>? CodeCopied;
    private readonly Dictionary<string, (string? Driver, long Stamp)> _copied = new();
    private readonly Dictionary<Guid, string> _processed = [];

    public void ClearRecent()
    {
        _copied.Clear();
        _processed.Clear();
    }

    public void Withdraw(Guid recordId) => _processed.Remove(recordId);

    private void RememberCopy(Guid recordId, string code, string? driver)
    {
        if (_copied.Count >= 128 && !_copied.ContainsKey(code))
            _copied.Remove(_copied.MinBy(p => p.Value.Stamp).Key);
        if (_processed.Count >= HistoryArchive.MaxRecords && !_processed.ContainsKey(recordId))
            _processed.Remove(_processed.Keys.First());
        _processed[recordId] = code;
        _copied[code] = (driver, clock.GetTimestamp());
    }

    public async Task ProcessAsync(NotificationDelivery delivery, string time, string context, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var item = delivery.Item;
        var (title, body, subtitle, _) = item.Text;
        void Record(MonitorRecord result) =>
            Recorded?.Invoke(result with { RecordId = delivery.RecordId, Source = item.Source });

        string? code = OtpParser.Extract(body) ?? OtpParser.Extract(subtitle) ?? OtpParser.Extract(title);
        if (code is null)
        {
            string message = string.IsNullOrWhiteSpace(body) && string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(subtitle)
                ? "通知里没有文本内容" : "通知里没有识别到验证码";
            Record(new(nameof(EventKind.NoMatch), "未匹配", message, context, null, time));
            return;
        }

        string masked = OtpParser.Mask(code);
        if (_processed.TryGetValue(delivery.RecordId, out var previous) && previous == code)
        {
            Record(new(nameof(EventKind.Copied), "已更新", $"验证码 {masked} 已复制过", context, code, time));
            return;
        }
        long now = clock.GetTimestamp();
        foreach (var pair in _copied)
            if (clock.GetElapsedTime(pair.Value.Stamp, now) >= TimeSpan.FromSeconds(90)) _copied.Remove(pair.Key);
        if (_copied.TryGetValue(code, out var recent) && recent.Driver != item.DriverId)
        {
            Record(new(nameof(EventKind.Filtered), "已去重", "其他渠道已复制相同验证码", context, null, time));
            return;
        }
        if (delivery.Codes == CodeHandling.Manual)
        {
            Record(new(nameof(EventKind.Info), "待复制", $"验证码 {masked}，点击可复制", context, code, time));
            return;
        }
        var result = await copy(code, token);
        if (token.IsCancellationRequested) return;
        if (!result.Success)
        {
            Record(new(nameof(EventKind.Failed), "失败", $"识别到验证码 {masked}，但写入剪贴板失败",
                $"{context}\n{result.Error}", code, time));
            return;
        }
        if (result.FlushWarning is not null) context += $"\n注意：Flush 失败（{result.FlushWarning}）";
        RememberCopy(delivery.RecordId, code, item.DriverId);
        Record(new(nameof(EventKind.Copied), "已复制", $"验证码 {masked} 已写入剪贴板", context, code, time));
        if (clock.GetUtcNow() - item.Created < TimeSpan.FromMinutes(2)) CodeCopied?.Invoke(code);
    }

    public async Task<bool> RecopyAsync(MonitorRecord item, CancellationToken token)
    {
        if (token.IsCancellationRequested || string.IsNullOrEmpty(item.Code)) return false;
        var result = await copy(item.Code, token);
        if (token.IsCancellationRequested) return false;
        string time = clock.GetLocalNow().ToString(HistoryArchive.TimeFormat, CultureInfo.InvariantCulture);
        if (!result.Success)
        {
            Recorded?.Invoke(new(nameof(EventKind.Failed), "失败", "重新复制失败", result.Error ?? "未知错误", null, time));
            return false;
        }
        RememberCopy(item.RecordId, item.Code, null);
        Recorded?.Invoke(new(nameof(EventKind.Copied), "已复制", $"验证码 {OtpParser.Mask(item.Code)} 已手动复制",
            item.Detail, item.Code, time, item.RecordId) { Source = item.Source });
        CodeCopied?.Invoke(item.Code);
        return true;
    }
}
