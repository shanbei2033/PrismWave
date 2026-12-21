using System.Xml.Linq;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PhaseEWinUiSettingsTests
{
    [Theory]
    [InlineData("zh-CN", "10段EQ", "EQ")]
    [InlineData("zh-TW", "10段EQ", "EQ")]
    [InlineData("en-US", "10-Band EQ", "EQ")]
    public void EqualizerLabels_UseTenBandEqAndShortEqAcrossLanguages(
        string language,
        string expectedTitle,
        string expectedShortTitle)
    {
        var text = SettingsText.For(language);

        Assert.Equal(expectedTitle, text.EqualizerTitle);
        Assert.Equal(expectedShortTitle, text.EqualizerShortTitle);
        Assert.DoesNotContain("均衡器", text.EqualizerTitle, StringComparison.Ordinal);
        Assert.DoesNotContain("等化器", text.EqualizerTitle, StringComparison.Ordinal);
    }

    [Fact]
    public void SettingsText_ExposesHonestDesktopLyricsSourceLabels()
    {
        var zh = SettingsText.For("zh-CN");
        var tw = SettingsText.For("zh-TW");
        var en = SettingsText.For("en-US");

        Assert.Contains("QRC & LRC", zh.LyricsSourceQq, StringComparison.Ordinal);
        Assert.Contains("QRC & LRC", en.LyricsSourceQq, StringComparison.Ordinal);
        Assert.Contains("LRC", zh.LyricsSourceKugou, StringComparison.Ordinal);
        Assert.DoesNotContain("KRC", zh.LyricsSourceKugou, StringComparison.Ordinal);
        Assert.Contains("LRC", en.LyricsSourceKugou, StringComparison.Ordinal);
        Assert.DoesNotContain("KRC", en.LyricsSourceKugou, StringComparison.Ordinal);
        Assert.Contains("备用", zh.LyricsSourceGdStudio, StringComparison.Ordinal);
        Assert.Contains("Fallback", en.LyricsSourceGdStudio, StringComparison.Ordinal);

        foreach (var text in new[] { zh, tw, en })
        {
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourcesDisplayTitle));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourcesSectionTitle));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourcesDescription));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceAmll));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceLunaBeat));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceZennmn));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceNetEase));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceQq));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceKugou));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceLrcLib));
            Assert.False(string.IsNullOrWhiteSpace(text.LyricsSourceGdStudio));
        }
    }

    [Fact]
    public void SettingsViewModel_PersistsAllEightPerSourceLyricsTogglesAndRestoresOnReload()
    {
        var settings = new FakeSettingsService();
        var vm = CreateSettingsViewModel(settings);

        Assert.True(vm.AmllLyricsEnabled);
        Assert.True(vm.LunaBeatLyricsEnabled);
        Assert.True(vm.ZennmnLyricsEnabled);
        Assert.True(vm.NetEaseLyricsEnabled);
        Assert.True(vm.QqLyricsEnabled);
        Assert.True(vm.KugouLyricsEnabled);
        Assert.True(vm.LrcLibLyricsEnabled);
        Assert.True(vm.GdStudioLyricsEnabled);

        vm.AmllLyricsEnabled = false;
        vm.LunaBeatLyricsEnabled = false;
        vm.ZennmnLyricsEnabled = false;
        vm.NetEaseLyricsEnabled = false;
        vm.QqLyricsEnabled = false;
        vm.KugouLyricsEnabled = false;
        vm.LrcLibLyricsEnabled = false;
        vm.GdStudioLyricsEnabled = false;

        Assert.Equal(8, settings.SaveCount);
        Assert.False(settings.Current.AmllLyricsEnabled);
        Assert.False(settings.Current.LunaBeatLyricsEnabled);
        Assert.False(settings.Current.ZennmnLyricsEnabled);
        Assert.False(settings.Current.NetEaseLyricsEnabled);
        Assert.False(settings.Current.QqLyricsEnabled);
        Assert.False(settings.Current.KugouLyricsEnabled);
        Assert.False(settings.Current.LrcLibLyricsEnabled);
        Assert.False(settings.Current.GdStudioLyricsEnabled);

        vm.NetEaseLyricsEnabled = true;
        vm.QqLyricsEnabled = true;
        vm.OnlineAccounts.Dispose();

        var reloaded = CreateSettingsViewModel(settings);
        try
        {
            Assert.False(reloaded.AmllLyricsEnabled);
            Assert.False(reloaded.LunaBeatLyricsEnabled);
            Assert.False(reloaded.ZennmnLyricsEnabled);
            Assert.True(reloaded.NetEaseLyricsEnabled);
            Assert.True(reloaded.QqLyricsEnabled);
            Assert.False(reloaded.KugouLyricsEnabled);
            Assert.False(reloaded.LrcLibLyricsEnabled);
            Assert.False(reloaded.GdStudioLyricsEnabled);
        }
        finally
        {
            reloaded.OnlineAccounts.Dispose();
        }
    }

    [Fact]
    public void WinUiSettingsPage_ExposesLyricsSourcesAndDisplayPivotWithEightToggles()
    {
        var xaml = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Views", "Settings", "SettingsPage.xaml"));
        var document = XDocument.Parse(xaml);

        Assert.Contains(document.Descendants(), e =>
            e.Name.LocalName == "PivotItem" && e.Attribute("Header")?.Value == "{Binding Text.LyricsTab}");
        Assert.Contains("Text.LyricsSourcesDisplayTitle", xaml, StringComparison.Ordinal);
        Assert.Contains("LyricsFontSizeSlider", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding AmllLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding LunaBeatLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding ZennmnLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding NetEaseLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding QqLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding KugouLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding LrcLibLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsOn=\"{Binding GdStudioLyricsEnabled, Mode=TwoWay}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("OnlineAccounts.SupportsManualNeteaseLogin", xaml, StringComparison.Ordinal);
        Assert.Contains("IsEnabled=\"{Binding OnlineAccounts.IsLoginEnabled}\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ToolTipService.ToolTip=", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PasswordBox", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", xaml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WinUiLyricsStage_RendersBilingualTranslationsAndScalesTypography()
    {
        var stageCode = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Controls", "Lyrics", "LyricsStageControl.xaml.cs"));
        var fullPlayCode = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Views", "Player", "FullPlayPage.xaml.cs"));

        Assert.Contains("line.HasTranslation", stageCode, StringComparison.Ordinal);
        Assert.Contains("TranslationLayout", stageCode, StringComparison.Ordinal);
        Assert.Contains("TranslationOffsetY", stageCode, StringComparison.Ordinal);
        Assert.Contains("ComputeTranslationFontSize", stageCode, StringComparison.Ordinal);
        Assert.Contains("TranslationLayout?.Dispose()", stageCode, StringComparison.Ordinal);
        Assert.Contains("_shadowBrush", stageCode, StringComparison.Ordinal);
        Assert.Contains("LyricsStage.LyricFontSize", fullPlayCode, StringComparison.Ordinal);
    }

    [Fact]
    public void WinUiFullPlay_RemovesHeavyDarkScrimAndSharesVividAmbientBackdrop()
    {
        var xaml = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Views", "Player", "FullPlayPage.xaml"));
        var document = XDocument.Parse(xaml);
        var backdrop = Assert.Single(document.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "FullPlayBackdrop");
        var image = Assert.Single(backdrop.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "FullPlayBackdropImage");

        Assert.DoesNotContain("#B80A0D13", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(backdrop.Descendants(), element => element.Name.LocalName == "Rectangle");
        Assert.True(double.Parse(image.Attribute("Opacity")!.Value, System.Globalization.CultureInfo.InvariantCulture) >= 0.7);
    }

    [Fact]
    public void PlaybackViewModel_LiveRadioShowsRealProgressLocksSeekAndHidesModeButton()
    {
        var playback = new FakePlaybackService();
        var hitsSession = new FakeHitsPlaybackSession();
        var lyrics = new FakeLyricsService([
            new LyricLineModel(0, "00:00", "Hello world", Translation: "你好世界"),
            new LyricLineModel(15, "00:15", "Second line", Translation: "第二行")
        ]);
        var viewModel = new PlaybackViewModel(
            playback,
            lyrics,
            hitsPlaybackSession: hitsSession);

        Assert.False(viewModel.IsHitsSessionActive);
        Assert.True(viewModel.ShowPlaybackModeButton);
        Assert.True(viewModel.CanSeek);
        Assert.True(viewModel.CanSeekLyrics);

        var liveTrack = new TrackModel(
            "hits-live-1",
            "hits://live/1",
            "Midnight Signal",
            "Prism Band",
            "Broadcast",
            "04:00",
            null,
            IsRemote: true,
            Provider: "hits",
            DurationSeconds: 240)
        {
            LiveStartSeconds = 73
        };
        hitsSession.StartLive(liveTrack, positionSeconds: 73, durationSeconds: 240);

        Assert.True(viewModel.IsHitsSessionActive);
        Assert.False(viewModel.ShowPlaybackModeButton);
        Assert.False(viewModel.CanSeek);
        Assert.False(viewModel.CanSeekLyrics);
        Assert.Equal("01:13", viewModel.PositionLabel);
        Assert.Equal("04:00", viewModel.DurationLabel);
        Assert.NotEqual("—:—", viewModel.PositionLabel);
        Assert.NotEqual("--:--", viewModel.PositionLabel);

        viewModel.Seek(180);
        viewModel.SeekToLyric(1);
        viewModel.CycleModeCommand.Execute(null);

        Assert.Equal(0, playback.SeekCalls);
        Assert.Equal(0, playback.CycleModeCalls);
        Assert.Equal(73, viewModel.PositionSeconds);

        hitsSession.End();

        Assert.False(viewModel.IsHitsSessionActive);
        Assert.True(viewModel.ShowPlaybackModeButton);
        Assert.True(viewModel.CanSeek);
        Assert.True(viewModel.CanSeekLyrics);
    }

    [Fact]
    public void WinUiFullPlay_BindsLiveRadioModeVisibilitySeekLockAndLyricTapGuard()
    {
        var xaml = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Views", "Player", "FullPlayPage.xaml"));
        var code = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Views", "Player", "FullPlayPage.xaml.cs"));
        var document = XDocument.Parse(xaml);
        var modeButton = Assert.Single(document.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "FullPlayModeButton");
        var seekSlider = Assert.Single(document.Descendants(), element =>
            element.Attribute("AutomationProperties.AutomationId")?.Value == "FullPlaySeekSlider");

        Assert.Equal(
            "{Binding ShowPlaybackModeButton, Converter={StaticResource BoolToVisibilityConverter}}",
            modeButton.Attribute("Visibility")?.Value);
        Assert.Equal("{Binding CanSeek}", seekSlider.Attribute("IsEnabled")?.Value);
        Assert.Contains("if (ViewModel.IsHitsSessionActive)", code, StringComparison.Ordinal);
        Assert.Contains("if (!ViewModel.CanSeek)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void BothDesktopCompositionRoots_WireCodePagesItunesTtmlPrewarmAndHitsCache()
    {
        var avaloniaDi = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.Avalonia", "Infrastructure", "AppServices.cs"));
        var avaloniaApp = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.Avalonia", "App.axaml.cs"));
        var winuiDi = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "Infrastructure", "AppServices.cs"));
        var winuiApp = File.ReadAllText(TestSourceFiles.Resolve(
            "src", "PrismWave.WinUI", "App.xaml.cs"));

        foreach (var di in new[] { avaloniaDi, winuiDi })
        {
            Assert.Contains("Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)", di, StringComparison.Ordinal);
            Assert.Contains("new ItunesCatalogService(", di, StringComparison.Ordinal);
            Assert.Contains("itunesCatalog: itunesCatalogService", di, StringComparison.Ordinal);
            Assert.Contains("AllowAutoRedirect = false", di, StringComparison.Ordinal);
            Assert.Contains("new CommunityTtmlLyricsClient(", di, StringComparison.Ordinal);
            Assert.Contains("new LyricsService(settingsService, itunesCatalogService, communityTtmlLyricsClient)", di, StringComparison.Ordinal);
            Assert.Contains("accountService: onlineAccountService", di, StringComparison.Ordinal);
            Assert.Contains("onlineAudioCache", di, StringComparison.Ordinal);
            Assert.Contains("new HitsStatusViewModel(", di, StringComparison.Ordinal);
        }

        foreach (var app in new[] { avaloniaApp, winuiApp })
        {
            Assert.Contains("OnlineModeEnabled", app, StringComparison.Ordinal);
            Assert.Contains("PrewarmIndexesAsync()", app, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task OnlineAccountSettingsViewModel_ManualNeteaseSessionIgnoresEmptyInputGracefully()
    {
        using var vm = new OnlineAccountSettingsViewModel(new FakeAccountService());

        Assert.False(vm.SupportsManualNeteaseLogin);
        Assert.Null(await vm.SignInNeteaseWithManualSessionAsync("   "));
        Assert.Null(await vm.SignInNeteaseWithManualSessionAsync("MUSIC_U=dummy"));
    }

    private static SettingsViewModel CreateSettingsViewModel(ISettingsService settings)
    {
        var library = new FakeLibraryService();
        var picker = new FakeFolderPicker();
        return new SettingsViewModel(
            settings,
            new LibraryFolderManagerViewModel(library, picker, settings),
            new FakePlaybackService(),
            new FakeThemeService(),
            new FakeDeveloperLogService(),
            new FakeAccountService(),
            picker,
            new FakeAudioCache());
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            "zh-CN", false, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public int SaveCount { get; private set; }
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            SaveCount++;
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class FakePlaybackService : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; } = new("t1", "song.flac", "Song", "Artist", "Album", "03:00", null, DurationSeconds: 180);
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is null ? [] : [CurrentTrack];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Playing;
        public double Volume => 0.8;
        public double PositionSeconds => 10;
        public double DurationSeconds => 180;
        public bool IsLoading => false;
        public bool IsPlaying => true;
        public string? Error => null;
        public int SeekCalls { get; private set; }
        public int CycleModeCalls { get; private set; }
        public event EventHandler? StateChanged { add { } remove { } }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() => CycleModeCalls++;
        public void SetVolume(double volume) { }
        public void Seek(double seconds) => SeekCalls++;
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class FakeHitsPlaybackSession : IHitsPlaybackSession
    {
        public bool IsActive { get; private set; }
        public TrackModel? CurrentTrack { get; private set; }
        public double PositionSeconds { get; private set; }
        public double DurationSeconds { get; private set; }
        public bool IsLoading => false;
        public bool IsPlaying { get; private set; }
        public string? Error => null;
        public event EventHandler? StateChanged;

        public void StartLive(TrackModel track, double positionSeconds, double durationSeconds)
        {
            IsActive = true;
            CurrentTrack = track;
            PositionSeconds = positionSeconds;
            DurationSeconds = durationSeconds;
            IsPlaying = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public long Begin() { IsActive = true; StateChanged?.Invoke(this, EventArgs.Empty); return 1; }
        public void Play(TrackModel track) { CurrentTrack = track; IsPlaying = true; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Pause() { IsPlaying = false; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Resume() { IsPlaying = true; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Seek(double seconds) => PositionSeconds = seconds;
        public void Stop() { IsPlaying = false; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void End()
        {
            IsActive = false;
            CurrentTrack = null;
            PositionSeconds = 0;
            DurationSeconds = 0;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeLyricsService(IReadOnlyList<LyricLineModel> lines) : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) =>
            Task.FromResult(lines);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LyricsDocumentModel(lines, "online", "AMLL", true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "online";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }

    private sealed class FakeLibraryService : ILibraryService
    {
        public IReadOnlyList<string> Folders => [];
        public IReadOnlyList<TrackModel> Tracks => [];
        public IReadOnlyList<TrackModel> Favorites => [];
        public IReadOnlyList<AlbumModel> Albums => [];
        public IReadOnlyList<ArtistModel> Artists => [];
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged { add { } remove { } }
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;
        public Task ToggleFavoriteAsync(TrackModel track) => Task.CompletedTask;
        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId) => [];
        public IReadOnlyList<TrackModel> GetArtistTracks(string artistName) => [];
    }

    private sealed class FakeFolderPicker : IMusicFolderPicker
    {
        public Task<MusicFolderPickResult> PickAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(MusicFolderPickResult.Canceled());
    }

    private sealed class FakeThemeService : IThemeService
    {
        public string ThemeName => "Dark";
    }

    private sealed class FakeDeveloperLogService : IDeveloperLogService
    {
        public string FilePath => string.Empty;
        public IReadOnlyList<string> Lines => [];
        public event EventHandler? LogsChanged { add { } remove { } }
        public void Write(string category, string message, Exception? exception = null) { }
        public void Clear() { }
        public void OpenLogFile() { }
    }

    private sealed class FakeAccountService : IOnlineAccountService
    {
        public event EventHandler<OnlineAccountSnapshot>? AccountChanged { add { } remove { } }
        public Task<OnlineLoginChallenge> CreateChallengeAsync(string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OnlineAccountSnapshot> PollAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult(GetSnapshot(providerKey));
        public OnlineAccountSnapshot GetSnapshot(string providerKey) => new(providerKey, OnlineProviderAuthState.Disconnected);
        public Task<OnlineProviderSession?> GetSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineProviderSession?> HandleAuthenticationFailureAsync(string providerKey, CancellationToken cancellationToken) => Task.FromResult<OnlineProviderSession?>(null);
        public Task InvalidateSessionAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SignOutAsync(string providerKey, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeAudioCache : IOnlineAudioCache
    {
        public OnlineAudioCacheStatus Status => new("", 0, 1024, 0, false);
        public event EventHandler? CacheChanged { add { } remove { } }
        public TrackModel? TryGetCachedTrack(TrackModel track) => null;
        public Task CacheAsync(TrackModel track, OnlinePlaybackResolution resolution, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Invalidate(TrackModel cachedTrack) { }
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Refresh() { }
    }
}
