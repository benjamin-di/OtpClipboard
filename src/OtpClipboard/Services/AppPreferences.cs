using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OtpClipboard.Core;
using Windows.Storage;

namespace OtpClipboard.Services;

/// <summary>
/// UI 用法：await AppPreferences.LoadAsync()；用 with 创建新设置后调用 SaveAsync()。
/// 文件不存在时使用默认值；读取、解析或保存失败会抛出异常，由调用方 catch 后上报。
/// 失败时不会自动覆盖原文件。所有磁盘访问和 JSON 处理均在后台进行。
/// </summary>
public sealed record AppPreferences
{
    public bool PhoneLinkOnly { get; init; } = true;
    public string[] WindowsRelays { get; init; } = [];
    public DeviceProfile[] Devices { get; init; } = [];
    public CodeHandling Codes { get; init; } = CodeHandling.Automatic;
    public CodeHandling WindowsCodes { get; init; } = CodeHandling.Automatic;
    public NotificationCategory Categories { get; init; } = NotificationCategory.All;
    public SubscriptionOptions[] Subscriptions { get; init; } = [new(DriverRegistry.Windows)];
    public bool KeepNotifications { get; init; }
    public string[] AllowedApps { get; init; } = [];
    public OtpRule[] MatchingRules { get; init; } = OtpRule.Defaults();
    public bool LearnApps { get; init; } = true;
    public bool ShowPopup { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;

    public const string FileName = "preferences.json";
    private static readonly SemaphoreSlim FileGate = new(1, 1);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<AppPreferences> LoadAsync()
    {
        // 先排队再调度后台工作，保证同一 UI 线程连续保存/读取的调用顺序。
        await FileGate.WaitAsync();
        try
        {
            return await Task.Run(async () =>
            {
                string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, FileName);
                string json;
                try
                {
                    json = await File.ReadAllTextAsync(path, Utf8);
                }
                catch (FileNotFoundException)
                {
                    return new AppPreferences();
                }

                using var document = JsonDocument.Parse(json);
                var settings = document.RootElement.Deserialize<AppPreferences>(JsonOptions)
                    ?? throw new JsonException("设置文件内容为 null，无法读取设置。");
                if (settings.Subscriptions is null || settings.AllowedApps is null || settings.WindowsRelays is null ||
                    !Enum.IsDefined(settings.WindowsCodes) || settings.Devices is null ||
                    settings.Subscriptions.Any(s => s == null || string.IsNullOrWhiteSpace(s.DriverId) ||
                        (s.DriverId == DriverRegistry.Windows ? s.DeviceId != null : string.IsNullOrWhiteSpace(s.DeviceId))) ||
                    settings.Subscriptions.Select(s => s.Key).Distinct().Count() != settings.Subscriptions.Length)
                    throw new JsonException("通知设置缺失。");
                new NotificationRule(settings.Codes, settings.Categories, settings.AllowedApps).Validate();
                _ = new OtpMatcher(settings.MatchingRules);
                DeviceInventory.ValidateSaved(settings.Devices);
                if (document.RootElement.TryGetProperty(nameof(Subscriptions), out _)) return settings;
                if (document.RootElement.TryGetProperty("Subscription", out var single) &&
                    single.Deserialize<SubscriptionOptions>() is { } option)
                    return settings with { Subscriptions = [option with { Enabled = true }] };
                if (document.RootElement.TryGetProperty("IphoneDeviceId", out var legacy) &&
                    legacy.ValueKind == JsonValueKind.String && legacy.GetString() is { Length: > 0 } id)
                    return settings with { Subscriptions = [new(DriverRegistry.Ancs, id)] };
                return settings;
            });
        }
        finally
        {
            FileGate.Release();
        }
    }

    public async Task SaveAsync()
    {
        await FileGate.WaitAsync();
        try
        {
            await Task.Run(async () =>
            {
                string? temporaryPath = null;
                try
                {
                    string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, FileName);
                    temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(this, JsonOptions), Utf8);
                    // 同目录临时文件写完再替换，避免写到一半破坏已有设置。
                    File.Move(temporaryPath, path, overwrite: true);
                }
                finally
                {
                    try
                    {
                        if (temporaryPath is not null) File.Delete(temporaryPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 清理失败不能掩盖原始保存异常。
                        Debug.WriteLine($"清理设置临时文件失败：{ex}");
                    }
                }
            });
        }
        finally
        {
            FileGate.Release();
        }
    }
}
