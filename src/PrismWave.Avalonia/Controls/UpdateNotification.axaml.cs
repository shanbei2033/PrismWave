using Avalonia.Controls;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Controls;

public partial class UpdateNotification : UserControl
{
    public UpdateNotification()
    {
        InitializeComponent();
        DataContext = App.Services?.About;
    }

    public UpdateNotification(AboutSettingsViewModel viewModel) : this() => DataContext = viewModel;
}
