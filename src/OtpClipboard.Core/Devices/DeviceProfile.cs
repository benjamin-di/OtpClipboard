namespace OtpClipboard.Core;

[Flags]
public enum DeviceFeatures { None = 0, Battery = 1, AppleMedia = 2, Audio = 4, Calls = 8 }

/// <summary>一台已选设备可以有两个配对端点。名称和电量仅在运行时查询。</summary>
public sealed record DeviceProfile(Guid Id, string? BleId, string? ClassicId, string Alias = "",
    DeviceFeatures Features = DeviceFeatures.None, bool Disconnected = false, NotificationRule? Rule = null)
{
    public bool Contains(string? endpoint) => !string.IsNullOrEmpty(endpoint) &&
        (string.Equals(endpoint, BleId, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(endpoint, ClassicId, StringComparison.OrdinalIgnoreCase));

    public DeviceProfile Rename(string? alias) => this with { Alias = SubscriptionOptions.NormalizeAlias(alias) };

    public bool Has(DeviceFeatures feature) => (Features & feature) != 0;

    public bool SameSettings(DeviceProfile other) =>
        this with { Rule = null } == other with { Rule = null } &&
        Rule?.Codes == other.Rule?.Codes && Rule?.Categories == other.Rule?.Categories &&
        (Rule?.Apps ?? []).SequenceEqual(other.Rule?.Apps ?? [], StringComparer.OrdinalIgnoreCase);
}

/// <summary>跨传输合并只采用唯一、非空容器。不会用名称、厂商或地址片段关联设备。</summary>
public static class DeviceInventory
{
    public static void ValidateSaved(IEnumerable<DeviceProfile> profiles)
    {
        HashSet<string> endpoints = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> ids = [];
        const DeviceFeatures allowed = DeviceFeatures.Battery | DeviceFeatures.AppleMedia | DeviceFeatures.Calls;
        foreach (var device in profiles)
        {
            if (device is null || device.Id == Guid.Empty || !ids.Add(device.Id) ||
                device.BleId == null && device.ClassicId == null || (device.Features & ~allowed) != 0 ||
                device.Alias == null || device.Alias != SubscriptionOptions.NormalizeAlias(device.Alias))
                throw new InvalidDataException("设备设置无效。");
            foreach (var endpoint in new[] { device.BleId, device.ClassicId })
                if (endpoint != null && (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 1024 ||
                    endpoint.Any(char.IsControl) || !endpoints.Add(endpoint)))
                    throw new InvalidDataException("设备端点无效或重复。");
            device.Rule?.Validate();
        }
    }

    public static DeviceProfile[] Include(DeviceProfile[] profiles, PairedEndpoint selected, PairedEndpoint[] paired,
        string? alias = null, DeviceFeatures defaults = DeviceFeatures.None)
    {
        if (!paired.Contains(selected) || string.IsNullOrWhiteSpace(selected.Id))
            throw new InvalidOperationException("所选手机已经不在配对列表中。");
        var other = selected.Counterpart(paired);
        var current = profiles.FirstOrDefault(p => p.Contains(selected.Id));
        var linked = profiles.FirstOrDefault(p => p.Contains(other?.Id));
        if (current != null && linked != null && current != linked)
            return profiles; // 既有设备有各自的权限，不因系统重新分组将它们合并。
        current ??= linked;
        var ble = selected.LowEnergy ? selected : other;
        var classic = selected.LowEnergy ? other : selected;
        if (current is null)
        {
            var added = new DeviceProfile(Guid.NewGuid(), ble?.Id, classic?.Id, Features: defaults).Rename(alias);
            return [.. profiles, added];
        }

        // 不将旧配对的权限悄悄转给新端点。
        if (current.BleId != null && ble != null && !current.Contains(ble.Id) ||
            current.ClassicId != null && classic != null && !current.Contains(classic.Id))
            throw new InvalidOperationException("设备配对已改变。请先移除旧设备再添加。");
        var updated = current with { BleId = current.BleId ?? ble?.Id, ClassicId = current.ClassicId ?? classic?.Id };
        return current == updated ? profiles : profiles.Select(p => p.Id == current.Id ? updated : p).ToArray();
    }

    public static DeviceProfile[] Migrate(DeviceProfile[] saved, SubscriptionOptions[] subscriptions,
        PairedEndpoint[] paired)
    {
        var profiles = saved;
        foreach (var sub in subscriptions.Where(o => o.Enabled && !string.IsNullOrEmpty(o.DeviceId)))
        {
            var actual = paired.FirstOrDefault(e => e.Id.Equals(sub.DeviceId, StringComparison.OrdinalIgnoreCase));
            var exists = profiles.FirstOrDefault(p => p.Contains(sub.DeviceId));
            if (actual is null)
            {
                if (exists is not null) continue;
                // 已保存的订阅即使暂时不在 Windows 枚举中也应可见和可移除。
                actual = new(sub.DeviceId!, Guid.Empty, sub.DriverId == "ancs");
            }
            var initial = sub.DriverId == "ancs" ? DeviceFeatures.Battery : DeviceFeatures.None;
            try
            {
                profiles = Include(profiles, actual, actual.Container == Guid.Empty ? [actual] : paired,
                    sub.Alias, initial);
            }
            catch (InvalidOperationException)
            {
                // 重新配对导致另一个端点改变。保留原权限，旧订阅缺少设备时单列。
                if (exists != null) continue;
                var isolated = actual with { Container = Guid.Empty };
                profiles = Include(profiles, isolated, [isolated], sub.Alias, initial);
            }
        }
        return profiles;
    }
}
