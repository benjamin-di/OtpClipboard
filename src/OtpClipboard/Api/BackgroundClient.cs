using OtpClipboard.Core;
using System.IO.Pipes;
namespace OtpClipboard.Api;

internal sealed class BackgroundClient
{
    public async Task ShowWindowAsync()
    {
        await SendRequestAsync(new PipeRequest(BridgeNames.Show));
    }

    public async Task<SnapshotResponse> GetSnapshotAsync() =>
        await SendAsync(BridgeNames.Snapshot);

    public Task<SnapshotResponse> DeviceAsync(DeviceRequest request) =>
        SendAsync(new PipeRequest(BridgeNames.Device, Device: request));

    public Task<SnapshotResponse> SelectSourceAsync(SubscriptionOptions subscription) =>
        SendAsync(new PipeRequest(BridgeNames.SelectSource, Subscription: subscription));

    public Task<SnapshotResponse> RenameDeviceAsync(SubscriptionOptions device) =>
        SendAsync(new PipeRequest(BridgeNames.RenameDevice, Subscription: device));

    public async Task<SnapshotResponse> RequestAccessAsync() =>
        await SendAsync(BridgeNames.RequestAccess);

    public Task<SnapshotResponse> ToggleMonitoringAsync(SubscriptionOptions? channel = null) =>
        SendAsync(new PipeRequest(BridgeNames.ToggleMonitoring, Subscription: channel));

    public async Task<SnapshotResponse> ScanAsync() =>
        await SendAsync(BridgeNames.Scan);

    public async Task<WindowsSender[]> ListSendersAsync() =>
        (await SendRequestAsync(BridgeNames.ListSenders)).Senders ?? [];

    public async Task<ObservedApp[]> GetKnownAppsAsync() =>
        (await SendRequestAsync(BridgeNames.KnownApps)).KnownApps ?? [];

    public async Task ClearKnownAppsAsync() => await SendRequestAsync(BridgeNames.ClearKnownApps);

    public Task<SnapshotResponse> SetMatchingAsync(OtpRule[] rules, bool learnApps) =>
        SendAsync(new PipeRequest(BridgeNames.SetMatching, MatchingRules: rules, LearnApps: learnApps));

    public Task<SnapshotResponse> SetWindowsRelaysAsync(string[] ids) =>
        SendAsync(new PipeRequest(BridgeNames.SetWindowsRelays, WindowsRelays: ids));

    public async Task<SnapshotResponse> UpdatePreferencesAsync(
        bool phoneLinkOnly, bool showPopup, bool minimizeToTray, bool? keep = null, string[]? apps = null)
    {
        var request = new PipeRequest(BridgeNames.UpdatePreferences,
            PhoneLinkOnly: phoneLinkOnly, ShowPopup: showPopup, MinimizeToTray: minimizeToTray,
            KeepNotifications: keep, AllowedApps: apps);
        return await SendAsync(request);
    }

    public async Task<SnapshotResponse> SetStartupAsync(bool enabled) =>
        await SendAsync(new PipeRequest(BridgeNames.SetStartup, StartupEnabled: enabled));

    public async Task<SnapshotResponse> GetStartupAsync() =>
        await SendAsync(BridgeNames.GetStartup);

    public async Task<SnapshotResponse> RecopyAsync(Guid copyId) =>
        await SendAsync(new PipeRequest(BridgeNames.Recopy, CopyId: copyId));

    public async Task<SnapshotResponse> ClearRecordsAsync() =>
        await SendAsync(BridgeNames.ClearRecords);

    public async Task PreviewPopupAsync(string code) =>
        await SendRequestAsync(new PipeRequest(BridgeNames.PreviewPopup, Code: code));

    public async Task DismissPopupAsync() =>
        await SendRequestAsync(BridgeNames.DismissPopup);

    public async Task ExitAsync() => await SendRequestAsync(BridgeNames.Exit);

    public async Task<SnapshotResponse?> TryGetSnapshotAsync()
    {
        try { return await GetSnapshotAsync(); }
        catch { return null; }
    }

    public Task WaitForBackgroundExitAsync(CancellationToken cancellationToken, Action changed)
    {
        return Task.Factory.StartNew(
            () =>
            {
                using var backgroundMutex = Mutex.OpenExisting(BridgeNames.Mutex);
                using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, BridgeNames.MonitorChanged);
                WaitHandle[] handles = [backgroundMutex, cancellationToken.WaitHandle, signal];
                while (WaitHandle.WaitAny(handles) == 2) changed();
                cancellationToken.ThrowIfCancellationRequested();
            },
            cancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private Task<SnapshotResponse> SendAsync(string command) =>
        SendAsync(new PipeRequest(command));

    private async Task<SnapshotResponse> SendAsync(PipeRequest request)
    {
        var response = await SendRequestAsync(request);
        return response.Snapshot ?? throw new InvalidDataException("后台没有返回状态。");
    }

    private async Task<PipeResponse> SendRequestAsync(string command) =>
        await SendRequestAsync(new PipeRequest(command));

    private async Task<PipeResponse> SendRequestAsync(PipeRequest request)
    {
        await using var pipe = new NamedPipeClientStream(
            ".", BridgeNames.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(1500);
        await PipeCodec.WriteAsync(pipe, request);
        var response = await PipeCodec.ReadAsync<PipeResponse>(pipe);
        if (!response.Success) throw new InvalidOperationException(response.Error ?? "后台拒绝了请求。");
        return response;
    }
}
