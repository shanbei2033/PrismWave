using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Library;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class LibraryService : ILibraryService
{
    private const char AlbumKeySeparator = '\u001f';
    private readonly ISettingsService _settingsService;
    private readonly ICoverService _coverService;
    private readonly ILocalMusicScanner _scanner;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly List<TrackModel> _tracks = new();
    private readonly List<string> _folders = new();
    private readonly List<AlbumModel> _albums = new();
    private ILookup<string, TrackModel> _albumTracks = Array.Empty<TrackModel>().ToLookup(AlbumIdOf, StringComparer.OrdinalIgnoreCase);
    private ILookup<string, TrackModel> _artistTracks = Array.Empty<TrackModel>().ToLookup(track => track.Artist, StringComparer.OrdinalIgnoreCase);
    private readonly List<ArtistModel> _artists = new();
    private readonly List<TrackModel> _favorites = new();
    private readonly List<LibraryFolderStatus> _folderStatuses = new();
    private readonly SemaphoreSlim _folderMutationGate = new(1, 1);
    private readonly object _scanSync = new();
    private CancellationTokenSource? _activeScanCancellation;
    private long _scanRevision;

    public LibraryService(ISettingsService settingsService, ICoverService coverService)
        : this(settingsService, coverService, new LocalMusicScanner(), new ImmediateUiDispatcher())
    {
    }

    public LibraryService(
        ISettingsService settingsService,
        ICoverService coverService,
        ILocalMusicScanner scanner,
        IUiDispatcher uiDispatcher)
    {
        _settingsService = settingsService;
        _coverService = coverService;
        _scanner = scanner;
        _uiDispatcher = uiDispatcher;
        _coverService.CoverChanged += CoverService_CoverChanged;
        ReplaceFolders(settingsService.Current.LibraryFolders);
        RefreshConfiguredFolderStatuses();
    }

    public IReadOnlyList<TrackModel> Tracks => _tracks;
    public IReadOnlyList<string> Folders => _folders;
    public IReadOnlyList<AlbumModel> Albums => _albums;
    public IReadOnlyList<ArtistModel> Artists => _artists;
    public IReadOnlyList<TrackModel> Favorites => _favorites;
    public IReadOnlyList<LibraryFolderStatus> FolderStatuses => _folderStatuses;
    public LibraryScanProgress ScanProgress { get; private set; } = LibraryScanProgress.Idle;
    public bool IsScanning { get; private set; }
    public string? Error { get; private set; }
    public event EventHandler? LibraryChanged;

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        return _folders.Count == 0
            ? CompleteEmptyInitializationAsync()
            : RescanAsync(cancellationToken);
    }

    public Task AddFolderAsync(string folder) => AddFolderAsync(folder, CancellationToken.None);

    public async Task AddFolderAsync(string folder, CancellationToken cancellationToken)
    {
        var normalized = LibraryFolderPath.Normalize(folder);
        if (normalized is null)
        {
            Error = "The selected music folder is unavailable.";
            Notify();
            return;
        }

        await _folderMutationGate.WaitAsync(cancellationToken);
        try
        {
            var folders = _settingsService.Current.LibraryFolders
                .Select(path => LibraryFolderPath.Normalize(path, requireExisting: false) ?? path)
                .ToList();
            if (folders.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            folders.Add(normalized);
            await SaveSettingsAsync(_settingsService.Current with { LibraryFolders = folders });
            ReplaceFolders(folders);
        }
        finally
        {
            _folderMutationGate.Release();
        }

        await RescanAsync(cancellationToken);
    }

    public Task RemoveFolderAsync(string folder) => RemoveFolderAsync(folder, CancellationToken.None);

    public async Task RemoveFolderAsync(string folder, CancellationToken cancellationToken)
    {
        await _folderMutationGate.WaitAsync(cancellationToken);
        try
        {
            var normalized = LibraryFolderPath.Normalize(folder, requireExisting: false) ?? folder;
            var folders = _settingsService.Current.LibraryFolders
                .Where(item => !PathsEqual(
                    LibraryFolderPath.Normalize(item, requireExisting: false) ?? item,
                    normalized))
                .ToList();
            await SaveSettingsAsync(_settingsService.Current with { LibraryFolders = folders });
            ReplaceFolders(folders);
        }
        finally
        {
            _folderMutationGate.Release();
        }

        await RescanAsync(cancellationToken);
    }

    public Task RescanAsync() => RescanAsync(CancellationToken.None);

    public async Task RescanAsync(CancellationToken cancellationToken)
    {
        if (_renamingAlbum)
        {
            await _folderMutationGate.WaitAsync(cancellationToken);
            _folderMutationGate.Release();
        }
        var (revision, scanCancellation) = BeginScan(cancellationToken);
        try
        {
            var scanToken = scanCancellation.Token;
            scanToken.ThrowIfCancellationRequested();
            IsScanning = true;
            Error = null;
            ReplaceFolders(_settingsService.Current.LibraryFolders);
            RefreshConfiguredFolderStatuses();
            ScanProgress = new LibraryScanProgress(revision, LibraryScanPhase.Enumerating, 0, 0, null);
            Notify();

            if (_folders.Count == 0)
            {
                if (IsCurrentScan(revision))
                {
                    _folderStatuses.Clear();
                    RestoreOnlineTracks();
                    IsScanning = false;
                    ScanProgress = new LibraryScanProgress(revision, LibraryScanPhase.Completed, 0, 0, null);
                    Notify();
                }
                return;
            }

            var settings = _settingsService.Current;
            StartupLog.Write($"library.scan.start: folders={_folders.Count}");
            var customCovers = settings.CustomCoverPaths
                ?? DecodeStringMap(settings.Migration.Values, "library.customCoverPaths");
            var progress = new InlineProgress<LibraryScanProgress>(value =>
            {
                if (!IsCurrentScan(revision))
                {
                    return;
                }

                ScanProgress = value with { Revision = revision };
                Notify();
            });
            var scanResult = await _scanner.ScanAsync(
                _folders.ToList(),
                customCovers,
                progress,
                scanToken);
            scanToken.ThrowIfCancellationRequested();
            if (!IsCurrentScan(revision))
            {
                return;
            }

            ReplaceFolderStatuses(scanResult.FolderStatuses);
            if (scanResult.FatalError is not null)
            {
                if (_tracks.Count == 0) RestoreOnlineTracks();
                Error = scanResult.FatalError;
                ScanProgress = new LibraryScanProgress(
                    revision,
                    LibraryScanPhase.Failed,
                    ScanProgress.DiscoveredFiles,
                    ScanProgress.ProcessedFiles,
                    null);
                StartupLog.Write($"library.scan.failed: {scanResult.FatalError}");
                return;
            }

            // Metadata enumeration may take minutes. Only the file list belongs to
            // this scan; favorites, hidden tracks and online entries are live edits.
            settings = _settingsService.Current;
            var tracks = BuildTracks(scanResult.Tracks, settings);
            ReplaceTracks(tracks, settings.FavoriteOrderPaths);
            Error = scanResult.Warnings.FirstOrDefault();
            ScanProgress = new LibraryScanProgress(
                revision,
                LibraryScanPhase.Completed,
                ScanProgress.DiscoveredFiles,
                tracks.Count,
                null);
            StartupLog.Write($"library.scan.complete: tracks={tracks.Count}, albums={_albums.Count}, artists={_artists.Count}");

            // An incomplete scan is not evidence that a song was removed.
            if (scanResult.Warnings.Count > 0 || scanResult.FolderStatuses.Any(folder => !folder.IsAvailable))
                return;

            var normalizedOrder = tracks.Select(track => track.Path).ToList();
            if (!SequenceEqual(settings.TrackOrderPaths, normalizedOrder))
            {
                await SaveSettingsAsync(settings with { TrackOrderPaths = normalizedOrder });
            }
        }
        catch (OperationCanceledException) when (scanCancellation.IsCancellationRequested)
        {
            if (IsCurrentScan(revision))
            {
                ScanProgress = LibraryScanProgress.Idle with { Revision = revision };
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentScan(revision))
            {
                Error = $"Library scan failed: {exception.Message}";
                ScanProgress = new LibraryScanProgress(
                    revision,
                    LibraryScanPhase.Failed,
                    ScanProgress.DiscoveredFiles,
                    ScanProgress.ProcessedFiles,
                    null);
                StartupLog.Write("library.scan.failed", exception);
            }
        }
        finally
        {
            if (IsCurrentScan(revision))
            {
                IsScanning = false;
                Notify();
            }

            EndScan(scanCancellation);
        }
    }

    public async Task ToggleFavoriteAsync(TrackModel track)
    {
        if (track.IsRemote)
        {
            await SaveOnlineTrackAsync(track, toggleFavorite: true);
            return;
        }

        var favorites = _settingsService.Current.FavoritePaths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var favoriteOrder = _settingsService.Current.FavoriteOrderPaths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var existing = favorites.FirstOrDefault(path => PathsEqual(path, track.Path));
        if (existing is null)
        {
            favorites.Add(track.Path);
            if (!favoriteOrder.Contains(track.Path, StringComparer.OrdinalIgnoreCase))
            {
                favoriteOrder.Add(track.Path);
            }
        }
        else
        {
            favorites.Remove(existing);
            favoriteOrder.RemoveAll(path => PathsEqual(path, track.Path));
        }

        await SaveSettingsAsync(_settingsService.Current with
        {
            FavoritePaths = favorites,
            FavoriteOrderPaths = favoriteOrder
        });
        ApplyFavoriteFlags(_settingsService.Current.FavoritePaths, _settingsService.Current.FavoriteOrderPaths);
        StartupLog.Write($"library.favorite: path={track.Path}, favorite={favorites.Contains(track.Path, StringComparer.OrdinalIgnoreCase)}");
        Notify();
    }

    public Task AddOnlineTrackAsync(TrackModel track) => SaveOnlineTrackAsync(track, toggleFavorite: false);

    private async Task SaveOnlineTrackAsync(TrackModel track, bool toggleFavorite)
    {
        if (!track.IsRemote || string.IsNullOrWhiteSpace(track.Path))
        {
            return;
        }

        var descriptor = track.Path;
        var settings = _settingsService.Current;
        var entries = (settings.OnlineLibraryTracks ?? []).ToList();
        var index = entries.FindIndex(e => PathsEqual(EntryPath(e), descriptor));
        var stored = index >= 0 ? entries[index] : null;
        var current = _tracks.FirstOrDefault(t => PathsEqual(t.Path, descriptor));
        var favorite = toggleFavorite
            ? stored?.IsFavorite != true
            : track.IsFavorite || stored?.IsFavorite == true || current?.IsFavorite == true;
        if (toggleFavorite && current is not null) track = current;
        track = OnlinePlaybackTrack.ForStorage(track) with { IsFavorite = favorite };
        if (index < 0) entries.Add(ToEntry(track));
        else entries[index] = toggleFavorite
            ? stored! with { Path = descriptor, IsFavorite = favorite }
            : ToEntry(track);

        var order = settings.FavoriteOrderPaths.ToList();
        if (!favorite) order.RemoveAll(path => PathsEqual(path, descriptor));
        else if (!order.Contains(descriptor, StringComparer.OrdinalIgnoreCase)) order.Add(descriptor);
        await SaveSettingsAsync(settings with { OnlineLibraryTracks = entries, FavoriteOrderPaths = order });
        if (!ReferenceEquals(entries, _settingsService.Current.OnlineLibraryTracks))
        {
            var latest = _settingsService.Current.OnlineLibraryTracks?.FirstOrDefault(e => PathsEqual(EntryPath(e), descriptor));
            if (latest is null) return;
            track = FromEntry(latest);
        }

        var existingIndex = _tracks.FindIndex(t => PathsEqual(t.Path, descriptor));
        if (existingIndex >= 0)
        {
            _tracks[existingIndex] = track;
        }
        else
        {
            _tracks.Add(track);
        }

        RebuildDerivedCollections(_settingsService.Current.FavoriteOrderPaths);
        StartupLog.Write($"library.online.save: provider={track.Provider}, favorite={track.IsFavorite}");
        Notify();
    }

    public bool IsOnlineTrackInLibrary(string descriptor)
    {
        return _tracks.Any(t => t.IsRemote && PathsEqual(t.Path, descriptor));
    }

    public async Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks)
    {
        var reordered = MergeVisibleOrder(
            IncludeUnavailable(_settingsService.Current.TrackOrderPaths, _tracks),
            visibleTracks.Select(track => track.Path).ToList());
        if (reordered.Count == 0)
        {
            return;
        }

        await SaveSettingsAsync(_settingsService.Current with { TrackOrderPaths = reordered });
        StartupLog.Write($"library.reorder: visible={visibleTracks.Count}, total={_tracks.Count}");
        ReorderTracksInMemory(reordered);
        Notify();
    }

    public async Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks)
    {
        var reordered = MergeVisibleOrder(
            IncludeUnavailable(_settingsService.Current.FavoriteOrderPaths, _favorites),
            visibleTracks.Select(track => track.Path).ToList());
        if (reordered.Count == 0)
        {
            return;
        }

        await SaveSettingsAsync(_settingsService.Current with { FavoriteOrderPaths = reordered });
        StartupLog.Write($"library.favoriteReorder: count={visibleTracks.Count}");
        RebuildDerivedCollections(reordered);
        Notify();
    }

    public async Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile)
    {
        if (track.IsRemote)
        {
            var descriptor = track.Path;
            var entries = (_settingsService.Current.OnlineLibraryTracks ?? [])
                .Where(e => !PathsEqual(EntryPath(e), descriptor))
                .ToList();
            await SaveSettingsAsync(_settingsService.Current with
            {
                OnlineLibraryTracks = entries,
                TrackOrderPaths = _settingsService.Current.TrackOrderPaths.Where(p => !PathsEqual(p, descriptor)).ToList(),
                FavoriteOrderPaths = _settingsService.Current.FavoriteOrderPaths.Where(p => !PathsEqual(p, descriptor)).ToList()
            });
            if (_settingsService.Current.OnlineLibraryTracks?.Any(e => PathsEqual(EntryPath(e), descriptor)) == true) return;
            _tracks.RemoveAll(t => PathsEqual(t.Path, descriptor));
            RebuildDerivedCollections(_settingsService.Current.FavoriteOrderPaths);
            StartupLog.Write($"library.online.remove: descriptor={descriptor}");
            Notify();
            return;
        }

        if (string.IsNullOrWhiteSpace(track.Path))
        {
            return;
        }

        if (deleteSourceFile)
        {
            try
            {
                await Task.Run(() => DeleteTrackSourceFiles(track.Path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Error = $"Could not delete '{track.Title}': {exception.Message}";
                StartupLog.Write($"library.remove.failed: path={track.Path}, error={exception.Message}");
                Notify();
                return;
            }
        }

        var settings = _settingsService.Current;
        var hidden = settings.HiddenTrackPaths
            .Where(path => !PathsEqual(path, track.Path))
            .ToList();
        if (!deleteSourceFile && !hidden.Contains(track.Path, StringComparer.OrdinalIgnoreCase))
        {
            hidden.Add(track.Path);
        }

        var favorites = settings.FavoritePaths.Where(path => !PathsEqual(path, track.Path)).ToList();
        var favoriteOrder = settings.FavoriteOrderPaths.Where(path => !PathsEqual(path, track.Path)).ToList();
        var trackOrder = settings.TrackOrderPaths.Where(path => !PathsEqual(path, track.Path)).ToList();
        await SaveSettingsAsync(settings with
        {
            HiddenTrackPaths = hidden,
            FavoritePaths = favorites,
            FavoriteOrderPaths = favoriteOrder,
            TrackOrderPaths = trackOrder
        });

        _tracks.RemoveAll(item => PathsEqual(item.Path, track.Path));
        Error = null;
        StartupLog.Write($"library.remove: path={track.Path}, deleteSource={deleteSourceFile}");
        RebuildDerivedCollections(favoriteOrder);
        Notify();
    }

    public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId)
    {
        return _albumTracks[albumId].ToList();
    }

    public IReadOnlyList<TrackModel> GetArtistTracks(string artistName)
    {
        return _artistTracks[ArtistCredits.Normalize(artistName)].ToList();
    }

    private void CoverService_CoverChanged(object? sender, CoverChangedEventArgs e)
    {
        var changed = false;
        for (var index = 0; index < _tracks.Count; index++)
        {
            var track = _tracks[index];
            if (!string.Equals(track.Id, e.TrackId, StringComparison.OrdinalIgnoreCase)
                && !PathsEqual(track.Path, e.TrackPath)
                && !TrackCoverIdentity.Matches(track.Title, track.Artist, e.Title, e.Artist))
            {
                continue;
            }

            _tracks[index] = track with { CoverPath = e.CoverPath };
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        RebuildDerivedCollections(_settingsService.Current.FavoriteOrderPaths);
        Notify();
    }

    private static List<TrackModel> BuildTracks(IReadOnlyList<TrackModel> local, SettingsSnapshot settings)
    {
        var hidden = settings.HiddenTrackPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var favorites = settings.FavoritePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, TrackModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in local)
        {
            if (!hidden.Contains(track.Path))
                byPath.TryAdd(track.Path, track with { IsFavorite = favorites.Contains(track.Path) });
        }
        foreach (var entry in settings.OnlineLibraryTracks ?? [])
        {
            var track = FromEntry(entry);
            byPath.TryAdd(track.Path, track);
        }
        var ordered = new List<TrackModel>(byPath.Count);

        foreach (var path in settings.TrackOrderPaths)
        {
            if (byPath.Remove(path, out var track))
            {
                ordered.Add(track);
            }
        }

        ordered.AddRange(byPath.Values.Where(t => !t.IsRemote).OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase));
        ordered.AddRange(byPath.Values.Where(t => t.IsRemote));
        return ordered;
    }

    private static List<string> IncludeUnavailable(IReadOnlyList<string> saved, IEnumerable<TrackModel> tracks) =>
        saved.Concat(tracks.Select(t => t.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static List<string> MergeVisibleOrder(IReadOnlyList<string> fullOrder, IReadOnlyList<string> visibleOrder)
    {
        var visible = visibleOrder.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var visibleSet = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (visible.Count <= 1 || !visibleSet.IsSubsetOf(fullOrder))
        {
            return fullOrder.ToList();
        }

        var cursor = 0;
        return fullOrder
            .Select(path => visibleSet.Contains(path) ? visible[cursor++] : path)
            .ToList();
    }

    private void ReplaceTracks(IReadOnlyList<TrackModel> tracks, IReadOnlyList<string> favoriteOrder)
    {
        _tracks.Clear();
        _tracks.AddRange(tracks);
        RebuildDerivedCollections(favoriteOrder);
    }

    private void ApplyFavoriteFlags(IReadOnlyList<string> favoritePaths, IReadOnlyList<string> favoriteOrder)
    {
        var favorites = favoritePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < _tracks.Count; index++)
        {
            if (_tracks[index].IsRemote) continue;
            _tracks[index] = _tracks[index] with { IsFavorite = favorites.Contains(_tracks[index].Path) };
        }

        RebuildDerivedCollections(favoriteOrder);
    }

    private void ReorderTracksInMemory(IReadOnlyList<string> orderedPaths)
    {
        var byPath = _tracks
            .GroupBy(track => track.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var reordered = new List<TrackModel>(_tracks.Count);
        foreach (var path in orderedPaths)
        {
            if (byPath.Remove(path, out var track)) reordered.Add(track);
        }
        foreach (var track in _tracks)
        {
            if (byPath.Remove(track.Path)) reordered.Add(track);
        }

        _tracks.Clear();
        _tracks.AddRange(reordered);
        RebuildDerivedCollections(_settingsService.Current.FavoriteOrderPaths);
    }

    private void RebuildDerivedCollections(IReadOnlyList<string> favoriteOrder)
    {
        var credits = new Dictionary<string, string[]>(StringComparer.Ordinal);
        string[] Names(TrackModel track)
        {
            var value = track.Artist ?? string.Empty;
            if (!credits.TryGetValue(value, out var names)) credits[value] = names = ArtistCredits.Names(value);
            return names;
        }
        _albumTracks = _tracks.ToLookup(track => AlbumIdOf(track, Names(track)[0]), StringComparer.OrdinalIgnoreCase);
        _artistTracks = _tracks.SelectMany(Names, (track, name) => (name, track))
            .ToLookup(entry => entry.name, entry => entry.track, StringComparer.OrdinalIgnoreCase);
        var albums = _albumTracks
            .OrderBy(group => NormalizeAlbum(group.First().Album), StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new AlbumModel(
                group.Key,
                NormalizeAlbum(group.First().Album),
                AlbumArtistOf(group.First(), Names(group.First())[0]),
                group.Count(),
                group.Select(track => track.CoverPath).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path))))
            .ToList();
        var artists = _artistTracks
            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new ArtistModel(group.Key, InitialOf(group.Key), group.Count()))
            .ToList();
        var favoriteByPath = _tracks
            .Where(track => track.IsFavorite)
            .GroupBy(track => track.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var favorites = new List<TrackModel>();
        foreach (var path in favoriteOrder)
        {
            if (favoriteByPath.Remove(path, out var track))
            {
                favorites.Add(track);
            }
        }
        favorites.AddRange(_tracks.Where(track => favoriteByPath.ContainsKey(track.Path)));

        _albums.Clear();
        _albums.AddRange(albums);
        _artists.Clear();
        _artists.AddRange(artists);
        _favorites.Clear();
        _favorites.AddRange(favorites);
    }

    private void ReplaceFolders(IEnumerable<string> folders)
    {
        _folders.Clear();
        _folders.AddRange(folders
            .Select(path => LibraryFolderPath.Normalize(path, requireExisting: false) ?? path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private void ReplaceFolderStatuses(IReadOnlyList<LibraryFolderStatus> statuses)
    {
        _folderStatuses.Clear();
        _folderStatuses.AddRange(statuses);
    }

    private void RefreshConfiguredFolderStatuses()
    {
        _folderStatuses.Clear();
        foreach (var folder in _folders)
        {
            var available = Directory.Exists(folder);
            _folderStatuses.Add(new LibraryFolderStatus(
                folder,
                available,
                available ? null : $"Music folder is unavailable: {folder}"));
        }
    }

    private Task CompleteEmptyInitializationAsync()
    {
        _folderStatuses.Clear();
        RestoreOnlineTracks();
        Error = null;
        IsScanning = false;
        ScanProgress = LibraryScanProgress.Idle;
        Notify();
        return Task.CompletedTask;
    }

    private (long Revision, CancellationTokenSource Cancellation) BeginScan(CancellationToken cancellationToken)
    {
        lock (_scanSync)
        {
            _activeScanCancellation?.Cancel();
            _activeScanCancellation?.Dispose();
            _activeScanCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            return (++_scanRevision, _activeScanCancellation);
        }
    }

    private bool IsCurrentScan(long revision)
    {
        lock (_scanSync)
        {
            return revision == _scanRevision;
        }
    }

    private void EndScan(CancellationTokenSource cancellation)
    {
        lock (_scanSync)
        {
            if (!ReferenceEquals(_activeScanCancellation, cancellation))
            {
                return;
            }

            _activeScanCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task SaveSettingsAsync(SettingsSnapshot snapshot)
    {
        await _settingsService.SaveAsync(snapshot);
    }

    private static void DeleteTrackSourceFiles(string trackPath)
    {
        if (File.Exists(trackPath))
        {
            File.Delete(trackPath);
        }

        var stem = Path.Combine(Path.GetDirectoryName(trackPath) ?? string.Empty, Path.GetFileNameWithoutExtension(trackPath));
        foreach (var extension in new[] { ".lrc", ".qrc" })
        {
            var lyricPath = stem + extension;
            if (File.Exists(lyricPath))
            {
                File.Delete(lyricPath);
            }
        }
    }

    private static IReadOnlyDictionary<string, string> DecodeStringMap(
        IReadOnlyDictionary<string, object?> values,
        string key)
    {
        if (!values.TryGetValue(key, out var raw) || raw is not string json || string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var decoded = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>();
            return new Dictionary<string, string>(decoded, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static bool SequenceEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        return left.Count == right.Count
            && left.Zip(right).All(pair => PathsEqual(pair.First, pair.Second));
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static OnlineLibraryTrackEntry ToEntry(TrackModel track) => new(
        track.Provider,
        track.OnlineProviderTrackId ?? string.Empty,
        track.Path,
        track.Title,
        track.Artist,
        track.Album,
        track.Duration,
        track.CoverPath,
        track.PlaybackUrl,
        track.DurationSeconds,
        track.IsFavorite,
        track.Genre);

    private static string EntryPath(OnlineLibraryTrackEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Path) ? FromEntry(entry).Path : entry.Path;

    private static TrackModel FromEntry(OnlineLibraryTrackEntry entry)
    {
        var provider = string.IsNullOrWhiteSpace(entry.Provider) ? "Online" : entry.Provider.Trim();
        var providerTrackId = entry.ProviderTrackId?.Trim() ?? string.Empty;
        var title = entry.Title ?? string.Empty;
        var artist = entry.Artist ?? string.Empty;
        var album = entry.Album ?? string.Empty;
        var fallbackTrackKey = string.Join("\u001f", new[]
        {
            artist.Trim(),
            album.Trim(),
            title.Trim()
        });
        var path = !string.IsNullOrWhiteSpace(entry.Path)
            ? entry.Path
            : $"online://{provider.ToLowerInvariant()}/{Uri.EscapeDataString(
                !string.IsNullOrWhiteSpace(providerTrackId) ? providerTrackId : fallbackTrackKey)}";
        // Older online library entries can lack a provider ID. Their source path is still
        // stable and unique, so use it as the model identity instead of collapsing all such
        // songs to the same "Provider:" ID.
        var trackId = !string.IsNullOrWhiteSpace(providerTrackId)
            ? $"{provider}:{providerTrackId}"
            : $"{provider}:{path}";
        return new TrackModel(
        trackId,
        path,
        title,
        artist,
        album,
        entry.Duration,
        entry.CoverUrl,
        IsRemote: true,
        Provider: provider,
        PlaybackUrl: entry.PlaybackUrl,
        DurationSeconds: entry.DurationSeconds,
        IsFavorite: entry.IsFavorite,
        OnlineProviderTrackId: providerTrackId,
        Genre: entry.Genre);
    }

    private void RestoreOnlineTracks()
    {
        var settings = _settingsService.Current;
        ReplaceTracks(BuildTracks([], settings), settings.FavoriteOrderPaths);
    }

    private static string AlbumIdOf(TrackModel track) => AlbumIdOf(track, ArtistCredits.Primary(track.Artist));

    private static string AlbumIdOf(TrackModel track, string primary) =>
        $"{AlbumArtistOf(track, primary)}{AlbumKeySeparator}{NormalizeAlbum(track.Album)}";

    private static string AlbumArtistOf(TrackModel track, string primary) => string.IsNullOrWhiteSpace(track.AlbumArtist)
        ? primary : ArtistCredits.Normalize(track.AlbumArtist);

    private static string NormalizeAlbum(string? value) => FirstNonEmpty(value, "Unknown Album");

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static string InitialOf(string value)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "?" : value.Trim();
        return System.Globalization.StringInfo.GetNextTextElement(text).ToUpperInvariant();
    }

    private void Notify()
    {
        _uiDispatcher.Enqueue(() => LibraryChanged?.Invoke(this, EventArgs.Empty));
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => true;

        public void Enqueue(Action action) => action();

        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => new ImmediateTimer();

        private sealed class ImmediateTimer : IUiDispatcherTimer
        {
            public event EventHandler? Tick { add { } remove { } }

            public void Start()
            {
            }

            public void Stop()
            {
            }

            public void Dispose()
            {
            }
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
