using System.IO.Pipes;
using OtpClipboard.Services;

namespace OtpClipboard.Api;

internal sealed class BackgroundPipeServer : IAsyncDisposable
{
    private readonly NotificationMonitorService _monitor;
    private readonly BackgroundDispatcher _dispatcher;
    private readonly Func<bool> _trayAvailable;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly EventWaitHandle _monitorChanged =
        new(false, EventResetMode.AutoReset, BridgeNames.MonitorChanged);
    private Task? _listenerTask;
    private bool _exitRequested;
    private StartupStatus? _startupStatus;
    private string? _listenerFailure;

    public BackgroundPipeServer(
        NotificationMonitorService monitor,
        BackgroundDispatcher dispatcher,
        Func<bool> trayAvailable)
    {
        _monitor = monitor;
        _dispatcher = dispatcher;
        _trayAvailable = trayAvailable;
        _monitor.StateChanged += SignalMonitor;
    }

    private void SignalMonitor()
    {
        if (!_shutdown.IsCancellationRequested) _monitorChanged.Set();
    }

    public void Start() =>
        _listenerTask ??= Task.Run(() => ServeAsync(_shutdown.Token));

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                BridgeNames.Pipe,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken);
                var request = await PipeCodec.ReadAsync<PipeRequest>(pipe, cancellationToken);
                var response = await HandleAsync(request, cancellationToken);
                await PipeCodec.WriteAsync(pipe, response, cancellationToken);
                if (_exitRequested)
                {
                    _shutdown.Cancel();
                    ExitRequested?.Invoke();
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _listenerFailure = $"后台控制服务异常：{ex.Message}";
                try { await Task.Delay(250, cancellationToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    public void RequestStop()
    {
        _shutdown.Cancel();
    }

    private async Task<PipeResponse> HandleAsync(PipeRequest request, CancellationToken cancellationToken)
    {
        try
        {
            // 状态变更和生成快照都在后台 STA 上完成，避免与驱动回调并发访问内存记录。
            return await _dispatcher.InvokeAsync(() => DispatchAsync(request),
                TimeSpan.FromSeconds(15), cancellationToken);
        }
        catch (Exception ex) { return new(false, ex.Message); }
    }

    private async Task<PipeResponse> DispatchAsync(PipeRequest request)
    {
        switch (request.Command)
        {
            case BridgeNames.Snapshot:
                break;
            case BridgeNames.Device:
                await _monitor.DeviceAsync(request.Device ?? throw new ArgumentException("缺少设备请求。"));
                break;
            case BridgeNames.RenameDevice:
                await _monitor.RenameDeviceAsync(request.Subscription ?? throw new ArgumentException("缺少设备。"));
                break;
            case BridgeNames.SelectSource:
                await _monitor.SelectSourceAsync(request.Subscription
                    ?? throw new ArgumentException("缺少通知来源。"));
                break;
            case BridgeNames.RequestAccess:
                await _monitor.RequestAccessAsync();
                break;
            case BridgeNames.SetStartup:
                if (request.StartupEnabled is not bool enabled) return new(false, "缺少自动启动设置。");
                _startupStatus = await StartupService.SetEnabledAsync(enabled);
                return new(_startupStatus.Error is null, _startupStatus.Error?.Message, CreateSnapshot());
            case BridgeNames.GetStartup:
                _startupStatus = await StartupService.QueryAsync();
                return new(_startupStatus.Error is null, _startupStatus.Error?.Message, CreateSnapshot());
            case BridgeNames.Scan:
                await _monitor.ScanCurrentNotificationsAsync();
                break;
            case BridgeNames.KnownApps:
                return new(true, KnownApps: _monitor.KnownApps);
            case BridgeNames.ClearKnownApps:
                await _monitor.ClearKnownAppsAsync();
                return new(true);
            case BridgeNames.SetMatching:
                await _monitor.SetMatchingAsync(request.MatchingRules ?? throw new ArgumentException("缺少匹配规则。"),
                    request.LearnApps ?? _monitor.Preferences.LearnApps);
                break;
            case BridgeNames.ListSenders:
                if (!_monitor.Channels.ContainsKey(DriverRegistry.Windows))
                    return new(false, "请先启用 Windows 通知渠道并完成授权。");
                return new(true, Senders: await WindowsNotificationDriver.ListSendersAsync());
            case BridgeNames.SetWindowsRelays:
                await _monitor.SetWindowsRelaysAsync(request.WindowsRelays ?? throw new ArgumentException("缺少应用列表。"));
                break;
            case BridgeNames.UpdatePreferences:
                await _monitor.UpdatePreferencesAsync(request.PhoneLinkOnly ?? true,
                    request.ShowPopup ?? true, request.MinimizeToTray ?? true,
                    request.KeepNotifications, request.AllowedApps);
                break;
            case BridgeNames.Recopy:
                if (!await _monitor.RecopyAsync(request.CopyId)) return new(false, "记录已更新、已撤销或无法复制。");
                break;
            case BridgeNames.Exit:
                _exitRequested = true;
                return new(true);
            default:
                if (!UiActions.TryGetValue(request.Command, out var action)) return new(false, "未知请求");
                action(request);
                break;
        }
        return new(true, Snapshot: CreateSnapshot());
    }

    private SnapshotResponse CreateSnapshot() => new(
        _monitor.Preferences,
        _monitor.Channels,
        _monitor.Devices,
        _trayAvailable(),
        _monitor.Records.ToArray(),
        _startupStatus?.IsEnabled,
        _startupStatus?.CanChange ?? false,
        _listenerFailure ?? _startupStatus?.Message ?? "正在读取开机自启动状态。",
        _listenerFailure ?? _startupStatus?.Error?.Message);

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        if (_listenerTask is not null)
        {
            try { await _listenerTask; }
            catch (OperationCanceledException) { }
        }
        _monitor.StateChanged -= SignalMonitor;
        _shutdown.Dispose();
        _monitorChanged.Dispose();
    }

    /// <summary>
    /// 由后台控制器注入；所有委托都在后台 STA 线程执行，不得直接操作管道线程的对象。
    /// </summary>
    public required IReadOnlyDictionary<string, Action<PipeRequest>> UiActions { get; init; }

    /// <summary>退出响应已经写回客户端后再触发，确保 UI 不会因后台先退出而丢失响应。</summary>
    public Action? ExitRequested { get; init; }
}
