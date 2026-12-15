using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace OtpClipboard.Transport;

/// <summary>每个服务独占自己的事件和取消源，底层设备由 BluetoothConnections 共享。</summary>
public sealed class GattLink : IDisposable
{
    private readonly SharedConnectionPool<BluetoothLEDevice>.Lease _lease;
    private readonly CancellationTokenSource _lifetime;
    private readonly List<GattDeviceService> _services = [];
    private readonly List<Action> _detach = [];
    private readonly SynchronizationContext _context;
    public CancellationToken Stop { get; }

    private GattLink(SharedConnectionPool<BluetoothLEDevice>.Lease lease, CancellationToken token,
        SynchronizationContext context)
    {
        _lease = lease;
        _context = context;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Stop = _lifetime.Token;
        lease.Value.ConnectionStatusChanged += OnConnection;
        lease.Value.GattServicesChanged += OnServicesChanged;
    }

    public static async Task<GattLink> OpenAsync(BluetoothConnections pool, string id, CancellationToken token)
    {
        var context = SynchronizationContext.Current ?? throw new InvalidOperationException("缺少设备调度线程。");
        var lease = await pool.Ble.RentAsync(id, token);
        try { return new(lease, token, context); }
        catch { lease.Dispose(); throw; }
    }

    public async Task<GattCharacteristic[]> FindAsync(Guid id)
    {
        using var deadline = Deadline();
        var result = await _lease.Value.GetGattServicesForUuidAsync(id, BluetoothCacheMode.Cached).AsTask(deadline.Token);
        if (result.Services is { } services) _services.AddRange(services);
        Check(result.Status);
        if (result.Services is not { Count: > 0 }) return [];
        var characteristics = await result.Services[0].GetCharacteristicsAsync(BluetoothCacheMode.Cached).AsTask(deadline.Token);
        Check(characteristics.Status);
        return characteristics.Characteristics.ToArray();
    }

    public async Task ListenAsync(GattCharacteristic characteristic, Action<byte[]> received)
    {
        void OnUpdate(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            if (Stop.IsCancellationRequested || args.CharacteristicValue.Length > 2048) return;
            var bytes = args.CharacteristicValue.ToArray();
            _context.Post(_ => { if (!Stop.IsCancellationRequested) received(bytes); }, null);
        }
        characteristic.ValueChanged += OnUpdate;
        _detach.Add(() => characteristic.ValueChanged -= OnUpdate);
        using var deadline = Deadline();
        Check(await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(deadline.Token));
    }

    public async Task WriteAsync(GattCharacteristic characteristic, byte[] bytes, CancellationToken token = default)
    {
        using var deadline = Deadline(token);
        var mode = characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
            ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse;
        var result = await characteristic.WriteValueWithResultAsync(bytes.AsBuffer(), mode).AsTask(deadline.Token);
        Check(result.Status);
    }

    public async Task<byte[]> ReadAsync(GattCharacteristic characteristic)
    {
        using var deadline = Deadline();
        var value = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(deadline.Token);
        Check(value.Status);
        if (value.Value.Length > 2048) throw new InvalidDataException("特征值过长。");
        return value.Value.ToArray();
    }

    private CancellationTokenSource Deadline(CancellationToken other = default)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stop, other);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }

    private static void Check(GattCommunicationStatus status)
    {
        if (status == GattCommunicationStatus.AccessDenied) throw new UnauthorizedAccessException();
        if (status != GattCommunicationStatus.Success) throw new IOException("低功耗蓝牙服务不可用。");
    }

    private void OnConnection(BluetoothLEDevice sender, object args)
    {
        if (Stop.IsCancellationRequested) return;
        try { if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void OnServicesChanged(BluetoothLEDevice sender, object args) => Cancel();
    private void Cancel() => _context.Post(_ => { if (!Stop.IsCancellationRequested) _lifetime.Cancel(); }, null);

    public void Dispose()
    {
        _lifetime.Cancel();
        _lease.Value.ConnectionStatusChanged -= OnConnection;
        _lease.Value.GattServicesChanged -= OnServicesChanged;
        foreach (var detach in _detach) detach();
        foreach (var service in _services) service.Dispose();
        _lease.Dispose();
        _lifetime.Dispose();
    }
}
