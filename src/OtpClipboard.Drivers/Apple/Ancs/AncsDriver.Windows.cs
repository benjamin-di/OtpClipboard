using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace OtpClipboard.Drivers;

/// <summary>由后台 STA 持有。每次连接独立订阅、排队和组包，断线后丢弃未完成的请求。</summary>
internal sealed class AncsDriver(BluetoothConnections connections, string deviceId) : INotificationDriver
{
    internal static readonly Guid ServiceId = new("7905F431-B5CE-4E99-A40F-4B1E122D00D0");
    private static readonly Guid NotificationSource = new("9FBF120D-6301-42D9-8C58-25E699A21DBD");
    private static readonly Guid ControlPoint = new("69D1D8F3-45E1-49A8-9821-9BBDFDAAD9D9");
    private static readonly Guid DataSource = new("22EAC6E9-24D6-4BB5-BE44-B36ACE7C7BFB");

    public Task SubscribeAsync(NotificationSink sink, CancellationToken stop) =>
        AncsReconnect.RunAsync((ready, token) => ListenAsync(sink, ready, token), sink.ReportStatus, stop);

    private async Task ListenAsync(NotificationSink sink, Action connected, CancellationToken stop)
    {
        using var lease = await connections.Ble.RentAsync(deviceId, stop);
        var device = lease.Value;
        var services = await device.GetGattServicesForUuidAsync(ServiceId, BluetoothCacheMode.Uncached)
            .AsTask(stop);
        Check(services.Status);
        using var service = services.Services.FirstOrDefault()
            ?? throw new InvalidOperationException("未发现 ANCS，请确认设备是 iPhone 并已开启通知共享。");
        var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached).AsTask(stop);
        Check(result.Status);
        GattCharacteristic Find(Guid id) => result.Characteristics.FirstOrDefault(c => c.Uuid == id)
            ?? throw new InvalidOperationException("此设备未提供完整的 ANCS 通知服务。");
        var source = Find(NotificationSource);
        var data = Find(DataSource);
        var control = Find(ControlPoint);
        var events = new AncsEvents();
        string sessionId = Guid.NewGuid().ToString("N");
        var pending = Channel.CreateBounded<(AncsEvent Event, DateTimeOffset Created)>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });
        var context = SynchronizationContext.Current!;
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = session.Token;
        AncsResponse? response = null;
        TaskCompletionSource<NotificationText>? completion = null;

        void Disconnect() => context.Post(_ =>
        {
            if (!token.IsCancellationRequested) session.Cancel();
        }, null);
        void OnConnection(BluetoothLEDevice sender, object args)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) Disconnect();
            }
            catch (ObjectDisposedException) { }
        }
        void OnServicesChanged(BluetoothLEDevice sender, object args) => Disconnect();

        void OnEvent(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            byte[] packet = args.CharacteristicValue.ToArray();
            context.Post(_ =>
            {
                if (token.IsCancellationRequested || !events.TryRead(packet, out var change)) return;
                if (change.Change == NotificationChange.Removed)
                {
                    _ = sink.PublishAsync(new("iPhone 蓝牙直连", DateTimeOffset.Now, new("", ""),
                        NotificationId: $"{sessionId}:{change.Uid}", Change: change.Change));
                    return;
                }
                pending.Writer.TryWrite((change, DateTimeOffset.Now));
            }, null);
        }

        void OnData(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            byte[] packet = args.CharacteristicValue.ToArray();
            context.Post(_ =>
            {
                if (token.IsCancellationRequested || response is null || completion is null ||
                    completion.Task.IsCompleted) return;
                try
                {
                    if (response.Append(packet, out var text)) completion.TrySetResult(text);
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }, null);
        }

        try
        {
            device.ConnectionStatusChanged += OnConnection;
            device.GattServicesChanged += OnServicesChanged;
            data.ValueChanged += OnData;
            source.ValueChanged += OnEvent;
            // 订阅通知源后手机可能立即发送事件，先准备好数据通道。
            await SubscribeAsync(data, token);
            await SubscribeAsync(source, token);
            token.ThrowIfCancellationRequested();
            if (device.ConnectionStatus != BluetoothConnectionStatus.Connected)
                throw new InvalidOperationException("iPhone 已断开。");
            connected();
            await foreach (var (change, created) in pending.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                if (!events.IsCurrent(change)) continue;
                response = new AncsResponse(change.Uid);
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var write = await control.WriteValueWithResultAsync(
                    response.CreateRequest().AsBuffer(), GattWriteOption.WriteWithResponse).AsTask(token);
                // iOS 在通知已被移除时返回 Invalid Parameter，无响应分片。
                if (write.Status == GattCommunicationStatus.ProtocolError && write.ProtocolError == 0xA2)
                {
                    response = null;
                    completion = null;
                    continue;
                }
                Check(write.Status);
                var text = await completion.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                response = null;
                completion = null;
                token.ThrowIfCancellationRequested();
                if (!events.IsCurrent(change)) continue;
                await sink.PublishAsync(new("iPhone 蓝牙直连", created, text,
                    NotificationId: $"{sessionId}:{change.Uid}", Change: change.Change,
                    Category: change.Classify(text.AppId),
                    Call: change.Category switch { 1 => CallState.Ringing, 2 => CallState.Missed, _ => null }));
            }
        }
        finally
        {
            session.Cancel();
            source.ValueChanged -= OnEvent;
            data.ValueChanged -= OnData;
            device.ConnectionStatusChanged -= OnConnection;
            device.GattServicesChanged -= OnServicesChanged;
        }
    }

    private static async Task SubscribeAsync(GattCharacteristic characteristic, CancellationToken token)
    {
        Check(await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(token));
    }

    private static void Check(GattCommunicationStatus status)
    {
        if (status == GattCommunicationStatus.Success) return;
        throw new InvalidOperationException(status switch
        {
            GattCommunicationStatus.Unreachable => "无法连接 iPhone，请检查距离和蓝牙开关。",
            GattCommunicationStatus.AccessDenied => "蓝牙访问被拒绝，请检查设备权限。",
            _ => "无法读取 ANCS，请在 iPhone 蓝牙设置中允许共享系统通知。",
        });
    }
}
