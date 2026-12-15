namespace OtpClipboard.Core;

public enum PlaybackState { Unknown, Paused, Playing, Rewinding, FastForwarding }
public enum MediaCommand { Play, Pause, Toggle, Next, Previous, VolumeUp, VolumeDown }

public sealed record MediaSession(string Player = "", string Artist = "", string Album = "", string Title = "",
    PlaybackState State = PlaybackState.Unknown, int? Volume = null, int Commands = 0)
{
    public bool Supports(MediaCommand command) => Enum.IsDefined(command) && (Commands & (1 << (int)command)) != 0;
    public MediaCommand? PlayAction => State is PlaybackState.Playing or PlaybackState.FastForwarding or PlaybackState.Rewinding
        ? Supports(MediaCommand.Pause) ? MediaCommand.Pause : Supports(MediaCommand.Toggle) ? MediaCommand.Toggle : null
        : Supports(MediaCommand.Play) ? MediaCommand.Play : Supports(MediaCommand.Toggle) ? MediaCommand.Toggle : null;
}

public interface IMediaDriver : IDeviceDriver
{
    Task WatchAsync(Action<MediaSession> report, CancellationToken stop);
    Task SendAsync(MediaCommand command, CancellationToken stop);
}
