using Microsoft.UI.Xaml.Controls;
using PrismWave_WinUI.ViewModels.Settings;
using PrismWave_WinUI.Views.Dialogs;

namespace PrismWave_WinUI.Views.Settings;

public sealed partial class SettingsPage : Page
{
    private bool _updatingExperimentalToggle;
    private bool _isManualLoginDialogOpen;
    private OnlineLoginDialog? _onlineLoginDialog;
    private CancellationTokenSource? _accountInitializationCancellation;

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = App.Services.Settings;
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private async void ExperimentalFeatures_Toggled(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_updatingExperimentalToggle
            || sender is not ToggleSwitch toggle
            || DataContext is not SettingsViewModel viewModel
            || toggle.IsOn == viewModel.ExperimentalFeaturesEnabled)
        {
            return;
        }

        if (!toggle.IsOn)
        {
            await viewModel.SetExperimentalFeaturesEnabledAsync(false);
            return;
        }

        var dialog = new RiskNoticeDialog { XamlRoot = XamlRoot };
        var accepted = await dialog.ShowAsync() == ContentDialogResult.Primary;
        if (accepted)
        {
            await viewModel.SetExperimentalFeaturesEnabledAsync(true);
            return;
        }

        _updatingExperimentalToggle = true;
        toggle.IsOn = false;
        _updatingExperimentalToggle = false;
    }

    private async void ScanLogin_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_onlineLoginDialog is not null
            || sender is not Button { Tag: string providerKey }
            || DataContext is not SettingsViewModel { OnlineAccounts.IsLoginEnabled: true })
        {
            return;
        }

        var dialog = new OnlineLoginDialog(App.Services.OnlineAccountService, providerKey)
        {
            XamlRoot = XamlRoot,
        };
        _onlineLoginDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            dialog.Dispose();
            _onlineLoginDialog = null;
        }
    }

    private async void SignOut_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (sender is Button { Tag: string providerKey }
            && DataContext is SettingsViewModel viewModel)
        {
            await viewModel.OnlineAccounts.SignOutCommand.ExecuteAsync(providerKey);
        }
    }

    private async void NeteaseManualLogin_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_isManualLoginDialogOpen
            || _onlineLoginDialog is not null
            || DataContext is not SettingsViewModel viewModel
            || !viewModel.OnlineAccounts.IsLoginEnabled
            || !viewModel.OnlineAccounts.SupportsManualNeteaseLogin)
        {
            return;
        }

        _isManualLoginDialogOpen = true;
        var text = viewModel.Text;
        var input = new TextBox
        {
            PlaceholderText = text.NeteaseManualSessionPlaceholder,
            AcceptsReturn = false
        };
        var errorText = new TextBlock
        {
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 118, 118)),
            FontSize = 12,
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
            Visibility = Microsoft.UI.Xaml.Visibility.Collapsed
        };
        try
        {
            var panel = new StackPanel { Width = 380, Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = text.NeteaseManualSessionHint,
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                FontSize = 12
            });
            panel.Children.Add(input);
            panel.Children.Add(errorText);

            var dialog = new ContentDialog
            {
                Title = text.NeteaseManualSessionTitle,
                PrimaryButtonText = text.NeteaseManualSessionConnect,
                CloseButtonText = text.NeteaseManualSessionCancel,
                DefaultButton = ContentDialogButton.Primary,
                Content = panel,
                XamlRoot = XamlRoot
            };
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    errorText.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
                    var raw = input.Text?.Trim() ?? string.Empty;
                    var snapshot = await viewModel.OnlineAccounts.SignInNeteaseWithManualSessionAsync(raw);
                    if (snapshot?.State != PrismWave_WinUI.Models.OnlineProviderAuthState.Authenticated)
                    {
                        args.Cancel = true;
                        errorText.Text = string.IsNullOrWhiteSpace(snapshot?.StatusMessage)
                            ? text.NeteaseManualSessionInvalid
                            : snapshot.StatusMessage;
                        errorText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                    }
                }
                catch (Exception error)
                {
                    args.Cancel = true;
                    PrismWave_WinUI.Infrastructure.StartupLog.Write(
                        $"settings.netease.manual-login.failed: {error.GetType().Name}");
                    errorText.Text = text.NeteaseManualSessionInvalid;
                    errorText.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
                }
                finally
                {
                    deferral.Complete();
                }
            };

            await dialog.ShowAsync();
        }
        catch (Exception error)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write(
                $"settings.netease.manual-login.failed: {error.GetType().Name}");
        }
        finally
        {
            input.Text = string.Empty;
            _isManualLoginDialogOpen = false;
        }
    }

    private void SettingsPage_Unloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _accountInitializationCancellation?.Cancel();
        _accountInitializationCancellation?.Dispose();
        _accountInitializationCancellation = null;
        _onlineLoginDialog?.CancelLogin();
        _onlineLoginDialog?.Hide();
    }

    private async void SettingsPage_Loaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        _accountInitializationCancellation?.Cancel();
        _accountInitializationCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _accountInitializationCancellation = cancellation;
        try
        {
            if (DataContext is SettingsViewModel viewModel)
            {
                await viewModel.OnlineAccounts.RefreshAccountsAsync(cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_accountInitializationCancellation, cancellation))
            {
                _accountInitializationCancellation = null;
                cancellation.Dispose();
            }
        }
    }
}
