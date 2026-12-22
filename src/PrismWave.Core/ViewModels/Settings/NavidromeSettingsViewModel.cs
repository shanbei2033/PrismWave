using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Settings;

public sealed record NavidromeServerItemViewModel(
    string Id,
    string Name,
    string BaseUrl,
    string DisplayBaseUrl,
    string Username,
    bool Enabled,
    bool SyncFavorites,
    bool CacheAudio,
    bool IsConnected,
    int TrackCount,
    DateTimeOffset? LastSyncedAt,
    string? ServerVersion,
    string? Error,
    string StatusText,
    string DetailText)
{
    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    public NavidromeServerConfig ToConfig() =>
        new(Id, Name, BaseUrl, Username, Enabled, SyncFavorites, CacheAudio);
}

public sealed partial class NavidromeSettingsViewModel : ObservableObject, IDisposable
{
    private readonly INavidromeService? _navidromeService;
    private readonly ILibraryService? _libraryService;
    private readonly ISettingsService? _settingsService;
    private readonly IUiDispatcher? _dispatcher;
    private readonly SynchronizationContext? _synchronizationContext;
    private bool _isSyncing;
    private string _statusMessage = string.Empty;
    private string? _errorMessage;
    private bool _disposed;

    public NavidromeSettingsViewModel(
        INavidromeService? navidromeService,
        ILibraryService? libraryService = null,
        ISettingsService? settingsService = null,
        IUiDispatcher? dispatcher = null)
    {
        _navidromeService = navidromeService;
        _libraryService = libraryService;
        _settingsService = settingsService;
        _dispatcher = dispatcher;
        _synchronizationContext = SynchronizationContext.Current;
        if (_navidromeService is not null)
        {
            _navidromeService.ServersChanged += NavidromeService_ServersChanged;
        }

        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged += SettingsService_SettingsChanged;
        }

        Refresh();
    }

    public ObservableCollection<NavidromeServerItemViewModel> Servers { get; } = new();

    public bool IsAvailable => _navidromeService is not null;
    public bool HasServers => Servers.Count > 0;
    public bool HasEnabledServers => Servers.Any(server => server.Enabled);
    public int ServerCount => Servers.Count;
    public int EnabledServerCount => Servers.Count(server => server.Enabled);
    public int TotalTrackCount => Servers.Where(server => server.Enabled).Sum(server => server.TrackCount);
    public bool CanSyncNow => IsAvailable && HasEnabledServers && !IsSyncing;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsSyncing
    {
        get => _isSyncing;
        private set
        {
            if (SetProperty(ref _isSyncing, value))
            {
                OnPropertyChanged(nameof(CanSyncNow));
                SyncNowCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string baseUrl,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null)
        {
            return Task.FromResult(new NavidromeConnectionTestResult(false, null, null, null, "Navidrome 服务未初始化。"));
        }

        return _navidromeService.TestConnectionAsync(baseUrl, username, password, cancellationToken);
    }

    public Task<NavidromeConnectionTestResult> TestConnectionAsync(
        string serverId,
        string baseUrl,
        string username,
        string? newPassword,
        CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null)
        {
            return Task.FromResult(new NavidromeConnectionTestResult(false, null, null, null, "Navidrome 服务未初始化。"));
        }

        return _navidromeService.TestConnectionAsync(serverId, baseUrl, username, newPassword, cancellationToken);
    }

    public async Task<NavidromeServerConfig> SaveServerAsync(
        NavidromeServerConfig config,
        string? newPassword,
        CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null)
        {
            throw new InvalidOperationException("Navidrome 服务未初始化。");
        }

        ErrorMessage = null;
        var saved = await _navidromeService.SaveServerAsync(config, newPassword, cancellationToken);
        Refresh();
        await SyncAfterMutationAsync(cancellationToken);
        return saved;
    }

    [RelayCommand]
    public async Task RemoveServerAsync(string? serverId, CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null || string.IsNullOrWhiteSpace(serverId))
        {
            return;
        }

        ErrorMessage = null;
        await _navidromeService.RemoveServerAsync(serverId, cancellationToken);
        Refresh();
        await SyncAfterMutationAsync(cancellationToken);
    }

    public async Task ToggleEnabledAsync(
        string serverId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null || string.IsNullOrWhiteSpace(serverId))
        {
            return;
        }

        ErrorMessage = null;
        await _navidromeService.SetServerEnabledAsync(serverId, enabled, cancellationToken);
        Refresh();
        await SyncAfterMutationAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    public async Task SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (_navidromeService is null || IsSyncing)
        {
            return;
        }

        var text = GetText();
        IsSyncing = true;
        ErrorMessage = null;
        StatusMessage = text.NavidromeSyncing;
        try
        {
            if (_libraryService is not null)
            {
                await _libraryService.SyncNavidromeAsync(cancellationToken);
            }
            else
            {
                await _navidromeService.SyncAllAsync(ct: cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ErrorMessage = NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message);
            StartupLog.Write($"navidrome.settings.sync.failed: {OnlineProviderLogSanitizer.Describe(exception)}");
        }
        finally
        {
            IsSyncing = false;
            Refresh();
        }
    }

    public void RefreshLocalization()
    {
        Dispatch(Refresh);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_navidromeService is not null)
        {
            _navidromeService.ServersChanged -= NavidromeService_ServersChanged;
        }

        if (_settingsService is not null)
        {
            _settingsService.SettingsChanged -= SettingsService_SettingsChanged;
        }
    }

    private async Task SyncAfterMutationAsync(CancellationToken cancellationToken)
    {
        if (_navidromeService is null || IsSyncing)
        {
            return;
        }

        var text = GetText();
        IsSyncing = true;
        StatusMessage = text.NavidromeSyncing;
        try
        {
            if (_libraryService is not null)
            {
                await _libraryService.SyncNavidromeAsync(cancellationToken);
            }
            else if (_navidromeService.Servers.Any(server => server.Enabled))
            {
                await _navidromeService.SyncAllAsync(ct: cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ErrorMessage = NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message);
            StartupLog.Write($"navidrome.settings.mutation-sync.failed: {OnlineProviderLogSanitizer.Describe(exception)}");
        }
        finally
        {
            IsSyncing = false;
            Refresh();
        }
    }

    private void NavidromeService_ServersChanged(object? sender, EventArgs e) => Dispatch(Refresh);

    private void SettingsService_SettingsChanged(object? sender, EventArgs e) => Dispatch(Refresh);

    private void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        var text = GetText();
        Servers.Clear();
        if (_navidromeService is not null)
        {
            var statusesById = _navidromeService.ServerStatuses
                .ToDictionary(status => status.ServerId, StringComparer.OrdinalIgnoreCase);

            foreach (var server in _navidromeService.Servers)
            {
                statusesById.TryGetValue(server.Id, out var status);
                var displayUrl = NavidromeTrackIdentity.SanitizeUrlForLog(server.BaseUrl);
                var trackCount = status?.TrackCount ?? 0;
                var isConnected = status?.IsConnected ?? false;
                var lastSyncedAt = status?.LastSyncedAt;
                var serverVersion = status?.ServerVersion;
                var error = status?.Error;

                var statusText = !server.Enabled
                    ? text.NavidromeDisabled
                    : !string.IsNullOrWhiteSpace(error)
                        ? text.NavidromeConnectionFailed
                        : isConnected || trackCount > 0 || lastSyncedAt.HasValue
                            ? text.NavidromeSyncedTracks(trackCount)
                            : text.NavidromeWaitingSync;

                var detailParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(displayUrl))
                {
                    detailParts.Add(displayUrl);
                }

                if (!string.IsNullOrWhiteSpace(server.Username))
                {
                    detailParts.Add(server.Username);
                }

                if (lastSyncedAt is { } syncedAt)
                {
                    detailParts.Add(text.NavidromeLastSynced(syncedAt));
                }

                if (!string.IsNullOrWhiteSpace(serverVersion))
                {
                    detailParts.Add($"v{serverVersion}");
                }

                Servers.Add(new NavidromeServerItemViewModel(
                    server.Id,
                    string.IsNullOrWhiteSpace(server.Name) ? displayUrl : server.Name,
                    server.BaseUrl,
                    displayUrl,
                    server.Username,
                    server.Enabled,
                    server.SyncFavorites,
                    server.CacheAudio,
                    isConnected,
                    trackCount,
                    lastSyncedAt,
                    serverVersion,
                    error,
                    statusText,
                    string.Join(" · ", detailParts)));
            }
        }

        if (!IsSyncing)
        {
            var firstServerError = Servers.FirstOrDefault(server => server.Enabled && server.HasError)?.Error;
            ErrorMessage = firstServerError;
            StatusMessage = Servers.Count == 0
                ? text.NavidromeNoServers
                : EnabledServerCount == 0
                    ? text.NavidromeAllDisabled
                    : text.NavidromeSummary(EnabledServerCount, TotalTrackCount);
        }

        OnPropertyChanged(nameof(HasServers));
        OnPropertyChanged(nameof(HasEnabledServers));
        OnPropertyChanged(nameof(ServerCount));
        OnPropertyChanged(nameof(EnabledServerCount));
        OnPropertyChanged(nameof(TotalTrackCount));
        OnPropertyChanged(nameof(CanSyncNow));
        SyncNowCommand.NotifyCanExecuteChanged();
    }

    private SettingsText GetText() =>
        SettingsText.For(_settingsService?.Current.Language ?? "zh-CN");

    private void Dispatch(Action action)
    {
        if (_dispatcher is not null)
        {
            if (_dispatcher.HasThreadAccess)
            {
                action();
            }
            else
            {
                _dispatcher.Enqueue(action);
            }

            return;
        }

        if (_synchronizationContext is null
            || ReferenceEquals(SynchronizationContext.Current, _synchronizationContext))
        {
            action();
            return;
        }

        _synchronizationContext.Post(static state => ((Action)state!)(), action);
    }
}
