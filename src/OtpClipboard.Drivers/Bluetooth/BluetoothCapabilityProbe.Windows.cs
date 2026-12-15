using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Bluetooth.Rfcomm;

namespace OtpClipboard.Drivers;

/// <summary>仅查询选定配对设备的服务目录。不会写 GATT、订阅事件或打开 MAP 收件箱。</summary>
public sealed class BluetoothCapabilityProbe(BluetoothConnections connections)
{
    private static readonly Guid Battery = new("0000180f-0000-1000-8000-00805f9b34fb");
    private static readonly Guid Ans = new("00001811-0000-1000-8000-00805f9b34fb");

    public static async Task<DeviceCapabilities> CheckAsync(PairedEndpoint selected,
        PairedEndpoint[] paired, CancellationToken stop)
    {
        var other = selected.Counterpart(paired);
        using var pool = new BluetoothConnections();
        return await new BluetoothCapabilityProbe(pool).DetectAsync(selected.LowEnergy ? selected.Id : other?.Id,
            selected.LowEnergy ? other?.Id : selected.Id, stop);
    }

    public async Task<DeviceCapabilities> DetectAsync(string? bleId, string? classicId, CancellationToken stop)
    {
        var ble = ProbeAsync(bleId, FindGattAsync, stop);
        var classic = ProbeAsync(classicId, FindClassicAsync, stop);
        await Task.WhenAll(ble, classic);
        stop.ThrowIfCancellationRequested();
        var gatt = await ble;
        var sdp = await classic;
        return new(gatt.Result(AncsDriver.ServiceId), gatt.Result(Ans), sdp.Result(MapDriver.ServiceId),
            gatt.Result(AmsProtocol.ServiceId), gatt.Result(Battery),
            sdp.Class(0x110A), sdp.Class(0x110C), sdp.Class(0x111F), sdp.Class(0x112F),
            sdp.Result(new Guid(CompanionProtocol.ServiceUuid)));
    }

    private sealed record Services(ServiceDiscovery State, Guid[]? Ids = null, HashSet<ushort>? Classes = null)
    {
        public ServiceDiscovery Result(Guid id) => Ids is null ? State :
            Ids.Contains(id) ? ServiceDiscovery.Found : ServiceDiscovery.Missing;

        public ServiceDiscovery Class(ushort id) => Classes == null ? Ids == null ? State : ServiceDiscovery.Unknown
            : Classes.Contains(id) ? ServiceDiscovery.Found : ServiceDiscovery.Missing;
    }

    private static async Task<Services> ProbeAsync(string? endpoint,
        Func<string, CancellationToken, Task<Services>> run, CancellationToken stop)
    {
        if (endpoint is null) return new(ServiceDiscovery.NoEndpoint);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try { return await run(endpoint, deadline.Token).WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new(ServiceDiscovery.Timeout); }
        catch (UnauthorizedAccessException) { return new(ServiceDiscovery.Denied); }
        catch (Exception) when (!stop.IsCancellationRequested) { return new(ServiceDiscovery.Failed); }
    }

    private async Task<Services> FindGattAsync(string id, CancellationToken stop)
    {
        using var lease = await connections.Ble.RentAsync(id, stop);
        var result = await lease.Value.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(stop);
        try
        {
            return result.Status switch
            {
                GattCommunicationStatus.Success => new(ServiceDiscovery.Found, result.Services.Select(s => s.Uuid).ToArray()),
                GattCommunicationStatus.AccessDenied => new(ServiceDiscovery.Denied),
                GattCommunicationStatus.Unreachable => new(ServiceDiscovery.Unavailable),
                _ => new(ServiceDiscovery.Failed),
            };
        }
        finally { if (result.Services is { } services) foreach (var service in services) service.Dispose(); }
    }

    private async Task<Services> FindClassicAsync(string id, CancellationToken stop)
    {
        using var lease = await connections.Classic.RentAsync(id, stop);
        var device = lease.Value;
        var result = await device.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask(stop);
        HashSet<ushort>? classes = null;
        try
        {
            foreach (var record in device.SdpRecords)
            {
                if (record.Length is 0 or > 65536 ||
                    !ServiceClasses.TryRead(record.ToArray(), out var ids)) continue;
                (classes ??= []).UnionWith(ids);
            }
        }
        catch (Exception) { /* Windows 可能只提供 RFCOMM 服务，其他经典蓝牙能力保持未知。 */ }
        try
        {
            var access = result.Error switch
            {
                BluetoothError.Success => ServiceDiscovery.Found,
                BluetoothError.DisabledByPolicy or BluetoothError.ConsentRequired => ServiceDiscovery.Denied,
                BluetoothError.RadioNotAvailable or BluetoothError.DeviceNotConnected => ServiceDiscovery.Unavailable,
                _ => ServiceDiscovery.Failed,
            };
            var ids = access == ServiceDiscovery.Found ? result.Services.Select(s => s.ServiceId.Uuid).ToArray() : null;
            return new(access, ids, classes);
        }
        finally { if (result.Services is { } services) foreach (var service in services) service.Dispose(); }
    }
}
