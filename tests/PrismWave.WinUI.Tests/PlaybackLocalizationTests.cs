using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PlaybackLocalizationTests
{
    [Theory]
    [InlineData("zh-CN", "未选择歌曲")]
    [InlineData("zh-TW", "未選擇歌曲")]
    [InlineData("en-US", "No track selected")]
    public void EmptyCurrentTitle_UsesConfiguredLanguage(string language, string expectedTitle)
    {
        var viewModel = CreatePlaybackViewModel(new FakeSettingsService(language));

        Assert.Equal(expectedTitle, viewModel.CurrentTitle);
    }

    [Fact]
    public void EmptyCurrentTitle_WithoutSettingsDefaultsToSimplifiedChinese()
    {
        var viewModel = new PlaybackViewModel(new FakePlaybackService(), new EmptyLyricsService());

        Assert.Equal("未选择歌曲", viewModel.CurrentTitle);
    }

    [Fact]
    public void EmptyCurrentTitle_UpdatesWhenLanguageChanges()
    {
        var settings = new FakeSettingsService("zh-CN");
        var viewModel = CreatePlaybackViewModel(settings);
        var titleNotifications = new List<string?>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PlaybackViewModel.CurrentTitle))
            {
                titleNotifications.Add(args.PropertyName);
            }
        };

        settings.SetLanguage("zh-TW");
        Assert.Equal("未選擇歌曲", viewModel.CurrentTitle);
        settings.SetLanguage("en-US");
        Assert.Equal("No track selected", viewModel.CurrentTitle);

        Assert.Equal(
            new[] { nameof(PlaybackViewModel.CurrentTitle), nameof(PlaybackViewModel.CurrentTitle) },
            titleNotifications);
    }

    [Fact]
    public void BackgroundLanguageChange_NotifiesThroughUiDispatcher()
    {
        var settings = new FakeSettingsService("zh-CN");
        var dispatcher = new QueuedDispatcher(Environment.CurrentManagedThreadId);
        var viewModel = CreatePlaybackViewModel(settings, dispatcher);
        var titleNotificationCount = 0;
        var notificationRanOnUiDispatcher = false;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PlaybackViewModel.CurrentTitle))
            {
                titleNotificationCount++;
                notificationRanOnUiDispatcher = dispatcher.HasThreadAccess && dispatcher.IsExecuting;
            }
        };

        var eventThreadId = 0;
        var backgroundThread = new Thread(() =>
        {
            settings.SetLanguage("en-US");
            eventThreadId = Environment.CurrentManagedThreadId;
        });
        backgroundThread.Start();
        Assert.True(backgroundThread.Join(TimeSpan.FromSeconds(5)), "The settings worker did not finish.");

        Assert.NotEqual(dispatcher.UiThreadId, eventThreadId);
        Assert.Equal(1, dispatcher.EnqueueCount);
        Assert.Equal(0, titleNotificationCount);

        dispatcher.Drain();

        Assert.Equal("No track selected", viewModel.CurrentTitle);
        Assert.Equal(1, titleNotificationCount);
        Assert.True(notificationRanOnUiDispatcher);
    }

    [Fact]
    public void LanguageChange_DoesNotTranslateAnExistingTrackTitle()
    {
        const string trackTitle = "未選擇歌曲";
        var settings = new FakeSettingsService("zh-CN");
        var playback = new FakePlaybackService(new TrackModel(
            "track-1",
            @"C:\Music\track.flac",
            trackTitle,
            "Artist",
            "Album",
            "03:45",
            null,
            DurationSeconds: 225));
        var viewModel = new PlaybackViewModel(
            playback,
            new EmptyLyricsService(),
            settingsService: settings,
            dispatcher: new ImmediateDispatcher());

        Assert.Equal(trackTitle, viewModel.CurrentTitle);
        settings.SetLanguage("en-US");
        Assert.Equal(trackTitle, viewModel.CurrentTitle);
    }

    [Theory]
    [InlineData("zh-CN", "让音乐，自在流淌。")]
    [InlineData("zh-TW", "讓音樂，自在流淌。")]
    [InlineData("en-US", "Let the music flow.")]
    public void AboutDescription_UsesLocalizedProductText(string language, string expectedDescription)
    {
        Assert.Equal(expectedDescription, SettingsText.For(language).AboutDescription);
    }

    private static PlaybackViewModel CreatePlaybackViewModel(
        ISettingsService settings,
        IUiDispatcher? dispatcher = null)
    {
        return new PlaybackViewModel(
            new FakePlaybackService(),
            new EmptyLyricsService(),
            settingsService: settings,
            dispatcher: dispatcher ?? new ImmediateDispatcher());
    }

    private static SettingsSnapshot CreateSettings(string language) => new(
        language,
        false,
        true,
        "wasapi_shared",
        "auto",
        true,
        220,
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        new FlutterPreferencesMigrationResult(
            string.Empty,
            false,
            0,
            DateTimeOffset.MinValue,
            new Dictionary<string, object?>()));

    private sealed class FakeSettingsService(string language) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = CreateSettings(language);

        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void SetLanguage(string language)
        {
            Current = Current with { Language = language };
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakePlaybackService(TrackModel? currentTrack = null) : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; } = currentTrack;
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is { } track
            ? new[] { track }
            : Array.Empty<TrackModel>();
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => 0.8;
        public double PositionSeconds => 0;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;

        public event EventHandler? StateChanged { add { } remove { } }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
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

    private sealed class EmptyLyricsService : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(
            TrackModel track,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricLineModel>>(Array.Empty<LyricLineModel>());

        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(
            TrackModel track,
            string? sourceOverride = null,
            bool forceOnline = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());

        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(
            TrackModel track,
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>(Array.Empty<LyricsSearchResultModel>());

        public Task<LyricsDocumentModel> LoadSearchResultAsync(
            TrackModel track,
            LyricsSearchResultModel result,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());

        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }

    private sealed class QueuedDispatcher(int uiThreadId) : IUiDispatcher
    {
        private readonly Queue<Action> _actions = new();

        public int UiThreadId { get; } = uiThreadId;
        public bool HasThreadAccess => Environment.CurrentManagedThreadId == UiThreadId;
        public bool IsExecuting { get; private set; }
        public int EnqueueCount { get; private set; }

        public void Enqueue(Action action)
        {
            lock (_actions)
            {
                _actions.Enqueue(action);
                EnqueueCount++;
            }
        }

        public void Drain()
        {
            while (true)
            {
                Action action;
                lock (_actions)
                {
                    if (_actions.Count == 0)
                    {
                        return;
                    }

                    action = _actions.Dequeue();
                }

                IsExecuting = true;
                try
                {
                    action();
                }
                finally
                {
                    IsExecuting = false;
                }
            }
        }

        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }
}
