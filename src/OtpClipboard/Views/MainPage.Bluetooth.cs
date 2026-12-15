using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private sealed record SourceRow(string Id, string Glyph, string Name, string Description, string State,
        string Action, Visibility StopVisibility);
    private sealed record DeviceRow(SubscriptionOptions Options, string Device, string State, bool Running);

    private async Task ResolveDeviceNamesAsync()
    {
        if (_controller is null) return;
        if (_controller.Preferences.Devices.Length == 0) return;
        var devices = await BluetoothCatalog.AllAsync();
        if (_controller == null) return;
        _catalog.Clear();
        foreach (var d in devices) _catalog[d.Id] = d;
        UpdateSources();
    }

    private readonly ObservableCollection<SourceRow> _sourceRows = [];
    private bool _busy;

    private void SourceLink_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = SourcesTab;

    private async void BluetoothSettings_Click(object sender, RoutedEventArgs e)
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth")); }
        catch (Exception ex) { ShowSourceError(ex.Message); }
    }

    private void ShowSourceError(string message)
    {
        SourceError.Message = message;
        SourceError.IsOpen = true;
    }

    private void UpdateSources()
    {
        if (_controller is null) return;
        var states = _controller.Channels;
        var prefs = _controller.Preferences;
        var status = states.GetValueOrDefault(DriverRegistry.Windows);
        var (state, action) = status switch
        {
            null => ("未启用", "启用"),
            { Authorized: false } => ("待授权", "授权"),
            { Running: false } => ("已暂停", "恢复"),
            { Connected: true } => ("监听中", "暂停"),
            _ => ("正在连接", "暂停"),
        };
        var mode = NotificationRule.Limit(prefs.Codes, NotificationRule.WindowsLimit(prefs.WindowsCodes, prefs.Devices));
        string modeText = prefs.Categories.HasFlag(NotificationCategory.Other) ? CodeLabel(mode) : "已过滤其他通知";
        var row = new SourceRow(DriverRegistry.Windows, "\uE7F4", "Windows 通知",
            "接收微软手机连接和已选互联应用的通知，也可包含本地应用。",
            $"{state} · {modeText}", action, status == null ? Visibility.Collapsed : Visibility.Visible);
        if (_sourceRows.Count == 0) _sourceRows.Add(row);
        else if (_sourceRows[0] != row) _sourceRows[0] = row;
        UpdateDeviceCards();
        int connected = states.Values.Count(s => s.Connected);
        int pending = states.Values.Count(s => !s.Authorized);
        ScanButton.Visibility = states.GetValueOrDefault(DriverRegistry.Windows) is { CanScan: true, Authorized: true }
            ? Visibility.Visible : Visibility.Collapsed;
        MonitorButton.Visibility = states.Values.Any(s => s.Authorized) ? Visibility.Visible : Visibility.Collapsed;
        MonitorButton.IsEnabled = true;
        UpdateOverview();
        UpdatePlayers();
        string title = connected > 0 ? "正在监听" : pending > 0 ? "需要通知授权" :
            _controller.IsMonitoring ? "正在连接" : states.Count == 0 ? "添加通知来源" : "监听已暂停";
        string message = pending > 0 ? "请在设备页授权 Windows 通知。" :
            connected > 0 ? $"{connected} / {states.Count} 个渠道已连接" :
            _controller.IsMonitoring ? "正在等待通知渠道就绪。" : states.Count == 0 ?
                "选择手机蓝牙或 Windows 通知开始使用。" : "恢复后将继续接收新通知。";
        SetStatus(connected > 0 ? StatusKind.Success : pending > 0 ? StatusKind.Caution : StatusKind.Neutral,
            title, message);
    }

    private async void DisableSource_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller is null || sender is not Button { DataContext: SourceRow row }) return;
        _busy = true;
        SourceError.IsOpen = false;
        try { await _controller.SelectSourceAsync(new(row.Id, Enabled: false)); }
        catch (Exception ex) { ShowSourceError(ex.Message); }
        finally { _busy = false; }
    }

    private async void ConfigureSource_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller is null || sender is not Button { DataContext: SourceRow row }) return;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            var state = _controller.Channels.GetValueOrDefault(row.Id);
            if (state is { Authorized: true })
            {
                await _controller.ToggleMonitoringAsync(new(row.Id));
                return;
            }
            if (state is null) await _controller.SelectSourceAsync(new(row.Id));
            if (!_controller.Channels[row.Id].Authorized && !await _controller.RequestAccessAsync())
                ShowSourceError("Windows 尚未授予通知访问权限。请检查系统的通知访问设置。");
        }
        catch (Exception ex) { ShowSourceError($"无法连接：{ex.Message}"); }
        finally { _busy = false; }
    }

    private async Task<string?> ChooseDeviceAsync()
    {
        var picker = new ListView
        {
            MaxHeight = 315, HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectionMode = ListViewSelectionMode.Single,
        };
        var devices = (await BluetoothCatalog.AllAsync()).OrderByDescending(d => d.IsPhone).ThenByDescending(d => d.Connected).ToArray();
        var endpoints = devices.Select(d => d.Endpoint).ToArray();
        foreach (var d in devices)
        {
            _catalog[d.Id] = d;
            if (d.LowEnergy && d.Endpoint.Counterpart(endpoints) != null) continue;
            var other = d.Endpoint.Counterpart(endpoints);
            bool added = _controller!.Preferences.Devices.Any(x => x.Contains(d.Id) || x.Contains(other?.Id));
            var profile = DescribeDevice(d.Id, added ? "已添加" : d.Connected ? "蓝牙已连接" : "已配对");
            picker.Items.Add(new ListViewItem
            {
                Content = profile, ContentTemplate = (DataTemplate)Resources["DeviceIdentity"],
                Tag = d.Id, IsEnabled = !added, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
        }
        UpdateSources();
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "选择手机后会检测蓝牙服务。通知、音乐及音频接收可分别开启。", TextWrapping = TextWrapping.Wrap });
        if (devices.Length == 0) panel.Children.Add(new TextBlock { Text = "没有已配对设备，请先配对。" });
        else panel.Children.Add(picker);
        var result = Hint("仅检测会读取所选设备的服务目录，不添加设备，不订阅通知。");
        panel.Children.Add(result);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "添加设备", Content = panel, PrimaryButtonText = "添加",
            SecondaryButtonText = "仅检测", CloseButtonText = "取消",
            IsPrimaryButtonEnabled = false, IsSecondaryButtonEnabled = false,
        };
        using var stop = new CancellationTokenSource();
        picker.SelectionChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = picker.SelectedItem != null;
            result.Text = "仅检测会读取所选设备的服务目录，不添加设备，不订阅通知。";
        };
        dialog.SecondaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (picker.SelectedItem is not ListViewItem { Tag: string id }) return;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = picker.IsEnabled = false;
            result.Text = "正在检测蓝牙服务…";
            try
            {
                var caps = await BluetoothCapabilityProbe.CheckAsync(endpoints.Single(p => p.Id == id), endpoints, stop.Token);
                if (stop.IsCancellationRequested) return;
                picker.MaxHeight = 180;
                result.Text = FormatCapabilities(caps);
            }
            catch (Exception)
            {
                if (!stop.IsCancellationRequested) result.Text = "检测失败，请检查设备配对、蓝牙和访问权限。";
            }
            finally
            {
                if (!stop.IsCancellationRequested)
                    dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = picker.IsEnabled = true;
            }
        };
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? (picker.SelectedItem as ListViewItem)?.Tag as string : null;
        }
        finally { stop.Cancel(); }
    }

    private static string FormatCapabilities(DeviceCapabilities caps)
    {
        static string State(ServiceDiscovery value) => DeviceCapabilities.Describe(value);
        return $"通知 ANCS {State(caps.Ancs)} · ANS {State(caps.Ans)}\n" +
            $"短信 MAP {State(caps.Map)} · 安卓伴侣 {State(caps.Companion)}\n" +
            $"音乐 AMS {State(caps.Ams)} · 电量 BAS {State(caps.Bas)}\n" +
            $"音频 A2DP {State(caps.A2dp)} · 遥控 AVRCP {State(caps.Avrcp)}\n" +
            $"免提 HFP {State(caps.Hfp)} · 通讯录 PBAP {State(caps.Pbap)}\n" +
            $"短信共享 {caps.SmsSharing(false)} · 应用通知 {caps.AppSharing(false, false)}";
    }

    private async void SaveAllowedApps_Click(object sender, RoutedEventArgs e)
    {
        if (_controller is null) return;
        var ids = AppIds(AllowedAppsBox.Text);
        try
        {
            await _controller.UpdatePreferencesAsync(PhoneLinkOnlyToggle.IsOn, PopupToggle.IsOn, TrayToggle.IsOn,
                KeepToggle.IsOn, ids);
            AllowedAppsBox.Text = string.Join(Environment.NewLine, ids);
            PolicyHint.Text = ids.Length == 0 ? "已允许所有应用" : $"已允许 {ids.Length} 个应用";
        }
        catch (Exception ex) { PolicyHint.Text = ex.Message; }
    }
}
