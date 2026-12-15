using System.Globalization;
using OtpClipboard.Core;

namespace OtpClipboard.Services;

/// <summary>后台 STA 持有的内存记录。持久化时只投影处理分类和时间。</summary>
internal sealed class MonitorHistory : IDisposable
{
    private readonly List<MonitorRecord> _records = [];
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private bool _saveFailed;

    public event Action? Changed;
    public IReadOnlyList<MonitorRecord> Records => _records;

    public async Task LoadAsync()
    {
        try
        {
            foreach (var entry in await NotificationHistoryStore.LoadAsync())
            {
                var kind = Enum.TryParse<EventKind>(entry.Kind, true, out var parsed) && Enum.IsDefined(parsed)
                    ? parsed : EventKind.Info;
                _records.Add(CreateRestoredRecord(kind, entry.Time));
            }
        }
        catch (Exception ex) { Add(EventKind.Failed, "失败", "读取历史记录失败", ErrorText.Describe(ex)); }
    }

    public void Clear()
    {
        _records.Clear();
        Changed?.Invoke();
        _ = SaveAsync();
    }

    public void RemovePreviews()
    {
        for (int i = 0; i < _records.Count; i++)
        {
            var record = _records[i];
            int start = record.Detail.IndexOf("\n内容：", StringComparison.Ordinal);
            if (start >= 0) _records[i] = record with { Detail = record.Detail[..start] };
        }
    }

    public void Add(EventKind kind, string status, string title, string detail) =>
        Add(new MonitorRecord(kind.ToString(), status, title, detail, null,
            DateTime.Now.ToString(HistoryArchive.TimeFormat, CultureInfo.InvariantCulture)));

    public void Withdraw(Guid id)
    {
        if (id == Guid.Empty || _records.RemoveAll(r => r.RecordId == id) == 0) return;
        Changed?.Invoke();
        _ = SaveAsync();
    }

    public void Add(MonitorRecord record)
    {
        if (record.RecordId != Guid.Empty) _records.RemoveAll(r => r.RecordId == record.RecordId);
        _records.Insert(0, record);
        while (_records.Count > NotificationHistoryStore.MaxRecords) _records.RemoveAt(_records.Count - 1);
        Changed?.Invoke();
        _ = SaveAsync();
    }

    private static MonitorRecord CreateRestoredRecord(EventKind kind, string time) => new(
        kind.ToString(),
        kind switch
        {
            EventKind.Copied => "已复制",
            EventKind.NoMatch => "未匹配",
            EventKind.Filtered => "已过滤",
            EventKind.Failed => "失败",
            _ => "提示",
        },
        "上次运行的处理记录",
        "为保护隐私，重启后仅恢复状态和时间，不保留通知内容或验证码。",
        null,
        time);

    public async Task SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            var payload = _records.Select(item => new HistoryEntry(item.Kind, item.Time)).ToList();
            await NotificationHistoryStore.SaveAsync(payload);
            _saveFailed = false;
        }
        catch (Exception ex)
        {
            if (_saveFailed) return;
            _saveFailed = true;
            Add(EventKind.Failed, "失败", "保存记录失败", ErrorText.Describe(ex));
        }
        finally { _saveLock.Release(); }
    }

    public void Dispose() => _saveLock.Dispose();
}
