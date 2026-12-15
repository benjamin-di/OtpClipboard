using System.Text.Json;
using OtpClipboard.Core;
using Windows.Storage;

namespace OtpClipboard.Services;

public sealed partial class NotificationMonitorService
{
    private readonly ObservedApps _observed = new();
    private readonly SemaphoreSlim _catalogGate = new(1, 1);
    private static string CatalogPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "observed-apps.json");
    public ObservedApp[] KnownApps => _observed.Snapshot();

    private async Task LoadCatalogAsync()
    {
        try
        {
            var path = CatalogPath;
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length > 256 * 1024) throw new InvalidDataException();
            var items = JsonSerializer.Deserialize<ObservedApp[]>(await File.ReadAllBytesAsync(path)) ?? [];
            foreach (var item in items.Take(ObservedApps.Limit).Reverse())
                if (item?.Channel != null) _observed.Add(item.Channel, item.AppId);
        }
        catch (Exception) { Report("无法读取已发现的应用，将从新通知重新收集。"); }
    }

    private async Task SaveCatalogAsync()
    {
        await _catalogGate.WaitAsync();
        try
        {
            var path = CatalogPath;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_observed.Snapshot());
            await File.WriteAllBytesAsync(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, true);
        }
        finally { _catalogGate.Release(); }
    }

    public async Task ClearKnownAppsAsync()
    {
        _observed.Clear();
        await SaveCatalogAsync();
    }

    private async Task ReceiveAsync(IncomingNotification item, CancellationToken stop)
    {
        if (Preferences.LearnApps && !stop.IsCancellationRequested && item.Change != NotificationChange.Removed
            && _observed.Add(item.DriverId, item.Text.AppId))
        {
            try { await SaveCatalogAsync(); }
            catch (Exception) { Report("无法保存新发现的应用标识。"); }
        }
        await _processor.ProcessAsync(item, stop);
    }

    public async Task SetMatchingAsync(OtpRule[] rules, bool learnApps)
    {
        var matcher = new OtpMatcher(rules);
        await SaveAsync(Preferences with { MatchingRules = rules, LearnApps = learnApps });
        _processor.Matcher = matcher;
        Notify();
    }
}
