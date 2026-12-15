using OtpClipboard.Core;

namespace OtpClipboard.Api;

public enum DeviceOperation { Add, Remove, Rename, Connect, Disconnect, Probe, SetFeature, SetRule, Media, GlobalRule, WindowsRule }

public sealed record DeviceRequest(DeviceOperation Operation, Guid Id = default, string? Value = null,
    DeviceFeatures Feature = DeviceFeatures.None, bool Enable = false, NotificationRule? Rule = null,
    MediaCommand? Command = null);

internal sealed record PipeRequest(
    string Command,
    bool? PhoneLinkOnly = null,
    bool? ShowPopup = null,
    bool? MinimizeToTray = null,
    string? Code = null,
    Guid CopyId = default,
    bool? StartupEnabled = null,
    SubscriptionOptions? Subscription = null,
    bool? KeepNotifications = null,
    string[]? AllowedApps = null,
    string[]? WindowsRelays = null,
    DeviceRequest? Device = null,
    OtpRule[]? MatchingRules = null,
    bool? LearnApps = null);

internal sealed record PipeResponse(
    bool Success,
    string? Error = null,
    SnapshotResponse? Snapshot = null,
    WindowsSender[]? Senders = null,
    ObservedApp[]? KnownApps = null);

internal sealed record SnapshotResponse(
    Services.AppPreferences Preferences,
    Dictionary<string, SubscriptionStatus> Channels,
    Dictionary<Guid, DeviceStatus> Devices,
    bool TrayAvailable,
    IReadOnlyList<MonitorRecord> Records,
    bool? StartupEnabled = null,
    bool StartupCanChange = false,
    string StartupMessage = "",
    string? StartupError = null);
