using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class BottomPlayerBarTrackTransitionTests
{
    [Fact]
    public void DirectionDetectionDistinguishesNextPreviousWrapAndDirectPick()
    {
        var albumA = new[]
        {
            CreateTrack("a1", "Alpha", "Artist A", "Album A"),
            CreateTrack("a2", "Beta", "Artist A", "Album A"),
            CreateTrack("a3", "Gamma", "Artist A", "Album A")
        };
        var albumB = new[]
        {
            CreateTrack("b1", "One", "Artist B", "Album B"),
            CreateTrack("b2", "Two", "Artist B", "Album B"),
            CreateTrack("b3", "Three", "Artist B", "Album B")
        };
        var sigA = PlayerBarTrackTransition.ComputeQueueSignature(albumA);
        var sigB = PlayerBarTrackTransition.ComputeQueueSignature(albumB);
        Assert.NotEqual(0UL, sigA);
        Assert.NotEqual(sigA, sigB);

        // First selection from empty state is always Direct (0).
        Assert.Equal(TrackTransitionDirection.Direct, PlayerBarTrackTransition.ResolveDirection(
            TrackTransitionDirection.Next, -1, 0, 0, 3, 0UL, sigA, hadPreviousTrack: false));

        // Explicit Next/Previous clicks win even if Shuffle jumps in the opposite index direction.
        Assert.Equal(TrackTransitionDirection.Next, PlayerBarTrackTransition.ResolveDirection(
            TrackTransitionDirection.Next, 2, 1, 3, 3, sigA, sigA, hadPreviousTrack: true));
        Assert.Equal(TrackTransitionDirection.Previous, PlayerBarTrackTransition.ResolveDirection(
            TrackTransitionDirection.Previous, 0, 2, 3, 3, sigA, sigA, hadPreviousTrack: true));

        // Same-queue forward, backward, and loop wrap-around.
        Assert.Equal(TrackTransitionDirection.Next, PlayerBarTrackTransition.ResolveDirection(
            null, 0, 1, 3, 3, sigA, sigA, hadPreviousTrack: true));
        Assert.Equal(TrackTransitionDirection.Previous, PlayerBarTrackTransition.ResolveDirection(
            null, 2, 1, 3, 3, sigA, sigA, hadPreviousTrack: true));
        Assert.Equal(TrackTransitionDirection.Next, PlayerBarTrackTransition.ResolveDirection(
            null, 2, 0, 3, 3, sigA, sigA, hadPreviousTrack: true));
        Assert.Equal(TrackTransitionDirection.Previous, PlayerBarTrackTransition.ResolveDirection(
            null, 0, 2, 3, 3, sigA, sigA, hadPreviousTrack: true));

        // Switching to a different queue is a Direct Pick (0).
        Assert.Equal(TrackTransitionDirection.Direct, PlayerBarTrackTransition.ResolveDirection(
            null, 0, 1, 3, 3, sigA, sigB, hadPreviousTrack: true));
    }

    [Fact]
    public void AmbientTintExtractionHandlesBothBgraAndRgbaChannelOrders()
    {
        var bgraCrimson = new byte[16 * 16 * 4];
        var rgbaCrimson = new byte[16 * 16 * 4];
        for (var i = 0; i < 16 * 16; i++)
        {
            var offset = i * 4;
            bgraCrimson[offset] = 40;
            bgraCrimson[offset + 1] = 44;
            bgraCrimson[offset + 2] = 224;
            bgraCrimson[offset + 3] = 255;

            rgbaCrimson[offset] = 224;
            rgbaCrimson[offset + 1] = 44;
            rgbaCrimson[offset + 2] = 40;
            rgbaCrimson[offset + 3] = 255;
        }

        var fromBgra = PlayerBarTrackTransition.ExtractAmbientTintColor(bgraCrimson, 16, 16, 64, isRgbaOrder: false);
        var fromRgba = PlayerBarTrackTransition.ExtractAmbientTintColor(rgbaCrimson, 16, 16, 64, isRgbaOrder: true);
        Assert.NotNull(fromBgra);
        Assert.NotNull(fromRgba);
        Assert.Equal(fromBgra.Value, fromRgba.Value);
        Assert.True(fromBgra.Value.R > fromBgra.Value.B + 40);
    }

    [Fact]
    public void PoseMathMatchesCoverSlideScaleStaggeredTextAndCompletionSpec()
    {
        var startNext = PlayerBarTrackTransition.EvaluatePose(0, TrackTransitionDirection.Next, true, true);
        Assert.True(startNext.OutgoingCoverVisible);
        Assert.Equal(1d, startNext.OutgoingCoverScale, 4);
        Assert.Equal(1d, startNext.OutgoingCoverOpacity, 4);
        Assert.Equal(8d, startNext.IncomingCoverTranslateX, 4);
        Assert.Equal(0.94d, startNext.IncomingCoverScale, 4);
        Assert.Equal(0d, startNext.IncomingCoverOpacity, 4);
        Assert.True(startNext.OutgoingTextVisible);
        Assert.Equal(0d, startNext.OutgoingTextTranslateX, 4);
        Assert.Equal(1d, startNext.OutgoingTextOpacity, 4);
        Assert.Equal(8d, startNext.IncomingTitleTranslateX, 4);
        Assert.Equal(0d, startNext.IncomingTitleOpacity, 4);
        Assert.Equal(8d, startNext.IncomingSubtitleTranslateX, 4);
        Assert.Equal(0d, startNext.IncomingSubtitleOpacity, 4);
        Assert.False(startNext.IsCompleted);

        // At 30ms stagger boundary: Title is already entering while Subtitle has not started yet.
        var atStagger = PlayerBarTrackTransition.EvaluatePose(30, TrackTransitionDirection.Next, true, true);
        Assert.True(atStagger.IncomingTitleOpacity > 0.15d);
        Assert.True(atStagger.IncomingTitleTranslateX < 7d);
        Assert.Equal(0d, atStagger.IncomingSubtitleOpacity, 4);
        Assert.Equal(8d, atStagger.IncomingSubtitleTranslateX, 4);

        // Previous (-1) slides incoming from -8 -> 0 and outgoing text toward +8.
        var midPrev = PlayerBarTrackTransition.EvaluatePose(90, TrackTransitionDirection.Previous, true, true);
        Assert.InRange(midPrev.IncomingCoverTranslateX, -7.9d, -0.1d);
        Assert.InRange(midPrev.OutgoingTextTranslateX, 0.1d, 7.9d);

        // Direct (0) stays centered (translateX == 0) with gentle scale + fade.
        var midDirect = PlayerBarTrackTransition.EvaluatePose(90, TrackTransitionDirection.Direct, true, true);
        Assert.Equal(0d, midDirect.IncomingCoverTranslateX, 4);
        Assert.Equal(0d, midDirect.OutgoingTextTranslateX, 4);
        Assert.Equal(0d, midDirect.IncomingTitleTranslateX, 4);
        Assert.Equal(0d, midDirect.IncomingSubtitleTranslateX, 4);
        Assert.InRange(midDirect.IncomingCoverScale, 0.941d, 0.999d);

        // Outgoing text completes at 180ms; outgoing cover completes at 220ms; total completes at 270ms.
        var at180 = PlayerBarTrackTransition.EvaluatePose(180, TrackTransitionDirection.Next, true, true);
        Assert.False(at180.OutgoingTextVisible);
        Assert.True(at180.OutgoingCoverVisible);

        var at220 = PlayerBarTrackTransition.EvaluatePose(220, TrackTransitionDirection.Next, true, true);
        Assert.False(at220.OutgoingCoverVisible);
        Assert.False(at220.IsCompleted);

        var done = PlayerBarTrackTransition.EvaluatePose(270, TrackTransitionDirection.Next, true, true);
        Assert.True(done.IsCompleted);
        Assert.False(done.OutgoingCoverVisible);
        Assert.False(done.OutgoingTextVisible);
        Assert.Equal(0d, done.IncomingCoverTranslateX, 4);
        Assert.Equal(1d, done.IncomingCoverScale, 4);
        Assert.Equal(1d, done.IncomingCoverOpacity, 4);
        Assert.Equal(0d, done.IncomingTitleTranslateX, 4);
        Assert.Equal(1d, done.IncomingTitleOpacity, 4);
        Assert.Equal(0d, done.IncomingSubtitleTranslateX, 4);
        Assert.Equal(1d, done.IncomingSubtitleOpacity, 4);
    }

    [AvaloniaFact]
    public async Task BottomPlayerBarAnimatesNextPreviousAndDirectTransitionsWithZeroCoverFlash()
    {
        var coverA = CreateSolidCover(new SKColor(215, 58, 58));
        var coverB = CreateSolidCover(new SKColor(46, 118, 224));
        var coverC = CreateSolidCover(new SKColor(44, 178, 108));
        var trackA = CreateTrack("t1", "Song Alpha", "Artist One", "Album One", coverA);
        var trackB = CreateTrack("t2", "Song Beta", "Artist Two", "Album Two", coverB);
        var trackC = CreateTrack("t3", "Song Gamma", "Artist Three", "Album Three", coverC);
        var playback = new SwitchablePlaybackStub([trackA, trackB], 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var bar = new BottomPlayerBar
        {
            DataContext = viewModel,
            AnimationsEnabledOverride = true
        };
        var callbacks = new Queue<Action<TimeSpan>>();
        bar.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            Render(window);
            await WaitForArtworkAsync(window, bar);
            var coverABitmap = bar.Artwork.Artwork;
            Assert.NotNull(coverABitmap);

            var outgoingArt = bar.FindControl<Image>("OutgoingArtwork")!;
            var outgoingText = bar.FindControl<StackPanel>("OutgoingTrackTextStack")!;
            var outgoingTitle = bar.FindControl<TextBlock>("OutgoingTitleText")!;
            var titleText = bar.FindControl<TextBlock>("TitleText")!;
            var subtitleText = bar.FindControl<TextBlock>("SubtitleText")!;
            var nextButton = bar.FindControl<Button>("NextButton")!;
            var previousButton = bar.FindControl<Button>("PreviousButton")!;

            var timestamp = 0d;
            void Step(double deltaMs)
            {
                timestamp += deltaMs;
                var pending = callbacks.ToArray();
                callbacks.Clear();
                foreach (var callback in pending) callback(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            // 1. Explicit Next click -> Next (+1) with zero-flash outgoing cover capture and 30ms text stagger.
            Click(window, CenterOf(nextButton, window));
            Render(window);
            Assert.Equal(TrackTransitionDirection.Next, bar.LastTransitionDirection);
            Assert.True(bar.IsTrackTransitionRunning);
            Assert.True(outgoingArt.IsVisible);
            Assert.Same(coverABitmap, outgoingArt.Source);
            Assert.True(outgoingText.IsVisible);
            Assert.Equal("Song Alpha", outgoingTitle.Text);
            Assert.Equal("Song Beta", titleText.Text);

            Step(0);
            Step(30);
            Assert.True(titleText.Opacity > 0.1d);
            Assert.Equal(0d, subtitleText.Opacity, 3);
            Assert.True(GetTranslateX(bar.Artwork) > 0d);
            Assert.True(GetTranslateX(outgoingText) < 0d);

            for (var i = 0; i < 20 && bar.IsTrackTransitionRunning; i++) Step(20);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.Null(outgoingArt.Source);
            Assert.False(outgoingText.IsVisible);
            Assert.Equal(1d, bar.Artwork.Opacity, 4);
            Assert.Equal(0d, GetTranslateX(bar.Artwork), 4);
            Assert.Equal(1d, titleText.Opacity, 4);
            Assert.Equal(1d, subtitleText.Opacity, 4);

            // 2. Explicit Previous click -> Previous (-1) slides incoming from negative X.
            Click(window, CenterOf(previousButton, window));
            Render(window);
            Assert.Equal(TrackTransitionDirection.Previous, bar.LastTransitionDirection);
            Assert.True(bar.IsTrackTransitionRunning);
            Assert.Equal(-8d, GetTranslateX(bar.Artwork), 3);
            for (var i = 0; i < 20 && bar.IsTrackTransitionRunning; i++) Step(20);
            Assert.False(bar.IsTrackTransitionRunning);

            // 3. Direct Pick into a new queue -> Direct (0) animates purely in-place (X == 0).
            playback.Play(trackC, [trackC]);
            Render(window);
            Assert.Equal(TrackTransitionDirection.Direct, bar.LastTransitionDirection);
            Assert.True(bar.IsTrackTransitionRunning);
            Assert.Equal(0d, GetTranslateX(bar.Artwork), 4);
            Assert.Equal(0d, GetTranslateX(titleText), 4);
            Step(0);
            Step(80);
            Assert.Equal(0d, GetTranslateX(bar.Artwork), 4);
            Assert.InRange(bar.Artwork.Opacity, 0.05d, 0.99d);
            for (var i = 0; i < 20 && bar.IsTrackTransitionRunning; i++) Step(20);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);
        }
        finally
        {
            window.Close();
            DeleteTempFile(coverA);
            DeleteTempFile(coverB);
            DeleteTempFile(coverC);
        }
    }

    [AvaloniaFact]
    public async Task RapidSkipBurstCancelsPriorTransitionsWithZeroLingeringGhostsOrCallbacks()
    {
        var covers = new[]
        {
            CreateSolidCover(new SKColor(210, 60, 60)),
            CreateSolidCover(new SKColor(60, 140, 220)),
            CreateSolidCover(new SKColor(60, 190, 110)),
            CreateSolidCover(new SKColor(215, 165, 45)),
            CreateSolidCover(new SKColor(165, 85, 220))
        };
        var tracks = covers
            .Select((cover, i) => CreateTrack($"rapid-{i}", $"Rapid Track {i}", $"Artist {i}", "Rapid Album", cover))
            .ToArray();
        var playback = new SwitchablePlaybackStub(tracks, 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var bar = new BottomPlayerBar
        {
            DataContext = viewModel,
            AnimationsEnabledOverride = true
        };
        var callbacks = new Queue<Action<TimeSpan>>();
        bar.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            Render(window);
            await WaitForArtworkAsync(window, bar);

            var outgoingArt = bar.FindControl<Image>("OutgoingArtwork")!;
            var outgoingText = bar.FindControl<StackPanel>("OutgoingTrackTextStack")!;
            var titleText = bar.FindControl<TextBlock>("TitleText")!;
            var subtitleText = bar.FindControl<TextBlock>("SubtitleText")!;

            var timestamp = 0d;
            void Step(double deltaMs)
            {
                timestamp += deltaMs;
                var pending = callbacks.ToArray();
                callbacks.Clear();
                foreach (var callback in pending) callback(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            // Rapidly skip 6 times mid-animation.
            for (var skip = 0; skip < 6; skip++)
            {
                playback.Next();
                Render(window);
                Assert.True(bar.IsTrackTransitionRunning);
                Assert.True(outgoingArt.IsVisible);
                Assert.NotNull(outgoingArt.Source);
                Step(20);
            }

            // Settle final transition; verify zero ghosts and zero queued callbacks remain.
            for (var i = 0; i < 25 && callbacks.Count > 0; i++) Step(20);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.Empty(callbacks);
            Assert.False(outgoingArt.IsVisible);
            Assert.Null(outgoingArt.Source);
            Assert.False(outgoingText.IsVisible);
            Assert.Equal("Rapid Track 1", titleText.Text);
            Assert.Equal(1d, titleText.Opacity, 4);
            Assert.Equal(1d, subtitleText.Opacity, 4);
            Assert.Equal(1d, bar.Artwork.Opacity, 4);

            // Start one more transition and detach mid-flight; verify clean teardown with zero leaks.
            playback.Next();
            Render(window);
            Assert.True(bar.IsTrackTransitionRunning);
            window.Content = null;
            Render(window);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.Null(outgoingArt.Source);
            Assert.False(outgoingText.IsVisible);

            // Stale callbacks queued before detach must be complete no-ops and schedule nothing new.
            Step(20);
            Assert.Empty(callbacks);
            Assert.False(bar.IsTrackTransitionRunning);
        }
        finally
        {
            window.Close();
            foreach (var cover in covers) DeleteTempFile(cover);
        }
    }

    [AvaloniaFact]
    public async Task FullPlayTriggerRevealTransitionAndSharedCoverHandoffSnapAnimationToRest()
    {
        var coverA = CreateSolidCover(new SKColor(198, 74, 88));
        var coverB = CreateSolidCover(new SKColor(72, 134, 214));
        var trackA = CreateTrack("fp1", "Before Flip", "Artist A", "Album A", coverA);
        var trackB = CreateTrack("fp2", "After Flip", "Artist B", "Album B", coverB);
        var playback = new SwitchablePlaybackStub([trackA, trackB], 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var commandObservedCleanRest = false;
        BottomPlayerBar? barRef = null;
        var fullPlayCommand = new RelayActionCommand(() =>
        {
            var b = barRef!;
            commandObservedCleanRest = !b.IsTrackTransitionRunning
                && !b.FindControl<Image>("OutgoingArtwork")!.IsVisible
                && !b.FindControl<StackPanel>("OutgoingTrackTextStack")!.IsVisible
                && Math.Abs(b.Artwork.Opacity - 1d) < 0.001d
                && Math.Abs(GetTranslateX(b.Artwork)) < 0.001d;
        });

        var bar = new BottomPlayerBar
        {
            DataContext = viewModel,
            FullPlayCommand = fullPlayCommand,
            AnimationsEnabledOverride = true
        };
        barRef = bar;
        var callbacks = new Queue<Action<TimeSpan>>();
        bar.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            Render(window);
            await WaitForArtworkAsync(window, bar);

            var outgoingArt = bar.FindControl<Image>("OutgoingArtwork")!;
            var outgoingText = bar.FindControl<StackPanel>("OutgoingTrackTextStack")!;
            var trackRegion = bar.FindControl<Button>("TrackRegion")!;

            // 1. Trigger FullPlay via TrackRegion click mid-animation.
            playback.Next();
            Render(window);
            Assert.True(bar.IsTrackTransitionRunning);
            Click(window, CenterOf(trackRegion, window));
            Render(window);
            Assert.True(commandObservedCleanRest, "Track transition must snap to rest BEFORE FullPlayCommand runs.");
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);

            // 2. Trigger dock reveal/collapse mid-animation.
            playback.Previous();
            Render(window);
            Assert.True(bar.IsTrackTransitionRunning);
            bar.SetRevealTransition(active: true, expanding: false, restingCaptureArea: null);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);
            Assert.Equal(1d, bar.Artwork.Opacity, 4);
            bar.SetRevealTransition(active: false, expanding: false, restingCaptureArea: null);

            // 3. Programmatic SharedCoverLayer handoff (CoverSurface.Opacity = 0) mid-animation.
            playback.Next();
            Render(window);
            Assert.True(bar.IsTrackTransitionRunning);
            bar.CoverSurface.Opacity = 0d;
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);
            bar.CoverSurface.Opacity = 1d;

            // 4. Ancestor occlusion (ShellPage sets PlayerLayer.Opacity = 0 under fullscreen FullPlay/Hits) skips VSync frames.
            window.Opacity = 0d;
            playback.Previous();
            Render(window);
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);
            window.Opacity = 1d;
        }
        finally
        {
            window.Close();
            DeleteTempFile(coverA);
            DeleteTempFile(coverB);
        }
    }

    [AvaloniaFact]
    public async Task LoadingMicroDebounceSuppressesBriefTrackSwitchFlashButShowsSustainedBuffering()
    {
        var trackA = CreateTrack("ld1", "Local One", "Artist", "Album");
        var trackB = CreateTrack("ld2", "Cached Two", "Artist", "Album");
        var trackC = CreateTrack("ld3", "Remote Three", "Artist", "Album");
        var playback = new SwitchablePlaybackStub([trackA, trackB, trackC], 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var bar = new BottomPlayerBar { DataContext = viewModel };
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            Render(window);
            var icon = bar.FindControl<PlaybackButtonIcon>("PlayPauseIcon")!;
            var statusText = bar.FindControl<TextBlock>("StatusText")!;
            Assert.False(icon.IsLoading);

            // Fast (<120ms) track switch load: spinner and transient status must NOT flash.
            playback.SwitchTo(1, isLoading: true, status: PlaybackStatus.Buffering);
            Render(window);
            Assert.False(icon.IsLoading);
            Assert.True(bar.IsLoadingDebouncePending);
            Assert.Equal(0d, statusText.Opacity, 4);

            await Task.Delay(40);
            Render(window);
            Assert.False(icon.IsLoading);
            Assert.True(bar.IsLoadingDebouncePending);

            playback.SetLoadingState(false, PlaybackStatus.Playing);
            Render(window);
            Assert.False(icon.IsLoading);
            Assert.False(bar.IsLoadingDebouncePending);
            Assert.Equal(1d, statusText.Opacity, 4);

            // Slow (>120ms) track switch load: spinner must appear promptly once debounce elapses.
            playback.SwitchTo(2, isLoading: true, status: PlaybackStatus.Resolving);
            Render(window);
            Assert.False(icon.IsLoading);
            Assert.True(bar.IsLoadingDebouncePending);

            for (var i = 0; i < 40 && !icon.IsLoading; i++)
            {
                await Task.Delay(15);
                Render(window);
            }

            Assert.True(icon.IsLoading);
            Assert.False(bar.IsLoadingDebouncePending);
            Assert.Equal(1d, statusText.Opacity, 4);

            // Clearing loading settles immediately with zero exit lag.
            playback.SetLoadingState(false, PlaybackStatus.Playing);
            Render(window);
            Assert.False(icon.IsLoading);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FloatingAmbientTintCrossfadesOver400msScalesWithDockProgressAndRespectsFreeze()
    {
        PlayerBarTrackTransition.ClearTintCacheForTests();
        var redCover = CreateSolidCover(new SKColor(220, 46, 46));
        var blueCover = CreateSolidCover(new SKColor(42, 112, 228));
        var trackRed = CreateTrack("tint-red", "Crimson Song", "Artist", "Red Album", redCover);
        var trackBlue = CreateTrack("tint-blue", "Sapphire Song", "Artist", "Blue Album", blueCover);
        var playback = new SwitchablePlaybackStub([trackRed, trackBlue], 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var bar = new BottomPlayerBar
        {
            DataContext = viewModel,
            AnimationsEnabledOverride = true
        };
        var callbacks = new Queue<Action<TimeSpan>>();
        bar.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            Render(window);
            var tintLayer = bar.FindControl<Border>("AmbientTintLayer")!;
            var surface = bar.FindControl<Border>("PlayerSurface")!;

            await WaitForArtworkAsync(window, bar);
            await WaitUntilAsync(window, () => bar.AmbientTintColor.R > bar.AmbientTintColor.B + 40,
                () => $"Expected crimson ambient tint, got {bar.AmbientTintColor}.");

            // Docked (progress == 0): tint layer stays hidden and PlayerSurface stays opaque.
            bar.SetDockProgress(0d);
            Render(window);
            Assert.False(tintLayer.IsVisible);
            Assert.Equal(0d, bar.AmbientTintEffectiveAlpha, 4);
            Assert.Equal((byte)0xFF, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color.A);

            // Half-morphed floating (progress == 0.5): alpha scales proportionally (~4.5%).
            bar.SetDockProgress(0.5d);
            Render(window);
            Assert.True(tintLayer.IsVisible);
            Assert.InRange(bar.AmbientTintEffectiveAlpha, 0.04d, 0.05d);

            // Settled floating (progress == 1.0): full restrained ~9% tint, PlayerSurface alpha stays 0x38.
            bar.SetDockProgress(1.0d);
            Render(window);
            Assert.True(tintLayer.IsVisible);
            Assert.InRange(bar.AmbientTintEffectiveAlpha, 0.085d, 0.095d);
            Assert.Equal((byte)0x38, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color.A);
            var startColor = bar.AmbientTintColor;
            Assert.True(startColor.R > startColor.B + 40);

            // Switch to sapphire track in floating mode; wait for off-thread extraction to start 400ms crossfade.
            playback.Next();
            Render(window);
            await WaitUntilAsync(window, () => bar.IsAmbientTintTransitionRunning);

            var timestamp = 0d;
            void Step(double deltaMs)
            {
                timestamp += deltaMs;
                var pending = callbacks.ToArray();
                callbacks.Clear();
                foreach (var callback in pending) callback(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            // Advance halfway through the 400ms crossfade (respecting 33.3ms frame clamp).
            Step(0);
            for (var i = 0; i < 8; i++) Step(25);
            var midColor = bar.AmbientTintColor;
            Assert.True(midColor.R < startColor.R - 10, $"Expected red channel to blend down from {startColor}, got {midColor}.");
            Assert.True(midColor.B > startColor.B + 10, $"Expected blue channel to blend up from {startColor}, got {midColor}.");

            // Entering dock morph freezes DockGlass and pauses the ambient tint crossfade loop.
            bar.SetDockProgress(0.6d);
            Render(window);
            Assert.False(bar.IsAmbientTintTransitionRunning);

            // Settling back to floating resumes and finishes the crossfade to sapphire.
            bar.SetDockProgress(1.0d);
            Render(window);
            Assert.True(bar.IsAmbientTintTransitionRunning);
            for (var i = 0; i < 30 && bar.IsAmbientTintTransitionRunning; i++) Step(25);
            Assert.False(bar.IsAmbientTintTransitionRunning);
            Assert.True(bar.AmbientTintColor.B > bar.AmbientTintColor.R + 40,
                $"Expected final tint to settle on sapphire, got {bar.AmbientTintColor}.");
        }
        finally
        {
            window.Close();
            DeleteTempFile(redCover);
            DeleteTempFile(blueCover);
        }
    }

    [AvaloniaFact]
    public async Task ReducedMotionSkipsSlideScaleAndCrossfadeWhileKeepingStaticTintAndCoverStability()
    {
        PlayerBarTrackTransition.ClearTintCacheForTests();
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        var redCover = CreateSolidCover(new SKColor(218, 52, 52));
        var greenCover = CreateSolidCover(new SKColor(48, 186, 102));
        var trackA = CreateTrack("rm1", "Quiet Alpha", "Artist A", "Album A", redCover);
        var trackB = CreateTrack("rm2", "Quiet Beta", "Artist B", "Album B", greenCover);
        var playback = new SwitchablePlaybackStub([trackA, trackB], 0);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var bar = new BottomPlayerBar { DataContext = viewModel };
        var callbacks = new Queue<Action<TimeSpan>>();
        bar.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(bar, 1280, 140);
        window.Show();
        try
        {
            bar.SetDockProgress(1.0d);
            Render(window);
            await WaitForArtworkAsync(window, bar);
            await WaitUntilAsync(window, () => bar.AmbientTintColor.R > bar.AmbientTintColor.G + 30);

            var outgoingArt = bar.FindControl<Image>("OutgoingArtwork")!;
            var outgoingText = bar.FindControl<StackPanel>("OutgoingTrackTextStack")!;
            var titleText = bar.FindControl<TextBlock>("TitleText")!;
            var subtitleText = bar.FindControl<TextBlock>("SubtitleText")!;

            playback.Next();
            Render(window);

            // Reduced motion: zero slide/scale animation frames, zero ghosts, immediate resting poses.
            Assert.False(bar.IsTrackTransitionRunning);
            Assert.Empty(callbacks);
            Assert.False(outgoingArt.IsVisible);
            Assert.False(outgoingText.IsVisible);
            Assert.Equal("Quiet Beta", titleText.Text);
            Assert.Equal(1d, titleText.Opacity, 4);
            Assert.Equal(1d, subtitleText.Opacity, 4);
            Assert.Equal(1d, bar.Artwork.Opacity, 4);
            Assert.Equal(0d, GetTranslateX(bar.Artwork), 4);
            Assert.Equal(0d, GetTranslateX(titleText), 4);
            // Cover remains non-null (no flash to empty music note).
            Assert.NotNull(bar.Artwork.Artwork);

            // Static ambient tint still updates off-thread without running a crossfade animation loop.
            await WaitUntilAsync(window, () => bar.AmbientTintColor.G > bar.AmbientTintColor.R + 30);
            Assert.False(bar.IsAmbientTintTransitionRunning);
            Assert.Empty(callbacks);
        }
        finally
        {
            window.Close();
            DeleteTempFile(redCover);
            DeleteTempFile(greenCover);
        }
    }

    private static double GetTranslateX(Visual control) => control.RenderTransform switch
    {
        TranslateTransform translate => translate.X,
        TransformGroup group => group.Children.OfType<TranslateTransform>().FirstOrDefault()?.X ?? 0d,
        _ => 0d
    };

    private static TrackModel CreateTrack(string id, string title, string artist, string album, string? coverPath = null) =>
        new(id, $"{id}.flac", title, artist, album, "03:30", coverPath, DurationSeconds: 210);

    private static string CreateSolidCover(SKColor color)
    {
        var path = Path.Combine(Path.GetTempPath(), $"prismwave-bar-transition-{Guid.NewGuid():N}.png");
        using var bitmap = new SKBitmap(96, 96);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
        return path;
    }

    private static void DeleteTempFile(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static Window CreateWindow(Control content, double width, double height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window
        {
            Width = width,
            Height = height,
            Content = content,
            Background = Brushes.Black,
            RequestedThemeVariant = ThemeVariant.Dark
        };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false, CustomAccentColor = Color.Parse("#F4617E") });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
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

    private static async Task WaitForArtworkAsync(Window window, BottomPlayerBar bar)
    {
        await WaitUntilAsync(window, () => bar.Artwork.Artwork is not null);
    }

    private static async Task WaitUntilAsync(Window window, Func<bool> predicate, Func<string>? failureMessage = null)
    {
        for (var i = 0; i < 120 && !predicate(); i++)
        {
            await Task.Delay(15);
            Render(window);
        }

        Assert.True(predicate(), failureMessage?.Invoke() ?? "Condition was not met before timeout.");
    }

    private static Point CenterOf(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private sealed class RelayActionCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }

    private sealed class SwitchablePlaybackStub : IPlaybackService
    {
        private List<TrackModel> _queue;
        private int _currentIndex;
        private long _queueRevision = 1;

        public SwitchablePlaybackStub(IReadOnlyList<TrackModel> queue, int initialIndex)
        {
            _queue = [.. queue];
            _currentIndex = initialIndex;
        }

        public TrackModel? CurrentTrack => _currentIndex >= 0 && _currentIndex < _queue.Count ? _queue[_currentIndex] : null;
        public IReadOnlyList<TrackModel> Queue => _queue;
        public int CurrentQueueIndex => _currentIndex;
        public long QueueRevision => _queueRevision;
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status { get; private set; } = PlaybackStatus.Playing;
        public double Volume => 0.7;
        public double PositionSeconds => 12;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading { get; private set; }
        public bool IsPlaying { get; private set; } = true;
        public string? Error => null;
        public event EventHandler? StateChanged;

        public void SwitchTo(int index, bool isLoading = false, PlaybackStatus status = PlaybackStatus.Playing)
        {
            _currentIndex = index;
            IsLoading = isLoading;
            Status = status;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetLoadingState(bool isLoading, PlaybackStatus status)
        {
            IsLoading = isLoading;
            Status = status;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null)
        {
            if (queue is not null)
            {
                _queue = [.. queue];
                _queueRevision++;
                _currentIndex = _queue.FindIndex(item => item.Id == track.Id);
            }
            else
            {
                _currentIndex = _queue.FindIndex(item => item.Id == track.Id);
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Stop()
        {
            _currentIndex = -1;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void TogglePlayPause()
        {
            IsPlaying = !IsPlaying;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Next()
        {
            if (_queue.Count == 0) return;
            _currentIndex = (_currentIndex + 1) % _queue.Count;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Previous()
        {
            if (_queue.Count == 0) return;
            _currentIndex = (_currentIndex - 1 + _queue.Count) % _queue.Count;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) => Play(track);
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class LyricsStub : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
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
