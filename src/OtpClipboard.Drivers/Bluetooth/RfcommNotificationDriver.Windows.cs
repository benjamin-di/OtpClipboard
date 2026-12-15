using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;

namespace OtpClipboard.Drivers;

/// <summary>只连接用户在本机选择的已配对经典蓝牙设备，要求身份验证和链路加密。</summary>
internal abstract class RfcommNotificationDriver(BluetoothConnections connections, string id, Guid serviceId) : INotificationDriver
{
    protected abstract Task ListenAsync(Stream input, Stream output, NotificationSink sink, CancellationToken token);
    protected abstract string MissingService { get; }

    public async Task SubscribeAsync(NotificationSink sink, CancellationToken stop)
    {
        int delay = 5;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                sink.ReportStatus(false, "正在查找手机蓝牙服务…");
                using var lease = await connections.Classic.RentAsync(id, stop);
                var result = await lease.Value.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(serviceId),
                    BluetoothCacheMode.Uncached).AsTask(stop);
                using var service = result.Services.FirstOrDefault() ?? throw new InvalidOperationException(MissingService);
                foreach (var unused in result.Services.Skip(1)) unused.Dispose();
                using var socket = new StreamSocket();
                using var cancel = stop.Register(socket.Dispose);
                await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName,
                    SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(stop);
                using var input = socket.InputStream.AsStreamForRead();
                using var output = socket.OutputStream.AsStreamForWrite();
                delay = 5;
                await ListenAsync(input, output, sink, stop);
            }
            catch (Exception ex)
            {
                if (stop.IsCancellationRequested) return;
                string reason = ex switch
                {
                    UnauthorizedAccessException => "访问被拒绝，请检查手机蓝牙权限。",
                    InvalidOperationException or IOException => ex.Message,
                    _ => $"蓝牙服务不可用（0x{ex.HResult:X8}）。",
                };
                sink.ReportStatus(false, $"{reason} {delay} 秒后重试。");
                await Task.Delay(TimeSpan.FromSeconds(delay), stop);
                delay = Math.Min(delay * 2, 60);
            }
        }
    }
}
