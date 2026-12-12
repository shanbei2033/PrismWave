using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Views.Library;

public sealed class PlaylistsPage : UserControl
{
    private readonly UserPlaylistStore _store;
    private readonly ListBox _playlists = new() { MinWidth = 180 };
    private readonly ListBox _tracks = new();
    private readonly TextBlock _status = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyTitle = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _emptyState = new()
    {
        Spacing = 10,
        MaxWidth = 420,
        Margin = new Thickness(24),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private string? _selectedId;

    public PlaylistsPage()
    {
        _store = App.Services.Playlists;
        var root = new Grid { Margin = new Thickness(24, 18), RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 18 };
        root.Children.Add(new TextBlock { Text = "我的歌单", FontSize = 28, FontWeight = FontWeight.SemiBold });
        Grid.SetRow(_status, 1); root.Children.Add(_status);
        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), ColumnSpacing = 20 };
        Grid.SetRow(lists, 2); root.Children.Add(lists);
        _playlists.ItemsSource = _store.Playlists;
        _playlists.IsEnabled = _store.LoadError is null;
        _playlists.ItemTemplate = new FuncDataTemplate<UserPlaylist>((p, _) => new TextBlock { Text = p?.Name, Margin = new Thickness(10, 12), TextTrimming = TextTrimming.CharacterEllipsis });
        PlaybackRowSelection.SetEnabled(_tracks, true);
        _tracks.Bind(PlaybackRowSelection.CurrentIdProperty, new Binding("CurrentTrack.Id") { Source = App.Services.Playback });
        _tracks.Bind(PlaybackRowSelection.CurrentPathProperty, new Binding("CurrentTrack.Path") { Source = App.Services.Playback });
        _tracks.ItemTemplate = new FuncDataTemplate<TrackModel>((track, _) => {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,120,64"), ColumnSpacing = 14, Margin = new Thickness(10, 10), Background = Brushes.Transparent };
            var title = new TextBlock { Text = track?.Title, TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(title);
            var artist = new TextBlock { Text = track?.Artist, Opacity = .65, TextTrimming = TextTrimming.CharacterEllipsis }; Grid.SetColumn(artist, 1); row.Children.Add(artist);
            var duration = new TextBlock { Text = track?.Duration, Opacity = .65 }; Grid.SetColumn(duration, 2); row.Children.Add(duration);
            return row;
        });
        TrackListInteraction.Attach(_tracks, item => {
            if (item is TrackModel track) App.Services.PlaybackService.Play(track, _tracks.Items.OfType<TrackModel>().ToList());
        }, (row, item) => {
            var track = (TrackModel)item;
            var playlistId = _selectedId;
            var menu = TrackContextMenu.Create(row, item);
            menu.Items.Add(new Separator());
            var remove = new MenuItem
            {
                Header = "从此歌单移除（保留音乐库）",
                IsEnabled = playlistId is not null && _store.LoadError is null
            };
            remove.Click += async (_, _) => {
                if (playlistId is null) return;
                remove.IsEnabled = false;
                try
                {
                    await _store.RemoveAsync(playlistId, track);
                    ShowStatus(null);
                }
                catch (Exception error)
                {
                    ShowStatus($"从歌单移除歌曲失败：{error.Message}\n请确认歌单文件可写且歌单仍存在后重试。");
                }
                finally { remove.IsEnabled = _store.LoadError is null; }
            };
            menu.Items.Add(remove); return menu;
        });
        _playlists.SelectionChanged += (_, _) => {
            if (_playlists.SelectedItem is UserPlaylist selected) ShowPlaylist(selected);
            // Replacing a playlist can briefly clear ListBox selection; keep its ID until Refresh runs.
            else if (_store.Playlists.Count == 0) ShowPlaylist(null);
        };
        _store.Playlists.CollectionChanged += Refresh;
        DetachedFromVisualTree += (_, _) => _store.Playlists.CollectionChanged -= Refresh;
        AttachedToVisualTree += (_, _) => {
            _store.Playlists.CollectionChanged -= Refresh;
            _store.Playlists.CollectionChanged += Refresh;
            RefreshPlaylists();
        };
        _emptyState.Children.Add(_emptyTitle);
        _emptyState.Children.Add(_emptyHint);
        var tracksPane = new Grid();
        tracksPane.Children.Add(_tracks);
        tracksPane.Children.Add(_emptyState);
        lists.Children.Add(_playlists); Grid.SetColumn(tracksPane, 1); lists.Children.Add(tracksPane); Content = root;
        ShowStatus(null);
        RefreshPlaylists();
    }

    private void Refresh(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshPlaylists();

    private void RefreshPlaylists()
    {
        var selected = _store.Playlists.FirstOrDefault(p => p.Id == _selectedId) ?? _store.Playlists.FirstOrDefault();
        _playlists.SelectedItem = selected;
        ShowPlaylist(selected);
    }

    private void ShowPlaylist(UserPlaylist? selected)
    {
        _selectedId = selected?.Id;
        _tracks.ItemsSource = selected?.Tracks ?? Array.Empty<TrackModel>();
        _tracks.IsVisible = selected is { Tracks.Count: > 0 };
        _emptyState.IsVisible = !_tracks.IsVisible;
        if (_store.LoadError is not null)
        {
            _emptyTitle.Text = "歌单暂不可用";
            _emptyHint.Text = "请先处理上方的读取错误，再重新打开程序。";
        }
        else if (selected is null)
        {
            _emptyTitle.Text = "还没有歌单";
            _emptyHint.Text = "右键点击歌曲，选择“添加到歌单”中的“新建歌单并添加…”。";
        }
        else
        {
            _emptyTitle.Text = "这个歌单还没有歌曲";
            _emptyHint.Text = "右键点击歌曲，选择“添加到歌单”，然后选择此歌单。";
        }
    }

    private void ShowStatus(string? message)
    {
        _status.Text = _store.LoadError is { } error
            ? $"歌单读取失败：{error.Message}\n原始 playlists.json 已保留，修改操作已暂停。请备份并修复文件后重新打开程序。"
            : message;
        _status.IsVisible = !string.IsNullOrWhiteSpace(_status.Text);
    }
}
