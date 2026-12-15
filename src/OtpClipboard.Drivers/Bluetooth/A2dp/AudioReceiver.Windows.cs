using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace OtpClipboard.Drivers;

/// <summary>音频由 Windows 本机音频服务接收和播放，应用不接触音频内容。</summary>
internal sealed class AudioReceiver(string classicId) : IAudioDriver
{
    public ServiceKind Kind => ServiceKind.Audio;

    public async Task ReceiveAsync(Action<bool> state, CancellationToken stop)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new InvalidOperationException("蓝牙音频接收需要 Windows 10 2004 或更高版本。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        var phone = (await BluetoothCatalog.ListAsync(false).WaitAsync(token))
            .SingleOrDefault(d => d.Id.Equals(classicId, StringComparison.OrdinalIgnoreCase));
        if (phone is null) throw new InvalidOperationException("手机未配对。");
        var entries = await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector(),
            ["System.Devices.Aep.ContainerId", "System.Devices.ContainerId"]).AsTask(token);
        var matches = entries.Where(d => d.Id.Equals(classicId, StringComparison.OrdinalIgnoreCase) ||
            (phone.ContainerId != Guid.Empty && d.Properties.Values.Any(v => v is Guid g && g == phone.ContainerId))).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("Windows 无法唯一匹配这台手机的音频端点。");

        using var link = AudioPlaybackConnection.TryCreateFromId(matches[0].Id)
            ?? throw new InvalidOperationException("系统未允许接收此设备的音频。");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnState(AudioPlaybackConnection sender, object args)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
            try { if (sender.State == AudioPlaybackConnectionState.Closed) closed.TrySetResult(); }
            catch (ObjectDisposedException) { }
        }
        await link.StartAsync().AsTask(token);
        var result = await link.OpenAsync().AsTask(token);
        if (result.Status != AudioPlaybackConnectionOpenResultStatus.Success)
            throw new InvalidOperationException("未能接收音频，请检查手机的蓝牙媒体音频开关。");
        link.StateChanged += OnState;
        try
        {
            if (link.State != AudioPlaybackConnectionState.Opened) return;
            state(true);
            await closed.Task.WaitAsync(stop);
        }
        finally { link.StateChanged -= OnState; state(false); }
    }
}
