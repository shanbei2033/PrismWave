using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayLayoutAndQualityBadgeTests : IDisposable
{
    private const string ScreenshotDirectory =
        @"C:\Users\Admin\.gemini\antigravity\brain\bbe925d6-0c97-405f-875f-e2dae46e6278";

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"PrismWave.FullPlayLayoutTests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, 820, false, false)]
    [InlineData(1280, 820, true, false)]
    [InlineData(1440, 900, false, false)]
    [InlineData(1440, 900, true, false)]
    [InlineData(1600, 960, false, false)]
    [InlineData(1600, 960, true, false)]
    [InlineData(1920, 1080, false, false)]
    [InlineData(1920, 1080, true, false)]
    [InlineData(1440, 900, false, true)]
    [InlineData(1280, 820, true, true)]
    public void FullPlayLeftColumn_LocksStrictVerticalCenterlineAcrossEightLayoutsAndHitsMode(
        double width,
        double height,
        bool sidebarCollapsed,
        bool hitsMode)
    {
        // Note: FullPlayPage overlays the whole shell content area, while sidebar toggle is modeled
        // alongside the 4 desktop viewport widths to cover all 8 desktop layout combinations + HITS mode.
        var sidebarWidth = sidebarCollapsed ? 68d : 240d;
        var playback = new QualityPlaybackStub
        {
            IsHitsActive = hitsMode,
            CurrentTrack = CreateSampleTrack("晴天", "周杰伦", "叶惠美"),
            CurrentAudioQuality = new AudioStreamQualityInfo(
                "flac", "FLAC", 2845, 96000, 0, 2, "stereo", false, true, false)
        };
        var vm = new PlaybackViewModel(
            playback,
            new StubLyricsService(),
            coverService: null,
            libraryService: null,
            settingsService: new StubSettingsService(),
            dispatcher: new ImmediateDispatcher(),
            hitsPlaybackSession: playback);

        var page = new FullPlayPage(vm);
        // Mount inside a shell-sized root simulating expanded/collapsed sidebar viewport geometry
        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions($"{sidebarWidth},*")
        };
        var fullHost = new Panel();
        fullHost.Children.Add(page);
        Grid.SetColumnSpan(fullHost, 2);
        root.Children.Add(fullHost);

        var window = CreateWindow(root, width, height);
        try
        {
            Render(window);

            var cover = page.FindControl<Border>("FullPlayCover")!;
            var title = page.FindControl<TextBlock>("FullPlayTitleText")!;
            var artist = page.FindControl<TextBlock>("FullPlayArtistText")!;
            var badge = page.FindControl<AudioQualityBadge>("AudioQualityBadge")!;
            var playPause = page.FindControl<Button>("PlayPauseButton")!;
            var modeBtn = page.FindControl<Button>("FullPlayModeButton")!;
            var seek = page.FindControl<PlaybackSeekSlider>("SeekSlider")!;
            var prev = page.FindControl<Button>("FullPlayPreviousButton")!;
            var next = page.FindControl<Button>("FullPlayNextButton")!;

            Assert.Equal(!hitsMode, modeBtn.IsVisible);
            Assert.True(badge.IsVisible);
            Assert.Equal("Hi-Res 无损", badge.BadgeText);
            Assert.Equal("24-bit / 96 kHz · 2845 kbps", badge.DetailText);

            var coverCenterX = CenterX(cover, window);
            var titleCenterX = CenterX(title, window);
            var artistCenterX = CenterX(artist, window);
            var badgeCenterX = CenterX(badge, window);
            var playCenterX = CenterX(playPause, window);
            var seekCenterX = CenterX(seek, window);

            Assert.InRange(Math.Abs(titleCenterX - coverCenterX), 0d, 1.0d);
            Assert.InRange(Math.Abs(artistCenterX - coverCenterX), 0d, 1.0d);
            Assert.InRange(Math.Abs(badgeCenterX - coverCenterX), 0d, 1.0d);
            Assert.InRange(Math.Abs(playCenterX - coverCenterX), 0d, 1.0d);
            Assert.InRange(Math.Abs(seekCenterX - coverCenterX), 0d, 1.0d);

            // Previous & Next buttons are mirrored symmetrically around PlayPauseButton
            var prevDist = playCenterX - CenterX(prev, window);
            var nextDist = CenterX(next, window) - playCenterX;
            Assert.InRange(Math.Abs(prevDist - nextDist), 0d, 1.0d);

            // Zero overflow or clipping at bottom edge
            var seekBottom = seek.TranslatePoint(new Point(0, seek.Bounds.Height), window)!.Value.Y;
            Assert.True(seekBottom <= height - 10, $"Seek bar clipped bottom ({seekBottom} > {height - 10})");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AudioQualityBadge_AnimatesSymmetricallyInPlaceWithoutShiftingTransportAndAutoCollapses()
    {
        using var noMotion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;

        var track1 = CreateSampleTrack("夜曲", "周杰伦", "十一月的萧邦");
        var track2 = CreateSampleTrack("Blank Space", "Taylor Swift", "1989", codec: "MP3", bitrate: 320, sampleRate: 44100, bitsPerSample: 0);
        var playback = new QualityPlaybackStub
        {
            CurrentTrack = track1,
            CurrentAudioQuality = new AudioStreamQualityInfo(
                "flac", "FLAC", 2845, 96000, 0, 2, "stereo", false, true, false)
        };
        var vm = new PlaybackViewModel(
            playback,
            new StubLyricsService(),
            settingsService: new StubSettingsService(),
            dispatcher: new ImmediateDispatcher());

        var page = new FullPlayPage(vm);
        var window = CreateWindow(page, 1440, 900);
        try
        {
            Render(window);
            var badge = page.FindControl<AudioQualityBadge>("AudioQualityBadge")!;
            var cover = page.FindControl<Border>("FullPlayCover")!;
            var playPause = page.FindControl<Button>("PlayPauseButton")!;

            var frameCallbacks = new Queue<Action<TimeSpan>>();
            badge.AnimationsEnabledOverride = true;
            badge.AnimationFrameSchedulerOverride = cb => frameCallbacks.Enqueue(cb);

            Assert.False(badge.IsExpanded);
            Assert.True(badge.HasDetail);
            Assert.Equal(AudioQualityBadge.FixedHeight, badge.Bounds.Height, 1);

            var collapsedWidth = badge.Bounds.Width;
            var initialCenterX = CenterX(badge, window);
            var initialPlayY = playPause.TranslatePoint(default, window)!.Value.Y;
            var initialPlayCenterX = CenterX(playPause, window);

            // Click badge to expand smoothly with frame-driven animation
            ClickCenter(window, badge);
            Assert.True(badge.IsExpanded);
            Assert.True(badge.IsAnimating);

            // Step animation frames deterministically: 0ms -> 140ms (mid) -> 320ms (complete)
            StepFrames(frameCallbacks, window, TimeSpan.FromMilliseconds(0), TimeSpan.FromMilliseconds(140));
            Assert.InRange(badge.ExpandProgress, 0.25d, 0.95d);
            var midWidth = badge.Bounds.Width;
            Assert.True(midWidth > collapsedWidth + 8, $"Expected mid animation width {midWidth} > {collapsedWidth}");
            Assert.Equal(AudioQualityBadge.FixedHeight, badge.Bounds.Height, 1);
            Assert.InRange(Math.Abs(CenterX(badge, window) - initialCenterX), 0d, 1.0d);
            Assert.Equal(initialPlayY, playPause.TranslatePoint(default, window)!.Value.Y, 1);

            StepFrames(frameCallbacks, window, TimeSpan.FromMilliseconds(170), TimeSpan.FromMilliseconds(360));
            Assert.False(badge.IsAnimating);
            Assert.Equal(1d, badge.ExpandProgress, 3);

            var expandedWidth = badge.Bounds.Width;
            Assert.True(expandedWidth > collapsedWidth + 40, $"Expected compact expanded rectangle ({expandedWidth} vs {collapsedWidth})");
            Assert.True(expandedWidth <= AudioQualityBadge.MaxBadgeWidth);
            Assert.Equal(AudioQualityBadge.FixedHeight, badge.Bounds.Height, 1);
            Assert.InRange(Math.Abs(CenterX(badge, window) - CenterX(cover, window)), 0d, 1.0d);
            Assert.Equal(initialPlayY, playPause.TranslatePoint(default, window)!.Value.Y, 1);
            Assert.Equal(initialPlayCenterX, CenterX(playPause, window), 1);

            // Clicking blank area of FullPlayPage collapses the expanded badge
            var blankPoint = new Point(window.Bounds.Width - 80, 90);
            window.MouseDown(blankPoint, MouseButton.Left);
            window.MouseUp(blankPoint, MouseButton.Left);
            Render(window);
            Assert.False(badge.IsExpanded);

            // Snap re-expand then switch track -> TrackIdentity auto-collapses badge!
            badge.AnimationsEnabledOverride = false;
            badge.IsExpanded = true;
            Render(window);
            Assert.True(badge.IsExpanded);

            playback.SetTrack(
                track2,
                new AudioStreamQualityInfo("mp3", "MP3", 320, 44100, 0, 2, "stereo", false, false, false));
            Render(window);
            Assert.False(badge.IsExpanded);
            Assert.Equal("高品质", badge.BadgeText);
            Assert.Equal("44.1 kHz · 320 kbps", badge.DetailText);
            Assert.DoesNotContain("bit", badge.DetailText!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FullPlayVolumeButton_OpensCompactPopoverAdjustsVolumeAndPreservesCenterline()
    {
        using var noMotion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        var playback = new QualityPlaybackStub
        {
            CurrentTrack = CreateSampleTrack("十年", "陈奕迅", "黑·白·灰"),
            CurrentAudioQuality = new AudioStreamQualityInfo(
                "eac3", "E-AC-3 (Dolby Atmos)", 768, 48000, 0, 6, "5.1(side)", true, false, false)
        };
        var vm = new PlaybackViewModel(
            playback,
            new StubLyricsService(),
            settingsService: new StubSettingsService(),
            dispatcher: new ImmediateDispatcher());

        var page = new FullPlayPage(vm);
        var window = CreateWindow(page, 1440, 900);
        try
        {
            Render(window);
            var volumeBtn = page.FindControl<Button>("FullPlayVolumeButton")!;
            var volumeReveal = page.FindControl<AnimatedReveal>("FullPlayVolumeReveal")!;
            var slider = page.FindControl<Slider>("VolumeSlider")!;
            var playPause = page.FindControl<Button>("PlayPauseButton")!;
            var cover = page.FindControl<Border>("FullPlayCover")!;
            var badge = page.FindControl<AudioQualityBadge>("AudioQualityBadge")!;

            Assert.Equal("杜比全景声", badge.BadgeText);
            Assert.Equal("Dolby Atmos · 768 kbps", badge.DetailText);
            Assert.False(volumeReveal.IsExpanded);
            var playCenterBefore = CenterX(playPause, window);

            // Click FullPlayVolumeButton -> popover opens above button
            ClickCenter(window, volumeBtn);
            Render(window);
            Dispatcher.UIThread.RunJobs();
            Render(window);

            Assert.True(volumeReveal.IsExpanded);
            Assert.Equal(playCenterBefore, CenterX(playPause, window), 1);
            Assert.InRange(Math.Abs(CenterX(playPause, window) - CenterX(cover, window)), 0d, 1.0d);

            // Adjust volume via slider click -> updates playback service & VolumeGlyph
            var sliderPt = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.2, slider.Bounds.Height * 0.5), window)!.Value;
            window.MouseDown(sliderPt, MouseButton.Left);
            window.MouseUp(sliderPt, MouseButton.Left);
            Render(window);
            Assert.InRange(playback.Volume, 0.10d, 0.30d);
            Assert.Equal("\uE993", vm.VolumeGlyph);

            // Escape closes volume popover cleanly
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Render(window);
            Assert.False(volumeReveal.IsExpanded);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FullPlayPage_CapturesVerificationScreenshotsForCollapsedExpandedBadgeAndVolumePopover()
    {
        Directory.CreateDirectory(_tempRoot);
        var coverPath = Path.Combine(_tempRoot, "sample-cover.png");
        CreateGradientCoverPng(coverPath, 512, 512);

        using var noMotion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        var playback = new QualityPlaybackStub
        {
            CurrentTrack = CreateSampleTrack("晴天", "周杰伦", "叶惠美", coverPath: coverPath),
            CurrentAudioQuality = new AudioStreamQualityInfo(
                "flac", "FLAC", 2845, 96000, 0, 2, "stereo", false, true, false)
        };
        var vm = new PlaybackViewModel(
            playback,
            new StubLyricsService(),
            settingsService: new StubSettingsService(),
            dispatcher: new ImmediateDispatcher());

        var page = new FullPlayPage(vm);
        var window = CreateWindow(page, 1440, 900);
        try
        {
            Render(window);
            Dispatcher.UIThread.RunJobs();
            Render(window);

            // 1. Collapsed FullPlay state (symmetric transport + compact matte acrylic quality badge)
            SaveScreenshot(window, "fullplay-collapsed-1440.png");

            // 2. Expanded AudioQualityBadge state (compact horizontal rounded rectangle with spec + bitrate)
            var badge = page.FindControl<AudioQualityBadge>("AudioQualityBadge")!;
            badge.AnimationsEnabledOverride = false;
            ClickCenter(window, badge);
            Render(window);
            Assert.True(badge.IsExpanded);
            SaveScreenshot(window, "fullplay-quality-expanded-1440.png");

            // Collapse badge, then open Volume popover for screenshot 3
            badge.IsExpanded = false;
            Render(window);
            var volumeBtn = page.FindControl<Button>("FullPlayVolumeButton")!;
            ClickCenter(window, volumeBtn);
            Render(window);
            Dispatcher.UIThread.RunJobs();
            Render(window);
            Assert.True(page.FindControl<AnimatedReveal>("FullPlayVolumeReveal")!.IsExpanded);
            SaveScreenshot(window, "fullplay-volume-popover-1440.png");
        }
        finally
        {
            window.Close();
        }
    }

    private static void StepFrames(
        Queue<Action<TimeSpan>> callbacks,
        Window window,
        TimeSpan start,
        TimeSpan target)
    {
        var current = start;
        while (callbacks.Count > 0 && current <= target)
        {
            var cb = callbacks.Dequeue();
            cb(current);
            Render(window);
            current += TimeSpan.FromMilliseconds(20);
        }
    }

    private static double CenterX(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2d, control.Bounds.Height / 2d), window)!.Value.X;

    private static void ClickCenter(Window window, Control control)
    {
        var pt = control.TranslatePoint(new Point(control.Bounds.Width / 2d, control.Bounds.Height / 2d), window)!.Value;
        window.MouseMove(pt);
        window.MouseDown(pt, MouseButton.Left);
        window.MouseUp(pt, MouseButton.Left);
        Render(window);
    }

    private static Window CreateWindow(Control content, double width, double height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
        {
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
            {
                Source = new Uri(root, "Themes/PrismTokens.axaml")
            });
        }

        var window = new Window
        {
            Width = width,
            Height = height,
            RequestedThemeVariant = ThemeVariant.Dark,
            Background = new SolidColorBrush(Color.Parse("#141418")),
            Content = content
        };
        window.Styles.Add(new FluentAvaloniaTheme
        {
            PreferSystemTheme = false,
            CustomAccentColor = Color.Parse("#F4617E")
        });
        window.Styles.Add(new StyleInclude(root)
        {
            Source = new Uri(root, "Themes/MacControls.axaml")
        });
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

    private static void SaveScreenshot(Window window, string fileName)
    {
        Directory.CreateDirectory(ScreenshotDirectory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame!.Save(Path.Combine(ScreenshotDirectory, fileName));
    }

    private static void CreateGradientCoverPng(string path, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            [new SKColor(0x2B, 0x4C, 0x7E), new SKColor(0xC9, 0x4F, 0x6D), new SKColor(0x1E, 0x24, 0x36)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, width, height, paint);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 95);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    private static TrackModel CreateSampleTrack(
        string title,
        string artist,
        string album,
        string? coverPath = null,
        string codec = "FLAC",
        int bitrate = 2845,
        int sampleRate = 96000,
        int bitsPerSample = 24) => new(
            Id: $"fullplay:{title}",
            Path: $@"C:\Music\{title}.flac",
            Title: title,
            Artist: artist,
            Album: album,
            Duration: "04:29",
            CoverPath: coverPath,
            DurationSeconds: 269,
            BitrateKbps: bitrate,
            SampleRateHz: sampleRate,
            Channels: 2,
            Codec: codec,
            BitsPerSample: bitsPerSample);

    private sealed class QualityPlaybackStub : IPlaybackService, IHitsPlaybackSession
    {
        public bool IsHitsActive { get; set; }
        public TrackModel? CurrentTrack { get; set; }
        public AudioStreamQualityInfo? CurrentAudioQuality { get; set; }
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is null ? [] : [CurrentTrack];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Playing;
        public double Volume { get; private set; } = 0.72;
        public double PositionSeconds => 74;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 269;
        public bool IsLoading => false;
        public bool IsPlaying => true;
        public string? Error => null;
        public event EventHandler? StateChanged;

        // IHitsPlaybackSession
        public bool IsActive => IsHitsActive;
        public long Begin() => 1;
        public void Play(TrackModel track) => SetTrack(track, CurrentAudioQuality);
        public void Pause() { }
        public void Resume() { }
        public void End() { }

        public void SetTrack(TrackModel? track, AudioStreamQualityInfo? quality)
        {
            CurrentTrack = track;
            CurrentAudioQuality = quality;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) => SetTrack(track, CurrentAudioQuality);
        public void Stop() => SetTrack(null, null);
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume)
        {
            Volume = Math.Clamp(volume, 0, 1);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class StubLyricsService : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LyricsDocumentModel(
                [
                    new LyricLineModel(10, "00:10", "故事的小黄花"),
                    new LyricLineModel(70, "01:10", "从出生那年就飘着"),
                    new LyricLineModel(80, "01:20", "童年的荡秋千")
                ],
                "local",
                "stub",
                true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public Task<LyricsDocumentModel> ApplyOnlineLyricsAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public Task ResetManualLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double offsetSeconds) => Task.CompletedTask;
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            "zh-CN",
            false,
            true,
            AudioOutputPolicy.WasapiSharedId,
            "auto",
            true,
            220,
            [],
            [],
            [],
            [],
            [],
            [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()));

        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
