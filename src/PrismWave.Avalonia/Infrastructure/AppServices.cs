using System.Net;
using System.Text;
using Avalonia.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure.Platform;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using PrismWave_WinUI.ViewModels.Home;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Search;
using PrismWave_WinUI.ViewModels.Settings;
using PrismWave_WinUI.ViewModels.Shell;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>
/// Avalonia 版手工组合根（与 WinUI AppServices.Create 的服务装配保持一致）。
/// </summary>
public sealed class AppServices
{
    private AppServices()
    {
    }

    private ArtistPhotoService? _artistPhotos;
    public ArtistPhotoService ArtistPhotos => _artistPhotos ??= new ArtistPhotoService(
        () => SettingsService.Current is { ExperimentalFeaturesEnabled: true, OnlineModeEnabled: true });

    public required UserPlaylistStore Playlists { get; init; }
    public required Equalizer Equalizer { get; init; }
    public required ListeningHistoryService ListeningHistory { get; init; }

    public required ISettingsService SettingsService { get; init; }
    public required INavidromeService NavidromeService { get; init; }
    public required ILibraryService LibraryService { get; init; }
    public required IPlaybackService PlaybackService { get; init; }
    public required MusicSources MusicSources { get; init; }
    public required IOnlineProviderService OnlineProviderService { get; init; }
    public required IOnlinePlaybackResolver OnlinePlaybackResolver { get; init; }
    public required IOnlineAudioCache OnlineAudioCache { get; init; }
    public required IOnlineAccountService OnlineAccountService { get; init; }
    public required IOnlineHomeService OnlineHomeService { get; init; }
    public required IOnlineSearchService OnlineSearchService { get; init; }
    public required IHitsService HitsService { get; init; }
    public required ILyricsService LyricsService { get; init; }
    public required ItunesCatalogService ItunesCatalogService { get; init; }
    public required CommunityTtmlLyricsClient CommunityTtmlLyricsClient { get; init; }
    public required ICoverService CoverService { get; init; }
    public required IThemeService ThemeService { get; init; }
    public required IDeveloperLogService DeveloperLogService { get; init; }

    public required PlaybackViewModel Playback { get; init; }
    public required ShellViewModel Shell { get; init; }
    public required HomeViewModel Home { get; init; }
    public required SearchViewModel Search { get; init; }
    public required LibraryViewModel Library { get; init; }
    public required LibraryFolderManagerViewModel LibraryFolders { get; init; }
    public required AlbumsViewModel Albums { get; init; }
    public required ArtistsViewModel Artists { get; init; }
    public required FavoritesViewModel Favorites { get; init; }
    public required SettingsViewModel Settings { get; init; }
    public required AboutSettingsViewModel About { get; init; }
    public required HitsStatusViewModel Hits { get; init; }

    public static AppServices Create(Func<Window?> topLevelProvider)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var uiDispatcher = AvaloniaUiDispatcher.Instance;
        var sharedHttpHandler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8
        };
        var noRedirectHttpHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 8
        };
        var sharedCooldown = new HostCooldownGuard();
        var migration = new FlutterPreferencesMigrationService();
        var developerLogService = new DeveloperLogService(uiDispatcher);
        var settingsService = new SettingsService(migration);
        var credentialStore = new JsonFileCredentialStore();
        var navidromeService = new NavidromeService(
            settingsService,
            credentialStore,
            new HttpClient(sharedHttpHandler, disposeHandler: false));
        RemoteCoverStore.Shared.RegisterUriResolver(
            NavidromeTrackIdentity.CoverScheme,
            (logicalUri, _) =>
            {
                if (NavidromeTrackIdentity.TryParseCoverUri(logicalUri.OriginalString, out var serverId, out var coverArtId)
                    || NavidromeTrackIdentity.TryParseCoverUri(logicalUri.AbsoluteUri, out serverId, out coverArtId))
                {
                    return navidromeService.BuildCoverArtUriAsync(serverId, coverArtId, maxEdge: null);
                }

                return Task.FromResult<Uri?>(null);
            });
        var itunesCatalogService = new ItunesCatalogService(
            new HttpClient(sharedHttpHandler, disposeHandler: false),
            canQuery: () => settingsService.Current.OnlineModeEnabled,
            cooldown: sharedCooldown);
        var coverService = new CoverService(
            settingsService,
            new HttpClient(sharedHttpHandler, disposeHandler: false),
            itunesCatalog: itunesCatalogService);
        var localMusicScanner = new LocalMusicScanner();
        var musicFolderPicker = new AvaloniaMusicFolderPicker(topLevelProvider);
        var libraryService = new LibraryService(settingsService, coverService, localMusicScanner, uiDispatcher, navidromeService);
        var onlineAccountService = new OnlineAccountService(credentialStore);
        var musicSources = new MusicSources(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismWave", "music-sources.json")) { Quality = () => settingsService.Current.OnlineQualityPreference };
        var onlineProviderService = new OnlineProviderService(
            httpClient: new HttpClient(sharedHttpHandler, disposeHandler: false),
            accountService: onlineAccountService,
            qualityPreference: () => settingsService.Current.OnlineQualityPreference) { BackupSources = musicSources };
        var onlinePlaybackResolver = new OnlinePlaybackResolver(onlineProviderService, () => libraryService.Tracks, navidromeService);
        var onlineAudioCache = new OnlineAudioCache(
            settingsService,
            new HttpClient(sharedHttpHandler, disposeHandler: false),
            accountService: onlineAccountService,
            navidromeService: navidromeService);
        var playlists = new UserPlaylistStore();
        var history = new ListeningHistoryService();
        var recommendations = new MusicRecommendationService(history, new MusicPreferenceService(), onlineProviderService);
        var equalizer = new Equalizer(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismWave", "equalizer.json"));
        var playbackService = new PlaybackService(settingsService, onlinePlaybackResolver, onlineAudioCache, uiDispatcher,
            new MpvPlaybackEngineFactory(equalizer), history);
        IHitsPlaybackSession hitsPlaybackSession = playbackService;
        var onlineHomeService = new OnlineHomeService(uiDispatcher);
        var onlineSearchService = new OnlineSearchService(libraryService, onlineProviderService, navidromeService);
        var hitsService = new HitsService(settingsService);
        var communityTtmlLyricsClient = new CommunityTtmlLyricsClient(
            new HttpClient(noRedirectHttpHandler, disposeHandler: false),
            canQuery: () => settingsService.Current is { OnlineModeEnabled: true, ExperimentalFeaturesEnabled: true },
            itunesCatalog: itunesCatalogService,
            cooldown: sharedCooldown);
        var lyricsService = new LyricsService(settingsService, itunesCatalogService, communityTtmlLyricsClient, navidromeService);
        var themeService = new ThemeService(settingsService);

        var playback = new PlaybackViewModel(
            playbackService,
            lyricsService,
            coverService,
            libraryService,
            settingsService,
            uiDispatcher,
            hitsPlaybackSession,
            navidromeService);
        var shell = new ShellViewModel(settingsService, libraryService, playback);
        var home = new HomeViewModel(onlineHomeService, playbackService, coverService, recommendations,
            () => libraryService.Favorites, () => playlists.Playlists.SelectMany(p => p.Tracks).ToArray(), settingsService);
        var search = new SearchViewModel(
            onlineSearchService,
            playbackService,
            settingsService,
            onlineAccountService,
            libraryService);
        var libraryFolders = new LibraryFolderManagerViewModel(libraryService, musicFolderPicker, settingsService, navidromeService);
        var library = new LibraryViewModel(libraryService, playbackService, libraryFolders, navidromeService);
        var albums = new AlbumsViewModel(libraryService, playbackService);
        var artists = new ArtistsViewModel(libraryService, playbackService);
        var favorites = new FavoritesViewModel(libraryService, playbackService);
        var settings = new SettingsViewModel(settingsService, libraryFolders, playbackService, themeService, developerLogService, onlineAccountService, musicFolderPicker, onlineAudioCache,
            clearRecommendations: home.ClearRecommendationsAsync,
            navidromeService: navidromeService,
            libraryService: libraryService);
        var hits = new HitsStatusViewModel(
            hitsService,
            hitsPlaybackSession,
            onlineProviderService,
            onlineAudioCache,
            sharedCooldown,
            coverService: coverService,
            libraryService: libraryService,
            settingsService: settingsService,
            uiDispatcher: uiDispatcher);
        var about = new AboutSettingsViewModel(settingsService, new UpdateService(), uiDispatcher,
            shutdown: () => topLevelProvider()?.Close());

        return new AppServices
        {
            Playlists = playlists,
            Equalizer = equalizer,
            ListeningHistory = history,
            SettingsService = settingsService,
            NavidromeService = navidromeService,
            LibraryService = libraryService,
            PlaybackService = playbackService,
            OnlineProviderService = onlineProviderService,
            MusicSources = musicSources,
            OnlinePlaybackResolver = onlinePlaybackResolver,
            OnlineAudioCache = onlineAudioCache,
            OnlineAccountService = onlineAccountService,
            OnlineHomeService = onlineHomeService,
            OnlineSearchService = onlineSearchService,
            HitsService = hitsService,
            LyricsService = lyricsService,
            ItunesCatalogService = itunesCatalogService,
            CommunityTtmlLyricsClient = communityTtmlLyricsClient,
            CoverService = coverService,
            ThemeService = themeService,
            DeveloperLogService = developerLogService,
            Playback = playback,
            Shell = shell,
            Home = home,
            Search = search,
            Library = library,
            LibraryFolders = libraryFolders,
            Albums = albums,
            Artists = artists,
            Favorites = favorites,
            Settings = settings,
            About = about,
            Hits = hits
        };
    }
}
