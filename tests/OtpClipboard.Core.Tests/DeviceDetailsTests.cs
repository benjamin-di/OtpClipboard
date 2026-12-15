using System.Text.Json;

namespace OtpClipboard.Core.Tests;

public class DeviceDetailsTests
{
    [Fact]
    public void AliasFollowsOnePhoneAcrossChannelsAndSurvivesSerialization()
    {
        var phone = new SubscriptionOptions("map", "phone-a");
        var other = new SubscriptionOptions("map", "phone-b", Alias: "备用机");
        SubscriptionOptions[] original = [phone, new("companion", "PHONE-A"), other, new("windows")];
        var renamed = SubscriptionOptions.Rename(original, phone with { Alias = " 工作手机 " });
        var restored = JsonSerializer.Deserialize<SubscriptionOptions[]>(JsonSerializer.Serialize(renamed))!;
        Assert.Equal(["工作手机", "工作手机", "备用机", ""], restored.Select(o => o.Alias));
        Assert.Equal(original.Select(o => o.Key), restored.Select(o => o.Key));
        Assert.Equal(original, SubscriptionOptions.Rename(restored, phone with { Alias = "  " }));
        Assert.Throws<ArgumentException>(() => SubscriptionOptions.Rename(original, phone with { Alias = new string('字', 33) }));
        Assert.Throws<ArgumentException>(() => SubscriptionOptions.Rename(original, phone with { Alias = "行\n行" }));
        Assert.Throws<InvalidOperationException>(() => SubscriptionOptions.Rename(original, new("map", "removed")));
    }

    [Fact]
    public void ExistingSettingsWorkWithoutAlias()
    {
        var old = JsonSerializer.Deserialize<SubscriptionOptions>("""{"DriverId":"map","DeviceId":"phone"}""");
        Assert.Equal(new SubscriptionOptions("map", "phone"), old);
    }

    [Theory]
    [InlineData("iPhone18,3", "iPhone 17")]
    [InlineData("iPhone17,3", "iPhone 16")]
    [InlineData("iPhone99,9", "iPhone99,9")]
    [InlineData("  品牌型号  ", "品牌型号")]
    [InlineData("a\nb", "")]
    public void DisplaysReportedModelOrKnownProductName(string model, string expected) =>
        Assert.Equal(expected, new DeviceDetails(Model: model).Clean().DisplayModel);

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(101, null)]
    public void AcceptsOnlyValidBatteryPercentages(int value, int? expected) =>
        Assert.Equal(expected, new DeviceDetails(Battery: value).Clean().Battery);
}
