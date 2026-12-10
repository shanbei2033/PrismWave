using Avalonia.Controls;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Views.Settings;

public partial class AboutSettingsPanel : UserControl
{
    public AboutSettingsPanel()
    {
        InitializeComponent();
        DataContext = App.Services?.About;
    }

    public AboutSettingsPanel(AboutSettingsViewModel viewModel) : this() => DataContext = viewModel;
}
