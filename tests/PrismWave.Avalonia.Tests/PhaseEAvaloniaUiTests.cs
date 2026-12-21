using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave.Avalonia.Views.Settings;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class PhaseEAvaloniaUiTests
{
    private static T Stub<T>() where T : class => SettingsPageUiTests.Stub<T>.Create();
    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    [AvaloniaFact]
    public void BilingualLyricsRenderTranslationLineUnderPrimaryAndScaleWithFontSize()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var stage = new LyricsStage
        {
            SingleLine = true,
            SoftEdges = false,
            InactiveLineBlurEnabled = true,
            LyricFontSize = 48
        };
        var window = CreateWindow(stage, 800, 700);
        try
        {
            var bilingualLines = new[]
            {
                new LyricLineModel(0, "00:00", "Hello moonlight", Translation: "你好月光，照亮夜色"),
                new LyricLineModel(10, "00:10", "Pure single line"),
                new LyricLineModel(20, "00:20", "Another verse in the night", Translation: "夜色中的另一句译文")
            };
            stage.SetLyrics(bilingualLines, 1);
            stage.UpdatePlaybackSample(2, false, LyricsPositionUpdateKind.TrackChanged);
            Render(window);

            var presenters = Field<List<LyricsLinePresenter>>(stage, "_presenters");
            var first = presenters[0];
            var second = presenters[1];

            Assert.True(first.HasTranslation);
            Assert.Equal("你好月光，照亮夜色", first.TranslationText);
            Assert.True(first.TranslationTop > 0);
            Assert.False(second.HasTranslation);
            Assert.Null(second.TranslationText);
            Assert.True(first.LineHeight > second.LineHeight,
                $"Bilingual line height ({first.LineHeight}) should exceed single-line height ({second.LineHeight}).");

            using (var frame = window.CaptureRenderedFrame()!)
            using (var locked = frame.Lock())
            {
                var scene = Field<LyricsSceneController>(stage, "_scene");
                var centerY = stage.Bounds.Height / 2 + scene.GetLineCenter(0) - scene.ScrollOffset;
                var topY = centerY - first.LineHeight / 2;
                var primaryBandPeak = SampleBandPeak(locked, (int)Math.Round(topY + 8), (int)Math.Round(topY + first.TranslationTop - 2));
                var translationBandPeak = SampleBandPeak(locked, (int)Math.Round(topY + first.TranslationTop + 2), (int)Math.Round(topY + first.LineHeight - 2));
                Assert.True(primaryBandPeak > 80, $"Expected sharp primary lyric pixels, got {primaryBandPeak}.");
                Assert.True(translationBandPeak > 50, $"Expected visible secondary translation pixels, got {translationBandPeak}.");
            }

            var heightAt48 = first.LineHeight;
            var translationTopAt48 = first.TranslationTop;
            stage.LyricFontSize = 68;
            Render(window);

            Assert.True(first.LineHeight > heightAt48);
            Assert.True(first.TranslationTop > translationTopAt48);
            Assert.True(LyricsStage.ComputeTranslationFontSize(68) > LyricsStage.ComputeTranslationFontSize(48));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsPageExposesAllEightLyricsTogglesAndTenBandEqLabel()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings("zh-CN");
        var folders = Stub<IMusicFolderPicker>();
        var vm = new SettingsViewModel(
            settings,
            new LibraryFolderManagerViewModel(Stub<ILibraryService>(), folders, settings),
            Stub<IPlaybackService>(),
            Stub<IThemeService>(),
            Stub<IDeveloperLogService>(),
            Stub<IOnlineAccountService>(),
            folders,
            Stub<IOnlineAudioCache>());
        var page = new SettingsPage(vm);
        var window = CreateWindow(page, 1180, 820);
        try
        {
            var tabs = page.FindControl<TabControl>("SettingsTabs")!;
            tabs.SelectedIndex = 2; // Playback
            Render(window);

            var eqPanel = page.FindControl<Border>("EqualizerPanel")!;
            var eqHeading = eqPanel.GetVisualDescendants().OfType<TextBlock>().First().Text;
            Assert.Equal("10段EQ", eqHeading);

            vm.Language = "en-US";
            Render(window);
            Assert.Equal("10-Band EQ", eqPanel.GetVisualDescendants().OfType<TextBlock>().First().Text);

            tabs.SelectedItem = page.FindControl<TabItem>("LyricsSettingsTab");
            Render(window);

            var toggles = new[]
            {
                page.FindControl<ToggleSwitch>("AmllLyricsToggle")!,
                page.FindControl<ToggleSwitch>("LunaBeatLyricsToggle")!,
                page.FindControl<ToggleSwitch>("ZennmnLyricsToggle")!,
                page.FindControl<ToggleSwitch>("NetEaseLyricsToggle")!,
                page.FindControl<ToggleSwitch>("QqLyricsToggle")!,
                page.FindControl<ToggleSwitch>("KugouLyricsToggle")!,
                page.FindControl<ToggleSwitch>("LrcLibLyricsToggle")!,
                page.FindControl<ToggleSwitch>("GdStudioLyricsToggle")!
            };
            Assert.All(toggles, toggle => Assert.True(toggle.IsChecked));

            foreach (var toggle in toggles)
            {
                toggle.IsChecked = false;
            }
            Render(window);

            Assert.False(settings.Current.AmllLyricsEnabled);
            Assert.False(settings.Current.LunaBeatLyricsEnabled);
            Assert.False(settings.Current.ZennmnLyricsEnabled);
            Assert.False(settings.Current.NetEaseLyricsEnabled);
            Assert.False(settings.Current.QqLyricsEnabled);
            Assert.False(settings.Current.KugouLyricsEnabled);
            Assert.False(settings.Current.LrcLibLyricsEnabled);
            Assert.False(settings.Current.GdStudioLyricsEnabled);
        }
        finally
        {
            window.Close();
            vm.OnlineAccounts.Dispose();
        }
    }

    [AvaloniaFact]
    public void FullPlayVividAmbientHasZeroDarkScrimOnQueueAndLyrics()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var vm = new PlaybackViewModel(new PlaybackStub(), new LyricsStub());
        var page = new FullPlayPage(vm, new MemorySettings("zh-CN"));
        var window = CreateWindow(page, 1440, 900);
        try
        {
            Render(window);
            var backdrop = page.FindControl<FullPlayBackdrop>("FullPlayBackdrop")!;
            var queueBackdrop = page.FindControl<Border>("FullPlayQueueBackdrop")!;
            var queueScrim = Assert.IsAssignableFrom<ISolidColorBrush>(queueBackdrop.Background).Color;

            Assert.Same(backdrop, Assert.IsAssignableFrom<Panel>(backdrop.Parent).Children[0]);
            Assert.Equal(0, queueScrim.A);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FullPlayLiveRadioShowsRealProgressLocksSeekAndLyricTapAndHidesModeButton()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var playback = new PlaybackStub();
        var hitsSession = new HitsSessionStub();
        var lyrics = new LyricsStub([
            new LyricLineModel(0, "00:00", "First live line", Translation: "第一句直播歌词"),
            new LyricLineModel(60, "01:00", "Second live line", Translation: "第二句直播歌词"),
            new LyricLineModel(120, "02:00", "Third live line", Translation: "第三句直播歌词")
        ]);
        var vm = new PlaybackViewModel(playback, lyrics, hitsPlaybackSession: hitsSession);
        var page = new FullPlayPage(vm, new MemorySettings("zh-CN"));
        var window = CreateWindow(page, 1440, 900);
        try
        {
            await Task.Delay(330);
            Render(window);

            var liveTrack = new TrackModel(
                "hits-radio-1",
                "hits://live/radio-1",
                "Live Midnight Radio",
                "HITS DJ",
                "HITS",
                "03:30",
                null,
                IsRemote: true,
                Provider: "hits",
                DurationSeconds: 210);
            hitsSession.StartLive(liveTrack, positionSeconds: 85, durationSeconds: 210);
            await Task.Delay(50);
            Render(window);

            var modeButton = page.FindControl<Button>("FullPlayModeButton")!;
            var prevButton = page.FindControl<Button>("FullPlayPreviousButton")!;
            var playButton = page.FindControl<Button>("PlayPauseButton")!;
            var nextButton = page.FindControl<Button>("FullPlayNextButton")!;
            var seekSlider = page.FindControl<PlaybackSeekSlider>("SeekSlider")!;
            var stage = page.FindControl<LyricsStage>("LyricsStageHost")!;

            Assert.False(modeButton.IsVisible);
            Assert.True(prevButton.IsEffectivelyVisible);
            Assert.True(playButton.IsEffectivelyVisible);
            Assert.True(nextButton.IsEffectivelyVisible);

            var prevPos = prevButton.TranslatePoint(default, window)!.Value;
            var playPos = playButton.TranslatePoint(default, window)!.Value;
            var nextPos = nextButton.TranslatePoint(default, window)!.Value;
            var leftGap = playPos.X - (prevPos.X + prevButton.Bounds.Width);
            var rightGap = nextPos.X - (playPos.X + playButton.Bounds.Width);
            Assert.InRange(Math.Abs(leftGap - rightGap), 0, 1);

            Assert.True(seekSlider.IsVisible);
            Assert.False(seekSlider.IsEnabled);
            Assert.Equal(85, seekSlider.Value, 1);
            Assert.Equal(210, seekSlider.Maximum, 1);

            var visibleTexts = page.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible)
                .Select(t => t.Text ?? string.Empty)
                .ToArray();
            Assert.Contains("01:25", visibleTexts);
            Assert.Contains("03:30", visibleTexts);
            Assert.DoesNotContain("—:—", visibleTexts);

            // Attempt dragging seek slider during live Radio: must remain locked.
            var sliderPoint = seekSlider.TranslatePoint(new Point(seekSlider.Bounds.Width * 0.8, seekSlider.Bounds.Height / 2), window)!.Value;
            window.MouseDown(sliderPoint, MouseButton.Left);
            window.MouseUp(sliderPoint, MouseButton.Left);
            Render(window);
            Assert.Equal(0, playback.SeekCalls);
            Assert.Equal(85, vm.PositionSeconds, 1);

            // Attempt tapping a lyric line during live Radio: must remain locked.
            var stageCenter = stage.TranslatePoint(new Point(100, stage.Bounds.Height / 2 - stage.ActiveLineVerticalOffset), window)!.Value;
            window.MouseDown(stageCenter, MouseButton.Left);
            window.MouseUp(stageCenter, MouseButton.Left);
            Render(window);
            Assert.Equal(0, playback.SeekCalls);
            Assert.Equal(85, vm.PositionSeconds, 1);

            // Ending live Radio restores mode button and seekability.
            hitsSession.End();
            Render(window);
            Assert.True(modeButton.IsVisible);
            Assert.True(seekSlider.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    private static int SampleBandPeak(global::Avalonia.Platform.ILockedFramebuffer frame, int startY, int endY)
    {
        var y0 = Math.Clamp(startY, 0, frame.Size.Height - 1);
        var y1 = Math.Clamp(endY, y0, frame.Size.Height - 1);
        var peak = 0;
        for (var y = y0; y <= y1; y++)
        for (var x = 28; x < Math.Min(frame.Size.Width, 320); x++)
        {
            var blue = Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4);
            var green = Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4 + 1);
            var red = Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4 + 2);
            peak = Math.Max(peak, Math.Max(red, Math.Max(green, blue)));
        }

        return peak;
    }

    private static Window CreateWindow(Control content, int width, int height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
            {
                Source = new Uri(root, "Themes/PrismTokens.axaml")
            });
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            Background = Brushes.Black,
            RequestedThemeVariant = ThemeVariant.Dark
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        Render(window);
        return window;
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class MemorySettings(string language) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            language, false, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; } = new("t1", "song.flac", "Song", "Artist", "Album", "04:00", null, DurationSeconds: 240);
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is null ? [] : [CurrentTrack];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => 0.5;
        public double PositionSeconds => 30;
        public double DurationSeconds => 240;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public int SeekCalls { get; private set; }
        public event EventHandler? StateChanged { add { } remove { } }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) => SeekCalls++;
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class HitsSessionStub : IHitsPlaybackSession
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

    private sealed class LyricsStub(IReadOnlyList<LyricLineModel>? lines = null) : ILyricsService
    {
        private readonly IReadOnlyList<LyricLineModel> _lines = lines ?? [];
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.FromResult(_lines);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LyricsDocumentModel(_lines, "online", "AMLL", true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "online";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }
}
