namespace OtpClipboard.Core.Tests;

public sealed class OtpMatcherTests
{
    private static readonly OtpRule Custom = new("示例", @"编号 (\d+) 口令 (?<code>[A-Z0-9]+)",
        true, ["ancs"], ["app.test"]);

    [Fact]
    public void PriorityAndScopeSurviveRoundTrip()
    {
        OtpRule[] rules = [Custom, .. OtpRule.Defaults()];
        var json = OtpRuleFile.Export(rules);
        var matcher = new OtpMatcher(OtpRuleFile.Import(json));
        var text = new NotificationText("编号 123 口令 X2Y3Z4", "验证码 246810", AppId: "APP.TEST");
        Assert.Equal("X2Y3Z4", matcher.Find(text, "ancs|endpoint")?.Code);
        Assert.Equal("246810", matcher.Find(text, "windows")?.Code);
        Assert.Equal("246810", matcher.Find(text with { AppId = "app.other" }, "ancs")?.Code);
        Assert.Equal("246810", new OtpMatcher([.. OtpRule.Defaults(), Custom]).Find(text, "ancs")?.Code);
        Assert.Null(new OtpMatcher([Custom with { Enabled = false }]).Find(text, "ancs"));
    }

    [Theory]
    [InlineData(@"ID-(\d+)", "1234")]
    [InlineData(@"ID-\d+", "ID-1234")]
    [InlineData(@"ID-\d+ end", null)]
    public void ExtractsFirstGroupOrWholeMatchAndRejectsSpaces(string pattern, string? expected)
    {
        var matcher = new OtpMatcher([new("测试", pattern, true, [], [])]);
        Assert.Equal(expected, matcher.Find(new("", "ID-1234 end"))?.Code);
    }

    [Fact]
    public void InvalidImportsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => OtpRuleFile.Import("""{"version":2,"rules":[]}"""));
        string valid = OtpRuleFile.Export([Custom]);
        Assert.Throws<ArgumentException>(() => OtpRuleFile.Import(valid.Replace("ancs", "unknown")));
        Assert.Throws<ArgumentException>(() => OtpRuleFile.Import(valid.Replace("(?<code>", "((")));
    }

    [Fact]
    public void DiscoveryKeepsOnlyDistinctChannelAndAppPairsAndHasALimit()
    {
        var known = new ObservedApps();
        Assert.True(known.Add("ancs|device-one", "app.test"));
        Assert.False(known.Add("ancs|device-two", "App.Test"));
        Assert.Equal(new ObservedApp("ancs", "app.test"), Assert.Single(known.Snapshot()));
        Assert.True(known.Add("windows", "app.test"));
        for (int i = 0; i < ObservedApps.Limit; i++) known.Add("companion", $"app.{i}");
        Assert.Equal(ObservedApps.Limit, known.Snapshot().Length);
        Assert.DoesNotContain(known.Snapshot(), item => item.AppId == "app.test");
    }

    [Fact]
    public async Task PipelineMasksCustomValueAndHonorsManualMode()
    {
        var pipeline = new NotificationPipeline((_, _) => throw new InvalidOperationException(), TimeProvider.System)
        {
            Matcher = new([Custom]), KeepNotifications = true,
        };
        pipeline.Bus.Global = new(CodeHandling.Manual);
        var records = new List<MonitorRecord>();
        pipeline.Recorded += records.Add;
        await pipeline.ProcessAsync(new("测试", DateTimeOffset.UtcNow,
            new("", "编号 123 口令 X2Y3Z4", AppId: "app.test"), DriverId: "ancs"), default);
        var record = Assert.Single(records);
        Assert.Equal("X2Y3Z4", record.Code);
        Assert.DoesNotContain("X2Y3Z4", record.Detail);
    }
}
