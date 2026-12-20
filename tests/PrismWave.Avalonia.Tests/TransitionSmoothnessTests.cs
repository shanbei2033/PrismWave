using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Shell;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class TransitionSmoothnessTests
{
    [AvaloniaFact]
    public async Task FullPlayEntranceDefersLyricsAndBackdropFlowUntilCoverFlipFinishes()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = CreateSolidCover(new SKColor(190, 82, 54));
        var playback = new PlaybackStub(coverPath);
        var lyrics = new LyricsStub();
        var viewModel = new PlaybackViewModel(playback, lyrics);
        var shellViewModel = new ShellViewModel(
            new MemorySettings(floatingDockEnabled: false),
            SettingsPageUiTests.Stub<ILibraryService>.Create(),
            viewModel);
        var shell = new ShellPage(shellViewModel,
            route => route == "FullPlay" ? new FullPlayPage(viewModel) : new Panel());
        var callbacks = new Queue<Action<TimeSpan>>();
        shell.FindControl<AnimatedReveal>("PlayerReveal")!.AnimationsEnabledOverride = false;
        var overlay = shell.FindControl<AnimatedReveal>("FullPlayOverlay")!;
        overlay.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(shell, 1440);

        try
        {
            Render(window);
            var dock = shell.FindControl<BottomPlayerBar>("ShellBottomPlayerBar")!;
            for (var i = 0; i < 100 && dock.Artwork.Artwork is null; i++)
            {
                await Task.Delay(10);
                Render(window);
            }

            // Ensure ViewModel.Lyrics is already populated before opening FullPlay.
            for (var i = 0; i < 100 && viewModel.Lyrics.Count == 0; i++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.NotEmpty(viewModel.Lyrics);

            shellViewModel.Navigate("FullPlay");
            Render(window);
            var page = Assert.IsType<FullPlayPage>(shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            var backdrop = page.FindControl<FullPlayBackdrop>("FullPlayBackdrop")!;
            var stage = page.FindControl<LyricsStage>("LyricsStageHost")!;

            // Advance into the middle of the 600ms flip and wait past the old 280ms timer.
            var timestamp = 0d;
            Assert.Single(callbacks);
            callbacks.Dequeue()(TimeSpan.Zero);
            Render(window);
            for (var frame = 1; frame <= 10; frame++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            await Task.Delay(340);
            Render(window);

            // Cover backdrop must still load and paint its initial frame, while continuous
            // water flow and heavy lyric shaping wait until the cover flip lands.
            for (var i = 0; i < 100 && !backdrop.HasCachedFrame; i++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.True(backdrop.HasCachedFrame);
            Assert.False(backdrop.MotionActive);
            Assert.False(backdrop.IsAnimationRunning);
            Assert.Empty(stage.Children);

            // Finish the cover flip; both backdrop flow and lyrics must activate immediately.
            for (var frame = 0; frame < 60 && callbacks.Count > 0; frame++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            await overlay.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            for (var i = 0; i < 40 && (!backdrop.MotionActive || stage.Children.Count == 0); i++)
            {
                await Task.Delay(10);
                Render(window);
            }

            Assert.True(backdrop.MotionActive);
            Assert.True(backdrop.IsAnimationRunning);
            Assert.NotEmpty(stage.Children);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    [Fact]
    public async Task SharedCoverLayerAndColorFieldWarmUpRunCleanlyOffUiThread()
    {
        await Task.Run(() =>
        {
            SharedCoverLayer.WarmUp();
            FullPlayColorField.WarmUp();
        });
    }

    [Fact]
    public void DockGlassFreezesCachedBlurDuringRevealAndResumesLiveCaptureAfterSettle()
    {
        using var surface = SKSurface.Create(new SKImageInfo(320, 120));
        using var cache = new DockGlass.BackdropCache();
        var bounds = new Rect(0, 0, 320, 92);

        // Steady-state capture over a red backdrop.
        surface.Canvas.Clear(SKColors.Red);
        cache.Paint(surface, surface.Canvas, bounds, DockGlass.Radius, 1f, null, frozen: false, restingCaptureArea: null);
        var redSample = ReadPixel(surface, 160, 46);
        Assert.True(redSample.Red > redSample.Blue + 30);

        // While frozen during collapse, changing the underlying surface or applying a
        // scale/translate transform reuses the cached blurred red glass without re-capturing.
        surface.Canvas.Clear(SKColors.Blue);
        using (new SKAutoCanvasRestore(surface.Canvas))
        {
            surface.Canvas.Translate(0, 10);
            surface.Canvas.Scale(0.97f, 0.97f, 160, 46);
            cache.Paint(surface, surface.Canvas, bounds, DockGlass.Radius, 1f, null, frozen: true, restingCaptureArea: null);
        }
        var frozenSample = ReadPixel(surface, 160, 56);
        Assert.True(frozenSample.Red > frozenSample.Blue + 30,
            $"Expected frozen collapse draw to reuse cached red blur, got {frozenSample}.");

        // Expanding from collapsed discards the stale cache and captures ONCE from the resting rect.
        cache.MarkCaptureStale();
        surface.Canvas.Clear(SKColors.Blue);
        cache.Paint(surface, surface.Canvas, bounds, DockGlass.Radius, 1f, null, frozen: true,
            restingCaptureArea: new SKRectI(0, 0, 320, 92));
        var expandedFirst = ReadPixel(surface, 160, 46);
        Assert.True(expandedFirst.Blue > expandedFirst.Red + 30,
            $"Expected first expand frame to capture blue resting backdrop, got {expandedFirst}.");

        // Subsequent frozen expand frames must reuse that single capture without re-snapshotting.
        surface.Canvas.Clear(SKColors.Lime);
        cache.Paint(surface, surface.Canvas, bounds, DockGlass.Radius, 1f, null, frozen: true,
            restingCaptureArea: new SKRectI(0, 0, 320, 92));
        var expandedSecond = ReadPixel(surface, 160, 46);
        Assert.True(expandedSecond.Blue > expandedSecond.Green + 30,
            $"Expected subsequent frozen expand frame to reuse single blue blur, got {expandedSecond}.");

        // Once settled (frozen: false), live backdrop tracking immediately resumes.
        surface.Canvas.Clear(SKColors.Lime);
        cache.Paint(surface, surface.Canvas, bounds, DockGlass.Radius, 1f, null, frozen: false, restingCaptureArea: null);
        var liveSample = ReadPixel(surface, 160, 46);
        Assert.True(liveSample.Green > liveSample.Blue + 30,
            $"Expected live tracking after settle to reflect green backdrop, got {liveSample}.");
    }

    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(1280, false)]
    [InlineData(1440, true)]
    [InlineData(1440, false)]
    [InlineData(1600, true)]
    [InlineData(1600, false)]
    [InlineData(1920, true)]
    [InlineData(1920, false)]
    public async Task FloatingDockRevealFreezesBackdropAcrossOpenAndCloseAtAllLayouts(int width, bool sidebarExpanded)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = CreateSolidCover(new SKColor(68, 128, 210));
        var playback = new PlaybackStub(coverPath);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var settings = new MemorySettings(floatingDockEnabled: true);
        var shellViewModel = new ShellViewModel(
            settings,
            SettingsPageUiTests.Stub<ILibraryService>.Create(),
            viewModel);
        var shell = new ShellPage(shellViewModel, _ => new Border { Background = Brushes.SlateBlue });
        var callbacks = new Queue<Action<TimeSpan>>();
        var playerReveal = shell.FindControl<AnimatedReveal>("PlayerReveal")!;
        playerReveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(shell, width);

        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = sidebarExpanded;
            Render(window);
            var bar = shell.FindControl<BottomPlayerBar>("ShellBottomPlayerBar")!;
            var glass = bar.FindControl<DockGlass>("Glass")!;
            var shadow = bar.FindControl<DockShadow>("Shadow")!;

            Assert.True(glass.IsVisible);
            Assert.True(shadow.IsVisible);
            Assert.False(glass.FreezeBackdrop);

            // Collapse floating dock: glass freezes during the slide-out, then unfreezes on settle.
            shellViewModel.ToggleDockCommand.Execute(null);
            Render(window);
            Assert.False(shellViewModel.IsPlayerExpanded);
            Assert.True(glass.FreezeBackdrop);

            var timestamp = 0d;
            Assert.NotEmpty(callbacks);
            callbacks.Dequeue()(TimeSpan.Zero);
            Render(window);
            for (var i = 0; i < 4 && callbacks.Count > 0; i++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
                Assert.True(glass.FreezeBackdrop);
            }

            for (var i = 0; i < 40 && callbacks.Count > 0; i++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }
            await playerReveal.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(glass.FreezeBackdrop);
            Assert.False(playerReveal.IsVisible);

            // Reopen floating dock: glass freezes across the slide-in, then restores live tracking.
            shellViewModel.ToggleDockCommand.Execute(null);
            Render(window);
            Assert.True(shellViewModel.IsPlayerExpanded);
            Assert.True(glass.FreezeBackdrop);

            Assert.NotEmpty(callbacks);
            callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
            Render(window);
            for (var i = 0; i < 6 && callbacks.Count > 0; i++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
                Assert.True(glass.FreezeBackdrop);
            }

            for (var i = 0; i < 60 && callbacks.Count > 0; i++)
            {
                timestamp += 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }
            await playerReveal.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(glass.FreezeBackdrop);
            Assert.True(playerReveal.IsVisible);
            Assert.Equal(1, playerReveal.Opacity);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    [AvaloniaFact]
    public void DockShadowRendersVisibleSoftShadowUnderScaleTransform()
    {
        var shadow = new DockShadow { Width = 240, Height = 80, CornerRadius = 26 };
        var host = new Border
        {
            Width = 240,
            Height = 80,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            Child = shadow
        };
        var window = new Window
        {
            Width = 360,
            Height = 200,
            Background = Brushes.White,
            Content = host
        };
        window.Show();
        try
        {
            Render(window);
            using var resting = Capture(window);
            var underBar = resting.GetPixel(180, 146);
            Assert.True(underBar.Red < 245 && underBar.Green < 245 && underBar.Blue < 245,
                $"Expected visible soft shadow below the dock at rest, got {underBar}.");

            host.RenderTransform = new ScaleTransform(0.96, 0.96);
            Render(window);
            using var scaled = Capture(window);
            var scaledUnderBar = scaled.GetPixel(180, 144);
            Assert.True(scaledUnderBar.Red < 245 && scaledUnderBar.Green < 245 && scaledUnderBar.Blue < 245,
                $"Expected visible soft shadow while scaled, got {scaledUnderBar}.");
        }
        finally { window.Close(); }
    }

    [Fact]
    public void DockGlassFrozenModeAnchorsBackdropInDeviceSpaceWithoutSquashing()
    {
        using var surface = SKSurface.Create(new SKImageInfo(320, 100));
        using var cache = new DockGlass.BackdropCache();
        using var redPaint = new SKPaint { Color = SKColors.Red };
        using var bluePaint = new SKPaint { Color = SKColors.Blue };
        surface.Canvas.DrawRect(0, 0, 160, 100, redPaint);
        surface.Canvas.DrawRect(160, 0, 160, 100, bluePaint);

        // Capture full-width strip once, then draw a narrower pill positioned in the right (blue) half.
        cache.MarkCaptureStale();
        surface.Canvas.Save();
        surface.Canvas.Translate(180, 4);
        cache.Paint(surface, surface.Canvas, new Rect(0, 0, 130, 92), DockGlass.Radius, 1f, null,
            frozen: true, restingCaptureArea: new SKRectI(0, 0, 320, 100));
        surface.Canvas.Restore();

        // A screen-anchored shader maps x=245 strictly into the blue half (never squashing the red left half into it).
        var pillCenter = ReadPixel(surface, 245, 50);
        Assert.True(pillCenter.Blue > pillCenter.Red + 30,
            $"Expected right-half pill to sample pure blue without horizontal squashing, got {pillCenter}.");
    }

    [AvaloniaFact]
    public async Task DockIndicatorHandsOffSmoothlyWithPlayerRevealWithoutHardPop()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = CreateSolidCover(new SKColor(68, 128, 210));
        var playback = new PlaybackStub(coverPath);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var settings = new MemorySettings(floatingDockEnabled: true);
        var shellViewModel = new ShellViewModel(
            settings,
            SettingsPageUiTests.Stub<ILibraryService>.Create(),
            viewModel);
        var shell = new ShellPage(shellViewModel, _ => new Border { Background = Brushes.SlateBlue });
        var callbacks = new Queue<Action<TimeSpan>>();
        var playerReveal = shell.FindControl<AnimatedReveal>("PlayerReveal")!;
        playerReveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(shell, 1440);

        try
        {
            Render(window);
            var indicator = shell.FindControl<Border>("DockIndicator")!;
            Assert.False(indicator.IsVisible);

            // Start collapsing: indicator must NOT pop on immediately at frame 0 while the bar is still open.
            shellViewModel.ToggleDockCommand.Execute(null);
            Render(window);
            Assert.False(indicator.IsVisible);

            var timestamp = 0d;
            var sawIntermediateIndicator = false;
            callbacks.Dequeue()(TimeSpan.Zero);
            Render(window);
            Assert.False(indicator.IsVisible);

            for (var i = 0; i < 40 && callbacks.Count > 0; i++)
            {
                timestamp += 12;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
                if (indicator.IsVisible && indicator.Opacity is > 0.05 and < 0.95)
                    sawIntermediateIndicator = true;
            }
            await playerReveal.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(sawIntermediateIndicator, "Expected DockIndicator to fade in smoothly during the second half of collapse.");
            Assert.True(indicator.IsVisible);
            Assert.Equal(1, indicator.Opacity, 4);

            // Start expanding: indicator must fade out smoothly rather than vanishing in 0ms.
            shellViewModel.ToggleDockCommand.Execute(null);
            Render(window);
            Assert.True(indicator.IsVisible);
            callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
            Render(window);

            var sawIntermediateExpandIndicator = false;
            for (var i = 0; i < 60 && callbacks.Count > 0; i++)
            {
                timestamp += 10;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
                if (indicator.IsVisible && indicator.Opacity is > 0.05 and < 0.95)
                    sawIntermediateExpandIndicator = true;
            }
            await playerReveal.TransitionTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(sawIntermediateExpandIndicator, "Expected DockIndicator to dissolve smoothly as the bar rises.");
            Assert.False(indicator.IsVisible);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    [AvaloniaFact]
    public void DockMorphInterpolatesSurfaceBackgroundAndCollapseWidthWithoutSnapping()
    {
        var bar = new BottomPlayerBar();
        var window = CreateWindow(bar, 1280);
        try
        {
            Render(window);
            var surface = bar.FindControl<Border>("PlayerSurface")!;
            var collapse = bar.FindControl<Button>("CollapseDock")!;

            bar.SetDockProgress(0.05);
            var earlyBg = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            Assert.InRange(earlyBg.A, (byte)230, (byte)254);
            Assert.InRange(collapse.Width, 1.0, 2.5);

            bar.SetDockProgress(0.5);
            var midBg = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            Assert.InRange(midBg.A, (byte)130, (byte)180);
            Assert.InRange(collapse.Width, 16.0, 18.0);

            bar.SetDockProgress(1.0);
            var settledBg = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            Assert.Equal((byte)0x38, settledBg.A);
            Assert.True(double.IsNaN(collapse.Width) || Math.Abs(collapse.Width - 34) < 0.5);

            bar.SetDockProgress(0.0);
            var dockedBg = Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color;
            Assert.Equal((byte)0xFF, dockedBg.A);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void FullPlayGpuShaderCompilesBothWaterAndRadioEffectsWithExpectedBindings()
    {
        Assert.True(FullPlayGpuShader.IsSupported, "Both WaterFlow and Radio SkSL runtime effects must compile.");
        var water = FullPlayGpuShader.WaterEffect!;
        var radio = FullPlayGpuShader.RadioEffect!;

        Assert.Contains("u_size", water.Uniforms);
        Assert.Contains("u_time", water.Uniforms);
        Assert.Contains("u_opacity", water.Uniforms);
        Assert.Contains("u_p5", water.Uniforms);
        Assert.Contains("u_currArt", water.Children);
        Assert.Contains("u_prevArt", water.Children);

        Assert.Contains("u_size", radio.Uniforms);
        Assert.Contains("u_motion", radio.Uniforms);
        Assert.Contains("u_opacity", radio.Uniforms);
        Assert.Contains("u_p2", radio.Uniforms);
        Assert.Contains("u_currArt", radio.Children);
        Assert.Contains("u_prevArt", radio.Children);
    }

    [AvaloniaFact]
    public void ShellPageOccludesUnderlyingShellOnlyAfterFullPlaySettlesAndRestoresImmediatelyOnExit()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = CreateSolidCover(SKColors.MediumSlateBlue);
        var playback = new PlaybackStub(coverPath);
        var vm = new PlaybackViewModel(playback, new LyricsStub());
        var shellVm = new ShellViewModel(new MemorySettings(floatingDockEnabled: true),
            SettingsPageUiTests.Stub<ILibraryService>.Create(), vm);
        var shell = new ShellPage(shellVm, route => route == "FullPlay" ? new FullPlayPage(vm) : new Panel());
        var callbacks = new Queue<Action<TimeSpan>>();
        var overlay = shell.FindControl<AnimatedReveal>("FullPlayOverlay")!;
        overlay.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var nav = shell.FindControl<SplitView>("Nav")!;
        var playerLayer = shell.FindControl<Grid>("PlayerLayer")!;
        var window = CreateWindow(shell, 1440);
        try
        {
            Render(window);
            Assert.Equal(1d, nav.Opacity);
            Assert.Equal(1d, playerLayer.Opacity);

            shellVm.Navigate("FullPlay");
            Render(window);
            // Mid-entrance: underlying shell stays visible behind the translucent overlay.
            Assert.Equal(1d, nav.Opacity);
            Assert.Equal(1d, playerLayer.Opacity);

            var t = 0d;
            for (var i = 0; i < 60 && callbacks.Count > 0; i++)
            {
                t += 16;
                var count = callbacks.Count;
                while (count-- > 0) callbacks.Dequeue()(TimeSpan.FromMilliseconds(t));
                Render(window);
            }
            Assert.True(overlay.TransitionTask.IsCompletedSuccessfully);
            Assert.Equal(0d, nav.Opacity);
            Assert.Equal(0d, playerLayer.Opacity);

            // Navigating away restores underlying shell synchronously before exit fade begins.
            shellVm.Navigate("Home");
            Assert.Equal(1d, nav.Opacity);
            Assert.Equal(1d, playerLayer.Opacity);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    private static SKColor ReadPixel(SKSurface surface, int x, int y)
    {
        using var snapshot = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(snapshot);
        return bitmap.GetPixel(x, y);
    }

    private static SKBitmap Capture(Window window)
    {
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var encoded = new MemoryStream();
        frame.Save(encoded);
        encoded.Position = 0;
        return SKBitmap.Decode(encoded);
    }

    private static string CreateSolidCover(SKColor color)
    {
        var path = Path.Combine(Path.GetTempPath(), $"prismwave-smooth-{Guid.NewGuid():N}.png");
        using var bitmap = new SKBitmap(128, 128);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
        return path;
    }

    private static Window CreateWindow(Control content, int width)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window
        {
            Width = width,
            Height = 900,
            Content = content,
            Background = Brushes.Black,
            RequestedThemeVariant = ThemeVariant.Dark
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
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

    private sealed class MemorySettings(bool floatingDockEnabled) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new("zh-CN", false, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()),
            FloatingDockEnabled: floatingDockEnabled);
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class PlaybackStub(string coverPath) : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; } = new("smooth-test", "test.flac", "测试歌曲", "歌手", "专辑", "04:00", coverPath, DurationSeconds: 240);
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => 0.5;
        public double PositionSeconds => 30;
        public double DurationSeconds => 240;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public event EventHandler? StateChanged { add { } remove { } }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) => CurrentTrack = track;
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void Seek(double seconds) { }
        public void SetVolume(double volume) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class LyricsStub : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LyricsDocumentModel([
                new LyricLineModel(0, "00:00", "第一行测试歌词"),
                new LyricLineModel(20, "00:20", "第二行测试歌词"),
                new LyricLineModel(40, "00:40", "第三行测试歌词")
            ], "local", "fixture", true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }
}
