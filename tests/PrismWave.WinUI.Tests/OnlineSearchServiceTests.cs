using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class OnlineSearchServiceTests
{
    [Fact]
    public async Task SearchAsync_KeepsMatchingTracksFromDifferentSources()
    {
        var local = new TrackModel(
            "local-song",
            @"C:\Music\Song.flac",
            "Song",
            "Artist",
            "Local Album",
            "02:00",
            @"C:\Covers\Song.jpg");
        var library = new FakeLibraryService(new[] { local });
        var online = new FakeProviderService(new[]
        {
            new OnlineProviderTrackModel(
                "netease",
                "123",
                "Song",
                "Artist",
                "Online Album",
                120,
                "https://cover.test/duplicate.jpg"),
            new OnlineProviderTrackModel(
                "qq",
                "qq-2",
                "Another Song",
                "Other Artist",
                "Online Album",
                180,
                "https://cover.test/other.jpg")
        });
        var service = new OnlineSearchService(library, online);

        var results = await service.SearchAsync("Song");

        Assert.Equal(3, results.Count);
        Assert.True(results[0].IsLocal);
        Assert.Equal(local.Path, results[0].Source);
        Assert.Contains(results, result => result.Provider == "NetEase" && result.Source == "online://netease/123");
        Assert.Contains(results, result => result.Provider == "QQ Music" && result.Source == "online://qq/qq-2");
    }

    [Fact]
    public async Task SearchProviderAsync_RequestsOnlyTheSelectedProvider()
    {
        var library = new FakeLibraryService(Array.Empty<TrackModel>());
        var online = new FakeProviderService(new[]
        {
            new OnlineProviderTrackModel("netease", "1", "Song", "Artist", "Album", 120),
            new OnlineProviderTrackModel("qq", "2", "Song", "Artist", "Album", 121)
        });
        var service = new OnlineSearchService(library, online);

        var results = await service.SearchProviderAsync("Song", "qq");

        Assert.Equal("qq", online.LastDirectProvider);
        Assert.Empty(online.LastRequestedProviders);
        Assert.Single(results);
        Assert.Equal("QQ Music", results[0].Provider);
    }

    [Fact]
    public async Task SearchLocalAsync_DoesNotContactOnlineProviders()
    {
        var track = new TrackModel("1", @"C:\Music\Song.flac", "Song", "Artist", "Album", "02:00", null);
        var online = new FakeProviderService(Array.Empty<OnlineProviderTrackModel>());
        var service = new OnlineSearchService(new FakeLibraryService(new[] { track }), online);

        var results = await service.SearchLocalAsync("Song");

        Assert.Single(results);
        Assert.Empty(online.LastRequestedProviders);
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_DefaultImplementationOnlyYieldsOnlineResults()
    {
        var local = new SearchResultModel("Song", "Artist", "Album", "Local", "02:00", true);
        var online = new SearchResultModel("Song", "Artist", "Album", "NetEase", "02:00", false);
        IOnlineSearchService mixed = new AggregateSearchService([local, online]);
        IOnlineSearchService localOnly = new AggregateSearchService([local]);

        var batches = await mixed.SearchOnlineBatchesAsync("Song").ToListAsync();

        Assert.Equal(online, Assert.Single(Assert.Single(batches)));
        Assert.Empty(await localOnly.SearchOnlineBatchesAsync("Song").ToListAsync());
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_StreamsCumulativeSnapshotsInCompletionOrderWithoutScanningLocal()
    {
        var netease = new OnlineProviderTrackModel("netease", "1", "Song", "Artist", "Album", 120);
        var qq = netease with { Provider = "qq" };
        var audius = netease with { Provider = "audius", DirectAudioUrl = "https://audio.test/song" };
        var prefix = qq with { ProviderTrackId = "2", Title = "Song Live" };
        var gates = new[] { "netease", "qq", "audius" }.ToDictionary(
            key => key,
            _ => new TaskCompletionSource<IReadOnlyList<OnlineProviderTrackModel>>(
                TaskCreationOptions.RunContinuationsAsynchronously));
        var online = new FakeProviderService([netease, prefix, qq, audius])
        {
            SearchProviders = ["netease", "qq", "audius", "QQ"],
            OnSearch = (provider, token) => gates[provider].Task.WaitAsync(token)
        };
        var local = new TrackModel("local", @"C:\Music\A.flac", "A", "Artist", "Song", "02:00", null);
        var library = new FakeLibraryService([local]);
        var service = new OnlineSearchService(library, online);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var batches = service.SearchOnlineBatchesAsync("  Song  ", timeout.Token).GetAsyncEnumerator();

        var firstMove = batches.MoveNextAsync().AsTask();
        Assert.Equal(new[] { "netease", "qq", "audius" }, online.DirectRequests);
        Assert.Equal("Song", online.LastQuery);
        gates["audius"].SetResult([audius]);
        Assert.True(await firstMove);
        var first = batches.Current;
        Assert.Equal("audius", Assert.Single(first).ProviderKey);

        gates["qq"].SetResult([prefix, qq]);
        Assert.True(await batches.MoveNextAsync());
        var second = batches.Current;
        Assert.Equal(new[] { qq.Descriptor, prefix.Descriptor, audius.Descriptor }, second.Select(r => r.Source));

        gates["netease"].SetResult([netease]);
        Assert.True(await batches.MoveNextAsync());
        var final = batches.Current;
        Assert.Equal(new[] { netease.Descriptor, qq.Descriptor, prefix.Descriptor, audius.Descriptor },
            final.Select(r => r.Source));
        Assert.False(await batches.MoveNextAsync());
        Assert.Single(first);
        Assert.Equal(3, second.Count);
        Assert.Equal(0, library.TrackReads);
        Assert.Equal(0, online.AggregateCalls);
        Assert.Empty(online.LastRequestedProviders);

        var merged = await service.SearchAsync("Song");
        Assert.True(merged[0].IsLocal);
        Assert.Equal(final, merged.Skip(1));
    }

    [Fact]
    public async Task MissingMiguCoverUsesOnlyMatchingArtworkAsOtherProvidersArrive()
    {
        var missing = new OnlineProviderTrackModel("migu", "mg", "晴天", "周杰伦", "叶惠美", 270,
            DirectAudioUrl: "https://audio.test/mg");
        var original = missing with { ProviderTrackId = "mg2", CoverUrl = "https://img.test/original.jpg" };
        var match = missing with { Provider = "netease", CoverUrl = "https://img.test/match.jpg", DurationSeconds = 271,
            DirectAudioUrl = null };
        OnlineProviderTrackModel[] other =
        [
            match with { ProviderTrackId = "a", Artist = "另一位歌手", CoverUrl = "https://img.test/other.jpg" },
            match with { ProviderTrackId = "b", Title = "晴天 (Live)", CoverUrl = "https://img.test/live.jpg" },
            match with { ProviderTrackId = "c", Album = "演唱会", CoverUrl = "https://img.test/album.jpg" },
            match with { ProviderTrackId = "d", DurationSeconds = 310, CoverUrl = "https://img.test/long.jpg" },
            match with { ProviderTrackId = "e", CoverUrl = "/not-an-online-cover" }
        ];
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var providers = new FakeProviderService([missing, original, .. other, match])
        {
            SearchProviders = ["migu", "netease"],
            OnSearch = async (provider, token) =>
            {
                if (provider == "migu") return [missing, original];
                await ready.Task.WaitAsync(token);
                return [.. other, match];
            }
        };
        var service = new OnlineSearchService(new FakeLibraryService([]), providers);
        await using var batches = service.SearchOnlineBatchesAsync("晴天").GetAsyncEnumerator();
        Assert.True(await batches.MoveNextAsync());
        var first = batches.Current.Single(result => result.Source == missing.Descriptor);
        Assert.Null(first.CoverPath);
        ready.SetResult();
        Assert.True(await batches.MoveNextAsync());
        var final = batches.Current;
        Assert.Equal(first with { CoverPath = match.CoverUrl }, final.Single(result => result.Source == missing.Descriptor));
        Assert.Equal(original.CoverUrl, final.Single(result => result.Source == original.Descriptor).CoverPath);
        Assert.Null(first.CoverPath);
        Assert.Equal(new[] { "migu", "netease" }, providers.DirectRequests);
        Assert.Equal(final, await service.SearchAsync("晴天"));

        var noMatch = new OnlineSearchService(new FakeLibraryService([]), new FakeProviderService([missing, .. other]));
        Assert.Null((await noMatch.SearchAsync("晴天")).Single(result => result.Source == missing.Descriptor).CoverPath);
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_AllSixDomesticProvidersOutrankAudiusEvenForWeakerMatches()
    {
        string[] domestic = ["netease", "kuwo", "migu", "qq", "kugou", "taihe"];
        var audius = new OnlineProviderTrackModel("Audius", "1", "Song", "Artist", "Album", 120);
        var tracks = domestic.Select(provider => audius with { Provider = provider, Title = "Other" })
            .Prepend(audius).ToArray();
        var online = new FakeProviderService(tracks) { SearchProviders = ["audius", .. domestic] };
        var service = new OnlineSearchService(new FakeLibraryService([]), online);

        var snapshots = await service.SearchOnlineBatchesAsync("Song").ToListAsync();

        Assert.Equal(domestic.Append("Audius"), snapshots[^1].Select(result => result.ProviderKey));
        Assert.Equal(snapshots[^1], await service.SearchAsync("Song"));
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_IsolatesFailuresAndSkipsEmptyAndDuplicateResults()
    {
        var track = new OnlineProviderTrackModel("qq", "abc", "Song", "Artist", "Album", 120);
        var online = new FakeProviderService([])
        {
            SearchProviders = ["netease", "kuwo", "migu", "qq", "taihe"],
            OnSearch = (provider, _) => provider switch
            {
                "netease" => throw new InvalidOperationException("Unavailable"),
                "kuwo" => Task.FromCanceled<IReadOnlyList<OnlineProviderTrackModel>>(new CancellationToken(true)),
                "migu" => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([]),
                "qq" => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
                    [track, track with { ProviderTrackId = "ABC" }, track with { ProviderTrackId = " " }]),
                _ => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>([track])
            }
        };
        var service = new OnlineSearchService(new FakeLibraryService([]), online);

        var snapshots = await service.SearchOnlineBatchesAsync("Song").ToListAsync();

        Assert.Equal(track.Descriptor, Assert.Single(Assert.Single(snapshots)).Source);
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_CancelsPendingSearchThroughEnumeratorToken()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<OnlineProviderTrackModel>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken providerToken = default;
        var online = new FakeProviderService([])
        {
            SearchProviders = ["qq"],
            OnSearch = (_, token) =>
            {
                providerToken = token;
                return pending.Task.WaitAsync(token);
            }
        };
        var service = new OnlineSearchService(new FakeLibraryService([]), online);
        using var cancellation = new CancellationTokenSource();
        await using var batches = service.SearchOnlineBatchesAsync("Song").GetAsyncEnumerator(cancellation.Token);

        var move = batches.MoveNextAsync().AsTask();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(providerToken.IsCancellationRequested);
    }

    [Fact]
    public async Task SearchOnlineBatchesAsync_SkipsBlankQueriesAndLimitsResultsAfterRanking()
    {
        var tracks = Enumerable.Range(0, 81)
            .Select(i => new OnlineProviderTrackModel("qq", i.ToString(), i == 80 ? "Song" : "Other", "A", "B", 120))
            .ToList();
        var online = new FakeProviderService(tracks) { SearchProviders = ["qq"] };
        var service = new OnlineSearchService(new FakeLibraryService([]), online);

        Assert.Empty(await service.SearchOnlineBatchesAsync("   ").ToListAsync());
        Assert.Empty(online.DirectRequests);
        var snapshot = Assert.Single(await service.SearchOnlineBatchesAsync("Song").ToListAsync());

        Assert.Equal(80, snapshot.Count);
        Assert.Equal("Song", snapshot[0].Title);
        Assert.Equal(snapshot, await service.SearchAsync("Song"));
    }

    private sealed class AggregateSearchService(IReadOnlyList<SearchResultModel> results) : IOnlineSearchService
    {
        public Task<IReadOnlyList<SearchResultModel>> SearchAsync(
            string query, CancellationToken cancellationToken = default) => Task.FromResult(results);
    }

    private sealed class FakeProviderService(IReadOnlyList<OnlineProviderTrackModel> results) : IOnlineProviderService
    {
        public IReadOnlyList<string> SearchProviders { get; init; } = [];
        public Func<string, CancellationToken, Task<IReadOnlyList<OnlineProviderTrackModel>>>? OnSearch { get; init; }
        public List<string> DirectRequests { get; } = [];
        public int AggregateCalls { get; private set; }
        public string? LastQuery { get; private set; }
        public IReadOnlyList<string> LastRequestedProviders { get; private set; } = Array.Empty<string>();
        public string? LastDirectProvider { get; private set; }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            AggregateCalls++;
            return Task.FromResult(results);
        }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
            string query,
            IReadOnlyCollection<string> providers,
            CancellationToken cancellationToken = default)
        {
            LastRequestedProviders = providers.ToList();
            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
                results.Where(result => providers.Contains(result.Provider, StringComparer.OrdinalIgnoreCase)).ToList());
        }

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(
            string query,
            string provider,
            CancellationToken cancellationToken = default)
        {
            LastDirectProvider = provider;
            DirectRequests.Add(provider);
            LastQuery = query;
            if (OnSearch is not null)
            {
                return OnSearch(provider, cancellationToken);
            }

            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
                results.Where(result => string.Equals(
                    result.Provider,
                    provider,
                    StringComparison.OrdinalIgnoreCase)).ToList());
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(
            string provider,
            string providerTrackId,
            string? coverUrl = null,
            double durationSeconds = 0,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
            TrackModel track,
            string? preferredProvider = null,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public void InvalidatePlaybackUrl(string playbackUrl)
        {
        }
    }

    private sealed class FakeLibraryService(IReadOnlyList<TrackModel> tracks) : ILibraryService
    {
        public int TrackReads { get; private set; }
        public IReadOnlyList<TrackModel> Tracks
        {
            get
            {
                TrackReads++;
                return tracks;
            }
        }

        public IReadOnlyList<string> Folders { get; } = Array.Empty<string>();
        public IReadOnlyList<AlbumModel> Albums { get; } = Array.Empty<AlbumModel>();
        public IReadOnlyList<ArtistModel> Artists { get; } = Array.Empty<ArtistModel>();
        public IReadOnlyList<TrackModel> Favorites { get; } = Array.Empty<TrackModel>();
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged
        {
            add { }
            remove { }
        }

        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;
        public Task ToggleFavoriteAsync(TrackModel track) => Task.CompletedTask;
        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId) => Array.Empty<TrackModel>();
        public IReadOnlyList<TrackModel> GetArtistTracks(string artistName) => Array.Empty<TrackModel>();
    }
}
