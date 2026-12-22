using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.Infrastructure.Audio;

namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IDeveloperLogService _developerLogService;
    private readonly IPlaybackService _playbackService;
    private readonly IMusicFolderPicker _folderPicker;
    private readonly IOnlineAudioCache _onlineAudioCache;
    private readonly Func<Task>? _clearRecommendations;
    private bool? _clearedRecommendations;
    public string ClearRecommendationsStatus => _clearedRecommendations switch
    {
        true => Text.RecommendationsCleared,
        false => Text.RecommendationClearFailed,
        _ => string.Empty
    };
    private double _lyricsFontSize = LyricsDisplayDefaults.FontSize;
    private bool _amllLyricsEnabled = true;
    private bool _lunaBeatLyricsEnabled = true;
    private bool _zennmnLyricsEnabled = true;
    private bool _netEaseLyricsEnabled = true;
    private bool _qqLyricsEnabled = true;
    private bool _kugouLyricsEnabled = true;
    private bool _lrcLibLyricsEnabled = true;
    private bool _gdStudioLyricsEnabled = true;
    private bool _floatingDockEnabled;
    private string _language = "zh-CN";
    private bool _experimentalFeaturesEnabled;
    private bool _onlineModeEnabled = true;
    private OnlineQualityPreference _onlineQualityPreference = OnlineQualityPreference.Lossless;
    private string _appearanceStyle = AppearanceStyleIds.Mica;
    private string _audioOutputMode = AudioOutputPolicy.WasapiSharedId;
    private string _audioOutputDevice = "auto";
    private bool _fadeEnabled = true;
    private int _fadeDurationMs = 220;
    private string _developerLogText = string.Empty;
    private string _developerLogCount = "0 entries";

    public SettingsViewModel(
        ISettingsService settingsService,
        LibraryFolderManagerViewModel libraryFolders,
        IPlaybackService playbackService,
        IThemeService themeService,
        IDeveloperLogService developerLogService,
        IOnlineAccountService onlineAccountService,
        IMusicFolderPicker folderPicker,
        IOnlineAudioCache onlineAudioCache,
        IAudioOutputDeviceEnumerator? audioOutputDeviceEnumerator = null,
        Func<Task>? clearRecommendations = null,
        INavidromeService? navidromeService = null,
        ILibraryService? libraryService = null)
    {
        _settingsService = settingsService;
        _developerLogService = developerLogService;
        _playbackService = playbackService;
        _folderPicker = folderPicker;
        _onlineAudioCache = onlineAudioCache;
        _clearRecommendations = clearRecommendations;
        _onlineAudioCache.CacheChanged += (_, _) => RefreshCacheStatus();
        LibraryFolders = libraryFolders;
        OnlineAccounts = new OnlineAccountSettingsViewModel(onlineAccountService);
        Navidrome = new NavidromeSettingsViewModel(
            navidromeService ?? libraryFolders.NavidromeService,
            libraryService ?? libraryFolders.LibraryService,
            settingsService);
        _developerLogService.LogsChanged += (_, _) => RefreshLogs();
        _playbackService.StateChanged += (_, _) => RefreshPlaybackStatus();
        var settings = settingsService.Current;
        _language = settings.Language;
        _lyricsFontSize = LyricsDisplayDefaults.NormalizeFontSize(settings.LyricsFontSize);
        _amllLyricsEnabled = settings.AmllLyricsEnabled;
        _lunaBeatLyricsEnabled = settings.LunaBeatLyricsEnabled;
        _zennmnLyricsEnabled = settings.ZennmnLyricsEnabled;
        _netEaseLyricsEnabled = settings.NetEaseLyricsEnabled;
        _qqLyricsEnabled = settings.QqLyricsEnabled;
        _kugouLyricsEnabled = settings.KugouLyricsEnabled;
        _lrcLibLyricsEnabled = settings.LrcLibLyricsEnabled;
        _gdStudioLyricsEnabled = settings.GdStudioLyricsEnabled;
        _floatingDockEnabled = settings.FloatingDockEnabled;
        _experimentalFeaturesEnabled = settings.ExperimentalFeaturesEnabled;
        _onlineModeEnabled = settings.OnlineModeEnabled;
        _onlineQualityPreference = settings.OnlineQualityPreference;
        // Account sign-in is managed from the Online tab and must remain discoverable
        // even before experimental playback is enabled.
        OnlineAccounts.IsLoginEnabled = true;
        _appearanceStyle = AppearanceStyleIds.Normalize(settings.AppearanceStyle);
        _ = themeService;
        _audioOutputMode = settings.AudioOutputMode;
        _audioOutputDevice = settings.AudioOutputDevice;
        _audioOutputDeviceEnumerator = audioOutputDeviceEnumerator ?? new MpvAudioOutputDeviceEnumerator();
        InitializeAudioOutputDevices();
        _fadeEnabled = settings.FadeEnabled;
        _fadeDurationMs = settings.FadeDurationMs;

        RefreshLogs();
    }

    public IReadOnlyList<string> LanguageOptions { get; } = new[] { "zh-CN", "zh-TW", "en-US" };
    public IReadOnlyList<LanguageOption> LanguageDisplayOptions { get; } =
    [
        new("zh-CN", "简体中文"),
        new("zh-TW", "繁体中文"),
        new("en-US", "English")
    ];
    public IReadOnlyList<AudioOutputModeOptionModel> AudioOutputModeOptions =>
    [
        new(AudioOutputPolicy.CompatibilityId, Text.MpvName, Text.MpvDescription),
        new(AudioOutputPolicy.WasapiSharedId, Text.WasapiSharedName, Text.WasapiSharedDescription),
        new(AudioOutputPolicy.WasapiExclusiveId, Text.WasapiExclusiveName, Text.WasapiExclusiveDescription)
    ];
    public IReadOnlyList<LocalizedOnlineQualityOption> OnlineQualityOptions =>
    [
        new(OnlineQualityPreference.Lossless, Text.Lossless),
        new(OnlineQualityPreference.High, Text.HighQuality),
        new(OnlineQualityPreference.Standard, Text.StandardQuality)
    ];
    public IReadOnlyList<LocalizedAppearanceStyleOption> AppearanceStyleOptions =>
    [
        new(AppearanceStyleIds.Solid, Text.SolidAppearance, Text.SolidAppearanceDescription),
        new(AppearanceStyleIds.Mica, Text.MicaAppearance, Text.MicaAppearanceDescription),
        new(AppearanceStyleIds.Acrylic, Text.AcrylicAppearance, Text.AcrylicAppearanceDescription)
    ];
    public OnlineAccountSettingsViewModel OnlineAccounts { get; }
    public LibraryFolderManagerViewModel LibraryFolders { get; }
    public NavidromeSettingsViewModel Navidrome { get; }
    public SettingsText Text => SettingsText.For(Language);

    public bool FloatingDockEnabled
    {
        get => _floatingDockEnabled;
        set
        {
            if (SetProperty(ref _floatingDockEnabled, value)) Save();
        }
    }

    public double LyricsFontSize
    {
        get => _lyricsFontSize;
        set
        {
            if (SetProperty(ref _lyricsFontSize, LyricsDisplayDefaults.NormalizeFontSize(value))) Save();
        }
    }

    public bool AmllLyricsEnabled
    {
        get => _amllLyricsEnabled;
        set
        {
            if (SetProperty(ref _amllLyricsEnabled, value)) Save();
        }
    }

    public bool LunaBeatLyricsEnabled
    {
        get => _lunaBeatLyricsEnabled;
        set
        {
            if (SetProperty(ref _lunaBeatLyricsEnabled, value)) Save();
        }
    }

    public bool ZennmnLyricsEnabled
    {
        get => _zennmnLyricsEnabled;
        set
        {
            if (SetProperty(ref _zennmnLyricsEnabled, value)) Save();
        }
    }

    public bool NetEaseLyricsEnabled
    {
        get => _netEaseLyricsEnabled;
        set
        {
            if (SetProperty(ref _netEaseLyricsEnabled, value)) Save();
        }
    }

    public bool QqLyricsEnabled
    {
        get => _qqLyricsEnabled;
        set
        {
            if (SetProperty(ref _qqLyricsEnabled, value)) Save();
        }
    }

    public bool KugouLyricsEnabled
    {
        get => _kugouLyricsEnabled;
        set
        {
            if (SetProperty(ref _kugouLyricsEnabled, value)) Save();
        }
    }

    public bool LrcLibLyricsEnabled
    {
        get => _lrcLibLyricsEnabled;
        set
        {
            if (SetProperty(ref _lrcLibLyricsEnabled, value)) Save();
        }
    }

    public bool GdStudioLyricsEnabled
    {
        get => _gdStudioLyricsEnabled;
        set
        {
            if (SetProperty(ref _gdStudioLyricsEnabled, value)) Save();
        }
    }

    public string Language
    {
        get => _language;
        set
        {
            if (SetProperty(ref _language, value))
            {
                OnPropertyChanged(nameof(Text));
                OnPropertyChanged(nameof(ClearRecommendationsStatus));
                RefreshAudioOutputDeviceLabels();
                OnPropertyChanged(nameof(AudioOutputModeOptions));
                OnPropertyChanged(nameof(ActiveAudioOutputMode));
                OnPropertyChanged(nameof(AudioOutputFallbackReason));
                OnPropertyChanged(nameof(OnlineQualityOptions));
                OnPropertyChanged(nameof(AppearanceStyleOptions));
                OnPropertyChanged(nameof(AppearanceStyleDescription));
                OnPropertyChanged(nameof(AudioOutputModeDescription));
                OnPropertyChanged(nameof(ThemeName));
                Navidrome.RefreshLocalization();
                RefreshLogs();
                Save();
            }
        }
    }

    public bool ExperimentalFeaturesEnabled
    {
        get => _experimentalFeaturesEnabled;
        set
        {
            if (SetProperty(ref _experimentalFeaturesEnabled, value))
            {
                RefreshOnlineAccountAvailability();
                Save();
            }
        }
    }

    public async Task SetExperimentalFeaturesEnabledAsync(bool value)
    {
        if (!SetProperty(ref _experimentalFeaturesEnabled, value, nameof(ExperimentalFeaturesEnabled)))
        {
            return;
        }

        RefreshOnlineAccountAvailability();
        await SaveAsync();
    }

    public bool OnlineModeEnabled
    {
        get => _onlineModeEnabled;
        set
        {
            if (SetProperty(ref _onlineModeEnabled, value))
            {
                RefreshOnlineAccountAvailability();
                Save();
            }
        }
    }

    public OnlineQualityPreference OnlineQualityPreference
    {
        get => _onlineQualityPreference;
        set
        {
            if (SetProperty(ref _onlineQualityPreference, value))
            {
                Save();
            }
        }
    }

    public string AppearanceStyle
    {
        get => _appearanceStyle;
        set
        {
            var normalized = AppearanceStyleIds.Normalize(value);
            if (SetProperty(ref _appearanceStyle, normalized))
            {
                OnPropertyChanged(nameof(AppearanceStyleDescription));
                Save();
            }
        }
    }

    public string AppearanceStyleDescription => AppearanceStyleOptions
        .First(option => option.Value == AppearanceStyle)
        .Description;

    public string ThemeName => Text.ThemeName;

    public double OnlineCacheMaximumGigabytes
    {
        get => _settingsService.Current.OnlineCacheMaximumBytes / (1024d * 1024d * 1024d);
        set
        {
            var normalized = Math.Clamp(value, 0.5, 1024);
            var bytes = (long)Math.Round(normalized * 1024 * 1024 * 1024, MidpointRounding.AwayFromZero);
            if (_settingsService.Current.OnlineCacheMaximumBytes == bytes)
            {
                return;
            }

            _ = _settingsService.SaveAsync(_settingsService.Current with { OnlineCacheMaximumBytes = bytes });
            RefreshCacheStatus();
        }
    }

    public string OnlineCacheDirectory => _onlineAudioCache.Status.DirectoryPath;
    public string OnlineCacheStatus => Text.CacheStatus(
        _onlineAudioCache.Status.CurrentGigabytes,
        _onlineAudioCache.Status.MaximumGigabytes,
        _onlineAudioCache.Status.FileCount);

    public string AudioOutputMode
    {
        get => _audioOutputMode;
        set
        {
            if (SetProperty(ref _audioOutputMode, value))
            {
                OnPropertyChanged(nameof(AudioOutputModeDescription));
                OnPropertyChanged(nameof(ActiveAudioOutputMode));
                Save();
            }
        }
    }

    public bool FadeEnabled
    {
        get => _fadeEnabled;
        set
        {
            if (SetProperty(ref _fadeEnabled, value))
            {
                Save();
            }
        }
    }

    public int FadeDurationMs
    {
        get => _fadeDurationMs;
        set
        {
            var normalized = Math.Clamp(value, 0, 2000);
            if (SetProperty(ref _fadeDurationMs, normalized))
            {
                OnPropertyChanged(nameof(FadeDuration));
                Save();
            }
        }
    }

    public string FadeDuration => $"{FadeDurationMs} ms";
    public string AudioOutputModeDescription =>
        AudioOutputModeOptions.FirstOrDefault(option => option.Id == AudioOutputMode)?.Description
        ?? AudioOutputPolicy.Options[1].Description;
    public string ActiveAudioOutputMode =>
        string.IsNullOrWhiteSpace(_playbackService.ActiveAudioOutputModeLabel)
            ? LocalizeAudioOutputRoute(AudioOutputPolicy.GetRouteDisplayName(
                AudioOutputPolicy.BuildFallbackChain(AudioOutputMode)[0]))
            : LocalizeAudioOutputRoute(_playbackService.ActiveAudioOutputModeLabel);
    public string? AudioOutputFallbackReason => _playbackService.AudioOutputFallbackReason;
    public string DeveloperLogPath => _developerLogService.FilePath;
    public string DeveloperLogText
    {
        get => _developerLogText;
        private set => SetProperty(ref _developerLogText, value);
    }

    public string DeveloperLogCount
    {
        get => _developerLogCount;
        private set => SetProperty(ref _developerLogCount, value);
    }

    [RelayCommand]
    private void ClearDeveloperLogs()
    {
        _developerLogService.Clear();
    }

    [RelayCommand]
    private void OpenDeveloperLog()
    {
        _developerLogService.OpenLogFile();
    }

    [RelayCommand]
    private async Task ChangeOnlineCacheDirectoryAsync()
    {
        var result = await _folderPicker.PickAsync();
        if (result.Status != MusicFolderPickStatus.Selected || string.IsNullOrWhiteSpace(result.Path))
        {
            return;
        }

        await _settingsService.SaveAsync(_settingsService.Current with
        {
            OnlineCacheDirectory = Path.GetFullPath(result.Path)
        });
        RefreshCacheStatus();
    }

    [RelayCommand]
    private Task ClearOnlineCacheAsync() => _onlineAudioCache.ClearAsync();

    [RelayCommand]
    private async Task ClearRecommendationsAsync()
    {
        if (_clearRecommendations is null) return;
        try
        {
            await _clearRecommendations();
            _clearedRecommendations = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _clearedRecommendations = false;
        }
        OnPropertyChanged(nameof(ClearRecommendationsStatus));
    }

    private void Save()
    {
        _ = SaveAsync();
    }

    private Task SaveAsync()
    {
        var current = _settingsService.Current;
        return _settingsService.SaveAsync(current with
        {
            Language = Language,
            LyricsFontSize = LyricsFontSize,
            AmllLyricsEnabled = AmllLyricsEnabled,
            LunaBeatLyricsEnabled = LunaBeatLyricsEnabled,
            ZennmnLyricsEnabled = ZennmnLyricsEnabled,
            NetEaseLyricsEnabled = NetEaseLyricsEnabled,
            QqLyricsEnabled = QqLyricsEnabled,
            KugouLyricsEnabled = KugouLyricsEnabled,
            LrcLibLyricsEnabled = LrcLibLyricsEnabled,
            GdStudioLyricsEnabled = GdStudioLyricsEnabled,
            FloatingDockEnabled = FloatingDockEnabled,
            ExperimentalFeaturesEnabled = ExperimentalFeaturesEnabled,
            OnlineModeEnabled = OnlineModeEnabled,
            OnlineQualityPreference = OnlineQualityPreference,
            AppearanceStyle = AppearanceStyle,
            AudioOutputMode = AudioOutputMode,
            AudioOutputDevice = AudioOutputDevice,
            FadeEnabled = FadeEnabled,
            FadeDurationMs = FadeDurationMs,
            OnlineCacheMaximumBytes = (long)Math.Round(OnlineCacheMaximumGigabytes * 1024 * 1024 * 1024),
            OnlineCacheDirectory = _settingsService.Current.OnlineCacheDirectory
        });
    }

    private void RefreshCacheStatus()
    {
        OnPropertyChanged(nameof(OnlineCacheDirectory));
        OnPropertyChanged(nameof(OnlineCacheMaximumGigabytes));
        OnPropertyChanged(nameof(OnlineCacheStatus));
    }

    private void RefreshLogs()
    {
        var lines = _developerLogService.Lines;
        DeveloperLogText = string.Join(Environment.NewLine, lines.TakeLast(500));
        DeveloperLogCount = $"{lines.Count} {Text.Entries}";
    }

    private void RefreshPlaybackStatus()
    {
        OnPropertyChanged(nameof(ActiveAudioOutputMode));
        OnPropertyChanged(nameof(AudioOutputFallbackReason));
    }

    private void RefreshOnlineAccountAvailability()
    {
        OnlineAccounts.IsLoginEnabled = true;
    }
}
