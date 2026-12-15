using System.Text;

namespace OtpClipboard.Core.Tests;

public class AncsProtocolTests
{
    private const uint Id = 0xFE120034;

    [Fact]
    public async Task RetriesUntilSubscribedAndResetsBackoffAfterDisconnect()
    {
        using var stop = new CancellationTokenSource();
        List<double> delays = [];
        int attempts = 0, connected = 0;
        await AncsReconnect.RunAsync((ready, token) =>
        {
            attempts++;
            if (attempts == 7)
            {
                ready();
                throw new OperationCanceledException("模拟设备断开");
            }
            if (attempts == 8) stop.Cancel();
            throw new TimeoutException();
        }, (online, _) => { if (online) connected++; }, stop.Token,
        (delay, token) =>
        {
            delays.Add(delay.TotalSeconds);
            return Task.CompletedTask;
        });
        Assert.Equal(1, connected);
        Assert.Equal(new double[] { 5, 10, 20, 40, 60, 60, 5 }, delays);
    }

    [Fact]
    public async Task CancellingDuringBackoffPreventsFurtherConnections()
    {
        using var stop = new CancellationTokenSource();
        int attempts = 0;
        await AncsReconnect.RunAsync((ready, token) =>
        {
            attempts++;
            throw new UnauthorizedAccessException();
        }, (_, _) => { }, stop.Token, (delay, token) =>
        {
            stop.Cancel();
            return Task.FromCanceled(token);
        });
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void AcceptsOnlyFreshEventsOncePerSession()
    {
        var events = new AncsEvents();
        byte[] packet = [0, 4, 1, 1, 0x34, 0, 0x12, 0xFE];
        Assert.False(events.TryRead(packet, out _));
        packet[1] = 0;
        packet[0] = 1;
        Assert.False(events.TryRead(packet, out _));
        packet[0] = 2;
        Assert.False(events.TryRead(packet, out _));
        packet[0] = 0;
        packet[1] = 2;
        Assert.False(events.TryRead(packet.AsSpan(0, 7), out _));
        Assert.True(events.TryRead(packet, out var added));
        Assert.Equal(Id, added.Uid);
        Assert.False(events.TryRead(packet, out _));
        Assert.True(new AncsEvents().TryRead(packet, out _));
    }

    [Fact]
    public void UpdatesInvalidateQueuedReadsAndRemovalStopsFutureUpdates()
    {
        var events = new AncsEvents();
        byte[] packet = [0, 0, 6, 1, 1, 0, 0, 0];
        Assert.True(events.TryRead(packet, out var added));
        Assert.Equal(NotificationCategory.Email, added.Classify("mail.app"));
        packet[0] = 1;
        Assert.True(events.TryRead(packet, out var update));
        Assert.Equal(NotificationChange.Modified, update.Change);
        Assert.False(events.IsCurrent(added));
        Assert.True(events.IsCurrent(update));
        packet[0] = 2;
        Assert.True(events.TryRead(packet, out var removed));
        Assert.Equal(NotificationChange.Removed, removed.Change);
        Assert.False(events.IsCurrent(update));
        packet[0] = 1;
        Assert.False(events.TryRead(packet, out _));
    }

    [Fact]
    public void RequestsBoundedTitleAndMessageInLittleEndian()
    {
        Assert.Equal(new byte[] { 0, 0x34, 0, 0x12, 0xFE, 1, 0, 1, 3, 0, 8, 0, 2, 0, 1 },
            new AncsResponse(Id).CreateRequest());
    }

    [Fact]
    public void DecodesAppIdentifierAndSubtitle()
    {
        var prefix = Packet("标题", "正文")[..^6];
        byte[] app = "com.apple.MobileSMS"u8.ToArray();
        byte[] subtitle = "副标题"u8.ToArray();
        var response = new AncsResponse(Id);
        Assert.True(response.Append([.. prefix, 0, (byte)app.Length, 0, .. app,
            2, (byte)subtitle.Length, 0, .. subtitle], out var fields));
        Assert.Equal(new NotificationText("标题", "正文", "副标题", "com.apple.MobileSMS"), fields);
    }

    [Fact]
    public void HandlesEveryPossibleBoundaryIncludingSplitUtf8()
    {
        var bytes = Packet("短信", "【示例】验证码 246810。");
        for (int split = 1; split < bytes.Length; split++)
        {
            var response = new AncsResponse(Id);
            Assert.False(response.Append(bytes.AsSpan(0, split), out _));
            Assert.True(response.Append(bytes.AsSpan(split), out var text));
            Assert.Equal(new NotificationText("短信", "【示例】验证码 246810。"), text);
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("123456", "验证码已隐藏")]
    [InlineData("OTP 135790", "")]
    [InlineData("OTP 135790", "验证码 246810")]
    public void PreservesBothFieldsEvenForByteSizedFragments(string title, string body)
    {
        var response = new AncsResponse(Id);
        var bytes = Packet(title, body);
        NotificationText text = default;
        for (int i = 0; i < bytes.Length; i++)
            Assert.Equal(i == bytes.Length - 1, response.Append(bytes.AsSpan(i, 1), out text));
        Assert.Equal(new NotificationText(title, body), text);
    }

    [Fact]
    public void RejectsMismatchedOrMalformedPackets()
    {
        var bytes = Packet("", "OTP 123456");
        Assert.Throws<InvalidDataException>(() => new AncsResponse(42).Append(bytes, out _));
        Assert.Throws<InvalidDataException>(() => new AncsResponse(Id).Append([.. bytes, 1], out _));
        Assert.Throws<InvalidDataException>(() => new AncsResponse(Id).Append(new byte[4096], out _));
        bytes[5] = 3;
        Assert.Throws<InvalidDataException>(() => new AncsResponse(Id).Append(bytes, out _));
        bytes[5] = 1;
        bytes[7] = 2;
        Assert.Throws<InvalidDataException>(() => new AncsResponse(Id).Append(bytes, out _));
    }

    [Fact]
    public void OmitsPossiblyTruncatedField()
    {
        var bytes = Packet("", new string(' ', 2038) + "OTP 123456");
        Assert.True(new AncsResponse(Id).Append(bytes, out var text));
        Assert.Empty(text.Body);
    }

    private static byte[] Packet(string title, string message)
    {
        byte[] a = Encoding.UTF8.GetBytes(title), b = Encoding.UTF8.GetBytes(message);
        return [0, 0x34, 0, 0x12, 0xFE, 1, (byte)a.Length, (byte)(a.Length >> 8), .. a,
            3, (byte)b.Length, (byte)(b.Length >> 8), .. b, 0, 0, 0, 2, 0, 0];
    }
}
