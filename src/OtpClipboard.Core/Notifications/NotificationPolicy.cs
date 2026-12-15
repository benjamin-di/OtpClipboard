namespace OtpClipboard.Core;

public enum NotificationChange { Added, Modified, Removed }

[Flags]
public enum NotificationCategory
{
    Sms = 1, Email = 2, Messaging = 4, Call = 8, Other = 16,
    All = Sms | Email | Messaging | Call | Other,
}

// 数值越大权限越高。全局和单机设置取更严格的一项。
public enum CodeHandling { Off, Manual, Automatic }

public sealed record NotificationRule(CodeHandling Codes = CodeHandling.Automatic,
    NotificationCategory Categories = NotificationCategory.All, string[]? Apps = null)
{
    public static CodeHandling Limit(CodeHandling first, CodeHandling second) =>
        (CodeHandling)Math.Min((int)first, (int)second);

    // Windows 转发不带可靠的原设备标识。直连已暂停时手机仍可能通过系统转发。
    public static CodeHandling WindowsLimit(CodeHandling windows, IEnumerable<DeviceProfile> profiles) =>
        profiles.Aggregate(windows, (mode, p) => Limit(mode, p.Rule?.Codes ?? CodeHandling.Automatic));

    public NotificationRule Validate()
    {
        if (!Enum.IsDefined(Codes) || (Categories & ~NotificationCategory.All) != 0)
            throw new ArgumentException("通知处理方式无效。");
        if (Apps is null) return this;
        if (Apps.Length > 100 || Apps.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 256 || a.Any(char.IsControl)))
            throw new ArgumentException("白名单最多 100 项，每个应用标识需为 1 至 256 个字符。");
        return this with { Apps = Apps.Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
    }

    public string? RejectReason(IncomingNotification item)
    {
        if ((Categories & item.Category) == 0) return "已关闭此类通知";
        if (Apps is { Length: > 0 } && !Apps.Contains(item.Text.AppId, StringComparer.OrdinalIgnoreCase))
            return "应用不在白名单中";
        return null;
    }

    public static string Describe(NotificationCategory category) => category switch
    {
        NotificationCategory.Sms => "短信",
        NotificationCategory.Email => "邮件",
        NotificationCategory.Messaging => "聊天",
        NotificationCategory.Call => "电话",
        _ => "其他",
    };
}

public sealed record NotificationRoute(string DisplayName, NotificationRule Rule)
{
    public static NotificationRoute Resolve(string? endpoint, DeviceProfile[] profiles, CodeHandling windowsCodes,
        Func<Guid, string?>? model = null)
    {
        if (endpoint is null) return new("", new(NotificationRule.WindowsLimit(windowsCodes, profiles)));
        var profile = profiles.FirstOrDefault(d => d.Contains(endpoint));
        if (profile == null || profile.Disconnected) return new("", new(CodeHandling.Off, 0));
        string name = profile.Alias.Length > 0 ? profile.Alias : model?.Invoke(profile.Id) ?? "";
        return new(name, profile.Rule ?? new());
    }
}
