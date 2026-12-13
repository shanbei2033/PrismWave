using Avalonia.Controls;
using PrismWave.Avalonia.Controls.Home;

namespace PrismWave.Avalonia.Views.Home;

public sealed partial class HomePage : UserControl
{
    public HomePage()
    {
        InitializeComponent();
        DataContext = App.Services.Home;
        Loaded += async (_, _) => await App.Services.Home.EnterHomeAsync();
        Unloaded += (_, _) => App.Services.Home.LeaveHome();
    }

    private void TrendingBanner_OpenRequested(object? sender, EventArgs e)
    {
        App.Services.Home.SelectHomeSectionCommand.Execute(App.Services.Home.TopPlaylist);
        App.Services.Shell.NavigateCommand.Execute("TopPlaylist");
    }

    private void DailyAlbum_OpenRequested(object? sender, EventArgs e)
    {
        var home = App.Services.Home;
        if (home.DailyAlbum is not { } edition) return;
        _ = home.SelectAlbumCommand.ExecuteAsync(edition.Album);
        App.Services.Shell.NavigateCommand.Execute("AlbumDetail");
    }

    private void GenreExplorer_OpenRequested(object? sender, SectionOpenRequestedEventArgs e)
    {
        App.Services.Home.SelectHomeSectionCommand.Execute(e.Section);
        App.Services.Shell.NavigateCommand.Execute("TopPlaylist");
    }
}
