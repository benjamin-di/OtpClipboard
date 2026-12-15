namespace OtpClipboard.Core.Tests;

public class NotificationBusTests
{
    private readonly List<MonitorRecord> _records = [];
    private readonly List<string> _copies = [];
    private readonly NotificationPipeline _pipeline;
    private readonly IncomingNotification _message = new("测试", DateTimeOffset.Now, new("消息", "验证码 234567", "", "com.test"),
        DriverId: "ancs|one", DeviceId: "one", NotificationId: "1", Category: NotificationCategory.Sms);

    public NotificationBusTests()
    {
        _pipeline = new((code, _) => { _copies.Add(code); return Task.FromResult(new ClipboardResult(true, null, null)); }, TimeProvider.System);
        _pipeline.Recorded += r => { _records.RemoveAll(p => p.RecordId == r.RecordId); _records.Add(r); };
        _pipeline.Bus.Withdrawn += id => _records.RemoveAll(r => r.RecordId == id);
    }

    [Fact]
    public async Task ChangesReplaceTheMatchingRecordWithoutRecopyAndRemovalPurgesIt()
    {
        var events = new List<NotificationDelivery>();
        _pipeline.Bus.Subscribe((value, _) => { events.Add(value); return Task.CompletedTask; });
        await _pipeline.ProcessAsync(_message, default);
        await _pipeline.ProcessAsync(_message, default);
        var changed = _message with { Text = _message.Text with { Title = "更新" } };
        await _pipeline.ProcessAsync(changed, default);
        Assert.Single(_records);
        Assert.Single(_copies);
        await _pipeline.ProcessAsync(changed with { Change = NotificationChange.Removed }, default);
        Assert.Empty(_records);
        Assert.Equal([NotificationChange.Added, NotificationChange.Modified, NotificationChange.Removed],
            events.Select(e => e.Item.Change));
        Assert.Equal("", events[^1].Item.Text.Body);
        Assert.Single(events.Select(e => e.RecordId).Distinct());
    }

    [Fact]
    public async Task DeviceAndCategoryFiltersAndManualModeAreIndependent()
    {
        _pipeline.Bus.Route = device => device == "one" ?
            new("工作手机", new(CodeHandling.Manual, NotificationCategory.Sms, ["com.test"])) : null;
        await _pipeline.ProcessAsync(_message, default);
        Assert.Empty(_copies);
        Assert.Equal("234567", Assert.Single(_records).Code);
        await _pipeline.ProcessAsync(_message with { DriverId = "map|two", DeviceId = "two" }, default);
        Assert.Equal(["234567"], _copies);
        Assert.Equal(2, _records.Count);
        await _pipeline.ProcessAsync(_message with { Change = NotificationChange.Removed }, default);
        Assert.Equal("Copied", Assert.Single(_records).Kind);
        await _pipeline.ProcessAsync(_message with { Category = NotificationCategory.Email }, default);
        Assert.Equal("Filtered", _records[^1].Kind);
        await _pipeline.ProcessAsync(_message with { Text = _message.Text with { AppId = "other" } }, default);
        Assert.Null(_records[^1].Code);
        Assert.Equal("Filtered", _records[^1].Kind);
    }

    [Fact]
    public async Task DisablingOtpDoesNotDisableTheBusOrAllowFilteredUpdatesThrough()
    {
        _pipeline.Bus.Global = new(CodeHandling.Off, Apps: ["com.test"]);
        List<NotificationDelivery> events = [];
        _pipeline.Bus.Subscribe((item, _) => { events.Add(item); return Task.CompletedTask; });
        await _pipeline.ProcessAsync(_message, default);
        Assert.Null(Assert.Single(_records).Code);
        Assert.Equal(_message.Text, Assert.Single(events).Item.Text);
        await _pipeline.ProcessAsync(_message with { Text = _message.Text with { AppId = "private" } }, default);
        Assert.Equal(NotificationChange.Removed, events[^1].Item.Change);
        Assert.Equal("", events[^1].Item.Text.Title);
        Assert.Equal("Filtered", Assert.Single(_records).Kind);
        Assert.Empty(_copies);
    }

    [Fact]
    public async Task OneFaultyConsumerDoesNotBlockOthers()
    {
        var bus = new NotificationBus();
        int received = 0;
        bus.Subscribe((_, _) => throw new IOException());
        bus.Subscribe((_, _) => { received++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PublishAsync(_message, default));
        Assert.Equal(1, received);
    }
}
