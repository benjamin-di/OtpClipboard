using OtpClipboard.Core;

namespace OtpClipboard.Services;

/// <summary>后台组合入口。协议、验证码处理、记录存储分别由独立模块负责。</summary>
public sealed partial class NotificationMonitorService : IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly MonitorHistory _history = new();
    private readonly BluetoothConnections _connections = new();
    private readonly DriverRegistry _drivers;
    private readonly NotificationHub _subscription;
    private readonly NotificationPipeline _processor = new(ClipboardService.TryCopyAsync, TimeProvider.System);
    private bool _disposed;

    public NotificationMonitorService(SynchronizationContext context)
    {
        _drivers = new(_connections, context, () => new(Preferences.PhoneLinkOnly, Preferences.WindowsRelays));
        _subscription = new(ReceiveAsync,
            message => _history.Add(EventKind.Failed, "失败", "通知监听异常", message));
        _processor.Recorded += _history.Add;
        _processor.Bus.Withdrawn += _history.Withdraw;
        _processor.Bus.Route = ResolveRoute;
        _processor.Bus.Subscribe(OnCallNotificationAsync);
        _processor.CodeCopied += code => CodeCopied?.Invoke(code);
        _history.Changed += Notify;
        _subscription.Changed += OnChannelsChanged;
    }

    public event Action? StateChanged;
    public event Action<string>? CodeCopied;
    public IReadOnlyList<MonitorRecord> Records => _history.Records;
    public AppPreferences Preferences { get; private set; } = new();
    public Dictionary<string, SubscriptionStatus> Channels => _subscription.Snapshot();

    private void Notify() => StateChanged?.Invoke();

    public async Task InitializeAsync()
    {
        try { Preferences = await AppPreferences.LoadAsync(); }
        catch (Exception ex)
        {
            // 无法确定用户授权的来源时，不主动订阅默认渠道。
            Preferences = new() { Subscriptions = [] };
            _history.Add(EventKind.Failed, "失败", "设置读取失败", ErrorText.Describe(ex));
        }
        await _history.LoadAsync();
        await LoadCatalogAsync();
        _processor.Matcher = new OtpMatcher(Preferences.MatchingRules);
        ApplyPolicy();
        await RestoreDevicesAsync();
        foreach (var option in Preferences.Subscriptions.Where(o => o.Enabled &&
            !Preferences.Devices.Any(d => d.Disconnected && d.Contains(o.DeviceId))))
        {
            try { _subscription.Configure(option, _drivers.Create(option)); }
            catch (Exception ex) { _history.Add(EventKind.Failed, "失败", "订阅初始化失败", ErrorText.Describe(ex)); }
        }
    }

    private void ApplyPolicy()
    {
        _processor.Bus.Global = new(Preferences.Codes, Preferences.Categories, Preferences.AllowedApps);
        _processor.KeepNotifications = Preferences.KeepNotifications;
        if (!Preferences.KeepNotifications) _history.RemovePreviews();
    }

    public Task RequestAccessAsync() => _subscription.Get(DriverRegistry.Windows).RequestAccessAsync();
    public void ToggleMonitoring(SubscriptionOptions? channel)
    {
        if (channel is null) _subscription.ToggleAll();
        else _subscription.Get(channel.Key).Toggle();
    }

    public async Task SelectSourceAsync(SubscriptionOptions options)
    {
        if (options.DriverId == DriverRegistry.Windows && options.DeviceId is not null)
            throw new ArgumentException("Windows 通知不使用蓝牙设备。");
        var driver = options.Enabled ? _drivers.Create(options) : null;
        var profiles = Preferences.Devices;
        if (options.Enabled && options.DeviceId is { } id)
        {
            var existing = profiles.FirstOrDefault(p => p.Contains(id));
            if (existing?.Disconnected == true) throw new InvalidOperationException("请先连接设备。");
            if (existing is null)
                profiles = await IncludeAsync(Preferences, id, options.DriverId == DriverRegistry.Ancs ?
                    DeviceFeatures.Battery : DeviceFeatures.None);
            var match = profiles.Single(d => d.Contains(id));
            if (match.Disconnected) throw new InvalidOperationException("请先连接设备。");
            options = options with { Alias = match.Alias };
        }
        var subscriptions = Preferences.Subscriptions.Where(o => o.Enabled && o.Key != options.Key).ToList();
        if (options.Enabled) subscriptions.Add(options);
        await SaveAsync(Preferences with { Subscriptions = subscriptions.ToArray(), Devices = profiles });
        if (profiles.FirstOrDefault(p => p.Contains(options.DeviceId)) is { } profile) ApplyDevice(profile);
        _subscription.Configure(options, driver);
    }

    public async Task RenameDeviceAsync(SubscriptionOptions device)
    {
        var profile = Preferences.Devices.FirstOrDefault(p => p.Contains(device.DeviceId))
            ?? throw new InvalidOperationException("设备已移除。");
        await DeviceAsync(new(Api.DeviceOperation.Rename, profile.Id, device.Alias));
    }

    public async Task SetWindowsRelaysAsync(string[] ids)
    {
        if (ids.Length > 100 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl)))
            throw new ArgumentException("最多选择 100 个有效的 Windows 应用。");
        var next = Preferences with { WindowsRelays = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
        await SaveAsync(next);
        Notify();
    }

    public async Task UpdatePreferencesAsync(bool phoneLinkOnly, bool showPopup, bool minimizeToTray,
        bool? keep, string[]? apps)
    {
        if (apps != null) apps = new NotificationRule(Apps: apps).Validate().Apps;
        var next = Preferences with
        {
            PhoneLinkOnly = phoneLinkOnly,
            AllowedApps = apps ?? Preferences.AllowedApps,
            KeepNotifications = keep ?? Preferences.KeepNotifications,
            ShowPopup = showPopup,
            MinimizeToTray = minimizeToTray,
        };
        await SaveAsync(next);
        ApplyPolicy();
        Notify();
    }

    public async Task ScanCurrentNotificationsAsync()
    {
        var result = await _subscription.Get(DriverRegistry.Windows).ScanAsync();
        _history.Add(EventKind.Info, "扫描完成", "通知扫描完成",
            $"共 {result.Total} 条，本次新处理 {result.Handled} 条。");
    }

    public Task<bool> RecopyAsync(Guid copyId) => _subscription.RunSerializedAsync(async () =>
    {
        if (copyId == Guid.Empty) return false;
        var item = Records.FirstOrDefault(r => r.CopyId == copyId);
        return item != null && await _processor.RecopyAsync(item, _shutdown.Token);
    }, _shutdown.Token);

    public void ClearRecords()
    {
        _subscription.ResetSeen();
        _processor.ClearRecent();
        _history.Clear();
    }

    public void Report(string message) =>
        _history.Add(EventKind.Info, "提示", message, DateTime.Now.ToString("HH:mm:ss"));

    public async Task ShutdownAsync()
    {
        if (_disposed) return;
        _subscription.Dispose();
        DisposeDevices();
        _shutdown.Cancel();
        await _history.SaveAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _subscription.Dispose();
        DisposeDevices();
        _shutdown.Cancel();
        _connections.Dispose();
        _shutdown.Dispose();
        _history.Dispose();
    }
}
