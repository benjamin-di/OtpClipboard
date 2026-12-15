using OtpClipboard.Api;
using OtpClipboard.Core;

namespace OtpClipboard.Services;

public sealed partial class NotificationMonitorService
{
    private readonly Dictionary<Guid, DeviceSession> _devices = [];
    private readonly HashSet<Guid> _receivingAudio = [];
    private readonly Dictionary<Guid, CallNotifications> _ringing = [];
    public Dictionary<Guid, DeviceStatus> Devices => _devices.ToDictionary(p => p.Key, p => p.Value.Status);

    private static async Task<PairedEndpoint[]> PairedAsync() =>
        (await BluetoothCatalog.AllAsync().WaitAsync(TimeSpan.FromSeconds(6))).Select(d => d.Endpoint).ToArray();

    private async Task RestoreDevicesAsync()
    {
        if (Preferences.Devices.Length == 0 && !Preferences.Subscriptions.Any(s => s.DeviceId != null)) return;
        PairedEndpoint[] paired;
        try { paired = await PairedAsync(); }
        catch { paired = []; }
        var devices = DeviceInventory.Migrate(Preferences.Devices, Preferences.Subscriptions, paired);
        Preferences = Preferences with { Devices = devices };
        foreach (var device in devices) ApplyDevice(device);
    }

    private void ApplyDevice(DeviceProfile profile)
    {
        if (!_devices.TryGetValue(profile.Id, out var session))
        {
            session = new(_drivers, () =>
            {
                if (_devices.TryGetValue(profile.Id, out var current) && current.Status.Audio is { Running: false })
                    _receivingAudio.Remove(profile.Id);
                Notify();
            });
            _devices.Add(profile.Id, session);
        }
        if (_receivingAudio.Contains(profile.Id))
            profile = profile with { Features = profile.Features | DeviceFeatures.Audio };
        session.Apply(profile);
    }

    private NotificationRoute ResolveRoute(string? endpoint) =>
        NotificationRoute.Resolve(endpoint, Preferences.Devices, Preferences.WindowsCodes,
            id => _devices.GetValueOrDefault(id)?.Status.Details?.DisplayModel);

    private Task OnCallNotificationAsync(NotificationDelivery delivery, CancellationToken stop)
    {
        var item = delivery.Item;
        if (stop.IsCancellationRequested || item.DeviceId == null) return Task.CompletedTask;
        var profile = Preferences.Devices.FirstOrDefault(d => d.Contains(item.DeviceId));
        if (profile is null || !profile.Has(DeviceFeatures.Calls) ||
            !_devices.TryGetValue(profile.Id, out var session)) return Task.CompletedTask;
        if (!_ringing.TryGetValue(profile.Id, out var active))
        {
            if (item.Call == null) return Task.CompletedTask;
            _ringing.Add(profile.Id, active = new());
        }
        session.ReportCall(active.Update(delivery));
        return Task.CompletedTask;
    }

    private void OnChannelsChanged()
    {
        if (_ringing.Count > 0)
        {
            var channels = Channels;
            foreach (var (id, calls) in _ringing)
                if (_devices.TryGetValue(id, out var device)) device.ReportCall(calls.RetainConnected(channels));
        }
        Notify();
    }

    private void DisposeDevices()
    {
        foreach (var session in _devices.Values) session.Dispose();
        _devices.Clear();
        _ringing.Clear();
        _receivingAudio.Clear();
    }

    private static async Task<DeviceProfile[]> IncludeAsync(AppPreferences current, string id, DeviceFeatures defaults)
    {
        var paired = await PairedAsync();
        var endpoint = paired.SingleOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("此设备未配对，请重新选择。");
        return DeviceInventory.Include(current.Devices, endpoint, paired, defaults: defaults);
    }

    public async Task DeviceAsync(DeviceRequest command)
    {
        if (command.Operation == DeviceOperation.WindowsRule)
        {
            await SaveAsync(Preferences with { WindowsCodes = command.Rule?.Validate().Codes ?? CodeHandling.Automatic });
            Notify();
            return;
        }
        if (command.Operation == DeviceOperation.GlobalRule)
        {
            var rule = command.Rule?.Validate() ?? throw new ArgumentException("缺少通知规则。");
            await SaveAsync(Preferences with { Codes = rule.Codes, Categories = rule.Categories,
                AllowedApps = rule.Apps ?? Preferences.AllowedApps });
            ApplyPolicy();
            Notify();
            return;
        }
        if (command.Operation == DeviceOperation.Add)
        {
            var id = command.Value ?? throw new ArgumentException("缺少配对端点。");
            var profiles = await IncludeAsync(Preferences, id, DeviceFeatures.None);
            await SaveAsync(Preferences with { Devices = profiles });
            ApplyDevice(profiles.Single(d => d.Contains(id)));
            Notify();
            return;
        }

        var device = Preferences.Devices.SingleOrDefault(p => p.Id == command.Id)
            ?? throw new InvalidOperationException("设备已移除。");
        var session = _devices[device.Id];
        var subscriptions = Preferences.Subscriptions.Where(o => device.Contains(o.DeviceId)).ToArray();
        var next = Preferences;
        switch (command.Operation)
        {
            case DeviceOperation.Probe:
                if (device.Disconnected) throw new InvalidOperationException("请先连接设备。");
                session.Probe();
                return;
            case DeviceOperation.Media:
                await session.SendAsync(command.Command ?? throw new ArgumentException("缺少媒体命令。"));
                return;
            case DeviceOperation.Remove:
                await SaveAsync(next with
                {
                    Devices = next.Devices.Where(d => d.Id != command.Id).ToArray(),
                    Subscriptions = next.Subscriptions.Except(subscriptions).ToArray(),
                });
                foreach (var sub in subscriptions) _subscription.Configure(sub, null);
                session.Dispose();
                _devices.Remove(device.Id);
                _receivingAudio.Remove(device.Id);
                _ringing.Remove(device.Id);
                Notify();
                return;
            case DeviceOperation.Rename:
                device = device.Rename(command.Value);
                next = next with { Subscriptions = next.Subscriptions.Select(s => device.Contains(s.DeviceId)
                    ? s with { Alias = device.Alias } : s).ToArray() };
                break;
            case DeviceOperation.SetRule:
                device = device with { Rule = command.Rule?.Validate() };
                break;
            case DeviceOperation.SetFeature:
                if (device.Disconnected) throw new InvalidOperationException("请先连接设备。");
                if (command.Feature == DeviceFeatures.Audio)
                {
                    if (command.Enable)
                    {
                        if (device.ClassicId is null || session.Status.Capabilities?.A2dp != ServiceDiscovery.Found)
                            throw new InvalidOperationException("未发现音频发送服务。");
                        _receivingAudio.Add(device.Id);
                    }
                    else _receivingAudio.Remove(device.Id);
                    ApplyDevice(device);
                    Notify();
                    return;
                }
                if (command.Feature is not (DeviceFeatures.AppleMedia or DeviceFeatures.Battery or DeviceFeatures.Calls))
                    throw new InvalidOperationException("不支持该服务。");
                if (command.Enable && command.Feature != DeviceFeatures.Calls)
                {
                    var caps = session.Status.Capabilities;
                    var found = command.Feature == DeviceFeatures.AppleMedia ? caps?.Ams : caps?.Bas;
                    if (device.BleId is null || found != ServiceDiscovery.Found)
                        throw new InvalidOperationException("请先确认设备提供此服务。");
                }
                device = device with { Features = command.Enable ? device.Features | command.Feature :
                    device.Features & ~command.Feature };
                break;
            case DeviceOperation.Connect:
            case DeviceOperation.Disconnect:
                device = device with { Disconnected = command.Operation == DeviceOperation.Disconnect };
                break;
            default: throw new InvalidOperationException("无法识别的设备操作。");
        }
        await SaveAsync(next with { Devices = next.Devices.Select(d => d.Id == device.Id ? device : d).ToArray() });
        if (!device.Has(DeviceFeatures.Calls) || device.Disconnected)
        {
            _ringing.Remove(device.Id);
            session.ReportCall(CallState.Idle);
        }
        if (device.Disconnected) _receivingAudio.Remove(device.Id);
        ApplyDevice(device);
        if (command.Operation is DeviceOperation.Disconnect or DeviceOperation.Connect)
            foreach (var sub in subscriptions.Where(o => o.Enabled))
                _subscription.Configure(sub, device.Disconnected ? null : _drivers.Create(sub));
        Notify();
    }

    private async Task SaveAsync(AppPreferences next)
    {
        await next.SaveAsync();
        Preferences = next;
    }
}
