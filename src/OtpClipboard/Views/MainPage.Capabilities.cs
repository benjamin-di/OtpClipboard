using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Api;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private TextBlock Hint(string text) => new() { Text = text, Style = (Style)Resources["DescriptionStyle"] };

    private async void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller == null) return;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            if (await ChooseDeviceAsync() is not { } id) return;
            await _controller.DeviceAsync(new(DeviceOperation.Add, Value: id));
            var profile = _controller.Preferences.Devices.First(p => p.Contains(id));
            await ShowServicesAsync(profile.Id);
        }
        catch (Exception ex) { ShowSourceError($"添加设备失败：{ex.Message}"); }
        finally { _busy = false; }
    }

    private async void ToggleDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller == null || sender is not Button { DataContext: PhoneCard card }) return;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            await _controller.DeviceAsync(new(card.Profile.Disconnected ? DeviceOperation.Connect :
                DeviceOperation.Disconnect, card.Profile.Id));
        }
        catch (Exception ex) { ShowSourceError(ex.Message); }
        finally { _busy = false; }
    }

    private async void ManageServices_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller == null || sender is not Button { DataContext: PhoneCard card }) return;
        _busy = true;
        SourceError.IsOpen = false;
        try { await ShowServicesAsync(card.Profile.Id); }
        catch (Exception ex) { ShowSourceError(ex.Message); }
        finally { _busy = false; }
    }

    private async Task ShowServicesAsync(Guid id)
    {
        var controller = _controller!;
        var panel = new StackPanel { Spacing = 10 };
        var statusLine = Hint("");
        panel.Children.Add(statusLine);
        var rows = new StackPanel { Spacing = 12 };
        var scroller = new ScrollViewer { Content = rows, MaxHeight = 335 };
        panel.Children.Add(scroller);
        var error = Hint("");
        error.Visibility = Visibility.Collapsed;
        panel.Children.Add(error);
        panel.Children.Add(Hint("开关立即生效。发现服务不代表手机已授权。音频接收只在本次运行开启。"));
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Content = panel, PrimaryButtonText = "重新检测",
            SecondaryButtonText = "移除设备", CloseButtonText = "完成",
        };
        var bindings = new List<Action<PhoneCard>>();
        bool working = false, closed = false;
        PhoneCard? Current() => _phones.FirstOrDefault(p => p.Profile.Id == id);
        void Refresh()
        {
            if (closed || Current() is not { } card) return;
            dialog.Title = card.Identity.Name;
            dialog.IsPrimaryButtonEnabled = !working && card.Enabled && !card.Status.Checking;
            dialog.IsSecondaryButtonEnabled = !working;
            statusLine.Text = !card.Enabled ? "已断开，在设备页重新连接后可调整服务。" :
                card.Status.Checking ? "正在检测服务…" : card.Status.Error.Length > 0 ? card.Status.Error :
                $"{card.Identity.Status} · {card.Identity.Power} · {card.Identity.Description}";
            foreach (var render in bindings) render(card);
        }
        async Task RunAsync(Func<Task> run)
        {
            if (working || closed) return;
            working = true;
            error.Visibility = Visibility.Collapsed;
            Refresh();
            try { await run(); }
            catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
            finally { working = false; Refresh(); }
        }

        // 行控件只创建一次。电量、播放器状态变化时不重置滚动位置或焦点。
        void Add(string label, Func<PhoneCard, (string Detail, string Action, bool Available)> get,
            Func<PhoneCard, Task>? invoke = null, Func<PhoneCard, DeviceRow?>? channel = null)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var caption = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            caption.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            var hint = Hint("");
            caption.Children.Add(hint);
            var button = new Button { MinWidth = 72, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(button, 2);
            if (channel != null)
            {
                var pause = new Button { VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(pause, 1);
                pause.Click += async (_, _) =>
                {
                    if (Current() is { Enabled: true } current && channel(current) is { } row)
                        await RunAsync(() => controller.ToggleMonitoringAsync(row.Options));
                };
                bindings.Add(card =>
                {
                    var row = channel(card);
                    pause.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
                    pause.IsEnabled = !working && card.Enabled;
                    pause.Content = row?.Running == true ? "暂停" : "恢复";
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pause, pause.Content + label);
                });
                grid.Children.Add(pause);
            }
            if (invoke != null)
            {
                button.Click += async (_, _) =>
                {
                    if (Current() is { } current && current.Enabled && get(current).Available)
                        await RunAsync(() => invoke(current));
                };
                grid.Children.Add(button);
            }
            grid.Children.Add(caption);
            rows.Children.Add(grid);
            bindings.Add(card =>
            {
                var (detail, action, available) = get(card);
                hint.Text = detail;
                button.Content = action;
                button.IsEnabled = !working && card.Enabled && available;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, action + label);
            });
        }

        static string Describe(ServiceDiscovery? state) =>
            DeviceCapabilities.Describe(state ?? ServiceDiscovery.Unknown);

        void AddNotification(string label, string driver, Func<DeviceCapabilities, ServiceDiscovery> capability,
            string note)
        {
            string? Endpoint(PhoneCard p) => driver == DriverRegistry.Ancs ? p.Profile.BleId : p.Profile.ClassicId;
            DeviceRow? Channel(PhoneCard p) => p.Channels.FirstOrDefault(c => c.Options.DriverId == driver);
            Add(label, card =>
            {
                var current = Channel(card);
                if (current != null) return (current.State, "关闭", true);
                var found = card.Status.Capabilities is { } caps ? capability(caps) : ServiceDiscovery.Unknown;
                bool allowed = Endpoint(card) != null && (found == ServiceDiscovery.Found ||
                    driver == DriverRegistry.Companion && found is not ServiceDiscovery.Denied);
                return ($"{Describe(found)} · {note}", "开启", allowed);
            }, async card =>
            {
                if (Channel(card) is { } current)
                    await controller.SelectSourceAsync(current.Options with { Enabled = false });
                else
                    await controller.SelectSourceAsync(new(driver, Endpoint(card)));
            }, Channel);
        }

        void AddFeature(string label, DeviceFeatures feature, Func<DeviceCapabilities, ServiceDiscovery> capability,
            Func<DeviceStatus, ServiceStatus?> service, string note)
        {
            bool Active(PhoneCard p) => feature == DeviceFeatures.Audio ? p.Status.Audio?.Running == true : p.Profile.Has(feature);
            Add(label, card =>
            {
                var current = service(card.Status);
                var found = card.Status.Capabilities is { } caps ? capability(caps) : ServiceDiscovery.Unknown;
                bool supported = found == ServiceDiscovery.Found &&
                    (feature != DeviceFeatures.Audio || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041));
                return (current?.Message ?? $"{Describe(found)} · {note}", Active(card) ? "关闭" : current != null ? "重试" : "开启",
                    Active(card) || supported);
            }, card => controller.DeviceAsync(new(DeviceOperation.SetFeature, id,
                Feature: feature, Enable: !Active(card))));
        }

        AddNotification("iPhone 通知 · ANCS", DriverRegistry.Ancs, c => c.Ancs, "请允许共享系统通知");
        AddNotification("蓝牙短信 · MAP", DriverRegistry.Map, c => c.Map, "仅接收连接后的新短信");
        AddNotification("安卓伴侣", DriverRegistry.Companion, c => c.Companion, "选好电脑和应用后可提前开启等待伴侣上线");
        AddFeature("手机电量 · BAS", DeviceFeatures.Battery, c => c.Bas, s => s.Power, "读取标准电池服务");
        AddFeature("音乐控制 · AMS", DeviceFeatures.AppleMedia, c => c.Ams, s => s.Player, "在概览显示手机播放器");
        AddFeature("接收音频 · A2DP", DeviceFeatures.Audio, c => c.A2dp, s => s.Audio, "使用电脑播放手机声音");
        Add("来电提醒", card => ("依赖已授权的手机通知，显示在概览",
            card.Profile.Has(DeviceFeatures.Calls) ? "关闭" : "开启", true),
            card => controller.DeviceAsync(new(DeviceOperation.SetFeature, id, Feature: DeviceFeatures.Calls,
                Enable: !card.Profile.Has(DeviceFeatures.Calls))));
        Add("提醒服务 · ANS", card => (Describe(card.Status.Capabilities?.Ans) + " · 仅探测，可能只有短文本", "", false));
        Add("媒体遥控 · AVRCP", card => (Describe(card.Status.Capabilities?.Avrcp) + " · 由 Windows 管理", "", false));
        Add("免提通话 · HFP", card => (Describe(card.Status.Capabilities?.Hfp) + " · 不接管通话", "", false));
        Add("通讯录 · PBAP", card => (Describe(card.Status.Capabilities?.Pbap) + " · 不读取联系人", "", false));

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await RunAsync(() => controller.DeviceAsync(new(DeviceOperation.Probe, id)));
        };
        controller.StateChanged += Refresh;
        try
        {
            Refresh();
            if (await dialog.ShowAsync() != ContentDialogResult.Secondary) return;
        }
        finally { closed = true; controller.StateChanged -= Refresh; }

        var remove = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "移除此设备？",
            Content = "这会停止该设备的服务并清除本机备注和规则。Windows 蓝牙配对会保留。",
            PrimaryButtonText = "移除", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await remove.ShowAsync() == ContentDialogResult.Primary)
            await controller.DeviceAsync(new(DeviceOperation.Remove, id));
    }
}
