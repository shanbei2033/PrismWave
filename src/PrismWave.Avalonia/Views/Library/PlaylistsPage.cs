using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Library.Dialogs;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Views.Library;

public sealed partial class PlaylistsPage : UserControl
{
    private readonly UserPlaylistStore _store = App.Services.Playlists;
    private string? _selectedId;
    private Button? _returnFocus;

    public PlaylistsPage()
    {
        InitializeComponent();
        Detail.IsVisible = false;
        Tracks.Bind(PlaybackRowSelection.CurrentIdProperty, new Binding("CurrentTrack.Id") { Source = App.Services.Playback });
        Tracks.Bind(PlaybackRowSelection.CurrentPathProperty, new Binding("CurrentTrack.Path") { Source = App.Services.Playback });
        TrackListInteraction.Attach(Tracks, item => {
            if (item is TrackModel track) App.Services.PlaybackService.Play(track, Tracks.Items.OfType<TrackModel>().ToList());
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
        AttachedToVisualTree += (_, _) =>
        {
            _store.Playlists.CollectionChanged += Refresh;
            App.Services.LibraryService.LibraryChanged += LibraryChanged;
            RefreshPlaylists();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _store.Playlists.CollectionChanged -= Refresh;
            App.Services.LibraryService.LibraryChanged -= LibraryChanged;
        };
        ShowStatus(null);
        CreatePlaylist.IsEnabled = _store.LoadError == null;
    }

    private void LibraryChanged(object? sender, EventArgs e)
    {
        if (!App.Services.LibraryService.IsScanning) RefreshPlaylists();
    }

    private void Refresh(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RefreshPlaylists();
    private void Filter_Changed(object? sender, TextChangedEventArgs e) => ApplyFilter();
    private UserPlaylist[] _items = [];

    private void RefreshPlaylists()
    {
        var current = new Dictionary<string, TrackModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in App.Services.LibraryService.Tracks) current.TryAdd(track.Path, track);
        TrackModel RefreshTrack(TrackModel saved)
        {
            if (!current.TryGetValue(saved.Path, out var track)) return saved;
            var cover = track.CoverPath ?? saved.CoverPath;
            return cover == saved.CoverPath && track.Album == saved.Album ? saved : saved with { CoverPath = cover, Album = track.Album };
        }
        _items = _store.Playlists.Select(p => p with { Tracks = p.Tracks.Select(RefreshTrack).ToArray() }).ToArray();
        ApplyFilter();
        ShowPlaylist(_items.FirstOrDefault(p => p.Id == _selectedId));
    }

    private void ApplyFilter()
    {
        var filter = Filter.Text?.Trim() ?? "";
        var visible = _items.Where(p => p.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        PlaylistCards.ItemsSource = visible;
        Empty.IsVisible = visible.Length == 0;
        EmptyTitle.Text = _store.LoadError != null ? "歌单暂不可用" : _items.Length == 0 ? "还没有歌单" : "没有匹配的歌单";
        EmptyHint.Text = _store.LoadError != null ? "请先处理上方的读取错误。" : _items.Length == 0
            ? "创建歌单后，可以右键点击歌曲将它加入歌单。" : "请尝试其他名称。";
        CreateFirst.IsVisible = _store.LoadError == null && _items.Length == 0;
    }

    private async void Create_Click(object? sender, RoutedEventArgs e)
    {
        var name = await TrackContextMenu.PromptPlaylistNameAsync(TopLevel.GetTopLevel(this) as Window, addingTrack: false);
        if (string.IsNullOrWhiteSpace(name)) return;
        try { Filter.Text = ""; ShowPlaylist(await _store.CreateAsync(name)); ShowStatus(null); }
        catch (Exception error) { ShowStatus($"新建歌单失败：{error.Message}"); }
    }

    private void Playlist_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: UserPlaylist playlist } button) return;
        _returnFocus = button;
        ShowPlaylist(playlist);
        BackButton.Focus();
    }

    private void ShowPlaylist(UserPlaylist? selected)
    {
        _selectedId = selected?.Id;
        DetailArtwork.Playlist = selected;
        Tracks.ItemsSource = selected?.Tracks;
        if (selected is not null)
        {
            Detail.IsVisible = true;
            PlaylistTitle.Text = selected.Name;
            TrackCount.Text = $"{selected.Tracks.Count} {UiText.Instance.Text.SongCountUnit}";
            PlayAll.IsEnabled = Tracks.IsVisible = selected.Tracks.Count > 0;
            EmptyDetail.IsVisible = !Tracks.IsVisible;
        }
        var entersDetail = selected is not null;
        if (!entersDetail) Gallery.IsVisible = true;
        DetailReveal.IsExpanded = entersDetail;
        GalleryReveal.IsExpanded = !entersDetail;
        if (entersDetail)
            _ = HideOutgoingAsync(Gallery, GalleryReveal.TransitionTask, () => _selectedId == selected!.Id);
        else
            _ = HideOutgoingAsync(Detail, DetailReveal.TransitionTask, () => _selectedId is null);
    }

    private static async Task HideOutgoingAsync(Control view, Task transition, Func<bool> stillCurrent)
    {
        await transition;
        if (stillCurrent()) view.IsVisible = false;
    }

    private UserPlaylist? SelectedPlaylist() =>
        _items.FirstOrDefault(p => p.Id == _selectedId) ?? _store.Playlists.FirstOrDefault(p => p.Id == _selectedId);

    private async void RenamePlaylist_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is UserPlaylist playlist) await RenamePlaylistAsync(playlist);
    }

    private async void ChangeCover_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is UserPlaylist playlist) await ChangeCoverAsync(playlist);
    }

    private async void DeletePlaylist_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is UserPlaylist playlist) await DeletePlaylistAsync(playlist);
    }

    private async void RenameSelected_Click(object? sender, RoutedEventArgs e) =>
        await RenamePlaylistAsync(SelectedPlaylist());

    private async void ChangeSelectedCover_Click(object? sender, RoutedEventArgs e) =>
        await ChangeCoverAsync(SelectedPlaylist());

    private async void DeleteSelected_Click(object? sender, RoutedEventArgs e) =>
        await DeletePlaylistAsync(SelectedPlaylist());

    private async Task RenamePlaylistAsync(UserPlaylist? playlist)
    {
        if (playlist is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var input = new TextBox
        {
            Text = playlist.Name, MaxLength = 80, MinWidth = 300, Watermark = "歌单名称"
        };
        var dialog = new ContentDialog
        {
            Title = UiText.Instance.Text.RenamePlaylist,
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            IsPrimaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Primary
        };
        void RefreshButton() => dialog.IsPrimaryButtonEnabled =
            !string.IsNullOrWhiteSpace(input.Text) && input.Text.Trim() != playlist.Name;
        input.TextChanged += (_, _) => RefreshButton();
        RefreshButton();
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        if (await dialog.ShowAsync(owner) != ContentDialogResult.Primary) return;
        try
        {
            await _store.RenameAsync(playlist.Id, input.Text!.Trim());
            ShowStatus(null);
        }
        catch (Exception error)
        {
            ShowStatus($"重命名歌单失败：{error.Message}");
        }
    }

    private async Task ChangeCoverAsync(UserPlaylist? playlist)
    {
        if (playlist is null) return;
        var choice = await PlaylistCoverDialog.ShowAsync(this, playlist);
        if (choice is null) return;
        try
        {
            await _store.SetCoverAsync(playlist.Id, choice.UseCollage ? choice.Tracks : null);
            ShowStatus(null);
        }
        catch (Exception error)
        {
            ShowStatus($"更新歌单封面失败：{error.Message}");
        }
    }

    private async Task DeletePlaylistAsync(UserPlaylist? playlist)
    {
        if (playlist is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var confirm = new ContentDialog
        {
            Title = UiText.Instance.Text.DeletePlaylist,
            Content = new TextBlock
            {
                Text = $"确定删除歌单「{playlist.Name}」吗？\n歌单中的歌曲和音乐库文件不会被删除。",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 380
            },
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirm.ShowAsync(owner) != ContentDialogResult.Primary) return;
        try
        {
            await _store.DeleteAsync(playlist.Id);
            ShowStatus(null);
        }
        catch (Exception error)
        {
            ShowStatus($"删除歌单失败：{error.Message}");
        }
    }

    private void PlayAll_Click(object? sender, RoutedEventArgs e)
    {
        if (DetailArtwork.Playlist is { Tracks.Count: > 0 } p) App.Services.PlaybackService.Play(p.Tracks[0], p.Tracks);
    }

    private void Back_Click(object? sender, RoutedEventArgs e) => Back();
    private void Back()
    {
        ShowPlaylist(null);
        if (_returnFocus?.Focus() != true) Filter.Focus();
        _returnFocus = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _selectedId != null) { Back(); e.Handled = true; }
        else base.OnKeyDown(e);
    }

    private void ShowStatus(string? message)
    {
        Status.Text = _store.LoadError is { } error
            ? $"歌单读取失败：{error.Message}\n原始 playlists.json 已保留，修改操作已暂停。请备份并修复文件后重新打开程序。"
            : message;
        Status.IsVisible = !string.IsNullOrWhiteSpace(Status.Text);
    }
}
