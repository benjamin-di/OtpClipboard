using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace OtpClipboard.Transport;

/// <summary>枚举已配对端点。设备选择器只用系统元数据，不尝试连接未选中的手机。</summary>
public static class BluetoothCatalog
{
    public sealed record Device(string Id, string Name, bool Connected, string? AddressSuffix,
        DeviceDetails Details, Guid ContainerId, bool IsPhone, bool LowEnergy)
    {
        public PairedEndpoint Endpoint => new(Id, ContainerId, LowEnergy);
    }
    private const string Container = "System.Devices.Aep.ContainerId";
    private const string Major = "System.Devices.Aep.Bluetooth.Cod.Major";
    private const string Connected = "System.Devices.Aep.IsConnected";
    private const string Address = "System.Devices.Aep.DeviceAddress";
    private const string Model = "System.Devices.ModelName";
    private const string Maker = "System.Devices.Manufacturer";
    private const string EndpointModel = "System.Devices.Aep.ModelName";
    private const string EndpointMaker = "System.Devices.Aep.Manufacturer";
    private const string Battery = "System.Devices.BatteryLife";

    private static string ModelName(object? value)
    {
        string name = DeviceDetails.CleanText(value as string);
        return name.StartsWith("Bluetooth", StringComparison.OrdinalIgnoreCase) ? "" : name;
    }

    public static async Task<Device[]> ListAsync(bool iphone)
    {
        var selector = iphone ? BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)
            : BluetoothDevice.GetDeviceSelectorFromPairingState(true);
        var paired = await DeviceInformation.FindAllAsync(selector,
            [Container, Address, Connected, Major, EndpointModel, EndpointMaker, Battery]);
        var names = new Dictionary<Guid, string>();
        var details = new Dictionary<Guid, DeviceDetails>();
        if (iphone)
        {
            try
            {
                var classic = await DeviceInformation.FindAllAsync(
                    BluetoothDevice.GetDeviceSelectorFromPairingState(true), [Container]);
                foreach (var entry in classic)
                    if (entry.Properties.TryGetValue(Container, out var id) && id is Guid key &&
                        key != Guid.Empty && !string.IsNullOrWhiteSpace(entry.Name))
                        names.TryAdd(key, entry.Name);
            }
            catch (Exception) { /* 经典蓝牙不可用时保留 BLE 名称。 */ }
        }
        try
        {
            var containers = await DeviceInformation.FindAllAsync("", [Model, Maker, Battery], DeviceInformationKind.DeviceContainer);
            foreach (var entry in containers)
            {
                if (!Guid.TryParse(entry.Id, out var key) || key == Guid.Empty) continue;
                var props = entry.Properties;
                var model = ModelName(props.GetValueOrDefault(Model));
                int? level = props.GetValueOrDefault(Battery) switch
                {
                    byte b => b, int i => i, uint u when u <= 100 => (int)u, _ => null,
                };
                details[key] = new DeviceDetails(props.GetValueOrDefault(Maker) as string ?? "", model, level).Clean();
            }
        }
        catch (Exception) { /* 设备容器的附加属性在部分系统不可用。 */ }

        return paired.Select(entry =>
        {
            var properties = entry.Properties;
            var key = properties.GetValueOrDefault(Container) is Guid cid ? cid : Guid.Empty;
            string name = names.GetValueOrDefault(key) ?? entry.Name;
            bool connected = properties.GetValueOrDefault(Connected) is true;
            string? suffix = properties.GetValueOrDefault(Address) is string { Length: >= 5 } value
                ? value[^5..].ToUpperInvariant() : null;
            var container = details.GetValueOrDefault(key) ?? new();
            string model = ModelName(properties.GetValueOrDefault(EndpointModel));
            string maker = DeviceDetails.CleanText(properties.GetValueOrDefault(EndpointMaker) as string);
            var info = new DeviceDetails(maker.Length > 0 ? maker : container.Manufacturer,
                model.Length > 0 ? model : container.Model,
                properties.GetValueOrDefault(Battery) is byte b && b <= 100 ? b : container.Battery);
            return new Device(entry.Id, string.IsNullOrWhiteSpace(name) ? "未命名设备" : name,
                connected, suffix, info, key,
                properties.GetValueOrDefault(Major) is ushort major && major == (ushort)BluetoothMajorClass.Phone, iphone);
        }).OrderByDescending(d => iphone == d.Name.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(d => d.IsPhone).ThenByDescending(d => d.Connected).ThenBy(d => d.Name).ToArray();
    }

    public static async Task<Device[]> AllAsync()
    {
        static async Task<Device[]> Read(bool lowEnergy)
        {
            try { return await ListAsync(lowEnergy); }
            catch (Exception) { return []; }
        }
        var results = await Task.WhenAll(Read(false), Read(true));
        return [.. results.SelectMany(group => group)];
    }

    public static async Task CheckAccessAsync(string id)
    {
        using var device = await BluetoothLEDevice.FromIdAsync(id);
        if (device is null || !device.DeviceInformation.Pairing.IsPaired)
            throw new InvalidOperationException("设备不可用，请检查配对和蓝牙权限。");
    }
}
