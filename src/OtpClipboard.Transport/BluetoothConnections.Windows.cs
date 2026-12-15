using Windows.Devices.Bluetooth;

namespace OtpClipboard.Transport;

/// <summary>设备对象按 Windows 配对端点共享。每个协议仍拥有自己的特征订阅或 RFCOMM 连接。</summary>
public sealed class BluetoothConnections : IDisposable
{
    public SharedConnectionPool<BluetoothLEDevice> Ble { get; } = new(async (id, stop) =>
    {
        var device = await BluetoothLEDevice.FromIdAsync(id).AsTask(stop);
        if (device?.DeviceInformation.Pairing.IsPaired == true) return device;
        device?.Dispose();
        throw new InvalidOperationException("低功耗蓝牙端点不可用，请检查配对。");
    });

    public SharedConnectionPool<BluetoothDevice> Classic { get; } = new(async (id, stop) =>
    {
        var device = await BluetoothDevice.FromIdAsync(id).AsTask(stop);
        if (device?.DeviceInformation.Pairing.IsPaired == true) return device;
        device?.Dispose();
        throw new InvalidOperationException("经典蓝牙端点不可用，请检查配对。");
    });

    public void Dispose()
    {
        Ble.Dispose();
        Classic.Dispose();
    }
}
