namespace OtpClipboard.Core;

public sealed record WindowsSender(string Id, string Name, DateTimeOffset Latest);
public readonly record struct WindowsNotificationPolicy(bool PhoneLinkOnly, string[] WindowsRelays);

/// <summary>判断通知是否来自“手机连接”，并生成记录里显示的来源文字。</summary>
public static class NotificationSource
{
    /// <summary>“手机连接 / Phone Link”的包系列名。按包身份判断，不依赖可能随系统语言变化的显示名称。</summary>
    public const string PhoneLinkPackageFamilyName = "Microsoft.YourPhone_8wekyb3d8bbwe";

    /// <summary>Windows 11 跨设备体验主机（Cross Device Experience Host）的包系列名。</summary>
    public const string CrossDevicePackageFamilyName = "MicrosoftWindows.CrossDevice_cw5n1h2txyewy";

    public static string WindowsId(string? family, string? appId) =>
        !string.IsNullOrWhiteSpace(family) ? family : appId ?? "";

    public static bool IsSelectedWindowsSource(string? family, string? appId, IEnumerable<string> additional)
    {
        if (IsPhoneLink(family, appId)) return true;
        string id = WindowsId(family, appId);
        return !string.IsNullOrWhiteSpace(id) && additional.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    public static WindowsSender[] LatestSenders(IEnumerable<WindowsSender> senders) =>
        senders.Where(s => !string.IsNullOrWhiteSpace(s.Id) && s.Id.Length <= 256 && !s.Id.Any(char.IsControl))
            .OrderByDescending(s => s.Latest).DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool IsPhoneLink(string? packageFamily, string? appUserModelId) =>
        MatchesPackageFamily(packageFamily, appUserModelId, PhoneLinkPackageFamilyName) ||
        MatchesPackageFamily(packageFamily, appUserModelId, CrossDevicePackageFamilyName);

    private static bool MatchesPackageFamily(string? packageFamily, string? appUserModelId, string expectedFamily) =>
        string.Equals(packageFamily, expectedFamily, StringComparison.OrdinalIgnoreCase) ||
        (appUserModelId?.StartsWith(expectedFamily + "!", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>优先显示应用名；非手机连接来源再附上包系列名，便于排查“已过滤”的记录。</summary>
    public static string Describe(string? appName, string? packageFamily)
    {
        string origin = !string.IsNullOrWhiteSpace(appName)
            ? appName
            : !string.IsNullOrWhiteSpace(packageFamily) ? packageFamily : "未知应用";
        if (!string.IsNullOrWhiteSpace(packageFamily) &&
            !packageFamily.Equals(origin, StringComparison.OrdinalIgnoreCase) &&
            !IsPhoneLink(packageFamily, null))
        {
            origin += $"（{packageFamily}）";
        }
        return origin;
    }
}
