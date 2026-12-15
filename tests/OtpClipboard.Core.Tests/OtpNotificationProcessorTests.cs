namespace OtpClipboard.Core.Tests;

public class OtpNotificationProcessorTests
{
    private sealed class FixedClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddDays(100);
    }

    private readonly FixedClock _clock = new();
    private readonly List<MonitorRecord> _records = [];
    private readonly List<string> _copies = [], _popups = [];
    private readonly NotificationPipeline _processor;
    private ClipboardResult _result = new(true, null, null);

    public OtpNotificationProcessorTests()
    {
        _processor = new((code, _) =>
        {
            _copies.Add(code);
            return Task.FromResult(_result);
        }, _clock);
        _processor.Recorded += _records.Add;
        _processor.CodeCopied += _popups.Add;
    }

    [Theory]
    [InlineData("OTP 135790", "验证码 246810", "246810")]
    [InlineData("OTP 135790", "", "135790")]
    [InlineData("123456", "验证码已隐藏", null)]
    [InlineData("", "", null)]
    public async Task ChecksBodyBeforeTitleWithoutJoiningFields(string title, string body, string? expected)
    {
        await _processor.ProcessAsync(new("自定义渠道", _clock.GetUtcNow(), new(title, body)), default);
        var record = Assert.Single(_records);
        Assert.Equal(expected, record.Code);
        Assert.DoesNotContain("内容", record.Detail);
        if (expected is null)
        {
            Assert.Equal("NoMatch", record.Kind);
            Assert.Empty(_copies);
            Assert.Empty(_popups);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(_copies));
            Assert.Equal(expected, Assert.Single(_popups));
            Assert.DoesNotContain(expected, record.Title);
        }
    }

    [Fact]
    public async Task CrossChannelDedupStartsAtSuccessAndExpiresAfterNinetySeconds()
    {
        var first = new IncomingNotification("短信", _clock.GetUtcNow(), new("", "OTP 246810"), DriverId: "map");
        var second = first with { DriverId = "companion" };
        _result = new(false, "忙", null);
        await _processor.ProcessAsync(first, default);
        _result = new(true, null, null);
        await _processor.ProcessAsync(second, default);
        _clock.Seconds = 89;
        await _processor.ProcessAsync(first, default);
        Assert.Equal("已去重", _records[^1].StatusText);
        Assert.Single(_popups);
        _clock.Seconds = 90;
        await _processor.ProcessAsync(first, default);
        Assert.Equal(2, _popups.Count);
        _processor.ClearRecent();
        await _processor.ProcessAsync(second, default);
        Assert.Equal(3, _popups.Count);
    }

    [Fact]
    public async Task AllowListFiltersUnknownSourcesBeforeRetentionAndAllowsSubtitle()
    {
        _processor.KeepNotifications = true;
        _processor.SetAllowList(["app.test"]);
        var item = new IncomingNotification("手机", _clock.GetUtcNow(), new("", "正文", "验证码 135790", "app.test.other"));
        await _processor.ProcessAsync(item, default);
        await _processor.ProcessAsync(item with { Text = item.Text with { AppId = "" } }, default);
        Assert.All(_records, r => Assert.DoesNotContain("正文", r.Detail));
        Assert.Empty(_copies);
        await _processor.ProcessAsync(item with { Text = item.Text with { AppId = "app.test" } }, default);
        Assert.Equal("135790", Assert.Single(_copies));
    }

    [Fact]
    public async Task FilteredContentNeverReachesClipboardOrPreview()
    {
        _processor.KeepNotifications = true;
        await _processor.ProcessAsync(new("测试", _clock.GetUtcNow(), new("", "验证码 246810"), FilterReason: "过滤"), default);
        var record = Assert.Single(_records);
        Assert.Equal("Filtered", record.Kind);
        Assert.DoesNotContain("内容", record.Detail);
        Assert.Null(record.Code);
        Assert.Empty(_copies);
    }

    [Fact]
    public async Task OldNotificationHasMaskedPreviewAndNoPopupUntilRecopied()
    {
        _processor.KeepNotifications = true;
        await _processor.ProcessAsync(new("测试", _clock.GetUtcNow().AddMinutes(-2),
            new("", "验证码 246810")), default);
        var record = Assert.Single(_records);
        Assert.Contains("24••10", record.Detail);
        Assert.DoesNotContain("246810", record.Detail);
        Assert.Empty(_popups);
        Assert.True(await _processor.RecopyAsync(record, default));
        Assert.Equal("246810", Assert.Single(_popups));
        Assert.Equal(2, _copies.Count);
    }

    [Fact]
    public async Task CancellationDuringCopySuppressesStaleRecordAndPopup()
    {
        using var stop = new CancellationTokenSource();
        var processor = new NotificationPipeline((_, _) =>
        {
            stop.Cancel();
            return Task.FromResult(new ClipboardResult(true, null, null));
        }, _clock);
        processor.Recorded += _records.Add;
        processor.CodeCopied += _popups.Add;
        await processor.ProcessAsync(new("旧来源", _clock.GetUtcNow(), new("", "OTP 123456")), stop.Token);
        Assert.Empty(_records);
        Assert.Empty(_popups);
    }

    [Fact]
    public async Task FailedCopyCanBeRetriedAndCancellationSuppressesDelivery()
    {
        _result = new(false, "剪贴板占用", null);
        var item = new IncomingNotification("测试", _clock.GetUtcNow(), new("", "OTP 246810"));
        await _processor.ProcessAsync(item, new CancellationToken(true));
        Assert.Empty(_copies);
        await _processor.ProcessAsync(item, default);
        Assert.Empty(_popups);
        var record = Assert.Single(_records);
        Assert.Equal("Failed", record.Kind);
        _result = new(true, null, null);
        Assert.True(await _processor.RecopyAsync(record, default));
        Assert.Equal("246810", Assert.Single(_popups));
    }
}
