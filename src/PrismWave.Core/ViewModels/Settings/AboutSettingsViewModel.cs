using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Settings;

/// <summary>Owns both the About page and the non-modal startup reminder.</summary>
public sealed class AboutSettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IUpdateService _updates;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _openUrl;
    private int _startupStarted;
    private int _checking;
    private UpdateCheckResult? _result;
    private bool _notificationVisible;
    private bool _openFailed;

    public AboutSettingsViewModel(ISettingsService settings, IUpdateService updates, IUiDispatcher dispatcher, Action<string>? openUrl = null)
    {
        _settings = settings;
        _updates = updates;
        _dispatcher = dispatcher;
        _openUrl = openUrl ?? (url => { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); });
        CheckUpdateCommand = new AsyncRelayCommand(CheckManuallyAsync, () => !IsCheckingUpdate);
        DismissUpdateCommand = new AsyncRelayCommand(DismissUpdateAsync);
        DownloadUpdateCommand = new RelayCommand(OpenUpdate, () => HasUpdate);
        _settings.SettingsChanged += (_, _) => _dispatcher.Enqueue(RefreshSettings);
    }

    public SettingsText Text => SettingsText.For(_settings.Current.Language);
    public string CurrentVersion => _updates.CurrentVersion;
    public IAsyncRelayCommand CheckUpdateCommand { get; }
    public IAsyncRelayCommand DismissUpdateCommand { get; }
    public IRelayCommand DownloadUpdateCommand { get; }
    public bool IsCheckingUpdate => Volatile.Read(ref _checking) != 0;
    public bool HasUpdate => _result?.HasUpdate == true;
    public bool IsUpdateNotificationVisible { get => _notificationVisible; private set => SetProperty(ref _notificationVisible, value); }
    public string UpdateButtonText => IsCheckingUpdate ? Text.CheckingForUpdates : Text.CheckForUpdates;
    public string UpdateNotificationMessage => Text.UpdateVersionSummary(_result?.LatestVersion ?? "", CurrentVersion);
    public string UpdateStatusText => _openFailed ? Text.UpdateOpenFailed : IsCheckingUpdate ? Text.UpdateCheckingStatus : _result?.Status switch
    {
        UpdateCheckStatus.UpdateAvailable => Text.NewVersionAvailable(_result.LatestVersion!),
        UpdateCheckStatus.UpToDate => Text.UpdateUpToDate,
        UpdateCheckStatus.Failed => Text.UpdateFailed,
        _ => Text.UpdateNotChecked
    };
    public bool AutoCheckUpdate
    {
        get => _settings.Current.AutoCheckUpdate;
        set
        {
            if (value == AutoCheckUpdate) return;
            _ = _settings.SaveAsync(_settings.Current with { AutoCheckUpdate = value });
            if (!value) IsUpdateNotificationVisible = false;
            OnPropertyChanged();
        }
    }

    public async Task CheckAtStartupAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _startupStarted, 1) != 0 || !AutoCheckUpdate) return;
        await CheckAsync(automatic: true, cancellationToken);
    }

    public Task CheckManuallyAsync() => CheckAsync(automatic: false, CancellationToken.None);

    private async Task CheckAsync(bool automatic, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _checking, 1, 0) != 0) return;
        _dispatcher.Enqueue(() => { _openFailed = false; RefreshUpdateState(); });
        try
        {
            var result = await _updates.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
            _dispatcher.Enqueue(() =>
            {
                _result = result;
                // Manual checks deliberately bypass a dismissed-version preference, but
                // keep their result on the About page rather than interrupting the user.
                if (automatic && AutoCheckUpdate && result.HasUpdate &&
                    !string.Equals(UpdateService.NormalizeVersion(result.LatestVersion!),
                        UpdateService.NormalizeVersion(_settings.Current.IgnoredUpdateVersion ?? ""), StringComparison.OrdinalIgnoreCase))
                    IsUpdateNotificationVisible = true;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
            _dispatcher.Enqueue(RefreshUpdateState);
        }
    }

    public async Task DismissUpdateAsync()
    {
        IsUpdateNotificationVisible = false;
        if (_result?.HasUpdate == true && !string.IsNullOrWhiteSpace(_result.LatestVersion))
            await _settings.SaveAsync(_settings.Current with { IgnoredUpdateVersion = UpdateService.NormalizeVersion(_result.LatestVersion) });
    }

    private void OpenUpdate()
    {
        if (!HasUpdate) return;
        var url = _result?.DownloadUrl ?? _result?.ReleaseNotesUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try { _openUrl(url); }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            _openFailed = true;
            OnPropertyChanged(nameof(UpdateStatusText));
        }
    }

    private void RefreshSettings()
    {
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(AutoCheckUpdate));
        if (!AutoCheckUpdate) IsUpdateNotificationVisible = false;
        RefreshUpdateState();
    }

    private void RefreshUpdateState()
    {
        OnPropertyChanged(nameof(IsCheckingUpdate));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateButtonText));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(UpdateNotificationMessage));
        CheckUpdateCommand.NotifyCanExecuteChanged();
        DownloadUpdateCommand.NotifyCanExecuteChanged();
    }
}
