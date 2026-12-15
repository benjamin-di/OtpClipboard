namespace OtpClipboard.Drivers;

internal sealed class MapDriver(BluetoothConnections connections, string id) : RfcommNotificationDriver(connections, id, ServiceId)
{
    internal static readonly Guid ServiceId = new("00001132-0000-1000-8000-00805f9b34fb");
    protected override string MissingService => "未发现 MAP 服务，请检查手机是否支持蓝牙消息访问。";

    protected override async Task ListenAsync(Stream input, Stream output, NotificationSink sink, CancellationToken token)
    {
        sink.ReportStatus(false, "请在手机上允许蓝牙消息访问。");
        var inbox = new MapInbox(input, output);
        await inbox.ConnectAsync(token);
        sink.ReportStatus(true, "已连接，每 10 秒检查一次新短信。");
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            await inbox.PollAsync(sink.PublishAsync, token);
        }
    }
}
