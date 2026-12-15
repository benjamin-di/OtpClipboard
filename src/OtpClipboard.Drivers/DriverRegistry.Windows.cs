namespace OtpClipboard.Drivers;

/// <summary>集中注册渠道和参数校验。没有配置的旧版本默认使用 Windows 通知。</summary>
public sealed class DriverRegistry : IDeviceDriverRegistry
{
    public const string Windows = "windows";
    public const string Ancs = "ancs";
    public const string Map = "map";
    public const string Companion = "companion";

    private readonly Dictionary<string, Func<string?, INotificationDriver>> _factories;
    private readonly BluetoothConnections _connections;
    private readonly BluetoothCapabilityProbe _probe;

    public DriverRegistry(BluetoothConnections connections, SynchronizationContext context, Func<WindowsNotificationPolicy> preferences)
    {
        _connections = connections;
        _probe = new(connections);
        // Windows 通知 ID 在切换来源后仍有效，保留已读集合以免手动扫描重复处理。
        var windows = new WindowsNotificationDriver(context, preferences);
        _factories = new()
        {
            [Windows] = _ => windows,
            [Ancs] = id => new AncsDriver(connections, RequireDevice(id)),
            [Map] = id => new MapDriver(connections, RequireDevice(id)),
            [Companion] = id => new CompanionDriver(connections, RequireDevice(id)),
        };
    }

    private static string RequireDevice(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 1024
        ? id : throw new ArgumentException("蓝牙设备标识无效。");

    public INotificationDriver Create(SubscriptionOptions options) =>
        !string.IsNullOrEmpty(options.DriverId) && _factories.TryGetValue(options.DriverId, out var create)
            ? create(options.DeviceId)
            : throw new InvalidOperationException("未找到所选通知驱动。");

    public Task<DeviceCapabilities> DetectAsync(DeviceProfile device, CancellationToken stop) =>
        _probe.DetectAsync(device.BleId, device.ClassicId, stop);

    public async Task<DeviceDetails> IdentifyAsync(DeviceProfile device, CancellationToken stop)
    {
        if (device.BleId is null) return new();
        using var link = await GattLink.OpenAsync(_connections, device.BleId, stop);
        return await BatteryDriver.IdentityAsync(link);
    }

    public IDeviceDriver Create(DeviceProfile device, DeviceFeatures feature) => feature switch
    {
        DeviceFeatures.AppleMedia => new AmsDriver(_connections, RequireDevice(device.BleId)),
        DeviceFeatures.Battery => new BatteryDriver(_connections, RequireDevice(device.BleId)),
        DeviceFeatures.Audio => new AudioReceiver(RequireDevice(device.ClassicId)),
        _ => throw new InvalidOperationException("此服务暂未开放。"),
    };
}
