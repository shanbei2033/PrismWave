using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Home;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Infrastructure;

internal sealed record TrackMenuActions(
    Action Play, Action AddToQueue, Action PlayNext, Func<Task> Favorite,
    Func<Task> AddToLibrary, Action ViewAlbum, Action ViewArtist,
    Action OpenLocation, Func<Task> RemoveLibrary, Func<Task> Properties,
    UserPlaylistStore Playlists, Func<Task<string?>> NewPlaylistName,
    bool IsFavorite, bool InLibrary, bool IsLocal,
    Action? RemoveQueue = null, Action? ViewPlaylists = null,
    bool IsNavidrome = false);

internal static class TrackContextMenu
{
    internal static object? Unwrap(object? item) => item switch
    {
        IndexedTrack indexed => indexed.Track,
        TrendingSongList.RecommendationItem recommendation => recommendation.Track,
        PlaybackQueueItemViewModel queued => queued.Track,
        _ => item
    };

    internal static TrackModel? ToTrack(object? item)
    {
        if (item is TrendingSongList.RecommendationItem recommendation)
            return PrismWave_WinUI.ViewModels.Home.HomeViewModel.RecommendationTrack(recommendation.Track);
        return Unwrap(item) switch
        {
            TrackModel track => track,
            HomeTrackModel home => new TrackModel($"{home.Provider}:{home.ProviderTrackId ?? home.Title}",
                $"online://{home.Provider}/{Uri.EscapeDataString(home.ProviderTrackId ?? home.Title)}",
                home.Title, home.Artist, home.Album, home.Duration, home.CoverUrl,
                IsRemote: true, Provider: home.Provider, PlaybackUrl: home.AudioUrl,
                DurationSeconds: ParseDuration(home.Duration), OnlineProviderTrackId: home.ProviderTrackId, Genre: home.Genre),
            SearchResultModel result => CreateTrackFromSearchResult(result),
            _ => null
        };
    }

    private static TrackModel CreateTrackFromSearchResult(SearchResultModel result)
    {
        if (NavidromeTrackIdentity.TryParseTrackPath(result.Source, out var serverId, out var songId))
        {
            return new TrackModel(
                NavidromeTrackIdentity.CreateTrackId(serverId, songId),
                result.Source!,
                result.Title,
                result.Artist,
                result.Album,
                result.Duration,
                result.CoverPath,
                IsRemote: true,
                Provider: NavidromeTrackIdentity.ProviderKey,
                PlaybackUrl: null,
                DurationSeconds: ParseDuration(result.Duration),
                IsFavorite: result.IsFavorite,
                OnlineProviderTrackId: result.ProviderTrackId ?? $"{serverId}:{songId}",
                Genre: result.Genre);
        }

        return new TrackModel(
            result.IsLocal
                ? result.Source ?? result.Title
                : $"{result.ProviderKey}:{result.ProviderTrackId ?? result.Source ?? result.Title}",
            result.Source ?? (result.IsLocal
                ? result.Title
                : $"online://{result.ProviderKey ?? result.Provider}/{Uri.EscapeDataString(result.ProviderTrackId ?? result.Title)}"),
            result.Title,
            result.Artist,
            result.Album,
            result.Duration,
            result.CoverPath,
            IsRemote: !result.IsLocal,
            Provider: result.ProviderKey ?? result.Provider,
            PlaybackUrl: result.PlaybackUrl,
            DurationSeconds: ParseDuration(result.Duration),
            IsFavorite: result.IsFavorite,
            OnlineProviderTrackId: result.ProviderTrackId,
            Genre: result.Genre);
    }

    private static double ParseDuration(string value) =>
        TrackDuration.ParseSeconds(value);

    public static ContextMenu Create(Control host, object source) => Create(host, source, null);

    internal static ContextMenu Create(Control host, object source, Action? removeQueue)
    {
        var track = ToTrack(source) ?? throw new ArgumentException("Not a song", nameof(source));
        var services = App.Services;
        var library = services.LibraryService;
        var current = library.Tracks.FirstOrDefault(t => UserPlaylistStore.SameTrack(t, track)) ?? track;
        var inLibrary = library.Tracks.Any(t => UserPlaylistStore.SameTrack(t, track));
        var favorite = current.IsFavorite || library.Favorites.Any(t => UserPlaylistStore.SameTrack(t, track));
        var isNavidrome = NavidromeTrackIdentity.IsNavidromeTrack(current);
        var owner = TopLevel.GetTopLevel(host) as Window;
        return Build(host, current, new TrackMenuActions(
            () => PlaySource(host, source, current),
            () => services.PlaybackService.AddToQueue(current),
            () => services.PlaybackService.PlayNext(current),
            () => library.ToggleFavoriteAsync(current),
            () => library.AddOnlineTrackAsync(current),
            () => ViewAlbum(current), () => ViewArtist(current),
            () => { if (!isNavidrome && File.Exists(current.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{current.Path}\"") { UseShellExecute = true }); },
            () => library.RemoveTrackAsync(current, deleteSourceFile: false),
            () => { services.Shell.ShowTrackProperties(current); return Task.CompletedTask; },
            services.Playlists, () => PromptPlaylistNameAsync(owner),
            favorite, inLibrary, !current.IsRemote && !isNavidrome,
            removeQueue, () => services.Shell.NavigateCommand.Execute("Playlists"),
            IsNavidrome: isNavidrome));
    }

    internal static ContextMenu Build(Control host, TrackModel track, TrackMenuActions actions)
    {
        var isNavidrome = actions.IsNavidrome || NavidromeTrackIdentity.IsNavidromeTrack(track);
        var isLocalFile = actions.IsLocal && !isNavidrome;
        var menu = new ContextMenu();
        // FluentAvalonia styles its own MenuFlyout controls, not Avalonia's
        // ContextMenu/MenuItem. Supply their native templates locally; the app
        // deliberately does not install the full FluentTheme globally.
        menu.Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());
        var owner = TopLevel.GetTopLevel(host) as Window;
        MenuItem Item(string id, string text, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Name = id, Header = text, IsEnabled = enabled, Tag = track };
            item.Click += (_, _) => { menu.Close(); Dispatcher.UIThread.Post(async () => {
                try { await action(); }
                catch (Exception ex) { await ShowErrorAsync(owner, ex.Message); }
            }); };
            return item;
        }
        MenuItem Sync(string id, string text, Action action, bool enabled = true) =>
            Item(id, text, () => { action(); return Task.CompletedTask; }, enabled);
        menu.Items.Add(Sync("PlayTrack", "立即播放", actions.Play));
        menu.Items.Add(Sync("PlayNext", "下一首播放", actions.PlayNext));
        menu.Items.Add(Sync("AddToQueue", "添加到播放队列", actions.AddToQueue));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("FavoriteTrack", actions.IsFavorite ? "从我最爱的移除" : "添加到我最爱的", actions.Favorite));
        menu.Items.Add(Item("AddToLibrary", actions.InLibrary || isLocalFile ? "已在音乐库中" : "添加到库",
            actions.AddToLibrary, !actions.InLibrary && !isLocalFile && !isNavidrome));
        var playlists = new MenuItem { Name = "AddToPlaylist", Header = "我的歌单" };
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
        if (isLocalFile) menu.Items.Add(Sync("OpenLocation", "打开文件位置", actions.OpenLocation, File.Exists(track.Path)));
        menu.Items.Add(Item("TrackProperties", "属性", actions.Properties));
        if (actions.RemoveQueue is { } remove)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Sync("RemoveFromQueue", "从播放队列移除", remove));
        }
        if (actions.InLibrary)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("RemoveFromLibrary",
                isNavidrome ? "从音乐库隐藏" : "从音乐库移除（保留文件）",
                actions.RemoveLibrary));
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
        if (source is TrendingSongList.RecommendationItem recommendation)
        {
            App.Services.Home.PlayRecommendationCommand.Execute(recommendation.Track);
            return;
        }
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
        var library = App.Services.LibraryService;
        var album = library.Albums.FirstOrDefault(a => string.Equals(a.Title, track.Album, StringComparison.OrdinalIgnoreCase) &&
            library.GetAlbumTracks(a.Id).Any(t => UserPlaylistStore.SameTrack(t, track)));
        if (album is null && NavidromeTrackIdentity.IsNavidromeTrack(track) && !string.IsNullOrWhiteSpace(track.Album))
        {
            var primary = ArtistCredits.Primary(string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist);
            album = library.Albums.FirstOrDefault(a =>
                string.Equals(a.Title, track.Album, StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(ArtistCredits.Primary(a.Artist), primary, StringComparison.OrdinalIgnoreCase)
                 || string.IsNullOrWhiteSpace(a.Artist)));
        }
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
        var primary = ArtistCredits.Primary(track.Artist);
        var artist = App.Services.LibraryService.Artists.FirstOrDefault(a => string.Equals(a.Name, primary, StringComparison.OrdinalIgnoreCase));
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

    internal static async Task<string?> PromptPlaylistNameAsync(Window? window, bool addingTrack = true)
    {
        if (window is null) return null;
        var input = new TextBox { Watermark = "歌单名称", MaxLength = 80, MinWidth = 280 };
        var dialog = new ContentDialog { Title = "新建歌单", Content = input,
            PrimaryButtonText = addingTrack ? "创建并添加" : "创建", CloseButtonText = "取消", IsPrimaryButtonEnabled = false };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        return await dialog.ShowAsync(window) == ContentDialogResult.Primary ? input.Text?.Trim() : null;
    }

    private static async Task ShowErrorAsync(Window? window, string message)
    {
        if (window is not null) await new ContentDialog { Title = "操作未完成", Content = message, CloseButtonText = "关闭" }.ShowAsync(window);
    }
}
