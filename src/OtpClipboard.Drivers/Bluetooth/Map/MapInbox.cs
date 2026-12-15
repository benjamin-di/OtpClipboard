using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OtpClipboard.Drivers;

/// <summary>只读 MAP 客户端。连接后先建立收件箱基线，只读取后来出现的短信。</summary>
public sealed class MapInbox(Stream input, Stream output)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly ObexReader _obex = new(input, output);
    private HashSet<string>? _previous;

    public async Task ConnectAsync(CancellationToken token)
    {
        await _obex.ConnectAsync(Convert.FromHexString("BB582B40420C11DBB0DE0800200C9A66"), ["telecom", "msg"], token);
        await PollAsync(_ => Task.CompletedTask, token);
    }

    public async Task PollAsync(Func<IncomingNotification, Task> receive, CancellationToken token)
    {
        // 最多 20 个句柄，排除邮件、彩信和即时消息，仅请求时间与类型。
        byte[] list = await _obex.GetAsync("x-bt/MAP-msg-listing", "inbox",
            [1, 2, 0, 20, 3, 1, 0x1C, 0x10, 4, 0, 0, 0, 0x42], token);
        foreach (var handle in NewMessages(list))
        {
            var data = await _obex.GetAsync("x-bt/message", handle, [0x0A, 1, 0, 0x14, 1, 1], token);
            var text = ReadSms(data);
            if (!string.IsNullOrWhiteSpace(text))
                await receive(new("蓝牙 MAP", DateTimeOffset.Now, new("", text, AppId: "map.sms"),
                    NotificationId: handle, Category: NotificationCategory.Sms));
        }
    }

    private string[] NewMessages(byte[] data)
    {
        using var reader = XmlReader.Create(new MemoryStream(data),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 });
        var root = XElement.Load(reader);
        if (root.Name.LocalName != "MAP-msg-listing") throw new InvalidDataException("MAP 列表格式异常。");
        var handles = root.Elements("msg").Where(m => (string?)m.Attribute("type") is "SMS_GSM" or "SMS_CDMA")
            .Select(m => (string?)m.Attribute("handle") ?? "")
            .Where(h => h.Length is > 0 and <= 16 && h.All(Uri.IsHexDigit))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
        var old = _previous;
        _previous = new(handles, StringComparer.OrdinalIgnoreCase);
        // 仅处理最新一段，避免删除短信使旧条目重新进入分页窗口。
        return old is null ? [] : handles.TakeWhile(h => !old.Contains(h)).Reverse().ToArray();
    }

    private static string ReadSms(byte[] data)
    {
        string message = Utf8.GetString(data).Replace("\r\n", "\n");
        const string marker = "\nBEGIN:MSG\n";
        int start = message.IndexOf(marker, StringComparison.Ordinal);
        int end = message.LastIndexOf("\nEND:MSG", StringComparison.Ordinal);
        if (start < 0 || end < start + marker.Length) return "";
        string header = message[..start];
        if (!header.Contains("\nTYPE:SMS_GSM\n") && !header.Contains("\nTYPE:SMS_CDMA\n")) return "";
        return message[(start + marker.Length)..end].Trim();
    }
}
