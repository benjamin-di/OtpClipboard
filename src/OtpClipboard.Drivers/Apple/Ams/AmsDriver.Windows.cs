using System.Threading.Channels;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace OtpClipboard.Drivers;

internal sealed class AmsDriver(BluetoothConnections connections, string id) : IMediaDriver
{
    private GattLink? _link;
    private GattCharacteristic? _command;
    private MediaSession _state = new();
    public ServiceKind Kind => ServiceKind.Media;

    public async Task WatchAsync(Action<MediaSession> report, CancellationToken stop)
    {
        using var link = await GattLink.OpenAsync(connections, id, stop);
        var fields = await link.FindAsync(AmsProtocol.ServiceId);
        var command = fields.FirstOrDefault(f => f.Uuid == AmsProtocol.Command);
        var update = fields.FirstOrDefault(f => f.Uuid == AmsProtocol.EntityUpdate);
        var attribute = fields.FirstOrDefault(f => f.Uuid == AmsProtocol.Attribute);
        if (update is null && command is null) throw new InvalidOperationException("设备未提供 AMS 播放器。");
        var packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true,
        });
        _state = new();
        try
        {
            if (command != null)
            {
                await link.ListenAsync(command, bytes =>
                {
                    _state = _state with { Commands = AmsProtocol.Supported(bytes) };
                    if (_link != null) report(_state);
                });
            }
            if (update != null)
            {
                await link.ListenAsync(update, bytes => packets.Writer.TryWrite(bytes));
                await link.WriteAsync(update, AmsProtocol.PlayerRequest);
                await link.WriteAsync(update, AmsProtocol.TrackRequest);
            }
            link.Stop.ThrowIfCancellationRequested();
            _link = link;
            _command = command;
            report(_state);
            await foreach (var packet in packets.Reader.ReadAllAsync(link.Stop))
            {
                byte[] current = packet;
                // Entity Attribute 采用先写选择器再读的方式，因此逐个处理，防止读取串到下一首。
                if (attribute != null && packet.Length >= 3 && (packet[2] & 1) != 0)
                {
                    try
                    {
                        await link.WriteAsync(attribute, [packet[0], packet[1]]);
                        var full = await link.ReadAsync(attribute);
                        if (full.Length <= 1024) current = [packet[0], packet[1], 0, .. full];
                    }
                    catch (Exception) when (!link.Stop.IsCancellationRequested) { /* 保留有省略标记的片段。 */ }
                }
                link.Stop.ThrowIfCancellationRequested();
                var next = AmsProtocol.Update(_state, current);
                if (_state == next) continue;
                _state = next;
                report(next);
            }
        }
        finally { _command = null; _link = null; }
    }

    public Task SendAsync(MediaCommand command, CancellationToken stop)
    {
        if (_link is null || _command is null || !_state.Supports(command))
            throw new InvalidOperationException("当前播放器未提供此命令。");
        return _link.WriteAsync(_command, [(byte)command], stop);
    }
}
