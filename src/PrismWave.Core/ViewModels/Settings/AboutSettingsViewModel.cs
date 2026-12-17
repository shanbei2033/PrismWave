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
    private readonly Action? _shutdown;
    private bool _prepared, _patchFailed, _installing;
    private int _percent;
    private CancellationTokenSource? _download;

    public AboutSettingsViewModel(ISettingsService settings, IUpdateService updates, IUiDispatcher dispatcher, Action<string>? openUrl = null, Action? shutdown = null)
    {
        _settings = settings;
        _updates = updates;
        _dispatcher = dispatcher;
        _openUrl = openUrl ?? (url => { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); });
        _shutdown = shutdown;
        CheckUpdateCommand = new AsyncRelayCommand(CheckManuallyAsync, () => !IsCheckingUpdate && _download is null && !_installing);
        DismissUpdateCommand = new AsyncRelayCommand(DismissUpdateAsync);
        DownloadUpdateCommand = new AsyncRelayCommand(UpdateAsync, () => HasUpdate && !IsCheckingUpdate && !_installing);
        CancelDownloadCommand = new RelayCommand(() => _download?.Cancel());
        FullUpdateCommand = new RelayCommand(OpenUpdate);
        _settings.SettingsChanged += (_, _) => _dispatcher.Enqueue(RefreshSettings);
    }

    public SettingsText Text => SettingsText.For(_settings.Current.Language);
    public string CurrentVersion => _updates.CurrentVersion;
    public IAsyncRelayCommand CheckUpdateCommand { get; }
    public IAsyncRelayCommand DismissUpdateCommand { get; }
    public IAsyncRelayCommand DownloadUpdateCommand { get; }
    public IRelayCommand CancelDownloadCommand { get; }
    public IRelayCommand FullUpdateCommand { get; }
    public bool IsDownloading => _download is not null;
    private bool CanPatch => HasUpdate && _result?.Patch != null && _updates is IIncrementalUpdateService && _shutdown != null;
    public bool ShowFullUpdate => CanPatch && !IsDownloading && !_installing;
    public string DownloadButtonText => !CanPatch ? Text.DownloadUpdate : _installing ? Text.StartingUpdate :
        IsDownloading ? Text.DownloadingPatch(_percent) : _prepared ? Text.RestartUpdate : Text.DownloadPatch(_result!.Patch!.Size);
    public bool IsCheckingUpdate => Volatile.Read(ref _checking) != 0;
    public bool HasUpdate => _result?.HasUpdate == true;
    public bool IsUpdateNotificationVisible { get => _notificationVisible; private set => SetProperty(ref _notificationVisible, value); }
    public string UpdateButtonText => IsCheckingUpdate ? Text.CheckingForUpdates : Text.CheckForUpdates;
    public string UpdateNotificationMessage => _patchFailed || _openFailed ? UpdateStatusText : Text.UpdateVersionSummary(_result?.LatestVersion ?? "", CurrentVersion);
    public string UpdateStatusText => _openFailed ? Text.UpdateOpenFailed : _patchFailed ? Text.PatchFailed : IsCheckingUpdate ? Text.UpdateCheckingStatus : _result?.Status switch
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
        if (IsDownloading || _installing || Interlocked.CompareExchange(ref _checking, 1, 0) != 0) return;
        _dispatcher.Enqueue(() => { _openFailed = _patchFailed = false; RefreshUpdateState(); });
        try
        {
            var result = await _updates.CheckForUpdatesAsync(cancellationToken).ConfigureAwait(false);
            _dispatcher.Enqueue(() =>
            {
                _prepared &= result.Patch != null && result.Patch == _result?.Patch;
                _result = result;
                if (!result.HasUpdate) IsUpdateNotificationVisible = false;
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
            _dispatcher.Enqueue(() =>
            {
                Interlocked.Exchange(ref _checking, 0);
                RefreshUpdateState();
            });
        }
    }

    public async Task DismissUpdateAsync()
    {
        IsUpdateNotificationVisible = false;
        if (_result?.HasUpdate == true && !string.IsNullOrWhiteSpace(_result.LatestVersion))
            await _settings.SaveAsync(_settings.Current with { IgnoredUpdateVersion = UpdateService.NormalizeVersion(_result.LatestVersion) });
    }

    private async Task UpdateAsync()
    {
        if (!HasUpdate || IsCheckingUpdate || _installing || IsDownloading) return;
        if (!CanPatch) { OpenUpdate(); return; }
        var updater = (IIncrementalUpdateService)_updates;
        _openFailed = _patchFailed = false;
        try
        {
            if (_prepared)
            {
                _installing = true;
                RefreshUpdateState();
                await updater.StartInstallerAsync(_result!, CancellationToken.None);
                _shutdown!();
                return;
            }
            using var download = new CancellationTokenSource();
            _download = download;
            _percent = 0;
            RefreshUpdateState();
            await updater.PrepareAsync(_result!, new Progress<int>(value =>
            {
                if (download != _download) return;
                _percent = value;
                OnPropertyChanged(nameof(DownloadButtonText));
            }), download.Token);
            download.Token.ThrowIfCancellationRequested();
            _prepared = true;
        }
        catch (OperationCanceledException) when (_download?.IsCancellationRequested == true) { }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
            OperationCanceledException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _patchFailed = true;
            _prepared = false;
        }
        finally
        {
            _download = null;
            _installing = false;
            RefreshUpdateState();
        }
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
            OnPropertyChanged(nameof(UpdateNotificationMessage));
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
        OnPropertyChanged(nameof(DownloadButtonText));
        OnPropertyChanged(nameof(IsDownloading));
        OnPropertyChanged(nameof(ShowFullUpdate));
        CheckUpdateCommand.NotifyCanExecuteChanged();
        DownloadUpdateCommand.NotifyCanExecuteChanged();
    }
}
