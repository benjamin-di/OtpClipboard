using System.Buffers.Binary;
using System.Text.Json;

namespace OtpClipboard.Core.Tests;

public class NotificationLifecycleTests
{
    private static Task<IncomingNotification?> ReadAsync(object frame)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(frame);
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, bytes.Length);
        return CompanionProtocol.ReadAsync(new MemoryStream([.. size, .. bytes]), default);
    }

    [Theory]
    [InlineData("sms", NotificationCategory.Sms)]
    [InlineData("email", NotificationCategory.Email)]
    [InlineData("msg", NotificationCategory.Messaging)]
    [InlineData("call", NotificationCategory.Call)]
    [InlineData("missed_call", NotificationCategory.Call)]
    [InlineData("unknown", NotificationCategory.Other)]
    public async Task CompanionUpdateAndRemovalShareOnlyATemporaryId(string category, NotificationCategory type)
    {
        string id = Guid.NewGuid().ToString("D");
        var frame = new { Package = "example.app", Title = "", Body = "占位", Id = id, Category = category, Removed = false };
        var first = await ReadAsync(frame);
        Assert.Equal(type, first!.Category);
        var changed = await ReadAsync(frame with { Title = "更新" });
        var removal = await ReadAsync(frame with { Body = "", Removed = true });
        Assert.Equal(id, changed!.NotificationId);
        Assert.Equal(id, removal!.NotificationId);
        Assert.Equal(NotificationChange.Removed, removal.Change);
        Assert.Empty(removal.Text.Body);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(frame with { Removed = true }));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(frame with { Id = "private raw key" }));
    }

    [Fact]
    public void CallsAreClearedByWithdrawalAndChannelDisconnect()
    {
        var calls = new CallNotifications();
        var item = new IncomingNotification("手机", DateTimeOffset.Now, new("", ""), DriverId: "A",
            NotificationId: "1", Category: NotificationCategory.Call, Call: CallState.Missed);
        var missed = new NotificationDelivery(item, Guid.NewGuid(), CodeHandling.Off);
        var incoming = new NotificationDelivery(item with { DriverId = "B", Call = CallState.Ringing }, Guid.NewGuid(), CodeHandling.Off);
        Assert.Equal(CallState.Missed, calls.Update(missed));
        Assert.Equal(CallState.Ringing, calls.Update(incoming));
        Assert.Equal(CallState.Missed, calls.Update(incoming with { Item = incoming.Item with { Change = NotificationChange.Removed } }));
        Assert.Equal(CallState.Missed, calls.RetainConnected(new Dictionary<string, SubscriptionStatus>
            { ["A"] = new(true, true, true, false) }));
        Assert.Equal(CallState.Idle, calls.RetainConnected(new Dictionary<string, SubscriptionStatus>()));
        Assert.Equal(CallState.Idle, calls.Update(missed with { Item = item with { Call = null } }));
        Assert.Equal(CallState.Idle, calls.Update(missed with { Item = item with { NotificationId = null } }));
    }

    [Fact]
    public async Task EqualIdsAndSameSecondNeverWithdrawTheOtherPhonesRecord()
    {
        var pipeline = new NotificationPipeline((_, _) => throw new InvalidOperationException(), TimeProvider.System);
        pipeline.Bus.Global = new(CodeHandling.Manual);
        var records = new Dictionary<Guid, MonitorRecord>();
        pipeline.Recorded += item => records[item.RecordId] = item;
        pipeline.Bus.Withdrawn += id => records.Remove(id);
        var phoneA = new IncomingNotification("工作", DateTimeOffset.Now, new("", "OTP 520931"), DriverId: "map",
            DeviceId: "left", NotificationId: "same");
        var phoneB = phoneA with { Source = "私人", DeviceId = "right" };
        await pipeline.ProcessAsync(phoneA, default);
        var left = Assert.Single(records.Values);
        await pipeline.ProcessAsync(phoneB, default);
        Assert.Equal(2, records.Count);
        Assert.Equal(2, records.Values.Select(r => r.CopyId).Distinct().Count());
        await pipeline.ProcessAsync(phoneA with { Text = new("", "OTP 830711") }, default);
        Assert.NotEqual(left.CopyId, records[left.RecordId].CopyId);
        await pipeline.ProcessAsync(phoneA with { Change = NotificationChange.Removed }, default);
        var remaining = Assert.Single(records.Values);
        Assert.Contains("私人", remaining.Detail);
        Assert.Equal("520931", remaining.Code);
    }

    [Fact]
    public async Task ManualCopyProtectsAgainstLateAutomaticDelivery()
    {
        var copied = new List<string>();
        var pipeline = new NotificationPipeline((code, _) =>
        {
            copied.Add(code);
            return Task.FromResult(new ClipboardResult(true, null, null));
        }, TimeProvider.System);
        var records = new List<MonitorRecord>();
        pipeline.Recorded += records.Add;
        pipeline.Bus.Route = id => id == "private" ? new("私人", new(CodeHandling.Manual)) : null;
        var first = new IncomingNotification("手机", DateTimeOffset.Now, new("", "验证码 753924"),
            DriverId: "companion", DeviceId: "private", NotificationId: "msg");
        await pipeline.ProcessAsync(first, default);
        Assert.Empty(copied);
        Assert.True(await pipeline.RecopyAsync(Assert.Single(records), default));
        Assert.Equal("私人 · 手机", records[^1].Source);
        await pipeline.ProcessAsync(first with { DriverId = "map", DeviceId = "other" }, default);
        Assert.Single(copied);
        Assert.Equal("已去重", records[^1].StatusText);
    }

    [Fact]
    public void WindowsFallbackTakesTheTightestCopyPermissionEvenIfPhoneIsDisconnected()
    {
        var privatePhone = new DeviceProfile(Guid.NewGuid(), "private", null, Disconnected: true,
            Rule: new(CodeHandling.Manual));
        var work = new DeviceProfile(Guid.NewGuid(), "work", null);
        Assert.Equal(CodeHandling.Manual, NotificationRule.WindowsLimit(CodeHandling.Automatic, [privatePhone, work]));
        Assert.Equal(CodeHandling.Off, NotificationRule.WindowsLimit(CodeHandling.Off, [work]));
        Assert.Equal(CodeHandling.Automatic, NotificationRule.WindowsLimit(CodeHandling.Automatic, [work]));
        Assert.Equal(CodeHandling.Off, NotificationRule.Limit(CodeHandling.Off, CodeHandling.Automatic));
        Assert.Throws<InvalidDataException>(() => DeviceInventory.ValidateSaved([privatePhone, work with { BleId = "PRIVATE" }]));
        Assert.Throws<InvalidDataException>(() => DeviceInventory.ValidateSaved([work with { Features = DeviceFeatures.Audio }]));
    }
}
