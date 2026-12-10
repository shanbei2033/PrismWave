using PrismWave.Avalonia.Infrastructure;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Views.Home;

public sealed partial class TopPlaylistPage : UserControl
{
    public TopPlaylistPage()
    {
        InitializeComponent();
        TrackListInteraction.Attach(TracksList, item => { if (item is HomeTrackModel track) App.Services.Home.PlayHomeTrackCommand.Execute(track); });
        DataContext = App.Services.Home;
    }

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        App.Services.Shell.GoBackCommand.Execute(null);
    }

    private void TracksList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox listBox)
        {
            return;
        }

        var track = listBox.SelectedItem as HomeTrackModel;
        listBox.SelectedIndex = -1;
        if (track is not null)
        {
            App.Services.Home.PlayHomeTrackCommand.Execute(track);
        }
    }
}
