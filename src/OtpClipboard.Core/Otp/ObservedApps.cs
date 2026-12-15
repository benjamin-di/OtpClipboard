namespace OtpClipboard.Core;

public sealed record ObservedApp(string Channel, string AppId);

/// <summary>只记录渠道和发送应用标识，不保留设备端点、通知内容或时间。</summary>
public sealed class ObservedApps
{
    public const int Limit = 128;
    private readonly List<ObservedApp> _items = [];
    public ObservedApp[] Snapshot() => _items.ToArray();
    public void Clear() => _items.Clear();

    public bool Add(string driverId, string appId)
    {
        if (string.IsNullOrWhiteSpace(appId) || appId.Length > 256 || appId.Any(char.IsControl)) return false;
        string channel = OtpRule.ChannelOf(driverId);
        if (channel is not ("ancs" or "map" or "companion" or "windows")) return false;
        appId = appId.Trim();
        if (_items.Any(a => a.Channel == channel && a.AppId.Equals(appId, StringComparison.OrdinalIgnoreCase))) return false;
        _items.Insert(0, new(channel, appId));
        if (_items.Count > Limit) _items.RemoveAt(Limit);
        return true;
    }
}
