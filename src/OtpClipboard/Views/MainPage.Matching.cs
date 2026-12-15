using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OtpClipboard.Core;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private static readonly Dictionary<string, string> MatchChannels = new()
    {
        [DriverRegistry.Ancs] = "iPhone ANCS",
        [DriverRegistry.Map] = "蓝牙 MAP",
        [DriverRegistry.Companion] = "安卓伴侣",
        [DriverRegistry.Windows] = "Windows 通知",
    };

    public sealed record MatchRow(int Number, OtpRule Rule)
    {
        public string Title => $"{Number}.  {Rule.Name}";
        public string Scope => (Rule.Channels.Length == 0 ? "全部渠道" :
            string.Join("、", Rule.Channels.Select(c => MatchChannels[c]))) + "  ·  " +
            (Rule.Apps.Length == 0 ? "全部应用" : string.Join("、", Rule.Apps));
    }

    private readonly ObservableCollection<MatchRow> _matchRows = [];
    private bool _loadingMatches;
    private bool _savingMatches;

    private void LoadMatches(string? message = null)
    {
        if (_controller is null) return;
        _loadingMatches = true;
        try
        {
            var prefs = _controller.Preferences;
            _matchRows.Clear();
            foreach (var rule in prefs.MatchingRules) _matchRows.Add(new(_matchRows.Count + 1, rule));
            LearnAppsToggle.IsOn = prefs.LearnApps;
            int count = _matchRows.Count(r => r.Rule.Enabled);
            MatchStatus.Text = message ?? (count == 0 ? "没有启用的规则，当前不会提取验证码。" :
                $"已启用 {count} / {_matchRows.Count} 条规则。更改自动保存，对新通知生效。");
        }
        finally { _loadingMatches = false; }
    }

    private async Task SaveMatchesAsync(OtpRule[] rules, bool? learnApps = null)
    {
        if (_savingMatches || _controller is null) return;
        _savingMatches = true;
        MatchingPanel.IsHitTestVisible = false;
        try
        {
            await _controller.SetMatchingAsync(rules, learnApps ?? _controller.Preferences.LearnApps);
            LoadMatches();
        }
        catch (Exception ex) { LoadMatches($"未保存更改。{ex.Message}"); }
        finally
        {
            _savingMatches = false;
            MatchingPanel.IsHitTestVisible = true;
        }
    }

    private int DropIndex(MatchRow row, double change)
    {
        int source = _matchRows.IndexOf(row);
        if (source < 0 || MatchList.ContainerFromIndex(source) is not FrameworkElement origin) return source;
        double Center(FrameworkElement element) =>
            element.TransformToVisual(MatchList).TransformPoint(new(0, element.ActualHeight / 2)).Y;
        double y = Center(origin) + change;
        int target = source;
        for (int i = 0; i < _matchRows.Count; i++)
        {
            if (MatchList.ContainerFromIndex(i) is not FrameworkElement other) continue;
            if (i < source && y < Center(other) + other.ActualHeight / 2) target = Math.Min(i, target);
            if (i > source && y > Center(other) - other.ActualHeight / 2) target = Math.Max(i, target);
        }
        return target;
    }

    private void RuleHandle_DragDelta(object sender, DragDeltaEventArgs args)
    {
        if (sender is not Thumb { DataContext: MatchRow row }) return;
        int target = DropIndex(row, args.VerticalChange);
        MatchStatus.Text = $"松开将「{row.Rule.Name}」移至第 {target + 1} 位";
        for (int i = 0; i < _matchRows.Count; i++)
            if (MatchList.ContainerFromIndex(i) is ListViewItem item)
                item.Opacity = i == target ? 1 : 0.55;
    }

    private async void RuleHandle_DragCompleted(object sender, DragCompletedEventArgs args)
    {
        for (int i = 0; i < _matchRows.Count; i++)
            if (MatchList.ContainerFromIndex(i) is ListViewItem item) item.Opacity = 1;
        if (sender is not Thumb { DataContext: MatchRow row }) return;
        int target = DropIndex(row, args.VerticalChange);
        int source = _matchRows.IndexOf(row);
        if (args.Canceled || target < 0 || source == target) { LoadMatches(); return; }
        var rules = _matchRows.Select(r => r.Rule).ToList();
        rules.RemoveAt(source);
        rules.Insert(target, row.Rule);
        await SaveMatchesAsync(rules.ToArray());
    }

    private async void MatchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingMatches || _savingMatches || sender is not ToggleSwitch { DataContext: MatchRow row } toggle
            || row.Rule.Enabled == toggle.IsOn || !_matchRows.Contains(row)) return;
        await SaveMatchesAsync(_matchRows.Select(r => r == row ? r.Rule with { Enabled = toggle.IsOn } : r.Rule).ToArray());
    }

    private async void LearnApps_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingMatches || _controller is null || _controller.Preferences.LearnApps == LearnAppsToggle.IsOn) return;
        await SaveMatchesAsync(_controller.Preferences.MatchingRules, LearnAppsToggle.IsOn);
    }

    private async Task<bool> ConfirmMatchAsync(string title, string detail, string action)
    {
        var dialog = new ContentDialog
        {
            Title = title, Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap },
            XamlRoot = XamlRoot, PrimaryButtonText = action, CloseButtonText = "取消",
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void ClearKnownApps_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_controller is null || !await ConfirmMatchAsync("清空已发现的应用？",
                    "当前规则和白名单不受影响。若保持自动发现开启，新消息仍会添加应用。", "清空")) return;
            await _controller.ClearKnownAppsAsync();
            MatchStatus.Text = "已清空本机发现列表。";
        }
        catch (Exception ex) { MatchStatus.Text = ex.Message; }
    }

    private async void ResetMatches_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await ConfirmMatchAsync("恢复默认匹配规则？",
                "用两条已启用的内置规则替换当前列表和优先级。如需保留自定义规则，请先导出。设备和白名单设置保持不变。", "恢复默认"))
                await SaveMatchesAsync(OtpRule.Defaults());
        }
        catch (Exception ex) { MatchStatus.Text = ex.Message; }
    }

    private async void MatchAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuFlyoutItem { DataContext: MatchRow row, Tag: string action }) return;
        try
        {
            int i = _matchRows.IndexOf(row);
            if (i < 0) return;
            var rules = _matchRows.Select(r => r.Rule).ToList();
            switch (action)
            {
                case "up" when i > 0: (rules[i - 1], rules[i]) = (rules[i], rules[i - 1]); break;
                case "down" when i + 1 < rules.Count: (rules[i + 1], rules[i]) = (rules[i], rules[i + 1]); break;
                case "copy": await EditMatchAsync(row.Rule with { Name = row.Rule.Name[..Math.Min(59, row.Rule.Name.Length)] + " 副本" }, -1); return;
                case "delete":
                    if (!await ConfirmMatchAsync("删除匹配规则？", row.Rule.Name, "删除")) return;
                    rules.RemoveAt(i);
                    break;
                default: return;
            }
            await SaveMatchesAsync(rules.ToArray());
        }
        catch (Exception ex) { MatchStatus.Text = ex.Message; }
    }

    private async void ExportMatches_Click(object sender, RoutedEventArgs e)
    {
        if (_controller is null) return;
        try
        {
            var picker = new FileSavePicker { SuggestedFileName = "OtpClipboard-rules" };
            picker.FileTypeChoices.Add("JSON 规则文件", new[] { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _controller.WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            var text = OtpRuleFile.Export(_controller.Preferences.MatchingRules);
            await FileIO.WriteTextAsync(file, text, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            MatchStatus.Text = "已导出规则及所选应用标识，不包含发现列表、设备或通知。";
        }
        catch (Exception ex) { MatchStatus.Text = $"导出失败。{ex.Message}"; }
    }

    private async void ImportMatches_Click(object sender, RoutedEventArgs e)
    {
        if (_controller is null) return;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _controller.WindowHandle);
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            if ((await file.GetBasicPropertiesAsync()).Size > OtpRuleFile.MaxBytes)
                throw new ArgumentException("规则文件不能超过 256 KB。");
            var text = await FileIO.ReadTextAsync(file, Windows.Storage.Streams.UnicodeEncoding.Utf8);
            var rules = OtpRuleFile.Import(text);
            if (await ConfirmMatchAsync("导入并替换匹配规则？",
                $"文件有 {rules.Length} 条规则，其中 {rules.Count(r => r.Enabled)} 条启用。请仅导入可信来源，规则会影响自动复制的内容。\n\n" +
                string.Join("\n", rules.Take(5).Select(r => r.Name)) + (rules.Length > 5 ? "\n…" : ""), "替换"))
                await SaveMatchesAsync(rules);
        }
        catch (System.Text.Json.JsonException) { MatchStatus.Text = "导入失败。请检查 JSON 字段及正则中的反斜杠转义。"; }
        catch (Exception ex) { MatchStatus.Text = $"导入失败。{ex.Message}"; }
    }
}
