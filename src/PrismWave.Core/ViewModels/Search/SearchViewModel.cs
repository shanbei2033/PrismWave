using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.ViewModels.Search;

public sealed partial class SearchViewModel : ObservableObject
{
    private const int HistoryLimit = 15;
    private readonly IOnlineSearchService _searchService;
    private readonly IPlaybackService _playbackService;
    private readonly ISettingsService _settingsService;
    private readonly ILibraryService? _libraryService;
    private string _query = string.Empty;
    private bool _isSearching;
    private string? _error;
    private int _searchRevision;
    private CancellationTokenSource? _searchCancellation;
    private string? _currentTrackId;

    private bool _hasSubmittedSearch;

    public SearchViewModel(
        IOnlineSearchService searchService,
        IPlaybackService playbackService,
        ISettingsService settingsService,
        IOnlineAccountService accountService,
        ILibraryService? libraryService = null)
    {
        _searchService = searchService;
        _playbackService = playbackService;
        _settingsService = settingsService;
        _ = accountService;
        _libraryService = libraryService;
        _playbackService.StateChanged += (_, _) => RefreshCurrentTrackState();
        foreach (var item in settingsService.Current.SearchHistory.Take(HistoryLimit))
        {
            History.Add(item);
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                OnPropertyChanged(nameof(HasQuery));
            }
        }
    }

    public ObservableCollection<string> History { get; } = new();
    public ObservableCollection<SearchDisplayItemViewModel> DisplayItems { get; } = new();

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);
    public bool HasResults => DisplayItems.Any(item => item.IsTrack);
    public bool HasHistory => History.Count > 0;
    public bool HasSubmittedSearch
    {
        get => _hasSubmittedSearch;
        private set
        {
            if (SetProperty(ref _hasSubmittedSearch, value))
            {
                OnPropertyChanged(nameof(ShowHistory));
                OnPropertyChanged(nameof(ShowNoResults));
            }
        }
    }

    public bool ShowHistory => !HasSubmittedSearch;
    public bool ShowNoResults => HasSubmittedSearch && !IsSearching && !HasResults;
    public bool IsSearching
    {
        get => _isSearching;
        private set => SetProperty(ref _isSearching, value);
    }

    public string? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(Error);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RunSearchAsync()
    {
        if (string.IsNullOrWhiteSpace(Query)) return;
        var query = Query.Trim();
        var revision = ++_searchRevision;
        using var cancellation = new CancellationTokenSource();
        var cancellationToken = cancellation.Token;
        var previous = _searchCancellation;
        _searchCancellation = cancellation;
        previous?.Cancel();

        IsSearching = true;
        HasSubmittedSearch = true;
        Error = null;
        try
        {
            await ExecuteSearchAsync(query, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (revision == _searchRevision) Error = exception.Message;
        }
        finally
        {
            if (revision == _searchRevision)
            {
                _searchCancellation = null;
                IsSearching = false;
                OnPropertyChanged(nameof(ShowNoResults));
            }
        }
    }

    private Task ExecuteSearchAsync(string query, CancellationToken cancellationToken)
    {
        DisplayItems.Clear();
        var local = AddSource("local", "本地音乐");
        var online = AddSource("online", "在线音乐");
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(ShowNoResults));

        // Start network I/O before the synchronous library scan or history persistence.
        var onlineTask = LoadSourceAsync(online, query, cancellationToken);
        var localTask = LoadSourceAsync(local, query, cancellationToken);
        return Task.WhenAll(onlineTask, localTask, AddHistoryAsync(query));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectHistoryAsync(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        Query = value;
        await RunSearchAsync();
    }

    [RelayCommand]
    private void RemoveHistory(string value)
    {
        History.Remove(value);
        OnPropertyChanged(nameof(HasHistory));
        _ = SaveHistoryAsync();
    }

    [RelayCommand]
    private void PlaySearchResult(SearchResultModel result)
    {
        var track = CreateTrack(result);
        var queue = DisplayItems
            .Where(item => item.IsTrack && item.Result is not null)
            .Select(item => CreateTrack(item.Result!))
            .ToList();
        if (queue.Count == 0)
        {
            queue.Add(track);
        }

        _playbackService.Play(track, queue);
    }

    [RelayCommand]
    private void AddToQueue(SearchResultModel result) => _playbackService.AddToQueue(CreateTrack(result));

    [RelayCommand]
    private void PlayNext(SearchResultModel result) => _playbackService.PlayNext(CreateTrack(result));

    [RelayCommand]
    private async Task ToggleFavoriteAsync(SearchResultModel result)
    {
        if (_libraryService is not null)
        {
            await _libraryService.ToggleFavoriteAsync(CreateTrack(result));
        }
    }

    [RelayCommand]
    private async Task AddToLibraryAsync(SearchResultModel result)
    {
        if (_libraryService is not null)
        {
            await _libraryService.AddOnlineTrackAsync(CreateTrack(result));
        }
    }

    private async Task AddHistoryAsync(string value)
    {
        var existing = History.FirstOrDefault(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            History.Remove(existing);
        }

        History.Insert(0, value);
        while (History.Count > HistoryLimit)
        {
            History.RemoveAt(History.Count - 1);
        }

        OnPropertyChanged(nameof(HasHistory));
        await SaveHistoryAsync();
    }

    private async Task SaveHistoryAsync()
    {
        try
        {
            await _settingsService.SaveAsync(_settingsService.Current with { SearchHistory = History.ToList() });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // History is optional: a full or read-only disk must not disable searching.
            StartupLog.Write("search.history.save.failed", error);
        }
    }

    private SearchSourceState AddSource(string key, string title)
    {
        var header = SearchDisplayItemViewModel.CreateHeader(key, title);
        var status = SearchDisplayItemViewModel.CreateStatus(key, "正在搜索…");
        DisplayItems.Add(header);
        DisplayItems.Add(status);
        return new SearchSourceState(header, status);
    }

    private async Task LoadSourceAsync(
        SearchSourceState source,
        string query,
        CancellationToken cancellationToken)
    {
        var key = source.Header.SourceKey;
        try
        {
            if (key == "local")
            {
                var results = await _searchService.SearchLocalAsync(query, cancellationToken);
                if (cancellationToken.IsCancellationRequested) return;
                ApplySnapshot(source, results);
            }
            else
            {
                await foreach (var snapshot in _searchService.SearchOnlineBatchesAsync(query, cancellationToken))
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    ApplySnapshot(source, snapshot);
                }
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                DisplayItems.Remove(source.Status);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (cancellationToken.IsCancellationRequested) return;
            DisplayItems[DisplayItems.IndexOf(source.Status)] = SearchDisplayItemViewModel.CreateStatus(
                key, FriendlySourceError(key, exception), true);
        }
    }

    private void ApplySnapshot(SearchSourceState source, IReadOnlyList<SearchResultModel> results)
    {
        // The local group can finish between online batches, shifting both boundaries.
        var start = DisplayItems.IndexOf(source.Header) + 1;
        var end = DisplayItems.IndexOf(source.Status);
        var hadResults = HasResults;
        for (var i = 0; i < results.Count; i++)
        {
            var target = start + i;
            var result = results[i];
            var existing = target;
            while (existing < end && DisplayItems[existing].Result != result)
            {
                existing++;
            }

            if (existing < end)
            {
                if (existing != target) DisplayItems.Move(existing, target);
                continue;
            }

            var item = SearchDisplayItemViewModel.CreateTrack(source.Header.SourceKey, result);
            item.IsCurrent = string.Equals(CreateTrack(result).Id, _playbackService.CurrentTrack?.Id, StringComparison.Ordinal);
            DisplayItems.Insert(target, item);
            end++;
        }

        while (end > start + results.Count)
        {
            DisplayItems.RemoveAt(--end);
        }

        if (hadResults != HasResults)
        {
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(ShowNoResults));
        }
    }

    private static TrackModel CreateTrack(SearchResultModel result)
    {
        var source = result.Source ?? (result.IsLocal
            ? result.Title
            : $"online://{result.ProviderKey ?? result.Provider}/{Uri.EscapeDataString(result.ProviderTrackId ?? result.Title)}");
        return new TrackModel(
            result.IsLocal ? source : $"{result.ProviderKey}:{result.ProviderTrackId ?? source}",
            source,
            result.Title,
            result.Artist,
            result.Album,
            result.Duration,
            result.CoverPath,
            !result.IsLocal,
            result.ProviderKey ?? result.Provider,
            result.IsLocal ? null : result.PlaybackUrl,
            DurationSeconds: ParseDuration(result.Duration),
            IsFavorite: result.IsFavorite,
            OnlineProviderTrackId: result.ProviderTrackId,
            Genre: result.Genre);
    }

    private static double ParseDuration(string value) =>
        TrackDuration.ParseSeconds(value);

    private static string FriendlySourceError(string source, Exception exception) => source switch
    {
        "netease" => $"网易云音乐暂时不可用：{exception.Message}",
        "qq" => $"QQ音乐暂时不可用：{exception.Message}",
        "online" => $"在线音乐暂时不可用：{exception.Message}",
        _ => $"本地音乐搜索失败：{exception.Message}"
    };

    private void RefreshCurrentTrackState()
    {
        var currentTrackId = _playbackService.CurrentTrack?.Id;
        if (string.Equals(_currentTrackId, currentTrackId, StringComparison.Ordinal))
        {
            return;
        }

        _currentTrackId = currentTrackId;
        foreach (var item in DisplayItems.Where(item => item.IsTrack && item.Result is not null))
        {
            item.IsCurrent = string.Equals(CreateTrack(item.Result!).Id, currentTrackId, StringComparison.Ordinal);
        }
    }

    private sealed record SearchSourceState(SearchDisplayItemViewModel Header, SearchDisplayItemViewModel Status);
}
