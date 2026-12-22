using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;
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
    private bool _isManualLoginDialogOpen;
    private bool _isNavidromeDialogOpen;
    private int _lastTab;
    private CancellationTokenSource? _tabMotion;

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

    private async void NeteaseManualLogin_Click(object? sender, RoutedEventArgs e)
    {
        if (_isManualLoginDialogOpen
            || DataContext is not SettingsViewModel viewModel
            || !viewModel.OnlineAccounts.IsLoginEnabled
            || !viewModel.OnlineAccounts.SupportsManualNeteaseLogin
            || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        _isManualLoginDialogOpen = true;
        var text = viewModel.Text;
        var input = new TextBox
        {
            Watermark = text.NeteaseManualSessionPlaceholder,
            AcceptsReturn = false
        };
        var errorText = new TextBlock
        {
            Foreground = SolidColorBrush.Parse("#FF8C9B"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        try
        {
            var dialog = new global::FluentAvalonia.UI.Controls.ContentDialog
            {
                Title = text.NeteaseManualSessionTitle,
                PrimaryButtonText = text.NeteaseManualSessionConnect,
                CloseButtonText = text.NeteaseManualSessionCancel,
                DefaultButton = global::FluentAvalonia.UI.Controls.ContentDialogButton.Primary,
                Content = new StackPanel
                {
                    Width = 380,
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock { Text = text.NeteaseManualSessionHint, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                        input,
                        errorText
                    }
                }
            };
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    errorText.IsVisible = false;
                    var raw = input.Text?.Trim() ?? string.Empty;
                    var snapshot = await viewModel.OnlineAccounts.SignInNeteaseWithManualSessionAsync(raw);
                    if (snapshot?.State != PrismWave_WinUI.Models.OnlineProviderAuthState.Authenticated)
                    {
                        args.Cancel = true;
                        errorText.Text = string.IsNullOrWhiteSpace(snapshot?.StatusMessage)
                            ? text.NeteaseManualSessionInvalid
                            : snapshot.StatusMessage;
                        errorText.IsVisible = true;
                    }
                }
                catch (Exception error)
                {
                    args.Cancel = true;
                    PrismWave_WinUI.Infrastructure.StartupLog.Write(
                        $"settings.netease.manual-login.failed: {error.GetType().Name}");
                    errorText.Text = text.NeteaseManualSessionInvalid;
                    errorText.IsVisible = true;
                }
                finally
                {
                    deferral.Complete();
                }
            };

            await dialog.ShowAsync(topLevel);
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

    private async void SettingsPage_Loaded(object? sender, RoutedEventArgs e)
    {
        RenderSources();
        if (App.Services is { } services) services.PlaybackService.StateChanged += UpdatePlayingSource;
        UpdatePlayingSource(null, EventArgs.Empty);
        _lastTab = SettingsTabs.SelectedIndex;
        SettingsTabs.SelectionChanged += SettingsTabs_SelectionChanged;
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

    private void SettingsPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        if (App.Services is { } services) services.PlaybackService.StateChanged -= UpdatePlayingSource;
        CancelSourceChecks();
        SettingsTabs.SelectionChanged -= SettingsTabs_SelectionChanged;
        _tabMotion?.Cancel();
        MotionPreferences.Changed -= MotionPreferences_Changed;
    }

    private async void SettingsTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != SettingsTabs || SettingsTabs.SelectedItem is not TabItem { Content: Control body }) return;
        var index = SettingsTabs.SelectedIndex;
        var direction = Math.Sign(index - _lastTab);
        _lastTab = index;
        _tabMotion?.Cancel();
        if (!MotionPreferences.AnimationsEnabled || direction == 0) return;

        using var motion = new CancellationTokenSource();
        _tabMotion = motion;
        body.RenderTransform ??= new TranslateTransform();
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(220),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Backward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters =
                    { new Setter(OpacityProperty, .25), new Setter(TranslateTransform.XProperty, 16d * direction) } },
                new KeyFrame { Cue = new Cue(1), Setters =
                    { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.XProperty, 0d) } }
            }
        };
        try { await animation.RunAsync(body, motion.Token); }
        catch (OperationCanceledException) when (motion.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_tabMotion, motion)) _tabMotion = null; }
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RefreshMotionToggle();
        else Dispatcher.UIThread.Post(RefreshMotionToggle);
    }

    private void RefreshMotionToggle()
    {
        if (!MotionPreferences.AnimationsEnabled) _tabMotion?.Cancel();
        _updatingMotionToggle = true;
        PageMotionToggle.IsChecked = MotionPreferences.AnimationsEnabled;
        _updatingMotionToggle = false;
    }

    private void PageMotion_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (!_updatingMotionToggle && IsLoaded && sender is ToggleSwitch toggle)
            MotionPreferences.AnimationsEnabled = toggle.IsChecked == true;
    }

    private void PlaybackLayoutChanged(object? sender, SizeChangedEventArgs e)
    {
        // Leave room for the 320 DIP device selector and the ten EQ bands.
        var wide = e.NewSize.Width >= 920;
        Grid.SetColumn(EqualizerPanel, wide ? 1 : 0);
        Grid.SetRow(EqualizerPanel, wide ? 0 : 1);
        EqualizerPanel.Margin = wide ? new global::Avalonia.Thickness(14, 0, 0, 0)
                                     : new global::Avalonia.Thickness(0, 14, 0, 0);
    }

    private async void AudioDevice_DropDownOpened(object? sender, EventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel) await viewModel.RefreshAudioDevicesAsync();
    }

    private async void NavidromeAddServer_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNavidromeDialogOpen || DataContext is not SettingsViewModel viewModel || !viewModel.Navidrome.IsAvailable)
        {
            return;
        }

        _isNavidromeDialogOpen = true;
        try
        {
            await Views.Library.Dialogs.NavidromeServerDialog.ShowAsync(this, viewModel.Navidrome);
        }
        finally
        {
            _isNavidromeDialogOpen = false;
        }
    }

    private async void NavidromeEditServer_Click(object? sender, RoutedEventArgs e)
    {
        if (_isNavidromeDialogOpen
            || sender is not Button { Tag: NavidromeServerItemViewModel item }
            || DataContext is not SettingsViewModel viewModel
            || !viewModel.Navidrome.IsAvailable)
        {
            return;
        }

        _isNavidromeDialogOpen = true;
        try
        {
            await Views.Library.Dialogs.NavidromeServerDialog.ShowAsync(this, viewModel.Navidrome, item.ToConfig());
        }
        finally
        {
            _isNavidromeDialogOpen = false;
        }
    }

    private async void NavidromeServerEnabled_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { Tag: NavidromeServerItemViewModel item } toggle
            || DataContext is not SettingsViewModel viewModel)
        {
            return;
        }

        var enabled = toggle.IsChecked == true;
        if (enabled == item.Enabled)
        {
            return;
        }

        toggle.IsEnabled = false;
        try
        {
            await viewModel.Navidrome.ToggleEnabledAsync(item.Id, enabled);
        }
        catch (Exception error)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write(
                $"settings.navidrome.toggle.failed: {error.GetType().Name}");
            toggle.IsChecked = item.Enabled;
        }
        finally
        {
            toggle.IsEnabled = true;
        }
    }
}
