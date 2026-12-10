using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Home;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Infrastructure;

internal sealed record TrackMenuActions(
    Action Play, Action AddToQueue, Action PlayNext, Func<Task> Favorite,
    Func<Task> AddToLibrary, Action ViewAlbum, Action ViewArtist,
    Action OpenLocation, Func<Task> RemoveLibrary, Func<Task> Properties,
    UserPlaylistStore Playlists, Func<Task<string?>> NewPlaylistName,
    bool IsFavorite, bool InLibrary, bool IsLocal,
    Action? RemoveQueue = null, Action? ViewPlaylists = null);

internal static class TrackContextMenu
{
    internal static object? Unwrap(object? item) => item switch
    {
        IndexedTrack indexed => indexed.Track,
        TrendingSongList.RankedTrackItem ranked => ranked.Track,
        PlaybackQueueItemViewModel queued => queued.Track,
        _ => item
    };

    internal static TrackModel? ToTrack(object? item)
    {
        return Unwrap(item) switch
        {
            TrackModel track => track,
            HomeTrackModel home => new TrackModel($"{home.Provider}:{home.ProviderTrackId ?? home.Title}",
                $"online://{home.Provider}/{Uri.EscapeDataString(home.ProviderTrackId ?? home.Title)}",
                home.Title, home.Artist, home.Album, home.Duration, home.CoverUrl,
                IsRemote: true, Provider: home.Provider, PlaybackUrl: home.AudioUrl,
                DurationSeconds: ParseDuration(home.Duration), OnlineProviderTrackId: home.ProviderTrackId),
            SearchResultModel result => new TrackModel(result.IsLocal ? result.Source ?? result.Title :
                $"{result.ProviderKey}:{result.ProviderTrackId ?? result.Source ?? result.Title}",
                result.Source ?? (result.IsLocal ? result.Title :
                    $"online://{result.ProviderKey ?? result.Provider}/{Uri.EscapeDataString(result.ProviderTrackId ?? result.Title)}"),
                result.Title, result.Artist, result.Album, result.Duration, result.CoverPath,
                IsRemote: !result.IsLocal, Provider: result.ProviderKey ?? result.Provider,
                PlaybackUrl: result.PlaybackUrl, DurationSeconds: ParseDuration(result.Duration),
                IsFavorite: result.IsFavorite, OnlineProviderTrackId: result.ProviderTrackId),
            _ => null
        };
    }

    private static double ParseDuration(string value) =>
        TimeSpan.TryParseExact(value, [@"m\:ss", @"mm\:ss", @"h\:mm\:ss", @"hh\:mm\:ss"],
            System.Globalization.CultureInfo.InvariantCulture, out var time) ? time.TotalSeconds : 0;

    public static ContextMenu Create(Control host, object source) => Create(host, source, null);

    internal static ContextMenu Create(Control host, object source, Action? removeQueue)
    {
        var track = ToTrack(source) ?? throw new ArgumentException("Not a song", nameof(source));
        var services = App.Services;
        var library = services.LibraryService;
        var current = library.Tracks.FirstOrDefault(t => UserPlaylistStore.SameTrack(t, track)) ?? track;
        var inLibrary = library.Tracks.Any(t => UserPlaylistStore.SameTrack(t, track));
        var favorite = current.IsFavorite || library.Favorites.Any(t => UserPlaylistStore.SameTrack(t, track));
        var owner = TopLevel.GetTopLevel(host) as Window;
        return Build(host, current, new TrackMenuActions(
            () => PlaySource(host, source, current),
            () => services.PlaybackService.AddToQueue(current),
            () => services.PlaybackService.PlayNext(current),
            () => library.ToggleFavoriteAsync(current),
            () => library.AddOnlineTrackAsync(current),
            () => ViewAlbum(current), () => ViewArtist(current),
            () => { if (File.Exists(current.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{current.Path}\"") { UseShellExecute = true }); },
            () => library.RemoveTrackAsync(current, deleteSourceFile: false),
            () => ShowPropertiesAsync(owner, current),
            services.Playlists, () => PromptPlaylistNameAsync(owner),
            favorite, inLibrary, !current.IsRemote,
            removeQueue, () => services.Shell.NavigateCommand.Execute("Playlists")));
    }

    internal static ContextMenu Build(Control host, TrackModel track, TrackMenuActions actions)
    {
        var menu = new ContextMenu();
        MenuItem Item(string id, string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Name = id, Header = text, IsEnabled = enabled, Tag = track };
            item.Click += (_, _) => { menu.Close(); Dispatcher.UIThread.Post(async () => {
                try { await action(); }
                catch (Exception ex) { await ShowErrorAsync(TopLevel.GetTopLevel(host) as Window, ex.Message); }
            }); };
            return item;
        }
        MenuItem Sync(string id, string text, Action action, bool enabled = true) =>
            Item(id, text, () => { action(); return Task.CompletedTask; }, enabled);
        menu.Items.Add(Sync("PlayTrack", "立即播放", actions.Play));
        menu.Items.Add(Sync("PlayNext", "下一首播放", actions.PlayNext));
        menu.Items.Add(Sync("AddToQueue", "添加到播放队列", actions.AddToQueue));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("FavoriteTrack", actions.IsFavorite ? "从我喜欢的移除" : "添加到我喜欢的", actions.Favorite));
        menu.Items.Add(Item("AddToLibrary", actions.InLibrary || actions.IsLocal ? "已在音乐库中" : "添加到库",
            actions.AddToLibrary, !actions.InLibrary && !actions.IsLocal));
        var playlists = new MenuItem { Name = "AddToPlaylist", Header = "添加到歌单" };
        foreach (var playlist in actions.Playlists.Playlists)
        {
            var exists = playlist.Tracks.Any(t => UserPlaylistStore.SameTrack(t, track));
            playlists.Items.Add(Item("Playlist_" + playlist.Id, playlist.Name + (exists ? "（已添加）" : ""),
                () => actions.Playlists.AddAsync(playlist.Id, track), !exists));
        }
        if (playlists.Items.Count > 0) playlists.Items.Add(new Separator());
        playlists.Items.Add(Item("CreatePlaylist", "新建歌单并添加…", async () => {
            var name = await actions.NewPlaylistName();
            if (!string.IsNullOrWhiteSpace(name)) await actions.Playlists.CreateAsync(name, track);
        }));
        if (actions.ViewPlaylists is { } view)
            playlists.Items.Add(Sync("ViewPlaylists", "查看我的歌单", view));
        menu.Items.Add(playlists);
        menu.Items.Add(new Separator());
        menu.Items.Add(Sync("ViewAlbum", "查看专辑", actions.ViewAlbum, !string.IsNullOrWhiteSpace(track.Album)));
        menu.Items.Add(Sync("ViewArtist", "查看艺术家", actions.ViewArtist, !string.IsNullOrWhiteSpace(track.Artist)));
        if (actions.IsLocal) menu.Items.Add(Sync("OpenLocation", "打开文件位置", actions.OpenLocation, File.Exists(track.Path)));
        menu.Items.Add(Item("TrackProperties", "歌曲属性", actions.Properties));
        if (actions.RemoveQueue is { } remove)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Sync("RemoveFromQueue", "从播放队列移除", remove));
        }
        if (actions.InLibrary)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("RemoveFromLibrary", "从音乐库移除（保留文件）", actions.RemoveLibrary));
        }
        return menu;
    }

    internal static void Show(Control host, object source)
    {
        var menu = Create(host, source);
        host.ContextFlyout = null; host.ContextMenu = menu;
        menu.Open(host);
    }

    private static void PlaySource(Control host, object source, TrackModel track)
    {
        if (source is PlaybackQueueItemViewModel queued)
        {
            App.Services.Playback.PlayQueueItem(queued);
            return;
        }
        if (host.GetSelfAndVisualAncestors().OfType<Views.Home.AlbumDetailPage>().FirstOrDefault()?.DataContext
                is PrismWave_WinUI.ViewModels.Home.HomeViewModel album && Unwrap(source) is HomeTrackModel albumTrack)
        {
            album.PlaySelectedAlbumTrackCommand.Execute(albumTrack);
            return;
        }
        if (host.GetSelfAndVisualAncestors().OfType<Views.Library.LocalAlbumDetailPage>().FirstOrDefault()?.DataContext
                is PrismWave_WinUI.ViewModels.Library.AlbumsViewModel localAlbum)
        {
            localAlbum.PlayTrackCommand.Execute(track);
            return;
        }
        switch (Unwrap(source))
        {
            case HomeTrackModel home: App.Services.Home.PlayHomeTrackCommand.Execute(home); break;
            case SearchResultModel result: App.Services.Search.PlaySearchResultCommand.Execute(result); break;
            default: App.Services.PlaybackService.Play(track); break;
        }
    }

    private static void ViewAlbum(TrackModel track)
    {
        var album = App.Services.LibraryService.Albums.FirstOrDefault(a => a.Title == track.Album && a.Artist == track.Artist);
        if (album is not null)
        {
            App.Services.Albums.SelectAlbumCommand.Execute(album);
            App.Services.Shell.NavigateCommand.Execute("LocalAlbumDetail");
        }
        else
        {
            // The online album endpoint requires a genuine provider album ID, not
            // a song path. Reuse a known album; otherwise show matching search results.
            var home = App.Services.Home;
            var online = home.Albums.Append(home.SelectedAlbum).FirstOrDefault(a => a is not null &&
                string.Equals(a.Title, track.Album, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Artist, track.Artist, StringComparison.OrdinalIgnoreCase));
            if (online is not null)
            {
                _ = home.SelectAlbumCommand.ExecuteAsync(online);
                App.Services.Shell.NavigateCommand.Execute("AlbumDetail");
            }
            else
            {
                App.Services.Search.Query = $"{track.Album} {track.Artist}".Trim();
                App.Services.Search.RunSearchCommand.Execute(null);
                App.Services.Shell.NavigateCommand.Execute("Search");
            }
        }
    }

    private static void ViewArtist(TrackModel track)
    {
        var artist = App.Services.LibraryService.Artists.FirstOrDefault(a => a.Name == track.Artist);
        if (artist is not null)
        {
            App.Services.Artists.SelectArtistCommand.Execute(artist);
            App.Services.Shell.NavigateCommand.Execute("ArtistDetail");
        }
        else
        {
            App.Services.Search.Query = track.Artist;
            App.Services.Search.RunSearchCommand.Execute(null);
            App.Services.Shell.NavigateCommand.Execute("Search");
        }
    }

    internal static async Task<string?> PromptPlaylistNameAsync(Window? window)
    {
        if (window is null) return null;
        var input = new TextBox { Watermark = "歌单名称", MaxLength = 80, MinWidth = 280 };
        var dialog = new ContentDialog { Title = "新建歌单", Content = input,
            PrimaryButtonText = "创建并添加", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        return await dialog.ShowAsync(window) == ContentDialogResult.Primary ? input.Text?.Trim() : null;
    }

    internal static Control PropertiesContent(TrackModel track)
    {
        var panel = new StackPanel { Spacing = 12, MinWidth = 320, MaxWidth = 620 };
        foreach (var (label, value) in new[] {
            ("标题", track.Title), ("艺术家", track.Artist), ("专辑", track.Album),
            ("时长", track.Duration), ("来源", track.Provider), ("位置", track.Path),
            ("编码", track.Codec ?? "未知"), ("比特率", track.BitrateLabel),
            ("采样率", track.SampleRateLabel), ("声道", track.ChannelLabel), ("文件大小", track.FileSizeLabel) })
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("78,*"), ColumnSpacing = 14 };
            row.Children.Add(new TextBlock { Text = label, Opacity = .65 });
            var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1); row.Children.Add(text); panel.Children.Add(row);
        }
        return new ScrollViewer { Content = panel, MaxHeight = 430, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    internal static async Task ShowPropertiesAsync(Window? window, TrackModel track)
    {
        if (window is not null) await new ContentDialog { Title = "歌曲属性", Content = PropertiesContent(track), CloseButtonText = "关闭" }.ShowAsync(window);
    }

    private static async Task ShowErrorAsync(Window? window, string message)
    {
        if (window is not null) await new ContentDialog { Title = "操作未完成", Content = message, CloseButtonText = "关闭" }.ShowAsync(window);
    }
}
