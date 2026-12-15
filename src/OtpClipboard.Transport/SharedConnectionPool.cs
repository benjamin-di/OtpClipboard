namespace OtpClipboard.Transport;

/// <summary>同一端点共用一次异步打开。取消某个等待者不影响其他租用者，最后释放时关闭。</summary>
public sealed class SharedConnectionPool<T>(Func<string, CancellationToken, Task<T>> open) : IDisposable
    where T : class, IDisposable
{
    private sealed class Entry
    {
        internal required CancellationTokenSource Lifetime;
        internal required Task<T> Resource;
        internal int Users;
        internal bool Closed;
    }

    public sealed class Lease(T value, Action release) : IDisposable
    {
        private Action? _release = release;
        public T Value { get; } = value;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _disposed;

    public async Task<Lease> RentAsync(string id, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        token.ThrowIfCancellationRequested();
        Entry entry;
        Task<T> pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(id, out entry!))
            {
                var lifetime = new CancellationTokenSource();
                entry = new() { Lifetime = lifetime, Resource = OpenAsync(id, lifetime.Token) };
                _entries.Add(id, entry);
            }
            entry.Users++;
            pending = entry.Resource;
        }

        try
        {
            var value = await pending.WaitAsync(token);
            lock (_gate) ObjectDisposedException.ThrowIf(entry.Closed, this);
            return new(value, () => Release(id, entry));
        }
        catch
        {
            Release(id, entry);
            throw;
        }
    }

    // 将工厂的同步异常也表示为异步失败，让所有等待者走同一清理流程。
    private async Task<T> OpenAsync(string id, CancellationToken token) => await open(id, token);

    private void Release(string id, Entry entry)
    {
        lock (_gate)
        {
            if (entry.Closed || --entry.Users != 0) return;
            entry.Closed = true;
            _entries.Remove(id);
        }
        _ = CloseAsync(entry);
    }

    private static async Task CloseAsync(Entry entry)
    {
        try
        {
            try { entry.Lifetime.Cancel(); } catch (AggregateException) { }
            var resource = await entry.Resource;
            resource.Dispose();
        }
        catch (Exception) { /* 打开失败、取消或系统已经移除了设备。 */ }
        finally { entry.Lifetime.Dispose(); }
    }

    public void Dispose()
    {
        Entry[] all;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            all = _entries.Values.ToArray();
            _entries.Clear();
            foreach (var entry in all) entry.Closed = true;
        }
        foreach (var entry in all) _ = CloseAsync(entry);
    }
}
