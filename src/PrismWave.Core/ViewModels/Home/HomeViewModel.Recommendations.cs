using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave_WinUI.ViewModels.Home;

public sealed partial class HomeViewModel
{
    private readonly IMusicRecommendationService? _recommendations;
    private readonly Func<IReadOnlyList<TrackModel>>? _favorites;
    private readonly Func<IReadOnlyList<TrackModel>>? _playlists;
    private readonly ISettingsService? _settings;
    private CancellationTokenSource? _loadingBatch;
    private RecommendationBatch _batch = new([], RecommendationReason.Discover);
    private bool _homeVisible;
    private bool _refreshingCatalog;
    private bool _clearing;
    private bool _online;

    public HomeViewModel(IOnlineHomeService home, IPlaybackService playback, ICoverService? covers,
        IMusicRecommendationService recommendations, Func<IReadOnlyList<TrackModel>> favorites,
        Func<IReadOnlyList<TrackModel>> playlists, ISettingsService? settings = null) : this(home, playback, covers)
    {
        _recommendations = recommendations;
        _favorites = favorites;
        _playlists = playlists;
        _settings = settings;
        GlobalTrendingTracks.Clear();
        _online = CanQueryOnline;
        if (_settings is not null) _settings.SettingsChanged += (_, _) =>
        {
            NotifyRecommendationText();
            if (_online == CanQueryOnline) return;
            _online = CanQueryOnline;
            _loadingBatch?.Cancel();
            if (!_online) _albumRequest?.Cancel();
            if (_online && _homeVisible) _ = EnterHomeAsync();
        };
    }

    private bool CanQueryOnline => _settings is null || _settings.Current is { ExperimentalFeaturesEnabled: true, OnlineModeEnabled: true };
    private SettingsText Text => SettingsText.For(_settings?.Current.Language ?? "zh-CN");
    public IReadOnlyList<HomeTrackModel> RecommendedTracks => _batch.Tracks;
    public string RecommendationTitle => _batch.Reason == RecommendationReason.Discover ? Text.DiscoverSongs : Text.ForYou;
    public bool ShowRecommendationStatus => _batch.Tracks.Count == 0;
    public string RecommendationSubtitle => !ShowRecommendationStatus
        ? string.Empty
        : _loadingBatch is not null ? Text.RecommendationLoading : Text.RecommendationEmpty;

    public Task EnterHomeAsync()
    {
        _homeVisible = true;
        return Task.WhenAll(LoadRecommendationsAsync(), LoadDailyAlbumAsync());
    }

    public void LeaveHome()
    {
        _homeVisible = false;
        _albumRequest?.Cancel();
        _loadingBatch?.Cancel();
    }

    public void LibraryInitialized()
    {
        if (_homeVisible && _favorites?.Invoke().Count > 0) _ = LoadRecommendationsAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NextRecommendationsAsync() => LoadRecommendationsAsync(next: true);

    private async Task LoadRecommendationsAsync(bool next = false, bool refresh = false)
    {
        if (_recommendations is null || _clearing) return;
        _loadingBatch?.Cancel();
        using var load = new CancellationTokenSource();
        _loadingBatch = load;
        OnPropertyChanged(nameof(RecommendationSubtitle));
        try
        {
            // Capture UI-owned collections before leaving the dispatcher. Use canonical covers for the disk cache.
            var request = new RecommendationRequest(_homeService.TopPlaylist, _homeService.Sections.ToArray(),
                _favorites!().ToArray(), _playlists!().ToArray(), CanQueryOnline, next, refresh);
            await foreach (var batch in _recommendations.RecommendAsync(request, load.Token))
            {
                if (load.IsCancellationRequested || _loadingBatch != load) break;
                PublishBatch(batch);
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception error)
        {
            StartupLog.Write($"recommendations.load.failed: {error.GetType().Name}");
        }
        finally
        {
            if (_loadingBatch == load)
            {
                _loadingBatch = null;
                OnPropertyChanged(nameof(RecommendationSubtitle));
            }
        }
    }

    private void PublishBatch(RecommendationBatch batch)
    {
        _batch = batch with { Tracks = batch.Tracks.Select(ApplyCoverOverride).ToArray() };
        OnPropertyChanged(nameof(RecommendedTracks));
        OnPropertyChanged(nameof(ShowRecommendationStatus));
        NotifyRecommendationText();
    }

    private void NotifyRecommendationText()
    {
        OnPropertyChanged(nameof(RecommendationTitle));
        OnPropertyChanged(nameof(RecommendationSubtitle));
    }

    public async Task ClearRecommendationsAsync()
    {
        if (_recommendations is null || _clearing) return;
        _clearing = true;
        _loadingBatch?.Cancel();
        PublishBatch(new([], RecommendationReason.Discover));
        try { await _recommendations.ClearAsync(); }
        finally { _clearing = false; }
        if (_homeVisible) await LoadRecommendationsAsync();
    }

    [RelayCommand]
    private void PlayRecommendation(HomeTrackModel track)
    {
        var batch = RecommendedTracks;
        var key = RecommendationIdentity.Key(track);
        var index = batch.ToList().FindIndex(t => ReferenceEquals(t, track) || RecommendationIdentity.Key(t) == key);
        if (index < 0) return;
        var queue = batch.Select(RecommendationTrack).ToArray();
        if (_playbackService.CurrentTrack?.Id == queue[index].Id &&
            _playbackService.Queue.Select(t => t.Id).SequenceEqual(queue.Select(t => t.Id)))
        {
            if (_playbackService.IsPlaying) return;
            if (_playbackService.Status == PlaybackStatus.Paused)
            {
                _playbackService.TogglePlayPause();
                return;
            }
        }
        _playbackService.Play(queue[index], queue);
    }

    public static TrackModel RecommendationTrack(HomeTrackModel song)
    {
        var key = string.IsNullOrWhiteSpace(song.ProviderTrackId) ? RecommendationIdentity.Key(song) : song.ProviderTrackId;
        var track = ToTrack(song, $"{song.Provider}:{key}");
        return track with { Path = $"online://{song.Provider}/{Uri.EscapeDataString(key)}" };
    }
}
