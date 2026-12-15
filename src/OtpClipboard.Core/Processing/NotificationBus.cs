using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OtpClipboard.Core;

/// <summary>允许的消息才会分发，更新和撤销沿用同一运行期标识。发布由 NotificationHub 串行调用。</summary>
public sealed record NotificationDelivery(IncomingNotification Item, Guid RecordId, CodeHandling Codes);

public sealed class NotificationBus
{
    private sealed record Entry(Guid Id, byte[] Fingerprint);
    private readonly Dictionary<(string Source, string Device, string Uid), Entry> _active = [];
    private readonly Queue<((string, string, string) Key, Guid Id)> _order = [];
    private readonly List<Func<NotificationDelivery, CancellationToken, Task>> _consumers = [];
    public NotificationRule Global { get; set; } = new();
    public Func<string?, NotificationRoute?>? Route { get; set; }

    public event Action<MonitorRecord>? Recorded;
    public event Action<Guid>? Withdrawn;

    public void Subscribe(Func<NotificationDelivery, CancellationToken, Task> consumer) => _consumers.Add(consumer);
    public void Unsubscribe(Func<NotificationDelivery, CancellationToken, Task> consumer) => _consumers.Remove(consumer);

    public void Clear()
    {
        _active.Clear();
        _order.Clear();
    }

    private static byte[] Fingerprint(IncomingNotification item, CodeHandling mode)
    {
        var (title, body, subtitle, app) = item.Text;
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{mode}\0{item.Category}\0{item.Call}\0{app}\0{title}\0{subtitle}\0{body}"));
    }

    public async Task PublishAsync(IncomingNotification item, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var route = Route?.Invoke(item.DeviceId);
        var action = NotificationRule.Limit(Global.Codes, route?.Rule.Codes ?? CodeHandling.Automatic);
        if (route?.DisplayName is { Length: > 0 } name)
            item = item with { Source = $"{name} · {item.Source}" };
        var key = (item.DriverId, item.DeviceId ?? "", item.NotificationId ?? "");
        bool tracked = key.Item3.Length > 0;
        var previous = tracked ? _active.GetValueOrDefault(key) : null;
        if (item.Change == NotificationChange.Removed)
        {
            if (previous is null) return;
            _active.Remove(key);
            Withdrawn?.Invoke(previous.Id);
            await DispatchAsync(new(item with { Text = new("", "") }, previous.Id, CodeHandling.Off), token);
            return;
        }

        string? reason = item.FilterReason ?? Global.RejectReason(item) ?? route?.Rule.RejectReason(item);
        if (reason is not null)
        {
            if (previous != null)
            {
                _active.Remove(key);
                Withdrawn?.Invoke(previous.Id);
                await DispatchAsync(new(item with { Change = NotificationChange.Removed, Text = new("", "") },
                    previous.Id, CodeHandling.Off), token);
            }
            string time = item.Created.LocalDateTime.ToString(HistoryArchive.TimeFormat, CultureInfo.InvariantCulture);
            Recorded?.Invoke(new(nameof(EventKind.Filtered), "已过滤", reason, Describe(item, time), null, time));
            return;
        }

        var id = previous?.Id ?? Guid.NewGuid();
        if (tracked)
        {
            var hash = Fingerprint(item, action);
            if (previous != null)
            {
                if (hash.AsSpan().SequenceEqual(previous.Fingerprint)) return;
                item = item with { Change = NotificationChange.Modified };
            }
            else
            {
                _order.Enqueue((key, id));
                if (_order.Count > 512)
                {
                    var old = _order.Dequeue();
                    if (_active.GetValueOrDefault(old.Key)?.Id == old.Id) _active.Remove(old.Key);
                }
            }
            _active[key] = new(id, hash);
        }
        await DispatchAsync(new(item, id, action), token);
    }

    private async Task DispatchAsync(NotificationDelivery delivery, CancellationToken token)
    {
        // 一个扩展失败不阻断其他订阅者，统一交由订阅会话报告。
        Exception? failure = null;
        foreach (var consumer in _consumers.ToArray())
        {
            if (token.IsCancellationRequested) return;
            try { await consumer(delivery, token); }
            catch (Exception ex) { failure ??= ex; }
        }
        if (failure != null) throw new InvalidOperationException("通知订阅者处理失败。", failure);
    }

    internal static string Describe(IncomingNotification item, string time)
    {
        string text = $"来源：{item.Source}　时间：{time}\n类型：{NotificationRule.Describe(item.Category)}";
        return string.IsNullOrEmpty(item.Text.AppId) ? text : $"{text}\n应用：{item.Text.AppId}";
    }
}
