namespace OtpClipboard.Core;

/// <summary>只使用有撤销标识且明确属于来电或未接来电的通知。每台手机独立维护。</summary>
public sealed class CallNotifications
{
    private readonly Dictionary<Guid, (string Channel, CallState State)> _active = [];

    public CallState State => _active.Values.Any(p => p.State == CallState.Ringing) ? CallState.Ringing :
        _active.Values.Any(p => p.State == CallState.InProgress) ? CallState.InProgress :
        _active.Count > 0 ? CallState.Missed : CallState.Idle;

    public CallState Update(NotificationDelivery delivery)
    {
        var item = delivery.Item;
        _active.Remove(delivery.RecordId);
        if (item.Change != NotificationChange.Removed && !string.IsNullOrEmpty(item.NotificationId) &&
            item.Category == NotificationCategory.Call &&
            item.Call is CallState.Ringing or CallState.Missed or CallState.InProgress)
        {
            if (_active.Count >= 16) _active.Remove(_active.Keys.First());
            _active[delivery.RecordId] = (item.DriverId, item.Call.Value);
        }
        return State;
    }

    public CallState RetainConnected(IReadOnlyDictionary<string, SubscriptionStatus> channels)
    {
        foreach (var (id, item) in _active)
            if (channels.GetValueOrDefault(item.Channel)?.Connected != true) _active.Remove(id);
        return State;
    }
}
