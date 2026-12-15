using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private async void WindowsRelays_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _controller is null) return;
        _busy = true;
        SourceError.IsOpen = false;
        try
        {
            var controller = _controller;
            var selected = controller.Preferences.WindowsRelays.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(Hint("让手机收到一条虚构的测试通知，再点“刷新”。核对新出现的 Windows 应用和时间，只勾选你信任的互联软件。"));
            var status = Hint("正在读取通知来源…");
            panel.Children.Add(status);
            var rows = new StackPanel { Spacing = 6 };
            panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 208 });
            panel.Children.Add(Hint("检测只查看发送方和时间。保存后所选应用的所有新通知均可参与识别，仍受全局白名单限制。仅在厂商窗口显示的消息无法检测。"));
            if (!controller.Preferences.PhoneLinkOnly)
                panel.Children.Add(Hint("当前允许所有 Windows 来源。开启上方的来源限制后，此选择才会限制接收范围。"));
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "检测互联应用", Content = panel,
                PrimaryButtonText = "保存选择", SecondaryButtonText = "刷新", CloseButtonText = "取消",
            };
            bool closed = false;
            DateTimeOffset? baseline = null;
            void AddRow(string id, string name, string info)
            {
                var label = new StackPanel { Spacing = 2 };
                label.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
                label.Children.Add(Hint(id));
                label.Children.Add(Hint(info));
                var check = new CheckBox { Content = label, IsChecked = selected.Contains(id),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                check.Checked += (_, _) => selected.Add(id);
                check.Unchecked += (_, _) => selected.Remove(id);
                rows.Children.Add(check);
            }
            async Task RefreshAsync()
            {
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
                status.Text = "正在读取通知来源…";
                WindowsSender[] senders = [];
                string? error = null;
                var started = DateTimeOffset.Now;
                try { senders = await controller.ListSendersAsync(); }
                catch (Exception ex) { error = ex.Message; }
                if (closed) return;
                rows.Children.Clear();
                int recent = 0;
                foreach (var app in senders)
                {
                    bool fresh = baseline.HasValue && app.Latest >= baseline.Value;
                    if (fresh) recent++;
                    string stamp = app.Latest.LocalDateTime.ToString("MM-dd HH:mm:ss");
                    AddRow(app.Id, app.Name.Length > 0 ? app.Name : "未命名应用", fresh ? $"新通知 · {stamp}" : stamp);
                }
                foreach (string id in selected.Except(senders.Select(s => s.Id), StringComparer.OrdinalIgnoreCase).ToArray())
                    AddRow(id, "已选应用", "当前无可见通知");
                status.Text = error ?? (senders.Length == 0 ? "暂无可识别的其他发送方，请保留测试通知后刷新。" :
                    baseline is null ? $"可见 {senders.Length} 个其他发送方，已排除微软手机连接。" :
                    $"检测期间有 {recent} 个发送方发来新通知。请核对来源。");
                if (error is null) baseline ??= started;
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = true;
            }
            dialog.Opened += async (_, _) => await RefreshAsync();
            dialog.SecondaryButtonClick += async (_, args) => { args.Cancel = true; await RefreshAsync(); };
            dialog.Closing += (_, _) => closed = true;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
                !selected.SetEquals(controller.Preferences.WindowsRelays))
                await controller.SetWindowsRelaysAsync(selected.ToArray());
        }
        catch (Exception ex) { ShowSourceError($"无法更新互联应用：{ex.Message}"); }
        finally { _busy = false; }
    }
}
