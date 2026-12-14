using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using PrismWave_WinUI.Services.Implementations;
using Avalonia.Interactivity;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Library;

namespace PrismWave.Avalonia.Views.Library;

public partial class AlbumsPage : UserControl
{
    private readonly Action _navigateToAlbum;
    private AlbumsViewModel Vm => (AlbumsViewModel)DataContext!;

    public AlbumsPage() : this(App.Services.Albums,
        () => App.Services.Shell.NavigateCommand.Execute("LocalAlbumDetail"))
    {
    }

    internal AlbumsPage(AlbumsViewModel viewModel, Action navigateToAlbum)
    {
        InitializeComponent();
        DataContext = viewModel;
        _navigateToAlbum = navigateToAlbum;
    }

    private void Album_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AlbumModel album)
        {
            Vm.SelectAlbumCommand.Execute(album);
            _navigateToAlbum();
            e.Handled = true;
        }
    }

    private void PlayAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AlbumModel album)
        {
            App.Services.Albums.PlayAlbumCommand.Execute(album);
        }
    }

    private void AddAlbumToQueue_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AlbumModel album)
        {
            App.Services.Albums.AddAlbumToQueueCommand.Execute(album);
        }
    }

    private void FavoriteAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AlbumModel album)
        {
            App.Services.Albums.ToggleAlbumFavoriteCommand.Execute(album);
        }
    }

    private async void RenameAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not AlbumModel album || TopLevel.GetTopLevel(this) is not Window owner) return;
        var services = App.Services;
        var tracks = services.LibraryService.GetAlbumTracks(album.Id);
        var local = tracks.Count(t => !t.IsRemote);
        var input = new TextBox { Text = album.Title, MaxLength = 255, MinWidth = 300, Watermark = "专辑名称" };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 370,
            Text = string.Join("\n", new[] {
                local > 0 ? $"将修改 {local} 个本地音频文件的专辑标签。文件名和位置保持不变。" : null,
                local < tracks.Count ? $"{tracks.Count - local} 首在线歌曲仅更新本机库中的专辑信息。" : null
            }.OfType<string>()) };
        var dialog = new ContentDialog { Title = "重命名专辑", PrimaryButtonText = "保存", CloseButtonText = "取消",
            Content = new StackPanel { Spacing = 12, Children = { input, note } }, IsPrimaryButtonEnabled = false };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text) && input.Text.Trim() != album.Title;
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        if (await dialog.ShowAsync(owner) != ContentDialogResult.Primary) return;
        var title = input.Text!.Trim();
        var paths = tracks.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var renamed = false;
        try
        {
            IsEnabled = false;
            if (!paths.SetEquals(services.LibraryService.GetAlbumTracks(album.Id).Select(t => t.Path)))
                throw new InvalidOperationException("曲目已变化，请重新选择专辑。");
            await services.LibraryService.RenameAlbumAsync(album, title);
            renamed = true;
            if (services.PlaybackService is PlaybackService player) player.UpdateAlbum(paths, title);
            await services.Playlists.UpdateAlbumAsync(paths, title);
        }
        catch (Exception error)
        {
            await new ContentDialog { Title = renamed ? "专辑已改名，歌单同步失败" : "专辑重命名失败",
                Content = new TextBlock { Text = error.Message, MaxWidth = 380, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = "关闭" }.ShowAsync(owner);
        }
        finally { IsEnabled = true; }
    }

    private void ViewAlbumArtist_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is AlbumModel album && !string.IsNullOrEmpty(album.Artist))
        {
            var artists = App.Services.Artists;
            var primary = ArtistCredits.Primary(album.Artist);
            var artist = artists.Artists.FirstOrDefault(a =>
                string.Equals(a.Name, primary, StringComparison.OrdinalIgnoreCase));
            artist ??= App.Services.LibraryService.GetAlbumTracks(album.Id)
                .Select(t => ArtistCredits.Primary(t.Artist))
                .Select(name => artists.Artists.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(a => a != null);
            if (artist is not null)
            {
                artists.SelectArtistCommand.Execute(artist);
                App.Services.Shell.NavigateCommand.Execute("ArtistDetail");
            }
        }
    }
}
