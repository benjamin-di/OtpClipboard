namespace OtpClipboard.Core;

/// <summary>属于单台手机的运行期服务。所有更新在宿主同步上下文内完成，不等待其他设备。</summary>
public sealed class DeviceSession(IDeviceDriverRegistry registry, Action changed) : IDisposable
{
    private readonly Dictionary<DeviceFeatures, CancellationTokenSource> _jobs = [];
    private CancellationTokenSource? _probe;
    private DeviceProfile? _profile;
    private IMediaDriver? _media;
    private bool _disposed;
    public DeviceStatus Status { get; private set; } = new();

    public void Apply(DeviceProfile profile)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool reconnect = _profile == null || _profile.Disconnected || _profile.BleId != profile.BleId ||
            _profile.ClassicId != profile.ClassicId;
        _profile = profile;
        if (reconnect || profile.Disconnected) StopAll();
        if (profile.Disconnected)
        {
            Update(new(Details: Status.Details is { } info ? info with { Battery = null } : null));
            return;
        }

        if (reconnect)
        {
            Update(new());
            Probe();
        }
        foreach (var feature in new[] { DeviceFeatures.Battery, DeviceFeatures.AppleMedia, DeviceFeatures.Audio })
        {
            if (profile.Has(feature) && !_jobs.ContainsKey(feature))
            {
                var session = new CancellationTokenSource();
                _jobs.Add(feature, session);
                _ = RunAsync(profile, feature, session.Token);
            }
            else if (!profile.Has(feature) && _jobs.Remove(feature, out var previous))
            {
                previous.Cancel();
                previous.Dispose();
                SetService(feature, null);
            }
        }
    }

    public void Probe()
    {
        if (_disposed || _profile is not { Disconnected: false } profile) return;
        _probe?.Cancel();
        _probe?.Dispose();
        _probe = new();
        _ = CheckAsync(profile, _probe.Token);
    }

    private async Task CheckAsync(DeviceProfile profile, CancellationToken stop)
    {
        Update(Status with { Checking = true, Error = "" });
        try
        {
            var result = await registry.DetectAsync(profile, stop);
            if (stop.IsCancellationRequested) return;
            Update(Status with { Checking = false, Capabilities = result });
            if (result.Ancs != ServiceDiscovery.Found && result.Bas != ServiceDiscovery.Found &&
                result.Ams != ServiceDiscovery.Found) return;
            try
            {
                var details = (await registry.IdentifyAsync(profile, stop)).Clean();
                if (stop.IsCancellationRequested || details.Model.Length == 0 && details.Manufacturer.Length == 0) return;
                Update(Status with { Details = details with { Battery = Status.Details?.Battery } });
            }
            catch (Exception) { /* 设备信息是可选的，不改变已有的服务检测结果。 */ }
        }
        catch (Exception)
        {
            if (!stop.IsCancellationRequested) Update(Status with { Checking = false, Error = "能力检测失败，请检查配对后重试。" });
        }
    }

    private async Task RunAsync(DeviceProfile profile, DeviceFeatures feature, CancellationToken stop)
    {
        int delay = 5;
        while (!stop.IsCancellationRequested)
        {
            SetService(feature, new(true, false, "正在连接"));
            string reason = "设备已断开";
            try
            {
                var driver = registry.Create(profile, feature);
                switch (driver)
                {
                    case IBatteryDriver battery when feature == DeviceFeatures.Battery:
                        await battery.WatchAsync(value =>
                        {
                            if (stop.IsCancellationRequested) return;
                            delay = 5;
                            var details = (Status.Details ?? new()) with { Battery = value.Clean().Battery };
                            Update(Status with { Details = details, Power = new(true, true, "已连接") });
                        }, stop);
                        break;
                    case IMediaDriver media when feature == DeviceFeatures.AppleMedia:
                        _media = media;
                        await media.WatchAsync(value =>
                        {
                            if (stop.IsCancellationRequested) return;
                            delay = 5;
                            Update(Status with { Media = value, Player = new(true, true, "已连接") });
                        }, stop);
                        break;
                    case IAudioDriver audio when feature == DeviceFeatures.Audio:
                        await audio.ReceiveAsync(online =>
                        {
                            if (stop.IsCancellationRequested) return;
                            SetService(feature, new(true, online, online ? "接收中" : "已断开"));
                        }, stop);
                        break;
                    default: throw new InvalidOperationException("无法启动此服务。");
                }
            }
            catch (Exception ex)
            {
                reason = ex switch
                {
                    UnauthorizedAccessException => "设备未授权",
                    InvalidOperationException => ex.Message,
                    TimeoutException => "连接超时",
                    _ => "蓝牙服务已断开",
                };
            }
            if (stop.IsCancellationRequested) return;
            // 音频涉及声音路由。系统或用户主动关闭后，不在后台抢回音频。
            if (feature == DeviceFeatures.Audio)
            {
                if (_jobs.Remove(feature, out var job)) job.Dispose();
                SetService(feature, new(false, false, reason));
                return;
            }
            SetService(feature, new(true, false, $"{reason} · {delay} 秒后重试"));
            try { await Task.Delay(TimeSpan.FromSeconds(delay), stop); }
            catch (OperationCanceledException) { return; }
            delay = Math.Min(delay * 2, 60);
        }
    }

    private void SetService(DeviceFeatures feature, ServiceStatus? state)
    {
        if (feature == DeviceFeatures.AppleMedia) _media = null;
        Update(feature switch
        {
            DeviceFeatures.Battery => Status with { Power = state, Details =
                Status.Details is { } details ? details with { Battery = null } : null },
            DeviceFeatures.AppleMedia => Status with { Player = state, Media = null },
            DeviceFeatures.Audio => Status with { Audio = state },
            _ => Status,
        });
    }

    public async Task SendAsync(MediaCommand command)
    {
        if (_media == null || Status.Media?.Supports(command) != true || !_jobs.TryGetValue(DeviceFeatures.AppleMedia, out var job))
            throw new InvalidOperationException("播放器已断开或暂不支持此命令。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await _media.SendAsync(command, timeout.Token).WaitAsync(timeout.Token);
    }

    public void ReportCall(CallState state) => Update(Status with { Call = state });

    private void Update(DeviceStatus next)
    {
        if (_disposed || Status == next) return;
        Status = next;
        changed();
    }

    private void StopAll()
    {
        _probe?.Cancel();
        _probe?.Dispose();
        _probe = null;
        foreach (var job in _jobs.Values) { job.Cancel(); job.Dispose(); }
        _jobs.Clear();
        _media = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAll();
    }
}
