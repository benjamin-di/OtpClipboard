using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Core;
using OtpClipboard.Api;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private enum PhoneIcon { Bluetooth, Iphone, Android, Windows }

    private sealed record IdentityRow(string Name, string Description, string Status,
        PhoneIcon Icon, bool Connected, int? Battery)
    {
        public Visibility IphoneIcon => Visible(Icon == PhoneIcon.Iphone);
        public Visibility AndroidIcon => Visible(Icon == PhoneIcon.Android);
        public Visibility WindowsIcon => Visible(Icon == PhoneIcon.Windows);
        public Visibility GenericIcon => Visible(Icon == PhoneIcon.Bluetooth);
        public Visibility Online => Visible(Connected);
        public Visibility Offline => Visible(!Connected);
        public Visibility HasBattery => Visible(Battery is not null);
        public double ChargeWidth => 18 * (Battery ?? 0) / 100d;
        public string Power => Battery is int level ? $"{level}%" : "电量未知";
        public override string ToString() => $"{Name}，{Description}，{Status}，{Power}";
        private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record PhoneCard(DeviceProfile Profile, DeviceStatus Status, IdentityRow Identity,
        DeviceRow[] Channels, string Policy)
    {
        public string ToggleLabel => Profile.Disconnected ? "连接" : "断开";
        public bool Enabled => !Profile.Disconnected;
        public string Summary => Status.Call switch
        {
            CallState.Ringing => "收到来电提醒",
            CallState.Missed => "有未接来电",
            CallState.InProgress => "通话中",
            _ => Status.Checking ? "检测服务中…" : Status.Error.Length > 0 ? Status.Error :
                string.Join(" · ", Services()),
        };
        private IEnumerable<string> Services()
        {
            foreach (var channel in Channels)
                yield return channel.Device + (!channel.Running && Enabled ? "（暂停）" : "");
            if (Channels.Length > 0) yield return Policy;
            if (Profile.Has(DeviceFeatures.AppleMedia)) yield return "音乐控制";
            if (Status.Audio?.Connected == true) yield return "接收音频";
            if (Profile.Has(DeviceFeatures.Battery)) yield return "电量";
            if (Channels.Length == 0 && !Profile.Has(DeviceFeatures.AppleMedia) &&
                Status.Audio?.Connected != true && !Profile.Has(DeviceFeatures.Battery)) yield return "选择服务以开始使用";
        }
    }
    private sealed record OverviewRow(IdentityRow Identity, Visibility Separator)
    {
        public Visibility ShowPower => Identity.Icon == PhoneIcon.Windows ? Visibility.Collapsed : Visibility.Visible;
    }
    private readonly ObservableCollection<OverviewRow> _overview = [];
    private readonly ObservableCollection<PhoneCard> _phones = [];
    private readonly Dictionary<string, BluetoothCatalog.Device> _catalog = new(StringComparer.OrdinalIgnoreCase);

    private IdentityRow DescribeDevice(string id, string? pickerState = null)
    {
        var profile = _controller!.Preferences.Devices.FirstOrDefault(d => d.Contains(id));
        var status = profile != null ? _controller.Devices.GetValueOrDefault(profile.Id) : null;
        var entry = _catalog.GetValueOrDefault(id) ?? _catalog.Values.FirstOrDefault(d => profile?.Contains(d.Id) == true);
        var options = _controller.Preferences.Subscriptions.Where(o => o.Enabled && o.DeviceId != null &&
            (profile?.Contains(o.DeviceId) ?? string.Equals(o.DeviceId, id, StringComparison.OrdinalIgnoreCase))).ToArray();
        var states = options.Select(o => _controller.Channels.GetValueOrDefault(o.Key)).OfType<SubscriptionStatus>().ToArray();
        var companion = states.Where(s => s.Connected).Select(s => s.Device).OfType<DeviceDetails>().FirstOrDefault();
        var info = status?.Details is { Model.Length: > 0 } known ? known :
            companion ?? states.Select(s => s.Device).OfType<DeviceDetails>().FirstOrDefault() ?? entry?.Details ?? new();
        bool online = states.Any(s => s.Connected) || status?.Power?.Connected == true ||
            status?.Player?.Connected == true || status?.Audio?.Connected == true;
        bool waiting = states.Any(s => s.Running) || status?.Power?.Running == true ||
            status?.Player?.Running == true || status?.Audio?.Running == true;
        string state = pickerState ?? (profile?.Disconnected == true ? "已断开" : online ? "已连接" :
            waiting ? "正在连接" : options.Length > 0 ? "已暂停" : "已添加");
        string system = entry?.Name ?? "";
        string model = info.DisplayModel;
        if (model.Length == 0) model = entry?.Details.DisplayModel ?? "";
        string alias = profile?.Alias ?? options.FirstOrDefault()?.Alias ?? "";
        string name = alias.Length > 0 ? alias : model.Length > 0 ? model : system.Length > 0 ? system : "已配对设备";
        string suffix = entry?.AddressSuffix ?? options.FirstOrDefault()?.Suffix ?? "";
        string description = string.Join(" · ", new[]
        {
            alias.Length > 0 ? model : "",
            info.Manufacturer,
            info.Model != model ? info.Model : "",
            model.Length == 0 && system.Length > 0 ? alias.Length == 0 ? "蓝牙名称" : system : "",
            suffix,
        }.Where(v => !string.IsNullOrWhiteSpace(v) && !v.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        if (description.Length == 0 || description == suffix)
            description = (model.Length > 0 ? "设备型号" : "型号未知") + (suffix.Length > 0 ? $" · {suffix}" : "");

        bool iphone = status?.Capabilities?.Ancs == ServiceDiscovery.Found || options.Any(o => o.DriverId == DriverRegistry.Ancs) ||
            system.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || model.StartsWith("iPhone", StringComparison.OrdinalIgnoreCase);
        string[] androidNames = ["Android", "Pixel ", "Galaxy S", "Galaxy A", "Galaxy Z", "Galaxy Note",
            "Redmi ", "小米手机", "一加", "vivo ", "OPPO Reno", "荣耀手机", "HUAWEI Mate ", "HUAWEI P", "HUAWEI nova"];
        bool android = status?.Capabilities?.Companion == ServiceDiscovery.Found || options.Any(o => o.DriverId == DriverRegistry.Companion) ||
            androidNames.Any(part => system.Contains(part, StringComparison.OrdinalIgnoreCase) ||
                model.StartsWith(part, StringComparison.OrdinalIgnoreCase)) ||
            (entry?.IsPhone == true && new[] { "Xiaomi", "OPPO", "HONOR", "OnePlus", "realme", "Samsung", "Motorola" }
                .Any(brand => system.Contains(brand, StringComparison.OrdinalIgnoreCase)));
        var icon = iphone ? PhoneIcon.Iphone : android ? PhoneIcon.Android : PhoneIcon.Bluetooth;
        bool connected = pickerState is null ? online : online || entry?.Connected == true;
        int? battery = connected ? status?.Details?.Battery ?? companion?.Battery ??
            (entry?.Connected == true ? entry.Details.Battery : null) : null;
        return new(name, description, state, icon, connected, battery);
    }

    private void UpdateDeviceCards()
    {
        int index = 0;
        if (_controller is null) return;
        DeviceRow Channel(SubscriptionOptions option)
        {
            var connection = _controller.Channels.GetValueOrDefault(option.Key);
            string name = option.DriverId switch
            {
                DriverRegistry.Ancs => "iPhone 通知",
                DriverRegistry.Map => "蓝牙短信",
                DriverRegistry.Companion => "安卓伴侣",
                _ => "手机通知",
            };
            string brief = connection switch
            {
                null => "已断开",
                { Running: false } => "已暂停",
                { Connected: true } => "监听中",
                _ => "连接中",
            };
            var detail = string.IsNullOrEmpty(connection?.Message) ? brief : $"{brief} · {connection.Message}";
            return new(option, name, detail, connection?.Running == true);
        }
        foreach (var profile in _controller.Preferences.Devices)
        {
            var channels = _controller.Preferences.Subscriptions.Where(s => s.Enabled && profile.Contains(s.DeviceId))
                .Select(Channel).ToArray();
            var status = _controller.Devices.GetValueOrDefault(profile.Id) ?? new();
            var prefs = _controller.Preferences;
            var rule = profile.Rule ?? new();
            var policy = (prefs.Categories & rule.Categories) == 0 ? "已过滤所有类型" :
                CodeLabel(NotificationRule.Limit(prefs.Codes, rule.Codes));
            var row = new PhoneCard(profile, status, DescribeDevice(profile.BleId ?? profile.ClassicId!), channels, policy);
            if (index == _phones.Count) _phones.Add(row);
            else if (_phones[index].Policy != row.Policy || _phones[index].Identity != row.Identity || _phones[index].Status != row.Status ||
                     !_phones[index].Profile.SameSettings(profile) || !_phones[index].Channels.SequenceEqual(channels))
                _phones[index] = row;
            index++;
        }
        while (_phones.Count > index) _phones.RemoveAt(_phones.Count - 1);
    }

    private void UpdateOverview()
    {
        if (_controller is null) return;
        int index = 0;
        void Add(IdentityRow identity)
        {
            var row = new OverviewRow(identity, index == 0 ? Visibility.Collapsed : Visibility.Visible);
            if (index == _overview.Count) _overview.Add(row);
            else if (_overview[index] != row) _overview[index] = row;
            index++;
        }

        foreach (var phone in _phones)
        {
            var device = phone.Identity;
            string detail = phone.Summary;
            if (_phones.Count(p => p.Identity.Name == device.Name) > 1 &&
                device.Description.Split(" · ").LastOrDefault() is { Length: 5 } suffix) detail += " · " + suffix;
            Add(device with { Description = detail });
        }
        if (_controller.Channels.GetValueOrDefault(DriverRegistry.Windows) is { } windows)
        {
            string detail = !_controller.Preferences.PhoneLinkOnly ? "手机连接及本地应用" :
                _controller.Preferences.WindowsRelays.Length > 0 ? "手机连接及已选互联应用" : "仅微软手机连接";
            string state = !windows.Authorized ? "待授权" : windows.Connected ? "监听中" :
                windows.Running ? "正在连接" : "已暂停";
            Add(new("Windows 通知", detail, state, PhoneIcon.Windows, windows.Connected, null));
        }
        while (_overview.Count > index) _overview.RemoveAt(_overview.Count - 1);
        EmptySources.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        ManageLabel.Text = index == 0 ? "添加来源" : "管理";
    }

    private async void RenameDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller is null || sender is not Button { DataContext: PhoneCard row }) return;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            var option = row.Profile;
            var edit = new TextBox
            {
                Header = "备注名", Text = option.Alias ?? "", MaxLength = 32, PlaceholderText = "例如 工作手机",
                IsSpellCheckEnabled = false,
            };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(edit);
            panel.Children.Add(new TextBlock
            {
                Text = "仅在这台电脑上显示，同一设备的各渠道共用。留空恢复默认名称。",
                TextWrapping = TextWrapping.Wrap, FontSize = 12,
            });
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "编辑设备备注", Content = panel,
                PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await _controller.DeviceAsync(new(DeviceOperation.Rename, option.Id, edit.Text.Trim()));
        }
        catch (Exception ex) { ShowSourceError($"无法保存备注：{ex.Message}"); }
        finally { _busy = false; }
    }
}
