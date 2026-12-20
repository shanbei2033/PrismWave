using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.Tests.TestSupport;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class LibraryServiceTests
{
    [Fact]
    public async Task InitializeWithoutFolders_ContainsNoPlaceholderData()
    {
        var scanner = new FakeScanner();
        var service = CreateService(CreateSettings(), scanner);

        await service.InitializeAsync();

        Assert.Empty(service.Tracks);
        Assert.Empty(service.Albums);
        Assert.Empty(service.Artists);
        Assert.Empty(service.Favorites);
        Assert.Equal(0, scanner.CallCount);
    }

    [Fact]
    public async Task AddFolder_NormalizesPersistsAndScans()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings();
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(Path.Combine(folders[0], "song.wav"))])));
        var service = CreateService(settings, scanner);

        await service.AddFolderAsync(Path.Combine(library.Root, "."));

        Assert.Equal(Path.GetFullPath(library.Root), Assert.Single(settings.Current.LibraryFolders));
        Assert.Equal(Path.GetFullPath(library.Root), Assert.Single(service.Folders));
        Assert.Single(service.Tracks);
        Assert.Equal(1, scanner.CallCount);
    }

    [Fact]
    public async Task AddDuplicateFolder_DoesNotPersistOrScanTwice()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings();
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(folders, [])));
        var service = CreateService(settings, scanner);

        await service.AddFolderAsync(library.Root);
        await service.AddFolderAsync(library.Root.ToUpperInvariant());

        Assert.Single(service.Folders);
        Assert.Equal(1, scanner.CallCount);
        Assert.Equal(1, settings.SaveCount);
    }

    [Fact]
    public async Task AddFolder_PublishesFolderBeforeScanCompletes()
    {
        using var library = new TemporaryMusicLibrary();
        var pending = new TaskCompletionSource<LibraryScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner((_, _, _) => pending.Task);
        var service = CreateService(CreateSettings(), scanner);

        var adding = service.AddFolderAsync(library.Root);
        await scanner.WaitForCallsAsync(1);

        Assert.Equal(Path.GetFullPath(library.Root), Assert.Single(service.FolderStatuses).Path);
        Assert.True(service.IsScanning);

        pending.SetResult(Success([library.Root], []));
        await adding;
    }

    [Fact]
    public async Task InvalidFolder_SetsErrorWithoutChangingSettings()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings();
        var scanner = new FakeScanner();
        var service = CreateService(settings, scanner);

        await service.AddFolderAsync(Path.Combine(library.Root, "missing"));

        Assert.Empty(settings.Current.LibraryFolders);
        Assert.Empty(service.Folders);
        Assert.NotNull(service.Error);
        Assert.Equal(0, scanner.CallCount);
    }

    [Fact]
    public async Task RemoveLastFolder_ClearsDerivedCollections()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings([library.Root]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(Path.Combine(library.Root, "song.wav"))])));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();
        Assert.Single(service.Tracks);

        await service.RemoveFolderAsync(library.Root);

        Assert.Empty(service.Folders);
        Assert.Empty(service.Tracks);
        Assert.Empty(service.Albums);
        Assert.Empty(service.Artists);
        Assert.Empty(settings.Current.LibraryFolders);
    }

    [Fact]
    public async Task RemoveFolder_RemovesOnlyTracksUnderThatRoot()
    {
        using var firstLibrary = new TemporaryMusicLibrary();
        using var secondLibrary = new TemporaryMusicLibrary();
        var settings = CreateSettings([firstLibrary.Root, secondLibrary.Root]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(
            folders,
            folders.Select(folder => CreateTrack(Path.Combine(folder, "song.wav"))).ToList())));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();

        await service.RemoveFolderAsync(firstLibrary.Root);

        var track = Assert.Single(service.Tracks);
        Assert.StartsWith(Path.GetFullPath(secondLibrary.Root), track.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.GetFullPath(secondLibrary.Root), Assert.Single(service.Folders));
    }

    [Fact]
    public async Task NewScan_CancelsPreviousScan()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings([library.Root]);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner();
        scanner.Enqueue(async (folders, _, token) =>
        {
            var waitingForCancellation = Task.Delay(Timeout.InfiniteTimeSpan, token);
            started.TrySetResult();
            try
            {
                await waitingForCancellation;
            }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult();
                throw;
            }

            return Success(folders, []);
        });
        scanner.Enqueue((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(Path.Combine(library.Root, "latest.wav"))])));
        var service = CreateService(settings, scanner);

        var firstScan = service.RescanAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var latestScan = service.RescanAsync();

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.WhenAll(firstScan, latestScan);
        Assert.Equal("latest", Assert.Single(service.Tracks).Title);
    }

    [Fact]
    public async Task CanceledScan_DoesNotPublishFailure()
    {
        using var library = new TemporaryMusicLibrary();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner(async (folders, _, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Success(folders, []);
        });
        var service = CreateService(CreateSettings([library.Root]), scanner);

        var scan = service.RescanAsync(cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        await scan;

        Assert.Null(service.Error);
        Assert.False(service.IsScanning);
        Assert.Equal(LibraryScanPhase.Idle, service.ScanProgress.Phase);
    }

    [Fact]
    public async Task StaleRevision_CannotReplaceLatestTracks()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings([library.Root]);
        var first = new TaskCompletionSource<LibraryScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new FakeScanner();
        scanner.Enqueue((folders, _, _) => first.Task);
        scanner.Enqueue((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(Path.Combine(library.Root, "latest.wav"))])));
        var service = CreateService(settings, scanner);

        var staleScan = service.RescanAsync();
        await scanner.WaitForCallsAsync(1);
        var latestScan = service.RescanAsync();
        await latestScan;
        first.SetResult(Success(
            [library.Root],
            [CreateTrack(Path.Combine(library.Root, "stale.wav"))]));
        await staleScan;

        Assert.Equal("latest", Assert.Single(service.Tracks).Title);
        Assert.Null(service.Error);
    }

    [Fact]
    public async Task FatalRescan_PreservesExistingLibrary()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings([library.Root]);
        var scanner = new FakeScanner();
        scanner.Enqueue((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(Path.Combine(library.Root, "kept.wav"))])));
        scanner.Enqueue((folders, _, _) => Task.FromResult(new LibraryScanResult(
            [],
            folders.Select(path => new LibraryFolderStatus(path, false, "Unavailable")).ToList(),
            ["Unavailable"],
            "Unavailable")));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();

        await service.RescanAsync();

        Assert.Equal("kept", Assert.Single(service.Tracks).Title);
        Assert.Equal("Unavailable", service.Error);
    }

    [Fact]
    public async Task RescanUsesEditsMadeWhileReadingMetadata()
    {
        using var library = new TemporaryMusicLibrary();
        var local = CreateTrack(Path.Combine(library.Root, "song.wav"));
        var hidden = CreateTrack(Path.Combine(library.Root, "hidden.wav"));
        var online = CreateTrack("online://test/new") with { IsRemote = true };
        var settings = CreateSettings([library.Root]);
        var pending = new TaskCompletionSource<LibraryScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = CreateService(settings, new FakeScanner((_, _, _) => pending.Task));
        var scan = service.RescanAsync();
        await service.ToggleFavoriteAsync(local);
        await service.RemoveTrackAsync(hidden, deleteSourceFile: false);
        await service.AddOnlineTrackAsync(online);
        await settings.SaveAsync(settings.Current with { SearchHistory = ["recent"] });
        pending.SetResult(Success([library.Root], [local, hidden]));
        await scan;

        Assert.Equal("recent", Assert.Single(settings.Current.SearchHistory));
        Assert.Equal(local.Path, Assert.Single(service.Favorites).Path);
        Assert.DoesNotContain(service.Tracks, t => t.Path == hidden.Path);
        Assert.True(service.IsOnlineTrackInLibrary(online.Path));
    }

    [Fact]
    public async Task PartialScanPreservesUnavailableFavoritesAndOrderAcrossReopen()
    {
        using var library = new TemporaryMusicLibrary();
        using var other = new TemporaryMusicLibrary();
        var a = CreateTrack(Path.Combine(library.Root, "a.wav"));
        var b = CreateTrack(Path.Combine(other.Root, "b.wav"));
        var c = CreateTrack(Path.Combine(library.Root, "c.wav"));
        var settings = CreateSettings([library.Root, other.Root], [a.Path, b.Path, c.Path]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(folders, [a, b, c])));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();
        await service.PersistFavoriteOrderAsync([c, b, a]);
        scanner.Enqueue((_, _, _) => Task.FromResult(new LibraryScanResult([a, c],
            [new(library.Root, true, null), new(other.Root, false, "offline")], ["offline"], null)));
        await service.RescanAsync();
        Assert.Equal(new[] { c.Path, a.Path }, service.Favorites.Select(t => t.Path));
        await service.PersistTrackOrderAsync([c, a]);
        var reopened = CreateService(settings, scanner);
        await reopened.InitializeAsync();
        Assert.Equal(new[] { c.Path, b.Path, a.Path }, reopened.Favorites.Select(t => t.Path));
        Assert.Equal(new[] { c.Path, b.Path, a.Path }, reopened.Tracks.Select(t => t.Path));
    }

    [Fact]
    public async Task CanceledScanDiscardsResultsEvenIfScannerReturnsNormally()
    {
        using var library = new TemporaryMusicLibrary();
        using var cancellation = new CancellationTokenSource();
        var settings = CreateSettings([library.Root]);
        var service = CreateService(settings, new FakeScanner((folders, _, _) =>
        {
            cancellation.Cancel();
            return Task.FromResult(Success(folders, [CreateTrack("late.wav")]));
        }));
        await service.RescanAsync(cancellation.Token);
        Assert.Empty(service.Tracks);
        Assert.Equal(0, settings.SaveCount);
        Assert.Equal(LibraryScanPhase.Idle, service.ScanProgress.Phase);
    }

    [Fact]
    public async Task SuccessfulScan_RebuildsAlbumsArtistsAndFavorites()
    {
        using var library = new TemporaryMusicLibrary();
        var path = Path.Combine(library.Root, "favorite.wav");
        var settings = CreateSettings([library.Root], [path]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(path)])));
        var service = CreateService(settings, scanner);

        await service.InitializeAsync();

        var track = Assert.Single(service.Tracks);
        Assert.True(track.IsFavorite);
        Assert.Equal(track.Path, Assert.Single(service.Favorites).Path);
        Assert.Single(service.Albums);
        Assert.Single(service.Artists);
    }

    [Fact]
    public async Task LibraryChanged_IsDispatchedThroughUiDispatcher()
    {
        using var library = new TemporaryMusicLibrary();
        var settings = CreateSettings([library.Root]);
        var dispatcher = new RecordingDispatcher();
        var service = CreateService(settings, new FakeScanner((folders, _, _) =>
            Task.FromResult(Success(folders, []))), dispatcher);
        var changed = 0;
        service.LibraryChanged += (_, _) => changed++;

        await service.InitializeAsync();

        Assert.True(dispatcher.EnqueueCount > 0);
        Assert.True(changed > 0);
    }

    [Fact]
    public async Task RemoveTrack_WhenSourceIsLocked_PreservesLibraryAndReportsError()
    {
        using var library = new TemporaryMusicLibrary();
        var path = library.CreateFile("locked.mp3");
        var settings = CreateSettings([library.Root]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(
            folders,
            [CreateTrack(path)])));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();
        var track = Assert.Single(service.Tracks);
        await using var lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        await service.RemoveTrackAsync(track, deleteSourceFile: true);

        Assert.True(File.Exists(path));
        Assert.Single(service.Tracks);
        Assert.NotNull(service.Error);
        Assert.Contains("Could not delete", service.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AlbumLookupIsCaseInsensitiveAndIndexesFollowFavoriteChanges()
    {
        using var library = new TemporaryMusicLibrary();
        var first = CreateTrack(Path.Combine(library.Root, "first.wav"));
        var second = CreateTrack(Path.Combine(library.Root, "second.wav"));
        var service = CreateService(CreateSettings([library.Root]), new FakeScanner((folders, _, _) => Task.FromResult(Success(folders, [first, second]))));
        await service.InitializeAsync();
        var album = Assert.Single(service.Albums);
        Assert.Equal(new[] { first.Id, second.Id }, service.GetAlbumTracks(album.Id.ToUpperInvariant()).Select(track => track.Id));
        Assert.Equal(2, service.GetArtistTracks("ARTIST").Count);
        await service.ToggleFavoriteAsync(first);
        Assert.True(service.GetAlbumTracks(album.Id)[0].IsFavorite);
        Assert.True(service.GetArtistTracks("Artist")[0].IsFavorite);
        Assert.Empty(service.GetAlbumTracks("missing"));
    }

    [Fact]
    public async Task AddingAnExistingOnlineFavoriteDoesNotClearItsFavoriteFlag()
    {
        var service = CreateService(CreateSettings(), new FakeScanner());
        var track = CreateTrack("online://test/song") with { IsRemote = true, Provider = "test" };
        await service.ToggleFavoriteAsync(track);
        Assert.True(Assert.Single(service.Favorites).IsFavorite);
        await service.AddOnlineTrackAsync(track);
        Assert.True(Assert.Single(service.Tracks).IsFavorite);
        Assert.Single(service.Favorites);
    }

    [Fact]
    public async Task SavingResolvedTrackKeepsDescriptorInsteadOfTemporaryPlaybackSource()
    {
        var settings = CreateSettings();
        var service = CreateService(settings, new FakeScanner());
        var track = CreateTrack("online://test/song") with { IsRemote = true, Provider = "test" };
        var resolved = OnlinePlaybackTrack.ApplyResolution(track,
            new OnlinePlaybackResolution("https://example.test/temporary", "test", "song"));
        await service.ToggleFavoriteAsync(resolved);
        Assert.Null(Assert.Single(settings.Current.OnlineLibraryTracks!).PlaybackUrl);
        Assert.Equal(track.Path, Assert.Single(service.Tracks).PlaybackSource);
        Assert.NotNull(resolved.PlaybackUrl);
    }

    [Fact]
    public async Task MixedLibraryPreservesOnlineFavoritesAndInterleavedOrder()
    {
        using var library = new TemporaryMusicLibrary();
        var local = CreateTrack(Path.Combine(library.Root, "song.wav"));
        var online = CreateTrack("online://test/remote") with { IsRemote = true };
        var settings = CreateSettings([library.Root]);
        var scanner = new FakeScanner((folders, _, _) => Task.FromResult(Success(folders, [local])));
        var service = CreateService(settings, scanner);
        await service.InitializeAsync();
        await service.ToggleFavoriteAsync(online);
        await service.ToggleFavoriteAsync(local);
        Assert.Equal(2, service.Favorites.Count);
        await service.PersistFavoriteOrderAsync([online, local]);
        await service.PersistTrackOrderAsync([online, local]);
        var reopened = CreateService(settings, scanner);
        await reopened.InitializeAsync();
        Assert.Equal(new[] { online.Path, local.Path }, reopened.Tracks.Select(t => t.Path));
        Assert.Equal(new[] { online.Path, local.Path }, reopened.Favorites.Select(t => t.Path));
        await reopened.ToggleFavoriteAsync(online);
        Assert.Equal(local.Path, Assert.Single(reopened.Favorites).Path);
        Assert.DoesNotContain(online.Path, settings.Current.FavoriteOrderPaths);
        await reopened.RemoveTrackAsync(online, false);
        Assert.DoesNotContain(online.Path, settings.Current.TrackOrderPaths);
    }

    [Fact]
    public async Task LegacyEntriesWithoutIdsOrPathsCanBeEditedAndRemovedIndependently()
    {
        var settings = CreateSettings();
        var a = new OnlineLibraryTrackEntry("test", "", "", "A", "Artist", "Album", "03:00", null, null, 180, false);
        await settings.SaveAsync(settings.Current with { OnlineLibraryTracks = [a, a with { Title = "B" }] });
        var service = CreateService(settings, new FakeScanner());
        await service.InitializeAsync();
        var first = service.Tracks.Single(t => t.Title == "A");
        await service.ToggleFavoriteAsync(first);
        Assert.Equal(2, settings.Current.OnlineLibraryTracks!.Count);
        await service.RemoveTrackAsync(service.Tracks.Single(t => t.Title == "B"), false);
        var reopened = CreateService(settings, new FakeScanner());
        await reopened.InitializeAsync();
        Assert.Equal(first.Path, Assert.Single(reopened.Tracks).Path);
        Assert.Single(reopened.Favorites);
    }

    [Fact]
    public async Task ColdStartWithUnavailableFoldersStillLoadsOnlineLibraryInSavedOrder()
    {
        var settings = CreateSettings(["offline"]);
        var service = CreateService(settings, new FakeScanner());
        var first = CreateTrack("online://test/a") with { IsRemote = true };
        var second = CreateTrack("online://test/b") with { IsRemote = true };
        await service.ToggleFavoriteAsync(first);
        await service.AddOnlineTrackAsync(second);
        await service.PersistTrackOrderAsync([second, first]);
        var reopened = CreateService(settings, new FakeScanner((_, _, _) =>
            Task.FromResult(new LibraryScanResult([], [new("offline", false, "offline")], ["offline"], "offline"))));
        await reopened.InitializeAsync();
        Assert.Equal("offline", reopened.Error);
        Assert.Equal(new[] { second.Path, first.Path }, reopened.Tracks.Select(t => t.Path));
        Assert.Equal(first.Path, Assert.Single(reopened.Favorites).Path);
    }

    [Fact]
    public async Task FolderlessInitializationRetainsSavedOnlineFavoriteOrder()
    {
        var settings = CreateSettings();
        var service = CreateService(settings, new FakeScanner());
        var first = CreateTrack("online://test/a") with { IsRemote = true };
        var second = CreateTrack("online://test/b") with { IsRemote = true };
        await service.ToggleFavoriteAsync(first);
        await service.ToggleFavoriteAsync(second);
        await service.PersistFavoriteOrderAsync(new[] { second, first });
        var reopened = CreateService(settings, new FakeScanner());
        await reopened.InitializeAsync();
        Assert.Equal(new[] { second.Path, first.Path }, reopened.Favorites.Select(track => track.Path));
    }

    [Theory]
    [InlineData("Daniel Caesar, Bon Iver", "Daniel Caesar|Bon Iver")]
    [InlineData(" Daniel  Caesar (feat. Bon Iver) ", "Daniel Caesar|Bon Iver")]
    [InlineData("A & B ft. C；D、E/F，a", "A|B|C|D|E|F")]
    [InlineData("AC/DC", "AC/DC")]
    [InlineData("Tyler, The Creator, Daniel Caesar", "Tyler, The Creator|Daniel Caesar")]
    [InlineData("Simon&Garfunkel", "Simon&Garfunkel")]
    public void SplitCreditsPreserveDistinctArtists(string raw, string expected) =>
        Assert.Equal(expected, string.Join("|", ArtistCredits.Names(raw)));

    [Fact]
    public async Task CollaborationsShareArtistCardsAndAlbumAndRetainOriginalCredit()
    {
        var settings = CreateSettings();
        var service = CreateService(settings, new FakeScanner());
        var solo = CreateTrack("online://test/a") with { Artist = "Daniel Caesar", IsRemote = true };
        var duet = CreateTrack("online://test/b") with { Artist = "Daniel Caesar, Bon Iver", IsRemote = true };
        await service.AddOnlineTrackAsync(solo);
        await service.AddOnlineTrackAsync(duet);
        Assert.Equal(2, service.Artists.Count);
        Assert.Equal(2, service.GetArtistTracks("daniel caesar").Count);
        Assert.Equal(duet, Assert.Single(service.GetArtistTracks("Bon Iver")));
        await service.RenameAlbumAsync(Assert.Single(service.Albums), "New title");
        var reopened = CreateService(settings, new FakeScanner());
        await reopened.InitializeAsync();
        Assert.All(reopened.Tracks, t => Assert.Equal("New title", t.Album));
        Assert.Equal(duet.Artist, Assert.Single(reopened.GetArtistTracks("Bon Iver")).Artist);
    }

    [Fact]
    public async Task AlbumRenameWritesEveryFileAndSurvivesRescanWithoutTouchingNamesake()
    {
        using var library = new TemporaryMusicLibrary();
        var first = library.CreateWave("1.wav", "First", "Artist", "Original");
        var second = library.CreateWave("2.wav", "Second", "Artist", "Original");
        var other = library.CreateWave("3.wav", "Third", "Other", "Original");
        var original = File.ReadAllBytes(other);
        var settings = CreateSettings([library.Root], [first]);
        var service = CreateService(settings, new LocalMusicScanner());
        await service.InitializeAsync();
        var album = service.Albums.Single(a => a.Artist == "Artist");
        await service.RenameAlbumAsync(album, " 新专辑 ");
        Assert.Equal("新专辑", Assert.Single(service.Favorites).Album);
        await service.RescanAsync();
        Assert.Equal(2, service.Albums.Single(a => a.Title == "新专辑").TrackCount);
        foreach (var path in new[] { first, second })
        {
            using var audio = TagLib.File.Create(path);
            Assert.Equal("新专辑", audio.Tag.Album);
            var rescanned = service.Tracks.Single(t => t.Path == path);
            Assert.Equal("Artist", rescanned.Artist);
            Assert.Equal(path == first ? "First" : "Second", rescanned.Title);
        }
        Assert.Equal(original, File.ReadAllBytes(other));
        Assert.Empty(Directory.GetFiles(library.Root, ".prism-*"));
    }

    [Fact]
    public async Task AlbumRenameRollsBackFilesIfOnlineMetadataCannotBeSaved()
    {
        using var library = new TemporaryMusicLibrary();
        var file = library.CreateWave("song.wav", "Music", "Artist", "Album");
        var original = File.ReadAllBytes(file);
        var settings = CreateSettings([library.Root]);
        var service = CreateService(settings, new LocalMusicScanner());
        await service.InitializeAsync();
        await service.AddOnlineTrackAsync(CreateTrack("online://test/one") with { IsRemote = true });
        var album = Assert.Single(service.Albums);
        settings.FailNextSave = true;
        await Assert.ThrowsAsync<IOException>(() => service.RenameAlbumAsync(album, "Other"));
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.Equal("Album", Assert.Single(settings.Current.OnlineLibraryTracks!).Album);
        Assert.Equal(2, service.GetAlbumTracks(album.Id).Count);
        Assert.Empty(Directory.GetFiles(library.Root, ".prism-*"));
    }

    [Fact]
    public async Task ReadOnlyFileBlocksWholeAlbumAndPreservesOriginalBytes()
    {
        using var library = new TemporaryMusicLibrary();
        var first = library.CreateWave("a.wav", "First", "Artist", "Album");
        var last = library.CreateWave("b.wav", "Last", "Artist", "Album");
        var before = File.ReadAllBytes(first);
        var service = CreateService(CreateSettings([library.Root]), new LocalMusicScanner());
        await service.InitializeAsync();
        File.SetAttributes(last, FileAttributes.ReadOnly);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => service.RenameAlbumAsync(Assert.Single(service.Albums), "Other"));
            Assert.Equal(before, File.ReadAllBytes(first));
            Assert.Empty(Directory.GetFiles(library.Root, ".prism-*"));
            Assert.Equal("Album", Assert.Single(service.Albums).Title);
        }
        finally { File.SetAttributes(last, FileAttributes.Normal); }
    }

    [Fact]
    public async Task CompilationGroupsByAlbumArtistAndRetainsAllPerformerTags()
    {
        using var library = new TemporaryMusicLibrary();
        var first = library.CreateWave("first.wav");
        var second = library.CreateWave("second.wav");
        foreach (var file in new[] { first, second })
        {
            using var audio = TagLib.File.Create(file);
            audio.Tag.Album = "Record";
            audio.Tag.Performers = file == first ? ["Daniel Caesar", "Bon Iver"] : ["Another Performer"];
            audio.Tag.AlbumArtists = ["Various Artists"];
            audio.Save();
        }
        var service = CreateService(CreateSettings([library.Root]), new LocalMusicScanner());
        await service.InitializeAsync();
        var album = Assert.Single(service.Albums);
        Assert.Equal(2, album.TrackCount);
        Assert.Equal("Various Artists", album.Artist);
        Assert.Equal(first, Assert.Single(service.GetArtistTracks("Bon Iver")).Path);
        await service.RenameAlbumAsync(album, "Record Two");
        using var updated = TagLib.File.Create(first);
        Assert.Equal("Record Two", updated.Tag.Album);
        Assert.Equal(new[] { "Daniel Caesar", "Bon Iver" }, updated.Tag.Performers);
        Assert.Equal("Various Artists", updated.Tag.FirstAlbumArtist);
    }

    private static LibraryService CreateService(
        FakeSettingsService settings,
        ILocalMusicScanner scanner,
        IUiDispatcher? dispatcher = null) =>
        new(settings, new FakeCoverService(), scanner, dispatcher ?? new RecordingDispatcher());

    private static FakeSettingsService CreateSettings(
        IReadOnlyList<string>? folders = null,
        IReadOnlyList<string>? favoritePaths = null) =>
        new(new SettingsSnapshot(
            "zh-CN",
            false,
            true,
            "wasapi_shared",
            "auto",
            true,
            220,
            folders ?? [],
            favoritePaths ?? [],
            [],
            [],
            [],
            [],
            new FlutterPreferencesMigrationResult(
                string.Empty,
                false,
                0,
                DateTimeOffset.MinValue,
                new Dictionary<string, object?>())));

    private static LibraryScanResult Success(
        IReadOnlyList<string> folders,
        IReadOnlyList<TrackModel> tracks) =>
        new(
            tracks,
            folders.Select(path => new LibraryFolderStatus(path, true, null)).ToList(),
            [],
            null);

    private static TrackModel CreateTrack(string path) =>
        new(path, path, Path.GetFileNameWithoutExtension(path), "Artist", "Album", "01:00", null);

    private sealed class FakeScanner : ILocalMusicScanner
    {
        private readonly Queue<Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, CancellationToken, Task<LibraryScanResult>>> _responses = new();
        private readonly Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, CancellationToken, Task<LibraryScanResult>>? _defaultResponse;
        private readonly TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeScanner(Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, CancellationToken, Task<LibraryScanResult>>? response = null)
        {
            _defaultResponse = response;
        }

        public int CallCount { get; private set; }

        public void Enqueue(Func<IReadOnlyList<string>, IReadOnlyDictionary<string, string>, CancellationToken, Task<LibraryScanResult>> response) =>
            _responses.Enqueue(response);

        public Task<LibraryScanResult> ScanAsync(
            IReadOnlyList<string> folders,
            IReadOnlyDictionary<string, string> customCoverPaths,
            IProgress<LibraryScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            CallCount++;
            _called.TrySetResult();
            var response = _responses.Count > 0 ? _responses.Dequeue() : _defaultResponse;
            return response is null
                ? Task.FromResult(Success(folders, []))
                : response(folders, customCoverPaths, cancellationToken);
        }

        public async Task WaitForCallsAsync(int count)
        {
            while (CallCount < count)
            {
                await _called.Task.WaitAsync(TimeSpan.FromSeconds(2));
                await Task.Yield();
            }
        }
    }

    private sealed class FakeSettingsService(SettingsSnapshot current) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = current;
        public int SaveCount { get; private set; }
        public bool FailNextSave { get; set; }
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            if (FailNextSave) { FailNextSave = false; throw new IOException("Write failed"); }
            SaveCount++;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingDispatcher : IUiDispatcher
    {
        public int EnqueueCount { get; private set; }

        public bool HasThreadAccess => true;

        public void Enqueue(Action action)
        {
            EnqueueCount++;
            action();
        }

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

    private sealed class FakeCoverService : ICoverService
    {
        public event EventHandler<CoverChangedEventArgs>? CoverChanged
        {
            add { }
            remove { }
        }
        public string? ResolveCoverPath(TrackModel track) => track.CoverPath;
        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CoverSearchResultModel>>([]);
        public Task<string> ApplyOnlineCoverAsync(TrackModel track, CoverSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }
}
