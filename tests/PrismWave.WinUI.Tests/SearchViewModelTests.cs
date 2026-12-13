using System.Collections.Specialized;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Search;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class SearchViewModelTests
{
    [Fact]
    public async Task EditingQuery_DoesNotSearchOrWriteHistory()
    {
        var search = new FakeSearchService();
        var settings = new FakeSettingsService(CreateSettings());
        var viewModel = CreateViewModel(search, settings);

        viewModel.Query = "Song";
        await Task.Delay(420);

        Assert.Empty(search.Calls);
        Assert.Empty(viewModel.History);
        Assert.False(viewModel.HasSubmittedSearch);
    }

    [Fact]
    public async Task SubmitSearch_StartsOnlineBeforeLocalButDisplaysLocalFirst()
    {
        var search = new FakeSearchService();
        var accounts = new FakeAccountService(
            new OnlineAccountSnapshot("netease", OnlineProviderAuthState.Disconnected),
            new OnlineAccountSnapshot("qq", OnlineProviderAuthState.Disconnected));
        var settings = new FakeSettingsService(CreateSettings());
        var viewModel = CreateViewModel(search, settings, accounts);
        viewModel.Query = "Song";

        await viewModel.RunSearchCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "online:Song", "local:Song" }, search.Calls);
        Assert.Equal(new[] { "local", "online" }, viewModel.DisplayItems.Where(item => item.IsHeader).Select(item => item.SourceKey));
        Assert.Equal("Song", viewModel.History[0]);
        Assert.True(viewModel.HasSubmittedSearch);
        Assert.Contains(viewModel.DisplayItems, item => item.Header == "本地音乐");
        Assert.Contains(viewModel.DisplayItems, item => item.Header == "在线音乐");
    }

    [Fact]
    public async Task CumulativeBatches_KeepRowsAndLoadingStatusAndUpdatePlaybackOrder()
    {
        var first = OnlineResult("First");
        var second = OnlineResult("Second");
        var nextBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> Batches(string query)
        {
            yield return [first, second, OnlineResult("Evicted")];
            await nextBatch.Task;
            yield return [second with { }, OnlineResult("New"), first with { }];
        }

        var search = new StreamingSearchService(Batches)
        {
            LocalResults = Task.FromResult<IReadOnlyList<SearchResultModel>>(
                [new SearchResultModel("Local", "Artist", "Album", "Local", "03:00", true, "song.mp3")])
        };
        var playback = new FakePlaybackService();
        var vm = new SearchViewModel(search, playback, new FakeSettingsService(CreateSettings()), new FakeAccountService());
        vm.Query = "Song";
        var running = vm.RunSearchCommand.ExecuteAsync(null);

        Assert.True(vm.IsSearching);
        Assert.True(vm.HasResults);
        Assert.False(vm.ShowNoResults);
        var initial = vm.DisplayItems.ToArray();
        Assert.Equal("正在搜索…", Assert.Single(initial, item => item.IsLoadingStatus).StatusMessage);
        Assert.True(initial[^1].IsLoadingStatus);
        Assert.Equal("online", initial[^1].SourceKey);
        vm.PlaySearchResultCommand.Execute(first);
        Assert.Equal(new[] { "Local", "First", "Second", "Evicted" }, playback.LastQueue.Select(track => track.Title));
        var changes = new List<NotifyCollectionChangedAction>();
        vm.DisplayItems.CollectionChanged += (_, args) => changes.Add(args.Action);

        nextBatch.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
        Assert.False(vm.IsSearching);
        Assert.DoesNotContain(vm.DisplayItems, item => item.IsStatus);
        Assert.Same(initial[0], vm.DisplayItems[0]); // Local header and result
        Assert.Same(initial[1], vm.DisplayItems[1]);
        Assert.Same(initial[2], vm.DisplayItems[2]); // Online header
        Assert.Same(initial[4], vm.DisplayItems[3]); // Second moved ahead of First
        Assert.Same(initial[3], vm.DisplayItems[5]);
        Assert.True(vm.DisplayItems[5].IsCurrent);
        vm.PlaySearchResultCommand.Execute(second);
        Assert.Equal(new[] { "Local", "Second", "New", "First" }, playback.LastQueue.Select(track => track.Title));
    }

    [Fact]
    public async Task OnlineResult_IsVisibleBeforeLocalFinishesAndSurvivesLateStreamFailure()
    {
        var local = new TaskCompletionSource<IReadOnlyList<SearchResultModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var localDisplayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> Batches(string query)
        {
            yield return [OnlineResult(query)];
            await localDisplayed.Task;
            throw new HttpRequestException("offline");
        }

        var search = new StreamingSearchService(Batches) { LocalResults = local.Task };
        var vm = CreateViewModel(search, new FakeSettingsService(CreateSettings()));
        vm.Query = "Song";
        var running = vm.RunSearchCommand.ExecuteAsync(null);
        var early = Assert.Single(vm.DisplayItems, item => item.IsTrack);
        Assert.True(vm.HasResults);
        Assert.Equal(new[] { "local", "online" }, vm.DisplayItems.Where(item => item.IsLoadingStatus).Select(item => item.SourceKey));

        vm.DisplayItems.CollectionChanged += (_, _) =>
        {
            if (!vm.DisplayItems.Any(item => item.SourceKey == "local" && item.IsLoadingStatus))
            {
                localDisplayed.TrySetResult();
            }
        };
        local.SetResult([new SearchResultModel("Local", "Artist", "Album", "Local", "03:00", true)]);
        await running.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Same(early, vm.DisplayItems[3]);
        Assert.Equal("Local", vm.DisplayItems[1].Result?.Title);
        Assert.True(vm.DisplayItems[^1].IsErrorStatus);
        Assert.Contains("offline", vm.DisplayItems[^1].StatusMessage);
        Assert.DoesNotContain(vm.DisplayItems, item => item.IsLoadingStatus);
        Assert.False(vm.IsSearching);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangingHistoryQuery_IgnoresLateBatchesOrErrorsWhileNextSearchIsBusy(bool failLate)
    {
        var releaseOld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseNew = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> Batches(string query)
        {
            yield return [OnlineResult(query)];
            if (query == "First")
            {
                // Simulate a provider that ignores cancellation.
                await releaseOld.Task;
                if (failLate) throw new HttpRequestException("stale error");
                yield return [OnlineResult("Stale")];
            }
            else
            {
                await releaseNew.Task;
            }
        }

        var search = new StreamingSearchService(Batches);
        var vm = CreateViewModel(search, new FakeSettingsService(CreateSettings()));
        var first = vm.SelectHistoryCommand.ExecuteAsync("First");
        var oldToken = search.OnlineToken;
        Assert.True(vm.SelectHistoryCommand.CanExecute("Second"));
        var second = vm.SelectHistoryCommand.ExecuteAsync("Second");
        Assert.True(oldToken.IsCancellationRequested);
        var currentRows = vm.DisplayItems.ToArray();
        releaseOld.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(vm.IsSearching);
        Assert.False(vm.HasError);
        Assert.Equal(currentRows, vm.DisplayItems);
        Assert.Equal("Second", Assert.Single(vm.DisplayItems, item => item.IsTrack).Result?.Title);
        Assert.True(vm.DisplayItems[^1].IsLoadingStatus);
        releaseNew.SetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.IsSearching);
        Assert.DoesNotContain(vm.DisplayItems, item => item.IsStatus);
    }

    [Fact]
    public async Task EmptySnapshot_ShowsNoResultsOnlyAfterEnumerationFinishes()
    {
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<IReadOnlyList<SearchResultModel>> Batches(string query)
        {
            yield return [];
            await finish.Task;
        }

        var vm = CreateViewModel(new StreamingSearchService(Batches), new FakeSettingsService(CreateSettings()));
        vm.Query = "Missing";
        var running = vm.RunSearchCommand.ExecuteAsync(null);
        Assert.False(vm.ShowNoResults);
        Assert.True(vm.DisplayItems[^1].IsLoadingStatus);
        finish.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.ShowNoResults);
        Assert.DoesNotContain(vm.DisplayItems, item => item.IsStatus);
    }

    [Fact]
    public async Task SelectingHistory_MovesItToFrontAndExecutesSearch()
    {
        var settings = new FakeSettingsService(CreateSettings(["First", "Second"]));
        var search = new FakeSearchService();
        var viewModel = CreateViewModel(search, settings);

        await viewModel.SelectHistoryCommand.ExecuteAsync("Second");

        Assert.Equal("Second", viewModel.Query);
        Assert.Equal(new[] { "Second", "First" }, viewModel.History);
        Assert.Contains("local:Second", search.Calls);
    }

    [Fact]
    public async Task NewSubmission_PreventsOlderResultsFromReplacingIt()
    {
        var search = new FakeSearchService { DelayFirstRequest = true };
        var viewModel = CreateViewModel(search, new FakeSettingsService(CreateSettings()));
        viewModel.Query = "First";
        var first = viewModel.RunSearchCommand.ExecuteAsync(null);
        await search.FirstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        viewModel.Query = "Second";
        Assert.True(viewModel.RunSearchCommand.CanExecute(null));
        var second = viewModel.RunSearchCommand.ExecuteAsync(null);
        search.ReleaseFirstRequest.TrySetResult();

        await Task.WhenAll(first, second);

        Assert.DoesNotContain(viewModel.DisplayItems, item => item.Result?.Title == "First");
        Assert.Contains(viewModel.DisplayItems, item => item.Result?.Title == "Second");
    }

    [Fact]
    public async Task ProviderFailure_LeavesSuccessfulSourcesVisibleAndShowsInlineError()
    {
        var search = new FakeSearchService { FailingProvider = "netease" };
        var accounts = new FakeAccountService(
            new OnlineAccountSnapshot("netease", OnlineProviderAuthState.Disconnected));
        var viewModel = CreateViewModel(search, new FakeSettingsService(CreateSettings()), accounts);
        viewModel.Query = "Song";

        await viewModel.RunSearchCommand.ExecuteAsync(null);

        Assert.Contains(viewModel.DisplayItems, item => item.Result?.Provider == "Local");
        Assert.Contains(viewModel.DisplayItems, item =>
            item.SourceKey == "online"
            && item.IsErrorStatus
            && item.StatusMessage?.Contains("暂时不可用", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task PlayingSearchResult_UsesLocalThenOnlineDisplayOrderAsQueue()
    {
        var search = new FakeSearchService();
        var playback = new FakePlaybackService();
        var viewModel = new SearchViewModel(
            search,
            playback,
            new FakeSettingsService(CreateSettings()),
            new FakeAccountService());
        viewModel.Query = "Song";
        await viewModel.RunSearchCommand.ExecuteAsync(null);
        var onlineResult = Assert.Single(
            viewModel.DisplayItems,
            item => item.IsTrack && item.Result is { IsLocal: false }).Result!;

        viewModel.PlaySearchResultCommand.Execute(onlineResult);

        Assert.Equal(2, playback.LastQueue.Count);
        Assert.True(playback.LastQueue[0].IsRemote == false);
        Assert.True(playback.LastQueue[1].IsRemote);
        Assert.Equal(onlineResult.Title, playback.LastPlayed?.Title);
    }

    [Fact]
    public async Task SlowHistorySaveCannotLetAnOlderSearchReplaceTheLatestResults()
    {
        var settings = new FakeSettingsService(CreateSettings()) { DelayFirstSave = true };
        var search = new FakeSearchService();
        var vm = CreateViewModel(search, settings);
        vm.Query = "First";
        var first = vm.RunSearchCommand.ExecuteAsync(null);
        await settings.FirstSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.IsSearching);
        Assert.Contains(vm.DisplayItems, item => item.Result?.Title == "First" && item.SourceKey == "online");
        vm.Query = "Second";
        await vm.SelectHistoryCommand.ExecuteAsync("Second");
        settings.ReleaseFirstSave.SetResult();
        await first;
        Assert.False(vm.IsSearching);
        Assert.Equal(new[] { "online:First", "local:First", "online:Second", "local:Second" }, search.Calls);
        Assert.Equal(new[] { "Second", "First" }, settings.Current.SearchHistory);
        Assert.DoesNotContain(vm.DisplayItems, item => item.Result?.Title == "First");
        Assert.Contains(vm.DisplayItems, item => item.Result?.Title == "Second");
        Assert.DoesNotContain(vm.DisplayItems, item => item.StatusMessage == "正在搜索…");
    }

    [Fact]
    public async Task EmptySubmissionDoesNotLeaveAnActiveSearchPermanentlyBusy()
    {
        var search = new FakeSearchService { DelayFirstRequest = true };
        var vm = CreateViewModel(search, new FakeSettingsService(CreateSettings()));
        vm.Query = "First";
        var first = vm.RunSearchCommand.ExecuteAsync(null);
        await search.FirstRequestStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        vm.Query = " ";
        await vm.SelectHistoryCommand.ExecuteAsync(" ");
        search.ReleaseFirstRequest.SetResult();
        await first;
        Assert.False(vm.IsSearching);
        Assert.Contains(vm.DisplayItems, item => item.Result?.Title == "First");
    }

    [Fact]
    public async Task HistoryWriteFailureStillAllowsSearchAndStopsTheBusyState()
    {
        var settings = new FakeSettingsService(CreateSettings()) { FailSaves = true };
        var search = new FakeSearchService();
        var vm = CreateViewModel(search, settings);
        vm.Query = "Song";
        await vm.RunSearchCommand.ExecuteAsync(null);
        Assert.False(vm.IsSearching);
        Assert.Contains(vm.DisplayItems, item => item.Result?.Title == "Song");
    }

    [Theory]
    [InlineData("03:00", 180)]
    [InlineData("125:30", 7530)]
    [InlineData("1:02:03", 3723)]
    [InlineData("--:--", 0)]
    public async Task SearchPlaybackUsesMusicDurationRatherThanHoursAndMinutes(string duration, double expected)
    {
        var search = new FakeSearchService { ResultDuration = duration };
        var playback = new FakePlaybackService();
        var vm = new SearchViewModel(search, playback, new FakeSettingsService(CreateSettings()), new FakeAccountService());
        vm.Query = "Song";
        await vm.RunSearchCommand.ExecuteAsync(null);
        var item = vm.DisplayItems.First(item => item.Result is not null).Result!;
        vm.PlaySearchResultCommand.Execute(item);
        Assert.Equal(expected, playback.LastPlayed!.DurationSeconds);
    }

    private static SearchViewModel CreateViewModel(
        IOnlineSearchService search,
        FakeSettingsService settings,
        FakeAccountService? accounts = null) =>
        new(search, new FakePlaybackService(), settings, accounts ?? new FakeAccountService());

    private static SettingsSnapshot CreateSettings(IReadOnlyList<string>? history = null) => new(
        "zh-CN", true, true, "WasapiShared", string.Empty, true, 180,
        [], [], [], [], [], history ?? [],
        new FlutterPreferencesMigrationResult(string.Empty, false, 0, DateTimeOffset.MinValue,
            new Dictionary<string, object?>()));

    private static SearchResultModel OnlineResult(string title) =>
        new(title, "Artist", "Album", "NetEase", "03:00", false, $"online://netease/{title}");

    private sealed class StreamingSearchService(
        Func<string, IAsyncEnumerable<IReadOnlyList<SearchResultModel>>> batches) : IOnlineSearchService
    {
        public CancellationToken OnlineToken { get; private set; }
        public Task<IReadOnlyList<SearchResultModel>> LocalResults { get; init; } =
            Task.FromResult<IReadOnlyList<SearchResultModel>>([]);

        public Task<IReadOnlyList<SearchResultModel>> SearchLocalAsync(string query, CancellationToken cancellationToken = default) =>
            LocalResults;

        public IAsyncEnumerable<IReadOnlyList<SearchResultModel>> SearchOnlineBatchesAsync(
            string query, CancellationToken cancellationToken = default)
        {
            OnlineToken = cancellationToken;
            return batches(query);
        }

        public Task<IReadOnlyList<SearchResultModel>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Use the online batch stream.");
    }

    private sealed class FakeSearchService : IOnlineSearchService
    {
        public string ResultDuration { get; set; } = "03:00";
        public List<string> Calls { get; } = [];
        public bool DelayFirstRequest { get; init; }
        public string? FailingProvider { get; init; }
        public TaskCompletionSource FirstRequestStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirstRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<SearchResultModel>> SearchLocalAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            Calls.Add($"local:{query}");
            if (DelayFirstRequest && query == "First")
            {
                FirstRequestStarted.TrySetResult();
                await ReleaseFirstRequest.Task;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return [new SearchResultModel(query, "Artist", "Album", "Local", ResultDuration, true, query)];
        }

        public Task<IReadOnlyList<SearchResultModel>> SearchProviderAsync(
            string query,
            string provider,
            CancellationToken cancellationToken = default)
        {
            Calls.Add($"{provider}:{query}");
            if (string.Equals(FailingProvider, provider, StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException("provider unavailable");
            }

            return Task.FromResult<IReadOnlyList<SearchResultModel>>(
                [new SearchResultModel(query, "Artist", "Album", provider, "03:00", false, $"online://{provider}/1")]);
        }

        public Task<IReadOnlyList<SearchResultModel>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            Calls.Add($"online:{query}");
            if (DelayFirstRequest && query == "First")
            {
                FirstRequestStarted.TrySetResult();
                return WaitAndReturnAsync(query, cancellationToken);
            }

            if (string.Equals(FailingProvider, "netease", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromException<IReadOnlyList<SearchResultModel>>(
                    new HttpRequestException("provider unavailable"));
            }

            return Task.FromResult<IReadOnlyList<SearchResultModel>>(
                [new SearchResultModel(query, "Artist", "Album", "NetEase", ResultDuration, false, $"online://netease/1")]);
        }

        private async Task<IReadOnlyList<SearchResultModel>> WaitAndReturnAsync(
            string query,
            CancellationToken cancellationToken)
        {
            await ReleaseFirstRequest.Task.WaitAsync(cancellationToken);
            return [new SearchResultModel(query, "Artist", "Album", "NetEase", ResultDuration, false, $"online://netease/1")];
        }
    }

    private sealed class FakeSettingsService(SettingsSnapshot current) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = current;
        public event EventHandler? SettingsChanged;
        public bool DelayFirstSave { get; init; }
        public bool FailSaves { get; init; }
        public TaskCompletionSource FirstSaveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirstSave { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _saves;
        public async Task SaveAsync(SettingsSnapshot snapshot)
        {
            if (FailSaves) throw new IOException("Simulated read-only disk");
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            if (++_saves == 1 && DelayFirstSave)
            {
                FirstSaveStarted.SetResult();
                await ReleaseFirstSave.Task;
            }
        }
    }

    private sealed class FakeAccountService(params OnlineAccountSnapshot[] snapshots) : IOnlineAccountService
    {
        private readonly Dictionary<string, OnlineAccountSnapshot> _snapshots = snapshots.ToDictionary(
            item => item.ProviderKey,
            StringComparer.OrdinalIgnoreCase);
        public event EventHandler<OnlineAccountSnapshot>? AccountChanged
        {
            add { }
            remove { }
        }
        public OnlineAccountSnapshot GetSnapshot(string providerKey) =>
            _snapshots.TryGetValue(providerKey, out var snapshot)
                ? snapshot
                : new OnlineAccountSnapshot(providerKey, OnlineProviderAuthState.Disconnected);
        public Task<OnlineLoginChallenge> CreateChallengeAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineAccountSnapshot> PollAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineProviderSession?> GetSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineProviderSession?> HandleAuthenticationFailureAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task InvalidateSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SignOutAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakePlaybackService : IPlaybackService
    {
        public TrackModel? LastPlayed { get; private set; }
        public IReadOnlyList<TrackModel> LastQueue { get; private set; } = [];
        public TrackModel? CurrentTrack => LastPlayed;
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Idle;
        public double Volume => 0.5;
        public double PositionSeconds => 0;
        public double DurationSeconds => 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public event EventHandler? StateChanged;
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null)
        {
            LastPlayed = track;
            LastQueue = queue ?? [track];
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }
}
