using System.Text;

namespace OtpClipboard.Core.Tests;

public class AmsProtocolTests
{
    private static byte[] Packet(byte entity, byte attribute, string value, byte flags = 0) =>
        [entity, attribute, flags, .. Encoding.UTF8.GetBytes(value)];

    [Fact]
    public void MediaCommandsAreLimitedToTheReportedIdsAndPlaybackState()
    {
        var state = new MediaSession(Commands: AmsProtocol.Supported([0, 1, 3, 6, 7, 31, 32, 255]));
        Assert.Equal(MediaCommand.Play, state.PlayAction);
        Assert.True(state.Supports(MediaCommand.Next));
        Assert.True(state.Supports(MediaCommand.VolumeDown));
        Assert.False(state.Supports(MediaCommand.VolumeUp));
        Assert.False(state.Supports((MediaCommand)32));
        state = AmsProtocol.Update(state, Packet(0, 1, "1,1.000,102.0"));
        Assert.Equal(PlaybackState.Playing, state.State);
        Assert.Equal(MediaCommand.Pause, state.PlayAction);
        state = state with { Commands = AmsProtocol.Supported([2]) };
        Assert.Equal(MediaCommand.Toggle, state.PlayAction);
        Assert.Null((state with { Commands = 0 }).PlayAction);
        Assert.Equal(new byte[] { 0, 0, 1, 2 }, AmsProtocol.PlayerRequest);
        Assert.Equal(new byte[] { 2, 0, 1, 2 }, AmsProtocol.TrackRequest);
    }

    [Theory]
    [InlineData("0.0", 0)]
    [InlineData("0.75", 75)]
    [InlineData("1.0", 100)]
    [InlineData("-0.5", null)]
    [InlineData("1.01", null)]
    [InlineData("NaN", null)]
    [InlineData("0,6", null)]
    public void VolumeUsesInvariantFormatAndDoesNotInventUnavailableValues(string value, int? expected) =>
        Assert.Equal(expected, AmsProtocol.Update(new(), Packet(0, 2, value)).Volume);

    [Fact]
    public void TruncationCanBeReplacedByFullTextWithoutMixingPlayerAndTrack()
    {
        var state = AmsProtocol.Update(new(), Packet(0, 0, "示例播放器"));
        state = AmsProtocol.Update(state, Packet(2, 0, "歌手"));
        state = AmsProtocol.Update(state, Packet(2, 1, "专辑"));
        state = AmsProtocol.Update(state, [.. Packet(2, 2, "曲", 1), 0xe6]);
        Assert.Equal("曲…", state.Title);
        state = AmsProtocol.Update(state, Packet(2, 2, "曲目🌅"));
        Assert.Equal(new MediaSession("示例播放器", "歌手", "专辑", "曲目🌅"), state);
        Assert.Same(state, AmsProtocol.Update(state, [2, 0]));
        Assert.Same(state, AmsProtocol.Update(state, [1, 0, 0]));
        Assert.Same(state, AmsProtocol.Update(state, new byte[1028]));
        var clipped = AmsProtocol.Update(state, Packet(2, 2, new string('x', 239) + "🌅", 1));
        Assert.Equal(new string('x', 239) + "…", clipped.Title);
    }
}
