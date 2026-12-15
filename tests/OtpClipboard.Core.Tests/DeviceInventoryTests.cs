namespace OtpClipboard.Core.Tests;

public class DeviceInventoryTests
{
    private readonly Guid _container = Guid.NewGuid();

    [Fact]
    public void MigratesBothChannelsIntoOnePhoneAndPreservesRulesOnRestart()
    {
        PairedEndpoint[] paired = [new("classic", _container, false), new("le", _container, true)];
        SubscriptionOptions[] channels = [new("ancs", "le", Alias: "私人"), new("map", "classic")];
        var phone = Assert.Single(DeviceInventory.Migrate([], channels, paired));
        Assert.True(phone.Contains("LE"));
        Assert.True(phone.Contains("classic"));
        Assert.True(phone.Has(DeviceFeatures.Battery));
        Assert.Equal("私人", phone.Alias);
        var configured = phone.Rename(" 工作 ") with { Disconnected = true,
            Rule = new(CodeHandling.Manual, NotificationCategory.Sms, ["map.sms"]) };
        var after = Assert.Single(DeviceInventory.Migrate([configured], [channels[1], channels[0]], paired));
        Assert.Equal(configured, after);
        Assert.Equal("工作", after.Alias);
        Assert.Equal(configured.Id, after.Id);
        Assert.True(after.SameSettings(after with { Rule = after.Rule! with { Apps = ["MAP.SMS"] } }));
        Assert.False(after.SameSettings(after with { Rule = null }));
    }

    [Fact]
    public void SameNameAndMissingContainerNeverMerge()
    {
        PairedEndpoint[] paired = [new("classic", Guid.Empty, false), new("le", Guid.Empty, true)];
        var result = DeviceInventory.Migrate([], [new("ancs", "le", Alias: "手机"), new("map", "classic", Alias: "手机")], paired);
        Assert.Equal(2, result.Length);
        Assert.NotEqual(result[0].Id, result[1].Id);
        Assert.False(result[0].Contains(result[1].ClassicId));
        Assert.False(result[1].Contains(null));
    }

    [Fact]
    public void ChangingPairingCannotSilentlyTransferSettings()
    {
        var saved = new DeviceProfile(Guid.NewGuid(), "old", "classic", "工作", Rule: new(CodeHandling.Off));
        PairedEndpoint[] paired = [new("classic", _container, false), new("new", _container, true)];
        Assert.Throws<InvalidOperationException>(() => DeviceInventory.Include([saved], paired[1], paired));
        var migrated = DeviceInventory.Migrate([saved], [new("ancs", "new"), new("map", "classic")], paired);
        Assert.Equal(2, migrated.Length);
        Assert.Equal(saved, migrated[0]);
        Assert.Equal("new", migrated[1].BleId);
        Assert.Null(migrated[1].Rule);
        Assert.Null(migrated[1].ClassicId);
    }

    [Fact]
    public void OfflineEndpointStaysVisibleAndCanBeEnrichedWithoutLosingItsId()
    {
        SubscriptionOptions[] subs = [new("ancs", "le", Alias: "测试设备")];
        DeviceProfile[] saved = DeviceInventory.Migrate([], subs, []);
        var updated = Assert.Single(DeviceInventory.Migrate(saved, subs, [new("le", _container, true), new("classic", _container, false)]));
        Assert.Equal(Assert.Single(saved).Id, updated.Id);
        Assert.Equal("classic", updated.ClassicId);
        Assert.Equal("测试设备", updated.Alias);
    }

    [Fact]
    public void PreviouslySeparateProfilesKeepIndependentPermissions()
    {
        DeviceProfile[] saved = [new(Guid.NewGuid(), "ble", null, Rule: new(CodeHandling.Off)),
            new(Guid.NewGuid(), null, "classic", Rule: new(CodeHandling.Manual))];
        PairedEndpoint[] paired = [new("classic", _container, false), new("ble", _container, true)];
        Assert.Same(saved, DeviceInventory.Include(saved, paired[0], paired));
        Assert.Equal(CodeHandling.Off, NotificationRule.WindowsLimit(CodeHandling.Automatic, saved));
    }
}
