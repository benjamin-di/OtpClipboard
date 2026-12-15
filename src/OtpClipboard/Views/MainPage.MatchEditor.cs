using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private async void AddMatch_Click(object sender, RoutedEventArgs e) =>
        await EditMatchAsync(new("", "", true, [], []), -1);

    private async void EditMatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MatchRow row }) await EditMatchAsync(row.Rule, _matchRows.IndexOf(row));
    }

    private async Task EditMatchAsync(OtpRule rule, int index)
    {
        if (_controller is null) return;
        try
        {
            var known = await _controller.GetKnownAppsAsync();
            var panel = new StackPanel { Spacing = 10 };
            var name = new TextBox { Header = "规则名称", Text = rule.Name, MaxLength = 64, PlaceholderText = "例如 工作邮箱" };
            var pattern = new TextBox
            {
                Header = "正则表达式（.NET）", Text = rule.Pattern, MaxLength = 2048,
                PlaceholderText = @"登录码[:：]\s*(?<code>[A-Z0-9]{6})",
                TextWrapping = TextWrapping.Wrap, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), MaxHeight = 104,
            };
            panel.Children.Add(name);
            panel.Children.Add(pattern);
            panel.Children.Add(Hint(@"优先取 (?<code>...)，其次取第一个捕获组，无分组时取完整匹配。结果限 1–64 个非空白、非控制字符。可用 (?i) 忽略大小写。"));
            var sample = new TextBox { Header = "试填一条文本（不会复制或保存）", PlaceholderText = "登录码：A1B2C3" };
            var test = new Button { Content = "试匹配" };
            var result = Hint("");
            test.Click += (_, _) =>
            {
                try
                {
                    var matcher = new OtpMatcher([new("测试", pattern.Text, true, [], [])]);
                    var match = matcher.Find(new("", sample.Text));
                    result.Text = match == null ? "未匹配到有效值。" : $"提取结果   {match.Code}";
                }
                catch (ArgumentException ex) { result.Text = ex.Message; }
            };
            panel.Children.Add(sample);
            panel.Children.Add(test);
            panel.Children.Add(result);
            panel.Children.Add(new TextBlock { Text = "匹配渠道（不勾选表示全部）" });
            var channels = new Grid { ColumnSpacing = 10 };
            channels.ColumnDefinitions.Add(new());
            channels.ColumnDefinitions.Add(new());
            var checks = new Dictionary<string, CheckBox>();
            foreach (var (id, label) in MatchChannels)
            {
                int pos = checks.Count;
                if (pos % 2 == 0) channels.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var check = new CheckBox { Content = label, IsChecked = rule.Channels.Contains(id) };
                Grid.SetRow(check, pos / 2);
                Grid.SetColumn(check, pos % 2);
                channels.Children.Add(check);
                checks.Add(id, check);
            }
            panel.Children.Add(channels);
            string[] SelectedChannels() => checks.Where(c => c.Value.IsChecked == true).Select(c => c.Key).ToArray();
            var apps = new TextBox
            {
                Header = "匹配的应用标识（留空表示全部）", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 108, MinHeight = 64, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
                PlaceholderText = "从下方勾选，或每行填一个包名", Text = string.Join(Environment.NewLine, rule.Apps),
            };
            panel.Children.Add(apps);
            panel.Children.Add(Hint("按完整标识匹配。Windows 只提供电脑端发送者，蓝牙短信使用 map.sms。"));
            var search = new TextBox { PlaceholderText = "搜索已发现的应用" };
            var rows = new StackPanel();
            panel.Children.Add(search);
            panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 144 });
            var options = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
            bool syncing = false;
            void ShowApps()
            {
                var selected = AppIds(apps.Text);
                var scope = SelectedChannels();
                options.Clear();
                rows.Children.Clear();
                foreach (var group in known.Where(a => (scope.Length == 0 || scope.Contains(a.Channel)) &&
                    a.AppId.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                    .GroupBy(a => a.AppId, StringComparer.OrdinalIgnoreCase))
                {
                    var label = new StackPanel();
                    label.Children.Add(new TextBlock { Text = group.Key, TextWrapping = TextWrapping.Wrap });
                    label.Children.Add(Hint(string.Join("、", group.Select(a => MatchChannels[a.Channel]))));
                    var check = new CheckBox
                    {
                        Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        IsChecked = selected.Contains(group.Key, StringComparer.OrdinalIgnoreCase),
                    };
                    check.Click += (_, _) =>
                    {
                        if (syncing) return;
                        var ids = AppIds(apps.Text).ToList();
                        ids.RemoveAll(a => a.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
                        if (check.IsChecked == true) ids.Add(group.Key);
                        apps.Text = string.Join(Environment.NewLine, ids);
                    };
                    options.Add(group.Key, check);
                    rows.Children.Add(check);
                }
                if (rows.Children.Count == 0) rows.Children.Add(Hint("暂无符合条件的应用。收到通知后重新打开即可选择。"));
            }
            apps.TextChanged += (_, _) =>
            {
                syncing = true;
                var selected = AppIds(apps.Text);
                foreach (var (id, check) in options)
                    check.IsChecked = selected.Contains(id, StringComparer.OrdinalIgnoreCase);
                syncing = false;
            };
            search.TextChanged += (_, _) => ShowApps();
            foreach (var check in checks.Values) check.Click += (_, _) => ShowApps();
            ShowApps();

            var error = Hint("");
            var scroll = new ScrollViewer { Content = panel, MaxHeight = 440 };
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(scroll);
            body.Children.Add(error);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = index < 0 ? "添加匹配规则" : "编辑匹配规则",
                Content = body, PrimaryButtonText = "保存", CloseButtonText = "取消",
            };
            OtpRule[]? updated = null;
            dialog.PrimaryButtonClick += (sender, args) =>
            {
                try
                {
                    var next = rule with { Name = name.Text.Trim(), Pattern = pattern.Text,
                        Channels = SelectedChannels(), Apps = AppIds(apps.Text) };
                    var rules = _matchRows.Select(r => r.Rule).ToList();
                    if (index < 0) rules.Insert(0, next);
                    else rules[index] = next;
                    updated = rules.ToArray();
                    _ = new OtpMatcher(updated);
                }
                catch (ArgumentException ex) { args.Cancel = true; error.Text = ex.Message; }
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && updated != null)
                await SaveMatchesAsync(updated);
        }
        catch (Exception ex) { MatchStatus.Text = $"无法编辑规则。{ex.Message}"; }
    }

    private async void TestMatches_Click(object sender, RoutedEventArgs e)
    {
        if (_controller is null) return;
        try
        {
            var matcher = new OtpMatcher(_controller.Preferences.MatchingRules);
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(Hint("仅模拟当前启用的匹配规则，不经过设备白名单，不写入剪贴板或记录。"));
            var channel = new ComboBox { Header = "渠道", ItemsSource = MatchChannels.Values.ToArray(),
                SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            var known = await _controller.GetKnownAppsAsync();
            var app = new AutoSuggestBox { Header = "应用标识", PlaceholderText = "输入包名或选择已发现的应用" };
            string Driver() => MatchChannels.Keys.ElementAt(channel.SelectedIndex);
            void Suggest()
            {
                if (channel.SelectedIndex < 0) return;
                app.ItemsSource = known.Where(a => a.Channel == Driver() &&
                    a.AppId.Contains(app.Text, StringComparison.OrdinalIgnoreCase)).Select(a => a.AppId).ToArray();
            }
            app.TextChanged += (_, _) => Suggest();
            app.GotFocus += (_, _) => { Suggest(); app.IsSuggestionListOpen = true; };
            channel.SelectionChanged += (_, _) => { app.Text = ""; Suggest(); };
            var title = new TextBox { Header = "标题" };
            var subtitle = new TextBox { Header = "副标题" };
            var content = new TextBox { Header = "正文", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 72, MaxHeight = 120, PlaceholderText = "例如 你的验证码是 246810" };
            var result = Hint("每条规则依次检查正文、副标题和标题。");
            body.Children.Add(channel);
            body.Children.Add(app);
            body.Children.Add(title);
            body.Children.Add(subtitle);
            body.Children.Add(content);
            body.Children.Add(result);
            var dialog = new ContentDialog { Title = "测试匹配顺序", Content = new ScrollViewer { Content = body, MaxHeight = 450 },
                PrimaryButtonText = "测试", CloseButtonText = "关闭", XamlRoot = XamlRoot };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                if (channel.SelectedIndex < 0) return;
                var hit = matcher.Find(new(title.Text, content.Text, subtitle.Text, app.Text.Trim()), Driver());
                result.Text = hit == null ? "未匹配到有效值。" : $"命中「{hit.RuleName}」   提取结果   {hit.Code}";
            };
            await dialog.ShowAsync();
        }
        catch (Exception ex) { MatchStatus.Text = ex.Message; }
    }
}
