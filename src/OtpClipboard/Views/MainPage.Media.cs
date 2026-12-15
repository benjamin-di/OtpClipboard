using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OtpClipboard.Api;
using OtpClipboard.Core;

namespace OtpClipboard.Views;

public sealed partial class MainPage
{
    private sealed record PlayerRow(Guid Id, string Name, MediaSession Media)
    {
        public string Title => Media.Title.Length == 0 ? "等待手机播放" : Media.Title;
        public string Details => string.Join(" · ", new[]
        {
            Name, Media.Artist, Media.Player,
            Media.State switch
            {
                PlaybackState.Paused => "已暂停",
                PlaybackState.Playing => "正在播放",
                PlaybackState.FastForwarding => "快进",
                PlaybackState.Rewinding => "快退",
                _ => "",
            },
            Media.Volume is int v ? $"音量 {v}%" : "",
        }.Where(t => t.Length > 0));
        public bool CanPlay => Media.PlayAction != null;
        public bool CanPrevious => Media.Supports(MediaCommand.Previous);
        public bool CanNext => Media.Supports(MediaCommand.Next);
        public bool CanLower => Media.Supports(MediaCommand.VolumeDown);
        public bool CanRaise => Media.Supports(MediaCommand.VolumeUp);
        public bool Playing => Media.State is PlaybackState.Playing or PlaybackState.FastForwarding or PlaybackState.Rewinding;
        public string PlayLabel => Playing ? "暂停" : "播放";
        public string PlayGlyph => Playing ? "\uE769" : "\uE768";
    }

    private readonly ObservableCollection<PlayerRow> _players = [];

    private void UpdatePlayers()
    {
        int index = 0;
        foreach (var phone in _phones)
        {
            if (phone.Status.Media is not { } media) continue;
            var row = new PlayerRow(phone.Profile.Id, phone.Identity.Name, media);
            if (_players.Count <= index) _players.Add(row);
            else if (_players[index] != row) _players[index] = row;
            index++;
        }
        while (_players.Count > index) _players.RemoveAt(_players.Count - 1);
        Players.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Media_Click(object sender, RoutedEventArgs e)
    {
        if (_controller == null || sender is not Button { Tag: string tag, DataContext: PlayerRow row }) return;
        if (!Enum.TryParse<MediaCommand>(tag, out var command)) return;
        if (command == MediaCommand.Play)
        {
            if (row.Media.PlayAction is not { } action) return;
            command = action;
        }
        try { await _controller.DeviceAsync(new(DeviceOperation.Media, row.Id, Command: command)); }
        catch (Exception ex) { ReportError($"控制手机播放失败：{ex.Message}"); }
    }
}
