namespace OtpClipboard.Core.Tests;

public sealed class NotificationSubscriptionTests
{
    private class FakeDriver : INotificationDriver
    {
        public NotificationSink Sink { get; private set; } = null!;
        public CancellationToken Stop { get; private set; }
        public int Starts { get; private set; }

        public Task SubscribeAsync(NotificationSink sink, CancellationToken stop)
        {
            Starts++;
            Sink = sink;
            Stop = stop;
            sink.ReportStatus(true, "就绪");
            return Task.Delay(Timeout.Infinite, stop);
        }
    }

    private sealed class Scanner : FakeDriver, INotificationScanner, INotificationAuthorization
    {
        public bool HasAccess { get; private set; }
        public bool Reset { get; private set; }
        public Task RequestAccessAsync()
        {
            HasAccess = true;
            return Task.CompletedTask;
        }

        public async Task<ScanResult> ScanAsync(Func<IncomingNotification, Task> publish, CancellationToken stop)
        {
            await publish(Item("扫描"));
            return new(2, 1);
        }

        public void ResetSeen() => Reset = true;
    }

    private static IncomingNotification Item(string source) =>
        new(source, DateTimeOffset.Now, new("", "验证码 135790"));

    [Fact]
    public async Task TwoPhonesAndWindowsEnforceTheSameRulesThroughTheFullSubscriptionPath()
    {
        var work = new DeviceProfile(Guid.NewGuid(), "work-le", "work-classic", "工作",
            Rule: new(CodeHandling.Automatic, NotificationCategory.Sms, ["app.sms", "map.sms"]));
        var personal = new DeviceProfile(Guid.NewGuid(), "private-le", null, "私人",
            Rule: new(CodeHandling.Manual));
        DeviceProfile[] devices = [work, personal];
        var copied = new List<string>();
        var records = new List<MonitorRecord>();
        var pipeline = new NotificationPipeline(async (code, stop) =>
        {
            await Task.Yield();
            stop.ThrowIfCancellationRequested();
            copied.Add(code);
            return new(true, null, null);
        }, TimeProvider.System);
        pipeline.Bus.Route = endpoint => NotificationRoute.Resolve(endpoint, devices, CodeHandling.Automatic);
        pipeline.Recorded += r =>
        {
            if (r.RecordId != Guid.Empty) records.RemoveAll(old => old.RecordId == r.RecordId);
            records.Add(r);
        };
        pipeline.Bus.Withdrawn += id => records.RemoveAll(old => old.RecordId == id);
        List<string> errors = [];
        using var hub = new NotificationHub(pipeline.ProcessAsync, errors.Add);
        FakeDriver Add(string channel, string? id)
        {
            var fake = new FakeDriver();
            hub.Configure(new(channel, id), fake);
            return fake;
        }
        var phone = Add("ancs", work.BleId);
        var map = Add("map", work.ClassicId);
        var personalPhone = Add("ancs", personal.BleId);
        var windows = Add("windows", null);
        var message = Item("短信") with { Text = new("", "验证码 135790", AppId: "app.sms"),
            Category = NotificationCategory.Sms, NotificationId = "42" };
        var relayed = Item("转发") with { NotificationId = "42" };
        await Task.WhenAll(phone.Sink.PublishAsync(message),
            map.Sink.PublishAsync(message with { Text = message.Text with { AppId = "map.sms" } }),
            windows.Sink.PublishAsync(relayed),
            personalPhone.Sink.PublishAsync(message with { Text = new("", "验证码 569832") }));
        Assert.Equal(["135790"], copied);
        Assert.Equal(4, records.Count);
        Assert.Equal(2, records.Count(r => r.StatusText == "已去重"));
        var manual = Assert.Single(records, r => r.StatusText == "待复制");
        Assert.Equal("私人 · 短信", manual.Source);
        Assert.Equal("569832", manual.Code);
        await personalPhone.Sink.PublishAsync(message with { Change = NotificationChange.Removed });
        Assert.DoesNotContain(records, r => r.RecordId == manual.RecordId);
        await windows.Sink.PublishAsync(relayed with { Text = new("", "验证码 569832") });
        Assert.Equal("待复制", records[^1].StatusText);
        await phone.Sink.PublishAsync(message with { Text = new("", "验证码 783410", AppId: "unselected") });
        Assert.Equal("已过滤", records[^1].StatusText);
        devices = [work with { Disconnected = true }, personal with { Rule = new(CodeHandling.Off) }];
        await windows.Sink.PublishAsync(relayed with { Text = new("", "验证码 981254") });
        Assert.Null(records[^1].Code);
        await map.Sink.PublishAsync(message with { Text = new("", "验证码 999013", AppId: "map.sms") });
        Assert.Equal("已过滤", records[^1].StatusText);
        Assert.Single(copied);
        Assert.Empty(errors);
    }

    [Fact]
    public void DeviceReportsAreScopedToTheConnectedSession()
    {
        var a = new FakeDriver();
        using var subscription = new NotificationSubscription((_, _) => Task.CompletedTask, Assert.Fail);
        subscription.Select(a);
        var old = a.Sink;
        var info = new DeviceDetails("品牌", "型号", 77);
        old.ReportDevice(info);
        Assert.Equal(info, subscription.Status.Device);
        old.ReportStatus(false, "断开");
        old.ReportDevice(info);
        Assert.Equal(info with { Battery = null }, subscription.Status.Device);
        old.ReportStatus(true, "已连接");
        old.ReportDevice(info);
        subscription.Toggle();
        Assert.Null(subscription.Status.Device!.Battery);
        subscription.Toggle();
        old.ReportDevice(info);
        Assert.Null(subscription.Status.Device!.Battery);
        var current = a.Sink;
        subscription.Select(new FakeDriver());
        current.ReportDevice(info);
        Assert.Null(subscription.Status.Device);
    }

    [Fact]
    public async Task MultiplePhonesPerDriverStayIndependentAndDeduplicateAcrossDevices()
    {
        var a = new SubscriptionOptions("ancs", "iPhone-aa:01");
        var b = new SubscriptionOptions("ancs", "iPhone-aa:02");
        var c = new SubscriptionOptions("map", "android-bb:01");
        var d = new SubscriptionOptions("companion", "android-bb:02");
        var e = new SubscriptionOptions("companion", c.DeviceId);
        var drivers = new[] { a, b, c, d, e }.ToDictionary(option => option, _ => new FakeDriver());
        List<string> copied = [];
        var processor = new NotificationPipeline((code, _) =>
        {
            copied.Add(code);
            return Task.FromResult(new ClipboardResult(true, null, null));
        }, TimeProvider.System);
        using var hub = new NotificationHub(processor.ProcessAsync, Assert.Fail);
        foreach (var pair in drivers) hub.Configure(pair.Key, pair.Value);
        Assert.Equal(5, hub.Snapshot().Count);
        Assert.Equal(a.Key, new SubscriptionOptions("ancs", "IPHONE-AA:01").Key);
        await Task.WhenAll(drivers.Values.Select(driver => driver.Sink.PublishAsync(Item("多渠道"))));
        Assert.Equal(["135790"], copied);
        drivers[a].Sink.ReportStatus(false, "断开");
        Assert.True(hub.Snapshot()[b.Key].Connected);
        hub.Get(c.Key).Toggle();
        Assert.True(drivers[c].Stop.IsCancellationRequested);
        Assert.True(hub.Snapshot()[e.Key].Running);
        hub.Configure(a, null);
        await drivers[a].Sink.PublishAsync(Item("迟到") with { Text = new("", "OTP 000000") });
        await drivers[b].Sink.PublishAsync(Item("继续") with { Text = new("", "OTP 246810") });
        Assert.Equal(["135790", "246810"], copied);
        Assert.Equal(4, hub.Snapshot().Count);
    }

    [Fact]
    public async Task ChannelsHaveIndependentLifetimeAndSerializedDelivery()
    {
        var a = new FakeDriver();
        var b = new FakeDriver();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> deliveries = [];
        using var hub = new NotificationHub(async (item, token) =>
        {
            deliveries.Add(item.DriverId);
            await gate.Task;
        }, Assert.Fail);
        hub.Configure(new("a"), a);
        hub.Configure(new("b"), b);
        var first = a.Sink.PublishAsync(Item("test"));
        var second = b.Sink.PublishAsync(Item("test"));
        Assert.Equal(["a"], deliveries);
        gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(["a", "b"], deliveries);
        hub.ToggleAll();
        Assert.All(hub.Snapshot().Values, s => Assert.False(s.Running));
        hub.ToggleAll();
        hub.Configure(new("a"), null);
        Assert.True(a.Stop.IsCancellationRequested);
        Assert.False(b.Stop.IsCancellationRequested);
        Assert.True(hub.Snapshot()["b"].Connected);
    }

    [Fact]
    public async Task ScannerAndLiveEventsShareProcessingAndRespectAccess()
    {
        var scanner = new Scanner();
        List<string> processed = [];
        using var subscription = new NotificationSubscription((item, _) =>
        {
            processed.Add(item.Source);
            return Task.CompletedTask;
        }, Assert.Fail);
        subscription.Select(scanner);
        Assert.False(subscription.Status.Authorized);
        Assert.False(subscription.Status.Running);
        await Assert.ThrowsAsync<InvalidOperationException>(() => subscription.ScanAsync());
        await subscription.RequestAccessAsync();
        Assert.True(subscription.Status.CanScan);
        Assert.True(subscription.Status.Connected);
        Assert.Equal(1, scanner.Starts);
        await scanner.Sink.PublishAsync(Item("实时"));
        Assert.Equal(new ScanResult(2, 1), await subscription.ScanAsync());
        subscription.ResetSeen();
        Assert.True(scanner.Reset);
        Assert.Equal(["实时", "扫描"], processed);
        subscription.Toggle();
        Assert.True(scanner.Stop.IsCancellationRequested);
        Assert.False(subscription.Status.Running);
        await scanner.Sink.PublishAsync(Item("已暂停"));
        subscription.Toggle();
        Assert.Equal(2, scanner.Starts);
        Assert.Equal(2, processed.Count);
    }

    [Fact]
    public async Task SwitchingCancelsInFlightAndDiscardsQueuedAndLateCallbacks()
    {
        var first = new FakeDriver();
        var second = new FakeDriver();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> started = [], completed = [], errors = [];
        using var subscription = new NotificationSubscription(async (item, token) =>
        {
            started.Add(item.Source);
            await gate.Task;
            if (!token.IsCancellationRequested) completed.Add(item.Source);
        }, errors.Add);
        subscription.Select(first);
        var busy = first.Sink.PublishAsync(Item("正在处理"));
        var queued = first.Sink.PublishAsync(Item("排队中"));
        subscription.Select(second);
        Assert.True(first.Stop.IsCancellationRequested);
        first.Sink.ReportError("过期错误");
        first.Sink.ReportStatus(false, "过期状态");
        await first.Sink.PublishAsync(Item("迟到"));
        var next = second.Sink.PublishAsync(Item("新渠道"));
        Assert.False(next.IsCompleted);
        Assert.Equal("就绪", subscription.Status.Message);
        Assert.False(subscription.Status.CanScan);
        await Assert.ThrowsAsync<InvalidOperationException>(() => subscription.ScanAsync());
        gate.SetResult();
        await Task.WhenAll(busy, queued, next).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(["正在处理", "新渠道"], started);
        Assert.Equal(["新渠道"], completed);
        Assert.Empty(errors);
        subscription.Dispose();
        Assert.True(second.Stop.IsCancellationRequested);
        await second.Sink.PublishAsync(Item("已退出"));
        Assert.Single(completed);
    }

    [Fact]
    public async Task BurstKeepsNewestTwoHundredPendingItemsInArrivalOrder()
    {
        var driver = new FakeDriver();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<int> seen = [];
        using var subscription = new NotificationSubscription(async (item, _) =>
        {
            seen.Add(int.Parse(item.Source));
            await gate.Task;
        }, Assert.Fail);
        subscription.Select(driver);
        var tasks = Enumerable.Range(0, 203).Select(i => driver.Sink.PublishAsync(Item(i.ToString()))).ToArray();
        Assert.Equal([0], seen);
        gate.SetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { 0 }.Concat(Enumerable.Range(3, 200)), seen);
    }

    [Fact]
    public async Task ProcessingFailureDoesNotDisconnectDriverOrBlockNextItem()
    {
        var driver = new FakeDriver();
        List<string> errors = [];
        int count = 0;
        using var subscription = new NotificationSubscription((item, _) =>
        {
            if (++count == 1) throw new InvalidOperationException();
            return Task.CompletedTask;
        }, errors.Add);
        subscription.Select(driver);
        await driver.Sink.PublishAsync(Item("失败"));
        await driver.Sink.PublishAsync(Item("正常"));
        Assert.Single(errors);
        Assert.Equal(2, count);
        Assert.True(subscription.Status.Connected);
    }
}
