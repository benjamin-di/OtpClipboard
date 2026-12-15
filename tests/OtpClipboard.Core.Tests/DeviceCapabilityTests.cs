namespace OtpClipboard.Core.Tests;

public sealed class DeviceCapabilityTests
{
    [Fact]
    public void OnlyAUniqueCounterpartInTheSameNonEmptyContainerCanBeUsed()
    {
        var key = Guid.NewGuid();
        var ble = new PairedEndpoint("a", key, true);
        var classic = new PairedEndpoint("b", key, false);
        var unrelated = new PairedEndpoint("c", Guid.NewGuid(), false);
        Assert.Equal(classic, ble.Counterpart([ble, classic, unrelated]));
        Assert.Equal(ble, classic.Counterpart([classic, ble]));
        Assert.Null(ble.Counterpart([ble, unrelated]));
        Assert.Null(ble.Counterpart([classic]));
        Assert.Null(ble.Counterpart([ble, classic with { LowEnergy = true }]));
        Assert.Null(ble.Counterpart([ble, classic, classic with { Id = "ambiguous" }]));
        var anonymous = ble with { Container = Guid.Empty };
        Assert.Null(anonymous.Counterpart([anonymous, classic with { Container = Guid.Empty }]));
    }

    [Fact]
    public void DiscoveryDoesNotImplyAuthorizationOrDelivery()
    {
        var services = new DeviceCapabilities(ServiceDiscovery.Missing, ServiceDiscovery.Found, ServiceDiscovery.Found);
        Assert.Contains("未验证", services.AppSharing(false, false));
        Assert.Contains("需连接", services.SmsSharing(false));
        Assert.Contains("已连接", services.SmsSharing(true));
        Assert.Contains("伴侣", services.AppSharing(false, true));
        Assert.Contains("已订阅", services.AppSharing(true, false));
        Assert.Contains("需连接", (services with { Ancs = ServiceDiscovery.Found }).AppSharing(false, false));
    }

    [Fact]
    public void InconclusiveDiscoveryDoesNotShowMissing()
    {
        foreach (var result in Enum.GetValues<ServiceDiscovery>().Except([ServiceDiscovery.Missing, ServiceDiscovery.Found]))
            Assert.DoesNotContain("发现", DeviceCapabilities.Describe(result));
    }

    [Fact]
    public void WindowsRelaysRequireExactSenderIdentity()
    {
        string[] ids = ["sample.relay", "relay.desktop"];
        Assert.True(NotificationSource.IsSelectedWindowsSource(NotificationSource.PhoneLinkPackageFamilyName, null, []));
        Assert.True(NotificationSource.IsSelectedWindowsSource("SAMPLE.RELAY", null, ids));
        Assert.True(NotificationSource.IsSelectedWindowsSource(null, "relay.desktop", ids));
        Assert.False(NotificationSource.IsSelectedWindowsSource("sample.relay.fake", null, ids));
        Assert.False(NotificationSource.IsSelectedWindowsSource("other", "relay.desktop", ids));
        Assert.False(NotificationSource.IsSelectedWindowsSource(null, null, ids));
        Assert.False(NotificationSource.IsSelectedWindowsSource("sample.relay", null, []));
    }

    [Fact]
    public void SenderListUsesLatestPerIdAndExcludesUnusableIdentities()
    {
        var now = DateTimeOffset.UtcNow;
        var latest = new WindowsSender("vendor", "互联应用", now);
        var other = new WindowsSender("other", "互联应用", now.AddMinutes(-1));
        var result = NotificationSource.LatestSenders([
            latest with { Id = "VENDOR", Latest = now.AddHours(-1) }, other, latest,
            latest with { Id = "" }, latest with { Id = "line\nbreak" }, latest with { Id = new string('x', 257) }
        ]);
        Assert.Equal([latest, other], result);
    }
}
