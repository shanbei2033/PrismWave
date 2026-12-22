using Avalonia.Controls;
using Avalonia.Interactivity;
using PrismWave_WinUI.ViewModels.Library;

namespace PrismWave.Avalonia.Views.Library;

public partial class TrackPropertiesPage : UserControl
{
    private readonly Action _back;
    public TrackPropertiesPage() : this(
        new TrackPropertiesViewModel(
            App.Services.Shell.PropertiesTrack
                ?? throw new InvalidOperationException("No song was selected for properties."),
            App.Services.NavidromeService),
        () => App.Services.Shell.GoBackCommand.Execute(null)) { }

    public TrackPropertiesPage(TrackPropertiesViewModel model, Action back)
    {
        InitializeComponent();
        DataContext = model;
        _back = back;
    }
    private void Back_Click(object? sender, RoutedEventArgs e) => _back();
}
