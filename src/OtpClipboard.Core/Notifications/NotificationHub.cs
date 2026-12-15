namespace OtpClipboard.Core;

/// <summary>各驱动拥有自己的会话和队列。所有渠道共用处理锁，复制成功后下一条才能检查重复。</summary>
public sealed class NotificationHub(
    Func<IncomingNotification, CancellationToken, Task> process,
    Action<string> reportError) : IDisposable
{
    private readonly Dictionary<string, NotificationSubscription> _channels = [];
    private readonly SemaphoreSlim _serial = new(1, 1);
    private bool _disposed;
    public event Action? Changed;

    public Dictionary<string, SubscriptionStatus> Snapshot() =>
        _channels.ToDictionary(p => p.Key, p => p.Value.Status);

    public NotificationSubscription Get(string id) => _channels.TryGetValue(id, out var channel)
        ? channel : throw new InvalidOperationException("请先启用该通知来源。");

    public async Task<bool> RunSerializedAsync(Func<Task<bool>> action, CancellationToken token)
    {
        await _serial.WaitAsync(token);
        try { return !_disposed && !token.IsCancellationRequested && await action(); }
        finally { _serial.Release(); }
    }

    public void Configure(SubscriptionOptions options, INotificationDriver? driver)
    {
        string id = options.Key;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_channels.Remove(id, out var previous)) previous.Dispose();
        if (driver is null) { Changed?.Invoke(); return; }

        var channel = new NotificationSubscription(async (item, token) =>
        {
            await _serial.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                string source = options.Suffix.Length > 0 ? $"{item.Source} · {options.Suffix}" : item.Source;
                await process(item with { DriverId = id, DeviceId = options.DeviceId, Source = source }, token);
            }
            finally { _serial.Release(); }
        }, message => reportError($"{options.DriverId} {options.Suffix} · {message}"));
        _channels.Add(id, channel);
        channel.Changed += () => Changed?.Invoke();
        channel.Select(driver);
    }

    public void ToggleAll()
    {
        bool pause = _channels.Values.Any(s => s.Status.Running);
        foreach (var channel in _channels.Values)
            if (channel.Status.Running == pause) channel.Toggle();
    }

    public void ResetSeen()
    {
        foreach (var channel in _channels.Values) channel.ResetSeen();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var channel in _channels.Values) channel.Dispose();
        _channels.Clear();
    }
}
