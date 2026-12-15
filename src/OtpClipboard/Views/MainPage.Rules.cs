using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Api;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private static readonly NotificationCategory[] Categories =
    [
        NotificationCategory.Sms, NotificationCategory.Email, NotificationCategory.Messaging,
        NotificationCategory.Call, NotificationCategory.Other,
    ];

    private static string CodeLabel(CodeHandling codes) => codes switch
    {
        CodeHandling.Off => "仅收通知",
        CodeHandling.Manual => "手动复制",
        _ => "自动复制",
    };

    private static string RuleDescription(CodeHandling codes, NotificationCategory categories)
    {
        var types = categories switch
        {
            NotificationCategory.All => "所有通知类型",
            0 => "已关闭全部通知类型",
            _ => string.Join("、", Categories.Where(c => categories.HasFlag(c)).Select(NotificationRule.Describe)),
        };
        return $"{CodeLabel(codes)} · {types}";
    }

    private static string[] AppIds(string value) => value.Split(['\r', '\n', ',', '，', ';', '；'],
        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private async void DeviceRules_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller is not { } controller || sender is not Button button) return;
        var phone = button.DataContext as PhoneCard;
        bool windows = button.DataContext is SourceRow;
        bool global = phone == null && !windows;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            var prefs = controller.Preferences;
            var rule = global ? new NotificationRule(prefs.Codes, prefs.Categories) :
                windows ? new(prefs.WindowsCodes) : phone!.Profile.Rule ?? new();
            var panel = new StackPanel { Spacing = 10 };
            var mode = new ComboBox
            {
                Header = "验证码处理方式", HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = new[] { "仅收通知，不识别验证码", "识别后手动复制", "识别后自动复制" },
                SelectedIndex = (int)rule.Codes,
            };
            panel.Children.Add(mode);
            var hint = Hint("");
            panel.Children.Add(hint);
            void UpdateHint()
            {
                if (mode.SelectedIndex < 0) return;
                var selected = (CodeHandling)mode.SelectedIndex;
                var current = windows ? NotificationRule.WindowsLimit(selected, prefs.Devices) : selected;
                var effective = global ? selected : NotificationRule.Limit(prefs.Codes, current);
                hint.Text = global ? "所有来源都受全局限制。单台手机和 Windows 可以进一步收紧规则。" :
                    windows ? $"当前生效为{CodeLabel(effective)}。Windows 无法可靠区分原手机，复制权限取全局、Windows 和所有已添加手机中最严格的一项。" :
                    $"当前生效为{CodeLabel(effective)}。同时遵循全局规则。此处的复制限制也适用于无法区分手机的 Windows 通知。";
            }
            UpdateHint();
            mode.SelectionChanged += (_, _) => UpdateHint();

            var checks = new Dictionary<NotificationCategory, CheckBox>();
            if (!windows)
            {
                panel.Children.Add(new TextBlock { Text = "接收的通知类型" });
                var grid = new Grid { ColumnSpacing = 8 };
                for (int i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new());
                for (int i = 0; i < 2; i++) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                for (int i = 0; i < Categories.Length; i++)
                {
                    var type = Categories[i];
                    var check = new CheckBox { Content = NotificationRule.Describe(type),
                        IsChecked = rule.Categories.HasFlag(type), MinWidth = 72 };
                    checks.Add(type, check);
                    Grid.SetRow(check, i / 3);
                    Grid.SetColumn(check, i % 3);
                    grid.Children.Add(check);
                }
                panel.Children.Add(grid);
                panel.Children.Add(Hint("按系统提供的类别筛选。Windows 和无法判定类别的通知归入“其他”。"));
            }
            else panel.Children.Add(Hint("Windows 只提供电脑端应用标识，类型归入“其他”。请在设备页单独选择要接收的互联应用。"));

            var apps = new TextBox
            {
                Header = "本机应用白名单", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                Text = string.Join(Environment.NewLine, rule.Apps ?? []), IsSpellCheckEnabled = false,
                MinHeight = 65, MaxHeight = 105, PlaceholderText = "每行一个应用标识，留空沿用全局白名单",
            };
            if (phone != null)
            {
                apps.Header = "这台手机的应用白名单";
                panel.Children.Add(apps);
                panel.Children.Add(Hint("与全局白名单同时生效，仅限手机直连渠道。MAP 短信用 map.sms。"));
            }
            var error = Hint("");
            error.Visibility = Visibility.Collapsed;
            panel.Children.Add(error);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = global ? "全局通知规则" : windows ? "Windows 通知规则" :
                    $"{phone!.Identity.Name} · 通知规则",
                Content = new ScrollViewer { Content = panel, MaxHeight = 425 },
                PrimaryButtonText = "保存", CloseButtonText = "取消",
                SecondaryButtonText = global ? "" : "恢复默认",
            };
            NotificationRule? result = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                try
                {
                    var categories = checks.Where(c => c.Value.IsChecked == true)
                        .Aggregate((NotificationCategory)0, (mask, c) => mask | c.Key);
                    result = new NotificationRule((CodeHandling)mode.SelectedIndex,
                        windows ? NotificationCategory.All : categories, phone == null ? null : AppIds(apps.Text)).Validate();
                }
                catch (ArgumentException ex)
                {
                    error.Text = ex.Message;
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None) return;
            if (choice == ContentDialogResult.Secondary) result = null;
            var operation = global ? DeviceOperation.GlobalRule : windows ? DeviceOperation.WindowsRule : DeviceOperation.SetRule;
            await controller.DeviceAsync(new(operation, phone?.Profile.Id ?? Guid.Empty, Rule: result));
        }
        catch (Exception ex)
        {
            if (global) PolicyHint.Text = ex.Message;
            else ShowSourceError(ex.Message);
        }
        finally { _busy = false; }
    }
}
