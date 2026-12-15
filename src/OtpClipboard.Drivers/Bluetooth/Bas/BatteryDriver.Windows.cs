using System.Text;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace OtpClipboard.Drivers;

internal sealed class BatteryDriver(BluetoothConnections connections, string id) : IBatteryDriver
{
    public ServiceKind Kind => ServiceKind.Battery;
    private static Guid Uuid(int code) => new($"{code:x8}-0000-1000-8000-00805f9b34fb");

    internal static async Task<DeviceDetails> IdentityAsync(GattLink link)
    {
        var fields = await link.FindAsync(Uuid(0x180A));
        async Task<string> TextAsync(int code)
        {
            var field = fields.FirstOrDefault(c => c.Uuid == Uuid(code));
            if (field is null) return "";
            try { return DeviceDetails.CleanText(Encoding.UTF8.GetString(await link.ReadAsync(field)).TrimEnd('\0')); }
            catch (Exception) when (!link.Stop.IsCancellationRequested) { return ""; }
        }
        return new(await TextAsync(0x2A29), await TextAsync(0x2A24));
    }

    public async Task WatchAsync(Action<DeviceDetails> update, CancellationToken stop)
    {
        using var link = await GattLink.OpenAsync(connections, id, stop);
        var field = (await link.FindAsync(Uuid(0x180F))).FirstOrDefault(c => c.Uuid == Uuid(0x2A19))
            ?? throw new InvalidOperationException("设备未提供标准电量特征。");

        void Report(byte[] value)
        {
            if (!link.Stop.IsCancellationRequested && value is [byte level] && level <= 100)
                update(new(Battery: level));
        }

        bool listening = false;
        if (field.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
        {
            try
            {
                await link.ListenAsync(field, Report);
                listening = true;
            }
            catch (Exception) when (!link.Stop.IsCancellationRequested) { /* 部分设备只允许读取。 */ }
        }
        if (!listening && !field.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read))
            throw new InvalidOperationException("无法订阅或读取设备电量。");
        do
        {
            if (field.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read))
            {
                var value = await link.ReadAsync(field);
                if (value is not [byte b] || b > 100) throw new InvalidDataException("电量数据无效。");
                Report(value);
            }
            await Task.Delay(listening ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(2), link.Stop);
        } while (!link.Stop.IsCancellationRequested);
    }
}
