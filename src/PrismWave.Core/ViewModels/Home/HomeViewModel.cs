using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave_WinUI.ViewModels.Home;

public sealed partial class HomeViewModel : ObservableObject
{
    private const int MaxCoverRescueConcurrency = 4;
    private const int MaxCoverRescuesPerCatalog = 48;

    private readonly IOnlineHomeService _homeService;
    private readonly IPlaybackService _playbackService;
    private readonly ICoverService? _coverService;
    private readonly SynchronizationContext? _synchronizationContext = SynchronizationContext.Current;
    private readonly Dictionary<TrackCoverKey, string> _coverOverrides = new();
    private readonly HashSet<TrackCoverKey> _attemptedCoverRescues = new();
    private readonly SemaphoreSlim _coverRescueGate = new(MaxCoverRescueConcurrency, MaxCoverRescueConcurrency);
    private readonly object _headlessCoverUpdateGate = new();
    private CancellationTokenSource? _coverRescueCts;
    private HomeSectionModel? _sourceTop;
    private IReadOnlyList<HomeSectionModel>? _sourceSections;
    private IReadOnlyList<AlbumModel>? _sourceAlbums;
    private HomeSectionModel _topPlaylist = new("daily-top-100", "Trending", string.Empty, Array.Empty<HomeTrackModel>());
    private HomeSectionModel _selectedPlaylist = new("daily-top-100", "Trending", string.Empty, Array.Empty<HomeTrackModel>());
    private HomeSectionModel _editorialSection = EmptyEditorialSection();
    private string _generatedAt = string.Empty;
    private string _recommendationsStatus = string.Empty;
    private bool _isRefreshing;
    private AlbumModel? _selectedAlbum;
    private bool _isAlbumLoading;
    private string? _albumError;
    private int _albumLoadRevision;
    private string? _bannerBackdrop;

    public HomeViewModel(
        IOnlineHomeService homeService,
        IPlaybackService playbackService,
        ICoverService? coverService = null)
    {
        _homeService = homeService;
        _playbackService = playbackService;
        _coverService = coverService;
        _homeService.HomeChanged += (_, _) =>
        {
            RefreshFromService();
            if (_homeVisible && !_homeService.IsRefreshing && !_refreshingCatalog)
                _ = LoadRecommendationsAsync();
        };
        _playbackService.StateChanged += (_, _) => SynchronizeCurrentTrackCover();
        if (_coverService is not null)
        {
            _coverService.CoverChanged += CoverService_CoverChanged;
        }

        RefreshFromService();
    }

    public HomeSectionModel TopPlaylist
    {
        get => _topPlaylist;
        private set => SetProperty(ref _topPlaylist, value);
    }

    public HomeSectionModel EditorialSection
    {
        get => _editorialSection;
        private set => SetProperty(ref _editorialSection, value);
    }

    public HomeSectionModel SelectedPlaylist
    {
        get => _selectedPlaylist;
        private set => SetProperty(ref _selectedPlaylist, value);
    }

    public ObservableCollection<HomeSectionModel> Sections { get; } = new();
    public ObservableCollection<HomeTrackModel> GlobalTrendingTracks { get; } = new();
    public ObservableCollection<HomeSectionModel> ChannelSections { get; } = new();
    public ObservableCollection<HomeSectionModel> GenreSections { get; } = new();
    public ObservableCollection<AlbumModel> Albums { get; } = new();
    public ObservableCollection<HomeTrackModel> BannerTracks { get; } = new();
    public string? BannerBackdrop
    {
        get => _bannerBackdrop;
        private set => SetProperty(ref _bannerBackdrop, value);
    }
    public string GeneratedAt
    {
        get => _generatedAt;
        private set => SetProperty(ref _generatedAt, value);
    }

    public string RecommendationsStatus
    {
        get => _recommendationsStatus;
        private set => SetProperty(ref _recommendationsStatus, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    public AlbumModel? SelectedAlbum
    {
        get => _selectedAlbum;
        private set => SetProperty(ref _selectedAlbum, value);
    }

    public ObservableCollection<HomeTrackModel> SelectedAlbumTracks { get; } = new();
    public bool IsAlbumLoading
    {
        get => _isAlbumLoading;
        private set => SetProperty(ref _isAlbumLoading, value);
    }

    public string? AlbumError
    {
        get => _albumError;
        private set
        {
            if (SetProperty(ref _albumError, value))
            {
                OnPropertyChanged(nameof(HasAlbumError));
            }
        }
    }

    public bool HasAlbumError => !string.IsNullOrWhiteSpace(AlbumError);

    [RelayCommand]
    private void PlayHomeTrack(HomeTrackModel track)
    {
        var section = SelectedPlaylist.Tracks.Any(item => ReferenceEquals(item, track))
            ? SelectedPlaylist
            : Sections.FirstOrDefault(candidate =>
                candidate.Tracks.Any(item => ReferenceEquals(item, track)))
              ?? (SelectedPlaylist.Tracks.Contains(track) ? SelectedPlaylist : null)
              ?? Sections.FirstOrDefault(candidate => candidate.Tracks.Contains(track));
        var source = (section?.Tracks ?? TopPlaylist.Tracks).ToList();
        var selectedIndex = source.FindIndex(item =>
            ReferenceEquals(item, track) || item.Equals(track));
        if (selectedIndex < 0)
        {
            source.Insert(0, track);
            selectedIndex = 0;
        }

        var idPrefix = section is null ? "top" : $"section-{section.Id}";
        var queue = source
            .Select((item, index) => ToTrack(item, $"{idPrefix}-{index}"))
            .ToList();
        var selectedTrack = queue[selectedIndex];
        if (_playbackService.CurrentTrack?.Id == selectedTrack.Id)
        {
            if (_playbackService.IsPlaying)
            {
                return;
            }

            if (_playbackService.Status == PlaybackStatus.Paused)
            {
                _playbackService.TogglePlayPause();
                return;
            }
        }

        _playbackService.Play(selectedTrack, queue);
    }

    [RelayCommand]
    private void PlayTopPlaylist()
    {
        var queue = TopPlaylist.Tracks
            .Select((track, index) => ToTrack(track, $"top-{index}"))
            .ToList();

        if (queue.Count > 0)
        {
            _playbackService.Play(queue[0], queue);
        }
    }

    [RelayCommand]
    private void SelectHomeSection(HomeSectionModel section)
    {
        SelectedPlaylist = section;
    }

    [RelayCommand]
    private void PlaySelectedPlaylist()
    {
        var queue = SelectedPlaylist.Tracks
            .Select((track, index) => ToTrack(track, $"section-{SelectedPlaylist.Id}-{index}"))
            .ToList();

        if (queue.Count > 0)
        {
            _playbackService.Play(queue[0], queue);
        }
    }

    [RelayCommand]
    private async Task RefreshHomeAsync()
    {
        _attemptedCoverRescues.Clear();
        _refreshingCatalog = true;
        try { await _homeService.RefreshAsync(force: true); }
        finally { _refreshingCatalog = false; }
        if (_homeVisible) await Task.WhenAll(LoadRecommendationsAsync(refresh: true), LoadDailyAlbumAsync());
    }

    [RelayCommand]
    private async Task SelectAlbumAsync(AlbumModel album)
    {
        var revision = ++_albumLoadRevision;
        SelectedAlbum = album;
        SelectedAlbumTracks.Clear();
        IsAlbumLoading = true;
        AlbumError = null;
        try
        {
            var tracks = DailyAlbum is { } edition && edition.Album.Id == album.Id
                ? edition.Tracks : await _homeService.LoadAlbumTracksAsync(album.Id);
            if (revision != _albumLoadRevision) return;
            foreach (var track in tracks) SelectedAlbumTracks.Add(ApplyCoverOverride(track));
            if (tracks.Count == 0) AlbumError = "No album tracks are currently available.";
            else ScheduleCoverRescueForTracks(SelectedAlbumTracks, resetCatalogRun: false);
        }
        catch (Exception error)
        {
            if (revision == _albumLoadRevision) AlbumError = error.Message;
        }
        finally
        {
            if (revision == _albumLoadRevision) IsAlbumLoading = false;
        }
    }

    [RelayCommand]
    private void PlaySelectedAlbumTrack(HomeTrackModel track)
    {
        var index = SelectedAlbumTracks.IndexOf(track);
        if (index >= 0) PlayAlbumTracks(SelectedAlbum?.Id, SelectedAlbumTracks, index);
    }

    [RelayCommand]
    private void PlaySelectedAlbum()
    {
        PlayAlbumTracks(SelectedAlbum?.Id, SelectedAlbumTracks);
    }

    private void PlayAlbumTracks(string? albumId, IEnumerable<HomeTrackModel> tracks, int startIndex = 0)
    {
        var queue = tracks
            .Select((track, index) => ToTrack(ApplyCoverOverride(track), $"album-{albumId}-{index}"))
            .ToList();
        if (startIndex >= 0 && startIndex < queue.Count)
            _playbackService.Play(queue[startIndex], queue);
    }

    private void RefreshFromService()
    {
        GeneratedAt = $"Generated {_homeService.GeneratedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC";
        IsRefreshing = _homeService.IsRefreshing;
        RecommendationsStatus = _homeService.RecommendationsUnavailable
            ? $"Recommendations unavailable{FormatError(_homeService.Error)}"
            : _homeService.RecommendationsPendingGeneration
                ? $"Today is not generated yet · {_homeService.SourceDescription}"
                : $"Schema 8 · {_homeService.SourceDescription}";

        if (ReferenceEquals(_sourceTop, _homeService.TopPlaylist) && ReferenceEquals(_sourceSections, _homeService.Sections)
            && ReferenceEquals(_sourceAlbums, _homeService.Albums)) return;
        _sourceTop = _homeService.TopPlaylist;
        _sourceSections = _homeService.Sections;
        _sourceAlbums = _homeService.Albums;
        var selectedPlaylistId = SelectedPlaylist.Id;
        TopPlaylist = ApplyCoverOverrides(_sourceTop);
        Sections.Clear();
        foreach (var section in _homeService.Sections)
        {
            Sections.Add(ApplyCoverOverrides(section));
        }
        SelectedPlaylist = selectedPlaylistId.Equals(TopPlaylist.Id, StringComparison.OrdinalIgnoreCase)
            ? TopPlaylist
            : Sections.FirstOrDefault(section =>
                section.Id.Equals(selectedPlaylistId, StringComparison.OrdinalIgnoreCase)) ?? TopPlaylist;

        Albums.Clear();
        foreach (var album in _homeService.Albums)
        {
            Albums.Add(album);
        }

        RefreshDerivedCollections();
        if (_batch.Tracks.Count != 0)
        {
            var blocked = TopPlaylist.Tracks.SelectMany(Infrastructure.RecommendationIdentity.Keys).ToHashSet();
            var remaining = _batch.Tracks.Where(t => !Infrastructure.RecommendationIdentity.Keys(t).Any(blocked.Contains)).ToArray();
            if (remaining.Length != _batch.Tracks.Count) PublishBatch(_batch with { Tracks = remaining });
        }

        ScheduleCoverRescueForCatalog();
    }

    private void RefreshDerivedCollections()
    {
        var globalTrending = Sections.FirstOrDefault(section =>
            section.Id.Equals("global-hot", StringComparison.OrdinalIgnoreCase))
            ?? Sections.FirstOrDefault();

        var editorial = Sections.FirstOrDefault(section =>
            section.Id.Equals("streamable-now", StringComparison.OrdinalIgnoreCase))
            ?? Sections.FirstOrDefault(section =>
                !ReferenceEquals(section, globalTrending))
            ?? EmptyEditorialSection();
        EditorialSection = editorial;

        // The legacy WinUI page still binds to the original projection.
        GlobalTrendingTracks.Clear();
        if (_recommendations is null && globalTrending is not null)
        {
            foreach (var track in globalTrending.Tracks.Take(10))
            {
                GlobalTrendingTracks.Add(track);
            }
        }

        ChannelSections.Clear();
        foreach (var section in Sections.Where(section =>
                     section.Id.Equals("world-charts", StringComparison.OrdinalIgnoreCase) ||
                     section.Id.Equals("audius-trending", StringComparison.OrdinalIgnoreCase)))
        {
            ChannelSections.Add(section);
        }

        GenreSections.Clear();
        foreach (var section in Sections.Where(section =>
                     section.Id.StartsWith("style-", StringComparison.OrdinalIgnoreCase)))
        {
            GenreSections.Add(section);
        }

        BannerTracks.Clear();
        var bannerCandidates = TopPlaylist.Tracks
            .Concat(Sections.SelectMany(section => section.Tracks))
            .Where(track => !string.IsNullOrWhiteSpace(track.CoverUrl))
            .DistinctBy(track => track.CoverUrl)
            .Take(4);
        foreach (var track in bannerCandidates)
        {
            BannerTracks.Add(track);
        }

        BannerBackdrop = BannerTracks.LastOrDefault()?.CoverUrl;
    }

    private void SynchronizeCurrentTrackCover()
    {
        var currentTrack = _playbackService.CurrentTrack;
        if (currentTrack is not { IsRemote: true }
            || !TryCreateCoverKey(currentTrack.Title, currentTrack.Artist, out var key))
        {
            return;
        }

        var coverPath = _coverService?.ResolveCoverPath(currentTrack) ?? currentTrack.CoverPath;
        if (string.IsNullOrWhiteSpace(coverPath)
            || CoverService.IsOverseasSlowCoverUrl(coverPath)
            || (_coverOverrides.TryGetValue(key, out var existing)
                && string.Equals(existing, coverPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _coverOverrides[key] = coverPath;
        ApplyCoverOverridesToCurrentCatalog();
    }

    private void ScheduleCoverRescueForCatalog()
    {
        var orderedTracks = TopPlaylist.Tracks
            .Concat(GlobalTrendingTracks)
            .Concat(EditorialSection.Tracks)
            .Concat(Sections.SelectMany(section => section.Tracks))
            .Concat(SelectedAlbumTracks)
            .Concat(_batch.Tracks);
        ScheduleCoverRescueForTracks(orderedTracks, resetCatalogRun: true);
    }

    private void ScheduleCoverRescueForTracks(
        IEnumerable<HomeTrackModel> tracks,
        bool resetCatalogRun)
    {
        if (_coverService is null
            || (_settings is not null && !_settings.Current.OnlineModeEnabled))
        {
            return;
        }

        if (resetCatalogRun)
        {
            CancelSafely(_coverRescueCts);
            _attemptedCoverRescues.Clear();
        }

        var candidates = new List<(TrackCoverKey Key, HomeTrackModel Track)>();
        var seenInBatch = new HashSet<TrackCoverKey>();
        foreach (var track in tracks)
        {
            if (!NeedsCoverRescue(track)
                || !TryCreateCoverKey(track.Title, track.Artist, out var key)
                || _coverOverrides.ContainsKey(key)
                || _attemptedCoverRescues.Contains(key)
                || !seenInBatch.Add(key))
            {
                continue;
            }

            _attemptedCoverRescues.Add(key);
            candidates.Add((key, track));
            if (candidates.Count >= MaxCoverRescuesPerCatalog)
            {
                break;
            }
        }

        if (candidates.Count == 0)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        if (resetCatalogRun)
        {
            _coverRescueCts = cts;
        }

        _ = RescueCoversAsync(candidates, cts, resetCatalogRun);
    }

    private async Task RescueCoversAsync(
        IReadOnlyList<(TrackCoverKey Key, HomeTrackModel Track)> candidates,
        CancellationTokenSource cts,
        bool ownsCatalogCts)
    {
        var token = cts.Token;
        var tasks = new List<Task>(candidates.Count);
        try
        {
            for (var index = 0; index < candidates.Count; index++)
            {
                var (key, track) = candidates[index];
                var id = $"home-rescue-{index}";
                tasks.Add(RescueSingleCoverAsync(key, track, id, token));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Superseded by a newer home catalog refresh.
        }
        catch (Exception)
        {
            // Cover rescue is strictly best-effort and must never surface unhandled task exceptions.
        }
        finally
        {
            if (ownsCatalogCts && ReferenceEquals(_coverRescueCts, cts))
            {
                _coverRescueCts = null;
            }

            cts.Dispose();
        }
    }

    private async Task RescueSingleCoverAsync(
        TrackCoverKey key,
        HomeTrackModel track,
        string id,
        CancellationToken cancellationToken)
    {
        if (_coverService is null)
        {
            return;
        }

        await _coverRescueGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rescuedUrl = await _coverService.TryRescueCoverUrlAsync(
                ToTrack(track, id),
                cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(rescuedUrl)
                || CoverService.IsOverseasSlowCoverUrl(rescuedUrl)
                || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            PostToUiThread(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (_coverOverrides.TryGetValue(key, out var existing)
                    && string.Equals(existing, rescuedUrl, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _coverOverrides[key] = rescuedUrl;
                ApplyCoverOverridesToCurrentCatalog();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancelled cleanly.
        }
        catch (Exception)
        {
            // Best-effort rescue; skip failing item without blocking siblings.
        }
        finally
        {
            _coverRescueGate.Release();
        }
    }

    private static bool NeedsCoverRescue(HomeTrackModel track) =>
        string.IsNullOrWhiteSpace(track.CoverUrl)
        || CoverService.IsOverseasSlowCoverUrl(track.CoverUrl);

    private void PostToUiThread(Action action)
    {
        var context = _synchronizationContext;
        if (context is null)
        {
            // Headless / test host without a UI SynchronizationContext: serialize catalog mutations.
            lock (_headlessCoverUpdateGate)
            {
                action();
            }

            return;
        }

        if (ReferenceEquals(SynchronizationContext.Current, context))
        {
            action();
            return;
        }

        context.Post(static state => ((Action)state!)(), action);
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ApplyCoverOverridesToCurrentCatalog()
    {
        var selectedPlaylistId = SelectedPlaylist.Id;
        TopPlaylist = ApplyCoverOverrides(TopPlaylist);
        for (var index = 0; index < Sections.Count; index++)
        {
            Sections[index] = ApplyCoverOverrides(Sections[index]);
        }

        SelectedPlaylist = selectedPlaylistId.Equals(TopPlaylist.Id, StringComparison.OrdinalIgnoreCase)
            ? TopPlaylist
            : Sections.FirstOrDefault(section =>
                section.Id.Equals(selectedPlaylistId, StringComparison.OrdinalIgnoreCase)) ?? TopPlaylist;

        for (var index = 0; index < SelectedAlbumTracks.Count; index++)
        {
            SelectedAlbumTracks[index] = ApplyCoverOverride(SelectedAlbumTracks[index]);
        }

        RefreshDerivedCollections();
        if (_batch.Tracks.Any(t => ApplyCoverOverride(t) != t)) PublishBatch(_batch);
    }

    private HomeSectionModel ApplyCoverOverrides(HomeSectionModel section)
    {
        var tracks = section.Tracks.Select(ApplyCoverOverride).ToList();
        return section with { Tracks = tracks };
    }

    private HomeTrackModel ApplyCoverOverride(HomeTrackModel track)
    {
        return TryCreateCoverKey(track.Title, track.Artist, out var key)
               && _coverOverrides.TryGetValue(key, out var coverPath)
               && !string.Equals(track.CoverUrl, coverPath, StringComparison.OrdinalIgnoreCase)
            ? track with { CoverUrl = coverPath }
            : track;
    }

    private void CoverService_CoverChanged(object? sender, CoverChangedEventArgs e)
    {
        if (TryCreateCoverKey(e.Title, e.Artist, out var changedKey))
        {
            _coverOverrides[changedKey] = e.CoverPath;
            ApplyCoverOverridesToCurrentCatalog();
            return;
        }

        var currentTrack = _playbackService.CurrentTrack;
        if (currentTrack is not null
            && (string.Equals(currentTrack.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(currentTrack.Path, e.TrackPath, StringComparison.OrdinalIgnoreCase)))
        {
            SynchronizeCurrentTrackCover();
        }
    }

    private static bool TryCreateCoverKey(
        string title,
        string artist,
        out TrackCoverKey key)
    {
        var normalizedTitle = NormalizeIdentityText(title);
        var normalizedArtist = NormalizeIdentityText(artist);
        key = new TrackCoverKey(normalizedTitle, normalizedArtist);
        return normalizedTitle.Length > 0 && normalizedArtist.Length > 0;
    }

    private static string NormalizeIdentityText(string value)
    {
        return string.Join(
                ' ',
                value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToUpperInvariant();
    }

    private readonly record struct TrackCoverKey(string Title, string Artist);

    private static string FormatError(string? error)
    {
        return string.IsNullOrWhiteSpace(error) ? string.Empty : $": {error}";
    }

    private static HomeSectionModel EmptyEditorialSection()
    {
        return new HomeSectionModel(
            "streamable-now",
            "可直接播放",
            string.Empty,
            Array.Empty<HomeTrackModel>());
    }

    private static TrackModel ToTrack(HomeTrackModel track, string id)
    {
        return new TrackModel(
            id,
            $"online://{track.Provider}/{Uri.EscapeDataString(track.ProviderTrackId ?? track.Title)}",
            track.Title,
            track.Artist,
            track.Album,
            track.Duration,
            track.CoverUrl,
            true,
            track.Provider,
            track.AudioUrl,
            DurationSeconds: Infrastructure.TrackDuration.ParseSeconds(track.Duration),
            OnlineProviderTrackId: track.ProviderTrackId,
            Genre: track.Genre);
    }
}
