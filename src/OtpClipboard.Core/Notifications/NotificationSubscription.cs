namespace OtpClipboard.Core;

/// <summary>在调用方的同步上下文中管理一个活动订阅。扫描和实时事件共用串行队列。</summary>
public sealed class NotificationSubscription(
    Func<IncomingNotification, CancellationToken, Task> process,
    Action<string> reportError) : IDisposable
{
    private const int Capacity = 200;
    private readonly Queue<Work> _queue = new();
    private INotificationDriver? _driver;
    private CancellationTokenSource _session = new();
    private bool _draining;
    private bool _disposed;

    private sealed record Work(IncomingNotification Item, CancellationToken Token, TaskCompletionSource Done);

    public event Action? Changed;
    public SubscriptionStatus Status { get; private set; } = new(false, false, false, false);

    private bool Authorized => _driver is not INotificationAuthorization auth || auth.HasAccess;

    public void Select(INotificationDriver driver)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CancelSession();
        _driver = driver;
        Status = Status with { Device = null };
        Start();
    }

    public async Task RequestAccessAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_driver is not INotificationAuthorization auth) return;
        var token = _session.Token;
        await auth.RequestAccessAsync();
        if (!token.IsCancellationRequested && !Status.Running) Start();
    }

    public void Toggle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Status.Running) Start();
        else
        {
            CancelSession();
            SetStatus(false, false);
        }
    }

    private void Start()
    {
        if (_driver is null) return;
        if (!Authorized)
        {
            SetStatus(false, false);
            return;
        }
        SetStatus(true, false);
        _ = ListenAsync(_driver, _session.Token);
    }

    private async Task ListenAsync(INotificationDriver driver, CancellationToken token)
    {
        var sink = new NotificationSink(
            item => EnqueueAsync(item, token),
            (connected, message) =>
            {
                if (!token.IsCancellationRequested) SetStatus(true, connected, message);
            },
            error => { if (!token.IsCancellationRequested) reportError(error); },
            info =>
            {
                if (token.IsCancellationRequested || !Status.Connected) return;
                var clean = info.Clean();
                if (Status.Device == clean) return;
                Status = Status with { Device = clean };
                Changed?.Invoke();
            });
        try { await driver.SubscribeAsync(sink, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) reportError($"订阅失败：{ErrorText.Describe(ex)}");
        }
        if (token.IsCancellationRequested) return;
        CancelSession();
        SetStatus(false, false, "订阅已结束，请重新开始监听。");
    }

    private void SetStatus(bool running, bool connected, string message = "")
    {
        var device = Status.Device;
        if (!connected && device is not null) device = device with { Battery = null };
        Status = new(running, connected, Authorized, _driver is INotificationScanner, message, device);
        Changed?.Invoke();
    }

    public Task<ScanResult> ScanAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_driver is not INotificationScanner scanner)
            throw new InvalidOperationException("当前渠道不支持扫描已有通知。");
        if (!Authorized) throw new InvalidOperationException("请先授权通知访问。");
        var token = _session.Token;
        return scanner.ScanAsync(item => EnqueueAsync(item, token), token);
    }

    public void ResetSeen() => (_driver as INotificationScanner)?.ResetSeen();

    private Task EnqueueAsync(IncomingNotification item, CancellationToken token)
    {
        if (token.IsCancellationRequested) return Task.CompletedTask;
        if (_queue.Count >= Capacity) _queue.Dequeue().Done.TrySetResult();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(new(item, token, done));
        if (!_draining) _ = DrainAsync();
        return done.Task;
    }

    private async Task DrainAsync()
    {
        _draining = true;
        try
        {
            while (_queue.TryDequeue(out var work))
            {
                try
                {
                    if (!work.Token.IsCancellationRequested)
                        await process(work.Item, work.Token);
                }
                catch (Exception ex)
                {
                    if (!work.Token.IsCancellationRequested)
                        reportError($"通知处理失败：{ErrorText.Describe(ex)}");
                }
                finally { work.Done.TrySetResult(); }
            }
        }
        finally { _draining = false; }
    }

    private void CancelSession()
    {
        var old = _session;
        if (!_disposed) _session = new();
        old.Cancel();
        old.Dispose();
        while (_queue.TryDequeue(out var work)) work.Done.TrySetResult();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelSession();
        Status = Status with { Running = false, Connected = false, Message = "", Device = null };
    }
}
