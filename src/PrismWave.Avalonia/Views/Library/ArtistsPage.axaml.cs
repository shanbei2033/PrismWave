using Avalonia.Interactivity;
using Avalonia.Controls;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Views.Library;

public partial class ArtistsPage : UserControl
{
    public ArtistsPage()
    {
        InitializeComponent();
        DataContext = App.Services.Artists;
    }

    private void Artist_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: ArtistModel artist }) return;
        App.Services.Artists.SelectArtistCommand.Execute(artist);
        App.Services.Shell.NavigateCommand.Execute("ArtistDetail");
    }

    private void Play_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: ArtistModel artist }) return;
        var songs = App.Services.LibraryService.GetArtistTracks(artist.Name);
        if (songs.Count > 0) App.Services.PlaybackService.Play(songs[0], songs);
    }

    private async void Photo_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ArtistModel artist }) await Dialogs.ArtistPhotoDialog.ShowAsync(this, artist);
    }
}
