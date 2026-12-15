using System.Globalization;
using System.Text;

namespace OtpClipboard.Drivers;

/// <summary>仅解析 AMS 通告的播放器、曲目属性和可用命令。不根据曲名推测播放状态。</summary>
public static class AmsProtocol
{
    public static readonly Guid ServiceId = new("89D3502B-0F36-433A-8EF4-C502AD55F8DC");
    public static readonly Guid Command = new("9B3C81D8-57B1-4A8A-B8DF-0E56F7CA51C2");
    public static readonly Guid EntityUpdate = new("2F7CABCE-808D-411F-9A0C-BB92BA96C102");
    public static readonly Guid Attribute = new("C6B2F38C-23AB-46D8-A6AB-A3A870BBD5D7");

    public static byte[] PlayerRequest => [0, 0, 1, 2];
    public static byte[] TrackRequest => [2, 0, 1, 2];
    public static int Supported(ReadOnlySpan<byte> commands)
    {
        int mask = 0;
        foreach (byte command in commands)
            if (command <= (int)MediaCommand.VolumeDown) mask |= 1 << command;
        return mask;
    }

    public static MediaSession Update(MediaSession state, ReadOnlySpan<byte> packet)
    {
        if (packet.Length is < 3 or > 1027) return state;
        string text = Encoding.UTF8.GetString(packet[3..]).TrimEnd('\0').Trim();
        bool truncated = (packet[2] & 1) != 0 || text.Length > 240;
        if (text.Length > 240) text = text[..(char.IsHighSurrogate(text[239]) ? 239 : 240)];
        if (truncated) text = text.TrimEnd('�', '…') + "…";
        switch (packet[0], packet[1])
        {
            case (0, 0): return state with { Player = text };
            case (0, 1):
                int comma = text.IndexOf(',');
                return state with
                {
                    State = (comma < 0 ? text : text[..comma]) switch
                    {
                        "0" => PlaybackState.Paused, "1" => PlaybackState.Playing,
                        "2" => PlaybackState.Rewinding, "3" => PlaybackState.FastForwarding,
                        _ => PlaybackState.Unknown,
                    }
                };
            case (0, 2):
                return state with
                {
                    Volume = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                        && value is >= 0 and <= 1 ? (int)Math.Round(100 * value) : null
                };
            case (2, 0): return state with { Artist = text };
            case (2, 1): return state with { Album = text };
            case (2, 2): return state with { Title = text };
            default: return state;
        }
    }
}
