namespace OtpClipboard.Core.Tests;

public class ServiceClassesTests
{
    [Theory]
    [InlineData("35080900013503191132", 0x1132)]
    [InlineData("36000909000135041A000000", -1)]
    [InlineData("36000A09000135051A0000110C", 0x110C)]
    [InlineData("351609000135111C0000110A00001000800000805F9B34FB", 0x110A)]
    [InlineData("351609000135111C0000110A00001000800000805F9B3400", 0)]
    public void ReadsOnlyAssignedServiceClassUuids(string hex, int expected)
    {
        bool ok = ServiceClasses.TryRead(Convert.FromHexString(hex), out var ids);
        if (expected < 0) Assert.False(ok);
        else if (expected == 0) { Assert.True(ok); Assert.Empty(ids); }
        else { Assert.True(ok); Assert.Equal(expected, Assert.Single(ids)); }
    }

    [Fact]
    public void IgnoresProtocolLikeBytesOutsideServiceListAndRejectsTruncation()
    {
        var full = Convert.FromHexString("35130900000A00001132090001350619111F191203");
        Assert.True(ServiceClasses.TryRead(full, out var ids));
        Assert.Equal(new ushort[] { 0x111F, 0x1203 }, ids);
        for (int i = 0; i < full.Length; i++) Assert.False(ServiceClasses.TryRead(full.AsSpan(0, i), out _));
        Assert.False(ServiceClasses.TryRead([0x37, 0xFF, 0xFF, 0xFF, 0xFF], out _));
    }
}
