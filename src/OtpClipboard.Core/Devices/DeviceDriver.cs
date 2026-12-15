namespace OtpClipboard.Core;

public enum ServiceKind { Notifications, Battery, Media, Audio, Telephony, Contacts }

/// <summary>每个实例属于一台设备和一种服务。由外部生命周期管理器启动、取消和重连。</summary>
public interface IDeviceDriver
{
    ServiceKind Kind { get; }
}

public interface IDeviceDriverRegistry
{
    Task<DeviceCapabilities> DetectAsync(DeviceProfile device, CancellationToken stop);
    Task<DeviceDetails> IdentifyAsync(DeviceProfile device, CancellationToken stop);
    IDeviceDriver Create(DeviceProfile device, DeviceFeatures feature);
}

public interface IBatteryDriver : IDeviceDriver
{
    Task WatchAsync(Action<DeviceDetails> update, CancellationToken stop);
}

public interface IAudioDriver : IDeviceDriver
{
    Task ReceiveAsync(Action<bool> state, CancellationToken stop);
}

public sealed record ServiceStatus(bool Running = false, bool Connected = false, string Message = "");
public sealed record DeviceStatus(DeviceCapabilities? Capabilities = null, bool Checking = false,
    DeviceDetails? Details = null, MediaSession? Media = null, ServiceStatus? Power = null,
    ServiceStatus? Player = null, ServiceStatus? Audio = null, CallState Call = CallState.Idle,
    string Error = "");
