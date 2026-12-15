namespace OtpClipboard.Drivers;

internal sealed class CompanionDriver(BluetoothConnections connections, string id) : RfcommNotificationDriver(connections, id, new(CompanionProtocol.ServiceUuid))
{
    protected override string MissingService => "请打开安卓伴侣，选择本机并启用转发。";

    protected override async Task ListenAsync(Stream input, Stream output, NotificationSink sink, CancellationToken token)
    {
        bool connected = false;
        while (!token.IsCancellationRequested)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            DeviceDetails? device = null;
            var item = await CompanionProtocol.ReadAsync(input, deadline.Token, details => device = details);
            if (!connected)
            {
                connected = true;
                sink.ReportStatus(true, "已连接，等待手机授权应用的新通知。");
            }
            if (device is not null) sink.ReportDevice(device);
            if (item is not null) await sink.PublishAsync(item);
        }
    }
}
