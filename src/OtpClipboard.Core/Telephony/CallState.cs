namespace OtpClipboard.Core;

public enum CallState { Idle, Ringing, InProgress, Missed }

public interface ITelephonyDriver : IDeviceDriver
{
    Task WatchAsync(Action<CallState> state, CancellationToken stop);
}

public interface IContactDriver : IDeviceDriver
{
    IAsyncEnumerable<Contact> ReadAuthorizedAsync(CancellationToken stop);
}

public sealed record Contact(string DisplayName, string Number);
