using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace OtpClipboard.Drivers;

public sealed class WindowsNotificationDriver(SynchronizationContext context, Func<WindowsNotificationPolicy> preferences)
    : INotificationDriver, INotificationAuthorization, INotificationScanner
{
    private readonly HashSet<uint> _seen = [];
    private readonly Queue<uint> _order = new();
    private static UserNotificationListener Listener => UserNotificationListener.Current;

    public bool HasAccess
    {
        get
        {
            try { return Listener.GetAccessStatus() == UserNotificationListenerAccessStatus.Allowed; }
            catch { return false; }
        }
    }

    public async Task RequestAccessAsync() => await Listener.RequestAccessAsync();

    public async Task SubscribeAsync(NotificationSink sink, CancellationToken stop)
    {
        var listener = Listener;
        void OnChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
        {
            if (stop.IsCancellationRequested) return;
            var change = args.ChangeKind;
            uint id = args.UserNotificationId;
            context.Post(_ =>
            {
                if (stop.IsCancellationRequested) return;
                if (change == UserNotificationChangedKind.Removed)
                {
                    _seen.Remove(id);
                    _ = sink.PublishAsync(new("Windows 通知", DateTimeOffset.Now, new("", ""),
                        NotificationId: id.ToString(), Change: NotificationChange.Removed));
                    return;
                }
                if (change != UserNotificationChangedKind.Added) return;
                try
                {
                    if (listener.GetNotification(id) is { } notification)
                        _ = DeliverAsync(notification, sink.PublishAsync);
                }
                catch (Exception ex) { sink.ReportError($"读取新通知失败：{ErrorText.Describe(ex)}"); }
            }, null);
        }

        listener.NotificationChanged += OnChanged;
        try
        {
            sink.ReportStatus(true, "已订阅 Windows 通知中心的新通知。");
            await Task.Delay(Timeout.Infinite, stop);
        }
        finally { listener.NotificationChanged -= OnChanged; }
    }

    public async Task<ScanResult> ScanAsync(Func<IncomingNotification, Task> publish, CancellationToken stop)
    {
        var items = await Listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(stop);
        int count = 0;
        foreach (var item in items.OrderBy(n => n.CreationTime))
        {
            stop.ThrowIfCancellationRequested();
            if (_seen.Contains(item.Id)) continue;
            await DeliverAsync(item, publish);
            count++;
        }
        return new(items.Count, count);
    }

    // 诊断只列出可见 Toast 的发送方。不读取文本，不触碰正常订阅的去重队列。
    public static async Task<WindowsSender[]> ListSendersAsync()
    {
        if (Listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            throw new InvalidOperationException("请先在 Windows 通知渠道完成授权。");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var items = await Listener.GetNotificationsAsync(NotificationKinds.Toast).AsTask(timeout.Token);
        List<WindowsSender> senders = [];
        foreach (var item in items)
        {
            try
            {
                var app = item.AppInfo;
                if (app is null || NotificationSource.IsPhoneLink(app.PackageFamilyName, app.AppUserModelId)) continue;
                string id = NotificationSource.WindowsId(app.PackageFamilyName, app.AppUserModelId);
                senders.Add(new(id, DeviceDetails.CleanText(app.DisplayInfo?.DisplayName), item.CreationTime));
            }
            catch (Exception) { /* 应用已卸载或通知已移除，忽略此项。 */ }
        }
        return NotificationSource.LatestSenders(senders);
    }

    private Task DeliverAsync(UserNotification item, Func<IncomingNotification, Task> publish)
    {
        var app = item.AppInfo;
        string family = app?.PackageFamilyName ?? "";
        string origin = NotificationSource.Describe(app?.DisplayInfo?.DisplayName, family);
        var policy = preferences();
        bool filtered = policy.PhoneLinkOnly &&
            !NotificationSource.IsSelectedWindowsSource(family, app?.AppUserModelId, policy.WindowsRelays);
        // 先判断身份，被过滤的应用不读取任何通知文本。
        string body = filtered ? "" : ReadText(item);
        if (_seen.Add(item.Id))
        {
            _order.Enqueue(item.Id);
            if (_order.Count > 512)
            {
                uint old = _order.Dequeue();
                if (!_order.Contains(old)) _seen.Remove(old);
            }
        }
        return publish(new(origin, item.CreationTime, new("", body, AppId: NotificationSource.WindowsId(family, app?.AppUserModelId)),
            FilterReason: filtered ? "未选择此 Windows 通知来源" : null, NotificationId: item.Id.ToString()));
    }

    public void ResetSeen()
    {
        _seen.Clear();
        _order.Clear();
    }

    private static string ReadText(UserNotification notification)
    {
        var binding = notification.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
        if (binding is null) return "";
        return string.Join("\n", binding.GetTextElements().Select(e => e.Text)
            .Where(text => !string.IsNullOrWhiteSpace(text))).Trim();
    }
}
