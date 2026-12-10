using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Dialogs;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Views.Settings;

/// <summary>Settings with device selection, a two-state motion preference and application information.</summary>
public partial class SettingsPage : UserControl
{
    private bool _updatingExperimentalToggle;
    private bool _updatingMotionToggle;

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = App.Services?.Settings;
        RefreshMotionToggle();
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    public SettingsPage(SettingsViewModel viewModel, AboutSettingsViewModel? about = null) : this()
    {
        DataContext = viewModel;
        if (about is not null) AboutPanel.DataContext = about;
    }

    private async void ExperimentalFeatures_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingExperimentalToggle || sender is not ToggleSwitch toggle
            || DataContext is not SettingsViewModel viewModel
            || toggle.IsChecked == viewModel.ExperimentalFeaturesEnabled) return;
        if (toggle.IsChecked != true)
        {
            await viewModel.SetExperimentalFeaturesEnabledAsync(false);
            return;
        }
        if (await RiskNoticeDialog.ShowAsync(this))
        {
            await viewModel.SetExperimentalFeaturesEnabledAsync(true);
            return;
        }
        _updatingExperimentalToggle = true;
        toggle.IsChecked = false;
        _updatingExperimentalToggle = false;
    }

    private async void ScanLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string providerKey })
            await OnlineLoginDialog.ShowAsync(this, providerKey);
    }

    private async void SettingsPage_Loaded(object? sender, RoutedEventArgs e)
    {
        RefreshMotionToggle();
        MotionPreferences.Changed -= MotionPreferences_Changed;
        MotionPreferences.Changed += MotionPreferences_Changed;
        if (DataContext is not SettingsViewModel viewModel) return;
        try
        {
            await Task.WhenAll(viewModel.RefreshAudioDevicesAsync(), viewModel.OnlineAccounts.RefreshAccountsAsync());
        }
        catch (OperationCanceledException) { }
    }

    private void SettingsPage_Unloaded(object? sender, RoutedEventArgs e) =>
        MotionPreferences.Changed -= MotionPreferences_Changed;

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshMotionToggle();
        else Dispatcher.UIThread.Post(RefreshMotionToggle);
    }

    private void RefreshMotionToggle()
    {
        _updatingMotionToggle = true;
        PageMotionToggle.IsChecked = MotionPreferences.AnimationsEnabled;
        _updatingMotionToggle = false;
    }

    private void PageMotion_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (!_updatingMotionToggle && IsLoaded && sender is ToggleSwitch toggle)
            MotionPreferences.AnimationsEnabled = toggle.IsChecked == true;
    }

    private async void AudioDevice_DropDownOpened(object? sender, EventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel) await viewModel.RefreshAudioDevicesAsync();
    }
}
