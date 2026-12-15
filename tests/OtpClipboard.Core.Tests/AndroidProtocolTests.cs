using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace OtpClipboard.Core.Tests;

public class AndroidProtocolTests
{
    [Fact]
    public async Task CompanionAcceptsHeartbeatThenUtf8Message()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new { Package = "test.app", Title = "标题", Body = "正文" });
        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, json.Length);
        using var input = new MemoryStream([0, 0, 0, 0, .. size, .. json]);
        Assert.Null(await CompanionProtocol.ReadAsync(input, default));
        var item = await CompanionProtocol.ReadAsync(input, default);
        Assert.Equal(new NotificationText("标题", "正文", AppId: "test.app"), item!.Text);
    }

    [Fact]
    public async Task DeviceFramesUpdateOnlyMetadataAndLeaveTheNextFrameIntact()
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { Device = new { Manufacturer = " 厂商 ", Model = "机型", Battery = 0 } });
        byte[] prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        using var input = new MemoryStream([.. prefix, .. body, 0, 0, 0, 0]);
        List<DeviceDetails> updates = [];
        Assert.Null(await CompanionProtocol.ReadAsync(input, default, updates.Add));
        Assert.Null(await CompanionProtocol.ReadAsync(input, default, updates.Add));
        Assert.Equal(new DeviceDetails("厂商", "机型", 0), Assert.Single(updates));
    }

    [Fact]
    public async Task CompanionRejectsOversizedAndIncompleteFrames()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CompanionProtocol.ReadAsync(new MemoryStream([0, 0, 128, 1]), default));
        await Assert.ThrowsAsync<EndOfStreamException>(() =>
            CompanionProtocol.ReadAsync(new MemoryStream([0, 0, 0, 5, 1]), default));
    }

    private static byte[] Packet(byte code, byte[] data) =>
        [code, (byte)((data.Length + 3) >> 8), (byte)(data.Length + 3), .. data];

    private static byte[] Body(string content, bool last = true) =>
        Packet(last ? (byte)0xA0 : (byte)0x90, Packet(last ? (byte)0x49 : (byte)0x48, Encoding.UTF8.GetBytes(content)));

    private static byte[] Connect() =>
        [.. Packet(0xA0, [0x10, 0, 0x20, 0, 0xCB, 0, 0, 0, 7]), .. Packet(0xA0, []), .. Packet(0xA0, [])];

    [Fact]
    public async Task MapSkipsOldMessagesAndMailAndReassemblesNewSmsOnlyOnce()
    {
        const string first = "<MAP-msg-listing><msg handle=\"aa\" type=\"SMS_GSM\"/></MAP-msg-listing>";
        const string second = "<MAP-msg-listing><msg handle=\"cc\" type=\"EMAIL\"/>" +
            "<msg handle=\"bb\" type=\"SMS_CDMA\"/><msg handle=\"aa\" type=\"SMS_GSM\"/></MAP-msg-listing>";
        using var incoming = new MemoryStream([.. Connect(), .. Body(first), .. Body(second),
            .. Body("BEGIN:BMSG\r\nTYPE:SMS_CDMA\r\nBEGIN:BBODY\r\nBEGIN:MSG\r\n验证码 ", false),
            .. Body("246810\r\nEND:MSG\r\nEND:BBODY\r\nEND:BMSG\r\n"), .. Body(second)]);
        using var outgoing = new MemoryStream();
        var inbox = new MapInbox(incoming, outgoing);
        await inbox.ConnectAsync(default);
        List<IncomingNotification> items = [];
        for (int i = 0; i < 2; i++)
            await inbox.PollAsync(n => { items.Add(n); return Task.CompletedTask; }, default);
        var sms = Assert.Single(items);
        Assert.Equal("map.sms", sms.Text.AppId);
        Assert.Equal("验证码 246810", sms.Text.Body);
        Assert.Equal(incoming.Length, incoming.Position);
        var wire = Encoding.ASCII.GetString(outgoing.ToArray());
        Assert.Contains("x-bt/MAP-msg-listing", wire);
        Assert.Contains("x-bt/message", wire);
        Assert.DoesNotContain("messageStatus", wire);
    }

    [Fact]
    public async Task MapRefusesDeniedAccessAndMalformedHeader()
    {
        var denied = new MapInbox(new MemoryStream(Packet(0xC3, [])), new MemoryStream());
        await Assert.ThrowsAsync<IOException>(() => denied.ConnectAsync(default));
        var malformed = new MapInbox(new MemoryStream(Packet(0xA0, [0x10, 0, 0x20, 0, 0x49, 0, 1])), new MemoryStream());
        await Assert.ThrowsAsync<InvalidDataException>(() => malformed.ConnectAsync(default));
    }
}
