using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OtpClipboard.Core;

/// <summary>空的渠道或应用列表表示不限制该维度。顺序由规则数组决定。</summary>
public sealed record OtpRule(string Name, string Pattern, bool Enabled, string[] Channels, string[] Apps)
{
    public static OtpRule[] Defaults() =>
    [
        new("关键词后的验证码", $@"(?i){OtpParser.KeywordPattern}\D{{0,24}}{OtpParser.CodePattern}", true, [], []),
        new("关键词前的验证码", $@"(?i){OtpParser.CodePattern}\D{{0,12}}{OtpParser.KeywordPattern}", true, [], []),
        new("Google G- 前缀验证码（关键词后）", $@"(?i){OtpParser.KeywordPattern}\D{{0,24}}{OtpParser.GoogleCodePattern}", true, [], []),
        new("Google G- 前缀验证码（关键词前）", $@"(?i){OtpParser.GoogleCodePattern}\D{{0,24}}{OtpParser.KeywordPattern}", true, [], []),
    ];

    public static string ChannelOf(string driverId)
    {
        // NotificationHub 的会话键可能附带设备端点，只使用渠道部分。
        int separator = driverId.IndexOf('|');
        return separator < 0 ? driverId : driverId[..separator];
    }

    internal bool AppliesTo(string channel, string app) =>
        Enabled && (Channels.Length == 0 || Channels.Contains(channel, StringComparer.OrdinalIgnoreCase))
        && (Apps.Length == 0 || Apps.Contains(app, StringComparer.OrdinalIgnoreCase));
}

public sealed record OtpMatch(string RuleName, string Code);

public sealed class OtpMatcher
{
    private sealed record Entry(OtpRule Rule, Regex Regex, int Group);
    private readonly List<Entry> _entries = [];
    public static OtpMatcher Default { get; } = new(OtpRule.Defaults());

    public OtpMatcher(OtpRule[] rules)
    {
        if (rules is null || rules.Length > 64) throw new ArgumentException("最多支持 64 条规则。");
        foreach (var rule in rules)
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Name) || rule.Name.Length > 64 || rule.Name.Any(char.IsControl))
                throw new ArgumentException("规则名需为 1 至 64 个字符。");
            if (string.IsNullOrWhiteSpace(rule.Pattern) || rule.Pattern.Length > 2048)
                throw new ArgumentException($"“{rule.Name}”的正则表达式需为 1 至 2048 个字符。");
            if (rule.Channels is null || rule.Channels.Any(c => c is not ("windows" or "ancs" or "map" or "companion")))
                throw new ArgumentException($"“{rule.Name}”包含未知渠道。");
            if (rule.Apps is null || rule.Apps.Length > 100 || rule.Apps.Any(a =>
                string.IsNullOrWhiteSpace(a) || a.Length > 256 || a != a.Trim() || a.Any(char.IsControl)))
                throw new ArgumentException($"“{rule.Name}”最多选择 100 个应用，每个标识需为 1 至 256 个字符。");
            try
            {
                var regex = new Regex(rule.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
                int group = regex.GroupNumberFromName("code");
                if (group < 0) group = regex.GetGroupNumbers().Skip(1).FirstOrDefault();
                if (rule.Enabled) _entries.Add(new(rule, regex, group));
            }
            catch (RegexParseException ex)
            {
                throw new ArgumentException($"“{rule.Name}”的正则表达式在第 {ex.Offset} 个字符附近有误（{ex.Error}）。", ex);
            }
        }
        if (JsonSerializer.SerializeToUtf8Bytes(rules).Length > 96 * 1024)
            throw new ArgumentException("规则内容过大，请缩短表达式或减少应用标识。");
    }

    private static readonly Regex GroupedDigitsRegex = new(
        @"^(?:[0-9]{3}[- ][0-9]{3}|[0-9]{4}[- ][0-9]{4})$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string NormalizeCode(string code) =>
        GroupedDigitsRegex.IsMatch(code)
            ? code.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)
            : code;

    public OtpMatch? Find(NotificationText text, string driverId = "")
    {
        string channel = OtpRule.ChannelOf(driverId);
        string[] fields = [text.Body, text.Subtitle, text.Title];
        long start = Stopwatch.GetTimestamp();
        foreach (var entry in _entries)
        {
            if (!entry.Rule.AppliesTo(channel, text.AppId)) continue;
            try
            {
                foreach (string value in fields)
                {
                    if (string.IsNullOrEmpty(value) || value.Length > OtpParser.MaxInputLength) continue;
                    if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 200) return null;
                    var match = entry.Regex.Match(value);
                    if (!match.Success) continue;
                    string code = NormalizeCode(match.Groups[entry.Group].Value);
                    if (code.Length is > 0 and <= 64 && !code.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                        return new(entry.Rule.Name, code);
                }
            }
            catch (RegexMatchTimeoutException) { /* 跳过耗时的表达式，不能阻塞后续通知。 */ }
        }
        return null;
    }
}

public static class OtpRuleFile
{
    public const int MaxBytes = 256 * 1024;
    private sealed record Document(int Version, OtpRule[] Rules);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Export(OtpRule[] rules)
    {
        _ = new OtpMatcher(rules);
        return JsonSerializer.Serialize(new Document(1, rules), Options);
    }

    public static OtpRule[] Import(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes) throw new ArgumentException("规则文件不能超过 256 KB。");
        var document = JsonSerializer.Deserialize<Document>(json, Options);
        if (document is not { Version: 1, Rules: not null }) throw new ArgumentException("规则文件缺少规则或版本不支持。");
        _ = new OtpMatcher(document.Rules);
        return document.Rules;
    }
}
