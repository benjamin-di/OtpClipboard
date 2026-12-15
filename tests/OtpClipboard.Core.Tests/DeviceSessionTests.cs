namespace OtpClipboard.Core.Tests;

public class DeviceSessionTests
{
    private sealed class Fake : IDeviceDriverRegistry, IMediaDriver, IBatteryDriver, IAudioDriver
    {
        public ServiceKind Kind => ServiceKind.Media;
        public Dictionary<DeviceFeatures, int> Starts { get; } = [];
        public List<MediaCommand> Sent { get; } = [];
        public Action<MediaSession>? Music { get; private set; }
        public Action<DeviceDetails>? Power { get; private set; }
        public bool FailDetection { get; set; }
        public int Detections { get; private set; }
        public bool AudioFails { get; set; }
        public CancellationToken MusicStop { get; private set; }
        public CancellationToken PowerStop { get; private set; }

        public Task<DeviceCapabilities> DetectAsync(DeviceProfile device, CancellationToken stop)
        {
            Detections++;
            if (FailDetection) throw new UnauthorizedAccessException();
            return Task.FromResult(new DeviceCapabilities(ServiceDiscovery.Found, ServiceDiscovery.Missing,
                ServiceDiscovery.Found, ServiceDiscovery.Found, ServiceDiscovery.Found));
        }
        public Task<DeviceDetails> IdentifyAsync(DeviceProfile device, CancellationToken stop) =>
            Task.FromResult(new DeviceDetails("厂商", "样机", 0));
        public IDeviceDriver Create(DeviceProfile device, DeviceFeatures feature)
        {
            Starts[feature] = Starts.GetValueOrDefault(feature) + 1;
            return this;
        }
        public Task WatchAsync(Action<MediaSession> report, CancellationToken stop)
        {
            Music = report;
            MusicStop = stop;
            report(new("音乐", State: PlaybackState.Paused, Commands: 1));
            return Task.Delay(Timeout.Infinite, stop);
        }
        public Task WatchAsync(Action<DeviceDetails> update, CancellationToken stop)
        {
            Power = update;
            PowerStop = stop;
            update(new(Battery: 75));
            return Task.Delay(Timeout.Infinite, stop);
        }
        public Task ReceiveAsync(Action<bool> state, CancellationToken stop)
        {
            if (AudioFails) throw new UnauthorizedAccessException();
            state(true);
            return Task.Delay(Timeout.Infinite, stop);
        }
        public Task SendAsync(MediaCommand command, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Sent.Add(command);
            return Task.CompletedTask;
        }
    }

    private static DeviceProfile NewPhone(DeviceFeatures services) => new(Guid.NewGuid(), "le", "classic", Features: services);

    [Fact]
    public async Task PowerAndMusicCanBeStoppedIndependentlyAndIgnoreLateReports()
    {
        var fake = new Fake();
        using var session = new DeviceSession(fake, () => { });
        var phone = NewPhone(DeviceFeatures.Battery | DeviceFeatures.AppleMedia);
        session.Apply(phone);
        Assert.Equal(new DeviceDetails("厂商", "样机", 75), session.Status.Details);
        session.Apply(phone.Rename("手机"));
        session.Probe();
        Assert.Equal(2, fake.Detections);
        Assert.Equal(75, session.Status.Details!.Battery);
        Assert.Equal(1, fake.Starts[DeviceFeatures.AppleMedia]);
        session.Apply(phone with { Features = DeviceFeatures.AppleMedia });
        Assert.True(fake.PowerStop.IsCancellationRequested);
        fake.Power!(new(Battery: 5));
        Assert.Null(session.Status.Details!.Battery);
        Assert.False(fake.MusicStop.IsCancellationRequested);
        await session.SendAsync(MediaCommand.Play);
        Assert.Equal([MediaCommand.Play], fake.Sent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SendAsync(MediaCommand.Next));
        session.Apply(phone with { Disconnected = true });
        Assert.True(fake.MusicStop.IsCancellationRequested);
        fake.Music!(new(Title: "过期"));
        Assert.Null(session.Status.Media);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SendAsync(MediaCommand.Play));
        session.Apply(phone);
        Assert.Equal(2, fake.Starts[DeviceFeatures.AppleMedia]);
        Assert.Equal(2, fake.Starts[DeviceFeatures.Battery]);
    }

    [Fact]
    public async Task CommandsAndDisconnectDoNotCrossDevices()
    {
        var first = new Fake();
        var second = new Fake();
        using var left = new DeviceSession(first, () => { });
        using var right = new DeviceSession(second, () => { });
        left.Apply(NewPhone(DeviceFeatures.AppleMedia));
        right.Apply(NewPhone(DeviceFeatures.AppleMedia));
        await right.SendAsync(MediaCommand.Play);
        left.Dispose();
        Assert.Empty(first.Sent);
        Assert.Single(second.Sent);
        Assert.False(second.MusicStop.IsCancellationRequested);
        Assert.True(first.MusicStop.IsCancellationRequested);
    }

    [Fact]
    public void DisconnectedProfileDoesNotProbeOrStartAnyService()
    {
        var fake = new Fake();
        using var session = new DeviceSession(fake, () => { });
        session.Apply(NewPhone(DeviceFeatures.Battery) with { Disconnected = true });
        session.Probe();
        Assert.Equal(0, fake.Detections);
        Assert.Empty(fake.Starts);
    }

    [Fact]
    public void FailedDetectionIsNotAFalseNegativeAndCanBeRetried()
    {
        var fake = new Fake { FailDetection = true };
        using var session = new DeviceSession(fake, () => { });
        session.Apply(NewPhone(DeviceFeatures.None));
        Assert.Null(session.Status.Capabilities);
        Assert.NotEmpty(session.Status.Error);
        Assert.False(session.Status.Checking);
        fake.FailDetection = false;
        session.Probe();
        Assert.Equal(ServiceDiscovery.Found, session.Status.Capabilities?.Ams);
        Assert.Empty(session.Status.Error);
        Assert.Empty(fake.Starts);
    }

    [Fact]
    public void AudioFailureNeedsExplicitRetryAndDoesNotResetThePlayer()
    {
        var fake = new Fake { AudioFails = true };
        using var session = new DeviceSession(fake, () => { });
        var phone = NewPhone(DeviceFeatures.Audio | DeviceFeatures.AppleMedia);
        session.Apply(phone);
        Assert.False(session.Status.Audio!.Running);
        Assert.True(session.Status.Player!.Connected);
        Assert.Equal(1, fake.Starts[DeviceFeatures.Audio]);
        fake.AudioFails = false;
        session.Apply(phone);
        Assert.True(session.Status.Audio!.Connected);
        Assert.Equal(2, fake.Starts[DeviceFeatures.Audio]);
        Assert.Equal(1, fake.Starts[DeviceFeatures.AppleMedia]);
    }
}
