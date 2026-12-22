using System.Reflection;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Hits;
using PrismWave.Avalonia.Views.Home;
using PrismWave.Avalonia.Views.Settings;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Hits;
using PrismWave_WinUI.ViewModels.Home;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Shell;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class HitsRadioRedesignTests
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

    // -------------------------------------------------------------------------
    // 1. HitsIntro Entrance Animation Exact Timeline & Replayability
    // -------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    [InlineData(1440, false)]
    [InlineData(1440, true)]
    [InlineData(1600, false)]
    [InlineData(1600, true)]
    [InlineData(1920, false)]
    [InlineData(1920, true)]
    public void HitsIntro_TimelineFollowsExactChoreographyAndSupportsMultipleReplays(int width, bool sidebarOpen)
    {
        var callbacks = new Queue<Action<TimeSpan>>();
        var intro = new HitsIntro
        {
            AnimationsEnabledOverride = true,
            AnimationFrameSchedulerOverride = callbacks.Enqueue
        };

        var root = new Grid();
        root.Children.Add(new Border
        {
            Width = sidebarOpen ? 216 : 64,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
            Background = SolidColorBrush.Parse("#1A1A20")
        });
        root.Children.Add(intro);

        var window = new Window
        {
            Width = width,
            Height = 900,
            Background = SolidColorBrush.Parse("#141418"),
            Content = root
        };
        window.Show();
        try
        {
            Render(window);

            // Matte solid backdrop, zero frosted glass / blur backdrop inside HitsIntro.
            Assert.Empty(intro.GetVisualDescendants().OfType<FullPlayBackdrop>());
            Assert.Empty(intro.GetVisualDescendants().OfType<DockGlass>());
            var bg = Assert.IsAssignableFrom<ISolidColorBrush>(intro.Background);
            Assert.Equal(Color.Parse("#141418"), bg.Color);

            var letters = intro.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var letterH = letters.Single(t => t.Text == "H");
            var letterI = letters.Single(t => t.Text == "I");
            var letterTs = letters.Single(t => t.Text == "TS");
            Assert.Equal(96, letterH.FontSize);
            Assert.Equal(96, letterI.FontSize);
            Assert.Equal(96, letterTs.FontSize);
            Assert.Equal(Color.Parse("#F5F5F7"), Assert.IsAssignableFrom<ISolidColorBrush>(letterH.Foreground).Color);
            Assert.Equal(Color.Parse("#F4617E"), Assert.IsAssignableFrom<ISolidColorBrush>(letterI.Foreground).Color);
            Assert.Equal(Color.Parse("#F5F5F7"), Assert.IsAssignableFrom<ISolidColorBrush>(letterTs.Foreground).Color);

            var wordmark = Assert.IsType<StackPanel>(letterH.Parent);
            var completedCount = 0;
            intro.Completed += (_, _) => completedCount++;

            // Run twice to prove repeatable Play() on repeated radio entries.
            for (var replay = 1; replay <= 2; replay++)
            {
                intro.Play();
                Assert.True(intro.IsRunning);
                Assert.True(intro.IsVisible);
                Assert.True(intro.IsHitTestVisible);

                for (var ms = 0; ms <= 1560; ms += 10)
                {
                    Assert.Single(callbacks);
                    callbacks.Dequeue()(TimeSpan.FromMilliseconds(ms));

                    if (ms == 0)
                    {
                        Assert.True(intro.HOffsetX < -width / 2d, $"0ms: expected H off-screen left, got {intro.HOffsetX}");
                        Assert.True(intro.TsOffsetX > width / 2d, $"0ms: expected TS off-screen right, got {intro.TsOffsetX}");
                        Assert.True(intro.IOffsetY < -450d, $"0ms: expected I off-screen top, got {intro.IOffsetY}");
                        Assert.Equal(0, intro.ExitOffsetX, 4);
                    }
                    else if (ms == 450)
                    {
                        // H & TS have settled at center; I has not yet settled.
                        Assert.Equal(0, intro.HOffsetX, 3);
                        Assert.Equal(0, intro.TsOffsetX, 3);
                        Assert.True(intro.IOffsetY < -100d, $"450ms: expected I not yet settled, got {intro.IOffsetY}");
                        Assert.Equal(0, intro.ExitOffsetX, 4);
                    }
                    else if (ms == 600)
                    {
                        // I is actively dropping in.
                        Assert.Equal(0, intro.HOffsetX, 3);
                        Assert.Equal(0, intro.TsOffsetX, 3);
                        Assert.InRange(intro.IOffsetY, -560d, -1d);
                        Assert.InRange(letterI.Opacity, 0.01, 1.0);
                    }
                    else if (ms == 920)
                    {
                        // H / I / TS fully assembled as "HITS" at center baseline.
                        Assert.Equal(0, intro.HOffsetX, 3);
                        Assert.Equal(0, intro.TsOffsetX, 3);
                        Assert.Equal(0, intro.IOffsetY, 3);
                        Assert.Equal(0, intro.ExitOffsetX, 3);
                        Assert.Equal(1, letterH.Opacity, 3);
                        Assert.Equal(1, letterI.Opacity, 3);
                        Assert.Equal(1, letterTs.Opacity, 3);

                        Render(window);
                        var hPos = letterH.TranslatePoint(default, window)!.Value;
                        var iPos = letterI.TranslatePoint(default, window)!.Value;
                        var tsPos = letterTs.TranslatePoint(default, window)!.Value;
                        Assert.Equal(hPos.Y, iPos.Y, 2);
                        Assert.Equal(iPos.Y, tsPos.Y, 2);
                        Assert.True(hPos.X < iPos.X && iPos.X < tsPos.X);
                        Assert.InRange(Math.Abs(width / 2d - (hPos.X + wordmark.Bounds.Width / 2d)), 0, 1.0);

                        if (replay == 1 && width == 1440 && !sidebarOpen)
                        {
                            CaptureEvidence(window, "hits-intro-mid.png");
                        }
                    }
                    else if (ms == 1250)
                    {
                        // All four letters sweep right together.
                        Assert.Equal(0, intro.HOffsetX, 3);
                        Assert.Equal(0, intro.TsOffsetX, 3);
                        Assert.Equal(0, intro.IOffsetY, 3);
                        Assert.True(intro.ExitOffsetX > 0, $"1250ms: expected ExitOffsetX > 0, got {intro.ExitOffsetX}");
                    }
                }

                Assert.False(intro.IsRunning);
                Assert.False(intro.IsVisible);
                Assert.False(intro.IsHitTestVisible);
                Assert.Empty(callbacks);
                Assert.Equal(replay, completedCount);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void HitsIntro_ReducedMotionSkipsImmediatelyWithoutBlocking()
    {
        var intro = new HitsIntro
        {
            AnimationsEnabledOverride = false,
            AnimationFrameSchedulerOverride = _ => throw new InvalidOperationException("No animation frames should be scheduled when animations are disabled.")
        };

        var completedCount = 0;
        intro.Completed += (_, _) => completedCount++;

        intro.Play();

        Assert.False(intro.IsRunning);
        Assert.False(intro.IsVisible);
        Assert.False(intro.IsHitTestVisible);
        Assert.Equal(1, completedCount);
    }

    [AvaloniaFact]
    public void HitsIntro_StalledFrameClampsDeltaAndStopDiscardsQueuedCallbacks()
    {
        var frames = new Queue<Action<TimeSpan>>();
        var intro = new HitsIntro
        {
            AnimationsEnabledOverride = true,
            AnimationFrameSchedulerOverride = frames.Enqueue
        };
        var window = new Window { Width = 1440, Height = 900, Content = intro };
        window.Show();
        try
        {
            intro.Play();
            frames.Dequeue()(TimeSpan.Zero);
            frames.Dequeue()(TimeSpan.FromSeconds(5));

            Assert.InRange(intro.ElapsedMilliseconds, 33.0, 33.5);
            Assert.True(intro.IsRunning);

            intro.Stop();
            Assert.False(intro.IsRunning);
            Assert.False(intro.IsVisible);
            Assert.False(intro.IsHitTestVisible);

            // Stale frame callback after Stop() must be ignored and schedule nothing further.
            frames.Dequeue()(TimeSpan.FromSeconds(6));
            Assert.Empty(frames);
        }
        finally
        {
            window.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 2. FullPlay-Identical 3-State HITS Design Across All 8 Layouts
    //    State 1: Centered | State 2: Non-Occluding Schedule Drawer | State 3: Lyrics Mode
    // -------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData(1280, false)]
    [InlineData(1280, true)]
    [InlineData(1440, false)]
    [InlineData(1440, true)]
    [InlineData(1600, false)]
    [InlineData(1600, true)]
    [InlineData(1920, false)]
    [InlineData(1920, true)]
    public async Task HitsStatusPage_ThreeStateFullPlayDesign_NonOccludingAcrossAllEightLayouts(int width, bool sidebarOpen)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var covers = new TemporaryArtworkPalette();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hitsService = new DeterministicRadioHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        var playbackService = new FakeRadioPlaybackService
        {
            LiveAudioQuality = new AudioStreamQualityInfo(
                CodecName: "flac",
                CodecDescription: "FLAC",
                BitrateKbps: 2845,
                SampleRateHz: 96000,
                BitDepth: 24,
                Channels: 2,
                ChannelLayout: "stereo",
                IsDolbyAtmos: false,
                IsLossless: true,
                IsDsd: false)
        };
        var library = new MemoryFavoriteLibrary();
        var coverService = new StaticPaletteCoverService(covers);
        var radioVm = new HitsStatusViewModel(
            hitsService,
            playbackService,
            providers: null,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: coverService,
            libraryService: library,
            settingsService: settings);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var page = new HitsStatusPage(radioVm, playbackVm, settings)
        {
            LayoutAnimationsEnabledOverride = false
        };
        var shellVm = new ShellViewModel(settings, library, playbackVm);
        var shell = new ShellPage(shellVm, route => route == "Hits" ? page : new Border());
        var window = SettingsPageUiTests.CreateWindow(shell);
        window.Width = width;
        window.Height = 900;
        window.Show();
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = sidebarOpen;
            Render(window);

            shellVm.Navigate("Hits");
            Render(window);
            await Task.Delay(50);
            Render(window);

            // FullPlay-identical visual contract: FullPlayBackdrop present, ZERO ChannelTaglineText, borderless '<' arrow.
            var backdrop = page.FindControl<FullPlayBackdrop>("HitsBackdrop");
            Assert.NotNull(backdrop);
            Assert.True(backdrop!.IsEffectivelyVisible);
            Assert.Null(page.FindControl<TextBlock>("ChannelTaglineText"));

            var drawerToggle = page.FindControl<Button>("ScheduleDrawerToggleButton")!;
            var drawerHost = page.FindControl<Border>("ScheduleDrawerHost")!;
            var nowPlayingColumn = page.FindControl<Grid>("NowPlayingColumn")!;
            var coverButton = page.FindControl<Button>("CoverButton")!;
            var titleText = page.FindControl<TextBlock>("TrackTitleText")!;
            var qualityBadge = page.FindControl<AudioQualityBadge>("RadioAudioQualityBadge")!;
            var progressBar = page.FindControl<ProgressBar>("LiveProgressBar")!;
            var elapsedText = page.FindControl<TextBlock>("ElapsedTimeText")!;
            var totalText = page.FindControl<TextBlock>("TotalDurationText")!;
            var favoriteButton = page.FindControl<Button>("RadioFavoriteButton")!;
            var playPauseButton = page.FindControl<Button>("RadioPlayPauseButton")!;
            var playPauseIcon = page.FindControl<PlaybackButtonIcon>("RadioPlayPauseIcon")!;
            var volumeButton = page.FindControl<Button>("RadioVolumeButton")!;
            var lyricsButton = page.FindControl<Button>("RadioLyricsButton")!;
            var lyricsContainer = page.FindControl<Grid>("RadioLyricsContainer")!;
            var lyricsStage = page.FindControl<LyricsStage>("RadioLyricsStageHost")!;

            // --- STATE 1: Centered Large Cover ---
            Assert.False(page.IsScheduleDrawerOpen);
            Assert.False(page.IsLyricsModeOpen);
            Assert.Equal(new Thickness(0), drawerToggle.BorderThickness);
            Assert.True(drawerToggle.IsEffectivelyVisible);
            Assert.True(drawerToggle.IsEnabled);
            Assert.False(drawerHost.IsVisible);
            Assert.False(lyricsContainer.IsVisible);

            Assert.True(qualityBadge.IsEffectivelyVisible);
            Assert.Equal("Hi-Res 无损", qualityBadge.BadgeText);
            Assert.Contains("24-bit / 96 kHz", qualityBadge.DetailText ?? string.Empty, StringComparison.Ordinal);

            Assert.True(progressBar.IsEffectivelyVisible);
            Assert.False(progressBar.IsHitTestVisible);
            Assert.False(progressBar.Focusable);
            Assert.InRange(progressBar.Value, 0.01, 0.99);
            Assert.True(playPauseIcon.IsPlaying);
            Assert.Equal(56, playPauseButton.Bounds.Width, 1);
            Assert.Equal(56, playPauseButton.Bounds.Height, 1);

            foreach (var control in new Control[]
            {
                drawerToggle, nowPlayingColumn, coverButton, titleText, qualityBadge,
                progressBar, elapsedText, totalText, favoriteButton, playPauseButton, volumeButton, lyricsButton
            })
            {
                AssertWithinWindow(control, window, width, 900);
            }

            // State 1 player column & focal controls are dead-centered on viewport centerline.
            AssertCenterAligned(nowPlayingColumn, window, width / 2d, tolerance: 2.0);
            AssertCenterAligned(playPauseButton, window, width / 2d, tolerance: 2.0);
            AssertCenterAligned(qualityBadge, window, width / 2d, tolerance: 2.0);

            // --- STATE 2: Option A Borderless Floating Schedule Over Unbroken Flowing Backdrop ---
            page.SetScheduleDrawerOpen(true);
            Render(window);

            Assert.True(page.IsScheduleDrawerOpen);
            Assert.False(page.IsLyricsModeOpen);
            Assert.True(drawerHost.IsEffectivelyVisible);
            Assert.False(drawerToggle.IsVisible);
            Assert.False(lyricsContainer.IsVisible);

            // Option A: zero vertical seam border & invisible-edge horizontal vignette (starts at alpha 0).
            Assert.Equal(new Thickness(0), drawerHost.BorderThickness);
            var drawerBg = Assert.IsType<LinearGradientBrush>(drawerHost.Background);
            Assert.Equal(0, drawerBg.GradientStops[0].Color.A);

            AssertWithinWindow(nowPlayingColumn, window, width, 900);
            AssertWithinWindow(drawerHost, window, width, 900);

            var state2PlayerRect = BoundsInWindow(nowPlayingColumn, window);
            var state2DrawerRect = BoundsInWindow(drawerHost, window);
            Assert.True(state2PlayerRect.Right <= state2DrawerRect.Left + 0.5,
                $"State 2 occlusion at width={width} sidebar={sidebarOpen}: NowPlayingColumn right ({state2PlayerRect.Right:F1}) > ScheduleDrawerHost left ({state2DrawerRect.Left:F1})");

            // Option A: compact 4-channel translucent pill switcher with shortened labels (stripping trailing " FM").
            var channelSwitcherPill = page.FindControl<Border>("ChannelSwitcherPill")!;
            Assert.True(channelSwitcherPill.IsEffectivelyVisible);
            var channelButtons = page.FindControl<ItemsControl>("ChannelTabBar")!
                .GetVisualDescendants()
                .OfType<Button>()
                .Where(b => b.Classes.Contains("radioChannel"))
                .ToArray();
            Assert.Equal(4, channelButtons.Length);
            var shortLabels = channelButtons
                .Select(b => b.GetVisualDescendants().OfType<TextBlock>().Single().Text)
                .ToArray();
            Assert.Equal(new[] { "精选综合", "华语金曲", "欧美流行", "深夜微醺" }, shortLabels);
            Assert.All(channelButtons, b =>
                Assert.EndsWith(" FM", global::Avalonia.Automation.AutomationProperties.GetName(b) ?? string.Empty, StringComparison.Ordinal));

            Assert.Equal("接下来播出", page.FindControl<TextBlock>("UpcomingHeaderText")!.Text);
            Assert.Equal("12 月 21 日", page.FindControl<TextBlock>("TodayDateText")!.Text);
            Assert.Equal(20, page.FindControl<ItemsControl>("UpcomingList")!.ItemCount);

            // Option A: UpcomingScrollViewer hides vertical scrollbar & applies top/bottom soft-edge OpacityMask.
            var upcomingScrollViewer = page.FindControl<ScrollViewer>("UpcomingScrollViewer")!;
            Assert.Equal(ScrollBarVisibility.Hidden, upcomingScrollViewer.VerticalScrollBarVisibility);
            var fadeMask = Assert.IsType<LinearGradientBrush>(upcomingScrollViewer.OpacityMask);
            Assert.Equal(0, fadeMask.GradientStops.First().Color.A);
            Assert.Equal(0, fadeMask.GradientStops.Last().Color.A);

            // Option A: borderless capsule '>' collapse arrow sits on far right with zero collision against pill/list/timestamps.
            var drawerClose = page.FindControl<Button>("ScheduleDrawerCloseButton")!;
            Assert.True(drawerClose.IsEffectivelyVisible);
            Assert.Equal(new Thickness(0), drawerToggle.BorderThickness);
            Assert.Equal(new CornerRadius(19), drawerToggle.CornerRadius);
            Assert.Equal(new Thickness(0), drawerClose.BorderThickness);
            Assert.Equal(new CornerRadius(19), drawerClose.CornerRadius);
            var closeRect = BoundsInWindow(drawerClose, window);
            var pillRect = BoundsInWindow(channelSwitcherPill, window);
            var scrollRect = BoundsInWindow(upcomingScrollViewer, window);
            Assert.True(closeRect.Right >= width - 20,
                $"Expected '>' close arrow pinned to far right at width={width}, got Right={closeRect.Right:F1}");
            Assert.True(pillRect.Right <= closeRect.Left + 0.5,
                $"ChannelSwitcherPill right ({pillRect.Right:F1}) collides with '>' arrow left ({closeRect.Left:F1})");
            Assert.True(scrollRect.Right <= closeRect.Left + 0.5,
                $"UpcomingScrollViewer right ({scrollRect.Right:F1}) collides with '>' arrow left ({closeRect.Left:F1})");

            // Line-free upcoming rows (BorderThickness == 0) & zero collision against far-right '>' arrow.
            var upcomingRows = page.FindControl<ItemsControl>("UpcomingList")!
                .GetVisualDescendants()
                .OfType<Border>()
                .Where(b => b.Classes.Contains("upcomingRow"))
                .ToArray();
            Assert.NotEmpty(upcomingRows);
            foreach (var row in upcomingRows)
            {
                Assert.Equal(new Thickness(0), row.BorderThickness);
                var rowRect = BoundsInWindow(row, window);
                Assert.True(rowRect.Right <= closeRect.Left + 0.5,
                    $"Upcoming row right ({rowRect.Right:F1}) collides with '>' arrow left ({closeRect.Left:F1})");
            }

            if (width == 1440 && !sidebarOpen)
            {
                CaptureEvidence(window, "hits-radio-1440.png");
            }

            // --- STATE 3: In-Place Radio Lyrics Mode (Strictly Forbids Schedule Drawer) ---
            page.SetLyricsModeOpen(true);
            Render(window);

            Assert.True(page.IsLyricsModeOpen);
            Assert.False(page.IsScheduleDrawerOpen);
            Assert.False(drawerHost.IsVisible);
            Assert.False(drawerToggle.IsVisible);
            Assert.False(drawerToggle.IsEnabled);
            Assert.False(drawerClose.IsEffectivelyVisible);
            Assert.True(lyricsContainer.IsEffectivelyVisible);
            Assert.True(lyricsStage.IsEffectivelyVisible);
            Assert.True(qualityBadge.IsEffectivelyVisible);

            // Attempt to open Schedule Drawer during Lyrics Mode must be strictly ignored.
            page.SetScheduleDrawerOpen(true);
            Render(window);
            Assert.False(page.IsScheduleDrawerOpen);
            Assert.False(drawerHost.IsVisible);

            AssertWithinWindow(nowPlayingColumn, window, width, 900);
            AssertWithinWindow(lyricsContainer, window, width, 900);
            var state3PlayerRect = BoundsInWindow(nowPlayingColumn, window);
            var state3LyricsRect = BoundsInWindow(lyricsContainer, window);
            Assert.True(state3PlayerRect.Right <= state3LyricsRect.Left + 0.5,
                $"State 3 overlap at width={width} sidebar={sidebarOpen}: NowPlayingColumn right ({state3PlayerRect.Right:F1}) > RadioLyricsContainer left ({state3LyricsRect.Left:F1})");

            // Esc exits Lyrics Mode cleanly back to State 1 when focus is inside the page.
            lyricsButton.Focus();
            Render(window);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Render(window);
            Assert.False(page.IsLyricsModeOpen);
            Assert.False(lyricsContainer.IsVisible);
            Assert.True(drawerToggle.IsEffectivelyVisible);
            Assert.True(drawerToggle.IsEnabled);
        }
        finally
        {
            page.StopSession();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HitsStatusPage_DrawerChannelSwitchControlsVolumePopoverAndRetryBannerWorkEndToEnd()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var covers = new TemporaryArtworkPalette();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hitsService = new DeterministicRadioHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        var playbackService = new FakeRadioPlaybackService();
        var library = new MemoryFavoriteLibrary();
        var radioVm = new HitsStatusViewModel(
            hitsService,
            playbackService,
            providers: null,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: new StaticPaletteCoverService(covers),
            libraryService: library,
            settingsService: settings);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var page = new HitsStatusPage(radioVm, playbackVm, settings)
        {
            LayoutAnimationsEnabledOverride = false
        };
        var window = SettingsPageUiTests.CreateWindow(page);
        window.Width = 1440;
        window.Height = 900;
        window.Show();
        try
        {
            Render(window);
            await Task.Delay(40);
            Render(window);

            // 1. Click borderless capsule right-edge '<' arrow -> opens Schedule Drawer, switch channel inside drawer, then close via '>'.
            var drawerToggle = page.FindControl<Button>("ScheduleDrawerToggleButton")!;
            var drawerClose = page.FindControl<Button>("ScheduleDrawerCloseButton")!;
            Assert.Equal(new Thickness(0), drawerToggle.BorderThickness);
            Assert.Equal(new CornerRadius(19), drawerToggle.CornerRadius);
            Assert.Equal(new Thickness(0), drawerClose.BorderThickness);
            Assert.Equal(new CornerRadius(19), drawerClose.CornerRadius);

            // HITS keeps interactive chrome clean with ZERO floating ToolTip popups.
            var interactiveControls = new Control[]
            {
                drawerToggle,
                drawerClose,
                page.FindControl<Button>("BackButton")!,
                page.FindControl<Button>("CoverButton")!,
                page.FindControl<Button>("RadioFavoriteButton")!,
                page.FindControl<Button>("RadioPlayPauseButton")!,
                page.FindControl<Button>("RadioVolumeButton")!,
                page.FindControl<Button>("RadioLyricsButton")!,
                page.FindControl<Button>("ChannelPillButton")!
            };
            Assert.All(interactiveControls, control => Assert.Null(ToolTip.GetTip(control)));

            Click(window, drawerToggle);
            Render(window);
            Assert.True(page.IsScheduleDrawerOpen);

            var channelButtons = page.FindControl<ItemsControl>("ChannelTabBar")!
                .GetVisualDescendants()
                .OfType<Button>()
                .Where(b => b.Classes.Contains("radioChannel"))
                .ToArray();
            Assert.All(channelButtons, button => Assert.Null(ToolTip.GetTip(button)));

            var cpopButton = channelButtons.Single(b => Equals(b.Tag, "cpop-fm"));
            var initialTrackId = radioVm.CurrentTrack!.Track.Id;

            Click(window, cpopButton);
            Render(window);
            await Task.Delay(30);
            Render(window);

            Assert.Equal("cpop-fm", radioVm.SelectedChannelId);
            Assert.Contains("selected", cpopButton.Classes);
            Assert.Equal("华语金曲 FM", page.FindControl<TextBlock>("ChannelPillText")!.Text);
            Assert.NotEqual(initialTrackId, radioVm.CurrentTrack!.Track.Id);
            Assert.Equal("cpop-fm", settings.Current.RadioChannelId);

            Click(window, drawerClose);
            Render(window);
            Assert.False(page.IsScheduleDrawerOpen);

            // 2. Click Play/Pause button -> toggles pause & resume cleanly.
            var playPauseButton = page.FindControl<Button>("RadioPlayPauseButton")!;
            var playPauseIcon = page.FindControl<PlaybackButtonIcon>("RadioPlayPauseIcon")!;
            Assert.False(radioVm.IsPaused);
            Assert.True(playPauseIcon.IsPlaying);

            Click(window, playPauseButton);
            Render(window);
            Assert.True(radioVm.IsPaused);
            Assert.False(playPauseIcon.IsPlaying);

            Click(window, playPauseButton);
            Render(window);
            Assert.False(radioVm.IsPaused);
            Assert.True(playPauseIcon.IsPlaying);

            // 3. Click Favorite heart button -> adds current radio track to favorites.
            var favoriteButton = page.FindControl<Button>("RadioFavoriteButton")!;
            Assert.False(radioVm.IsCurrentTrackFavorite);
            Click(window, favoriteButton);
            Render(window);
            Assert.True(radioVm.IsCurrentTrackFavorite);
            Assert.Contains("favorited", favoriteButton.Classes);
            Assert.Single(library.Favorites);

            // 4. Click Volume button -> opens FullPlay-style translucent volume popover, adjusts slider, Esc closes.
            var volumeButton = page.FindControl<Button>("RadioVolumeButton")!;
            var volumeReveal = page.FindControl<AnimatedReveal>("RadioVolumeReveal")!;
            var volumePopover = page.FindControl<Border>("RadioVolumePopover")!;
            var volumeSlider = page.FindControl<Slider>("RadioVolumeSlider")!;

            Assert.False(volumeReveal.IsExpanded);
            Click(window, volumeButton);
            Render(window);

            Assert.True(volumeReveal.IsExpanded);
            Assert.True(volumePopover.IsEffectivelyVisible);
            AssertWithinWindow(volumePopover, window, 1440, 900);

            volumeSlider.Value = 0.42;
            Render(window);
            Assert.InRange(radioVm.Volume, 0.41, 0.43);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Render(window);
            Assert.False(volumeReveal.IsExpanded);

            // 5. Click RadioLyricsButton -> enters State 3 Lyrics Mode & clicking again exits cleanly.
            var lyricsButton = page.FindControl<Button>("RadioLyricsButton")!;
            Click(window, lyricsButton);
            Render(window);
            Assert.True(page.IsLyricsModeOpen);
            Assert.True(page.FindControl<LyricsStage>("RadioLyricsStageHost")!.IsEffectivelyVisible);

            Click(window, lyricsButton);
            Render(window);
            Assert.False(page.IsLyricsModeOpen);

            // Dynamic state changes (play/pause, favorite, channel switch, lyrics toggle) must never re-attach ToolTips.
            Assert.All(interactiveControls, control => Assert.Null(ToolTip.GetTip(control)));
            Assert.All(page.GetVisualDescendants().OfType<Control>(), control => Assert.Null(ToolTip.GetTip(control)));
        }
        finally
        {
            page.StopSession();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HitsStatusPage_UnplayableLiveSlotShowsRetryBannerAndRecoversInPlace()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var covers = new TemporaryArtworkPalette();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hitsService = new DeterministicRadioHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        var playbackService = new FakeRadioPlaybackService();
        var provider = new ToggleableRadioProvider(hitsService);
        var radioVm = new HitsStatusViewModel(
            hitsService,
            playbackService,
            providers: provider,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: new StaticPaletteCoverService(covers),
            libraryService: new MemoryFavoriteLibrary(),
            settingsService: settings);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var page = new HitsStatusPage(radioVm, playbackVm, settings)
        {
            LayoutAnimationsEnabledOverride = false
        };
        var window = SettingsPageUiTests.CreateWindow(page);
        window.Width = 1440;
        window.Height = 900;
        window.Show();
        try
        {
            Render(window);
            await WaitUntilAsync(() => radioVm.HasSessionError, TimeSpan.FromSeconds(4));
            Render(window);

            var lockedTrackId = radioVm.CurrentTrack!.Track.Id;
            var errorBanner = page.FindControl<StackPanel>("SessionErrorBanner")!;
            var errorText = page.FindControl<TextBlock>("SessionErrorText")!;
            var retryButton = page.FindControl<Button>("RetryCurrentTrackButton")!;

            Assert.True(errorBanner.IsEffectivelyVisible);
            Assert.Equal("当前曲目暂无可用音源", errorText.Text);
            Assert.True(retryButton.IsEnabled);
            Assert.False(radioVm.IsLivePlaying);
            AssertWithinWindow(errorBanner, window, 1440, 900);

            // Restore provider and click RetryCurrentTrackButton -> recovers the exact same live slot in place.
            provider.AllowResolve = true;
            Click(window, retryButton);
            Render(window);
            await WaitUntilAsync(() => radioVm.IsLivePlaying && !radioVm.HasSessionError, TimeSpan.FromSeconds(4));
            Render(window);

            Assert.Equal(lockedTrackId, radioVm.CurrentTrack!.Track.Id);
            Assert.False(errorBanner.IsVisible);
            Assert.True(radioVm.IsLivePlaying);
        }
        finally
        {
            page.StopSession();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HitsStatusPage_CoverArtworkHidesPlaceholderGlyphAndDisabledCoverKeepsFullOpacity()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var covers = new TemporaryArtworkPalette();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hitsService = new DeterministicRadioHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        var playbackService = new FakeRadioPlaybackService();
        var switchableCover = new SwitchablePaletteCoverService(covers) { Enabled = false };
        var radioVm = new HitsStatusViewModel(
            hitsService,
            playbackService,
            providers: null,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: switchableCover,
            libraryService: new MemoryFavoriteLibrary(),
            settingsService: settings);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var page = new HitsStatusPage(radioVm, playbackVm, settings)
        {
            LayoutAnimationsEnabledOverride = false
        };
        var window = SettingsPageUiTests.CreateWindow(page);
        window.Width = 1440;
        window.Height = 900;
        window.Show();
        try
        {
            Render(window);
            await WaitUntilAsync(() => radioVm.IsSessionActive && radioVm.CurrentTrack is not null, TimeSpan.FromSeconds(4));
            Render(window);

            var coverButton = page.FindControl<Button>("CoverButton")!;
            var radioArtwork = page.FindControl<StableCoverImage>("RadioArtwork")!;
            var placeholderGlyph = page.FindControl<TextBlock>("CoverPlaceholderGlyph")!;

            // Before any bitmap loads, HasArtwork is false and the music-note placeholder is shown.
            Assert.False(radioArtwork.HasArtwork);
            Assert.True(placeholderGlyph.IsVisible);

            // Once a real bitmap cover becomes available, HasArtwork flips true and placeholder is completely hidden (never bleeds through).
            switchableCover.Enabled = true;
            switchableCover.NotifyChanged(radioVm.CurrentTrack!.Track);
            foreach (var upcoming in radioVm.Tracks.Take(6))
            {
                switchableCover.NotifyChanged(upcoming.Track);
            }
            await WaitUntilAsync(() => radioArtwork.HasArtwork, TimeSpan.FromSeconds(4));
            Render(window);

            Assert.True(radioArtwork.HasArtwork);
            Assert.False(placeholderGlyph.IsVisible);

            // Even if CoverButton is temporarily disabled, Button.radioCover:disabled preserves full Opacity = 1.0.
            coverButton.IsEnabled = false;
            Render(window);
            Assert.Equal(1.0, coverButton.Opacity, 3);
            Assert.False(placeholderGlyph.IsVisible);

            // Open Schedule Drawer and verify upcoming thumbnails also hide their placeholder once loaded.
            page.SetScheduleDrawerOpen(true);
            Render(window);
            var upcomingList = page.FindControl<ItemsControl>("UpcomingList")!;
            await WaitUntilAsync(
                () => upcomingList.GetVisualDescendants().OfType<StableCoverImage>().Any(img => img.HasArtwork),
                TimeSpan.FromSeconds(4));
            Render(window);

            var loadedThumbnails = upcomingList.GetVisualDescendants()
                .OfType<StableCoverImage>()
                .Where(img => img.HasArtwork)
                .ToArray();
            Assert.NotEmpty(loadedThumbnails);
            foreach (var thumb in loadedThumbnails)
            {
                var hostPanel = thumb.Parent as Panel;
                Assert.NotNull(hostPanel);
                var thumbPlaceholder = hostPanel!.Children.OfType<TextBlock>().Single();
                Assert.False(thumbPlaceholder.IsVisible);
            }
        }
        finally
        {
            page.StopSession();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task HitsStatusPage_AutoPreparesSessionWhenAvailabilityArrivesAsynchronouslyAfterInitialize()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        using var covers = new TemporaryArtworkPalette();

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var delayedHits = new DelayedAvailabilityHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        var playbackService = new FakeRadioPlaybackService();
        var radioVm = new HitsStatusViewModel(
            delayedHits,
            playbackService,
            providers: null,
            audioCache: null,
            audiusCooldown: null,
            timeProvider: clock,
            coverService: new StaticPaletteCoverService(covers),
            libraryService: new MemoryFavoriteLibrary(),
            settingsService: settings);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var page = new HitsStatusPage(radioVm, playbackVm, settings)
        {
            LayoutAnimationsEnabledOverride = false
        };
        var window = SettingsPageUiTests.CreateWindow(page);
        window.Width = 1440;
        window.Height = 900;
        window.Show();
        try
        {
            Render(window);
            await WaitUntilAsync(() => delayedHits.RefreshCalled, TimeSpan.FromSeconds(3));
            await Task.Delay(50);
            Render(window);

            // InitializeAsync completed while snapshot was still Idle (IsAvailable == false).
            Assert.False(radioVm.IsAvailable);
            Assert.False(radioVm.IsSessionActive);

            // Asynchronously publish the live snapshot AFTER InitializeAsync already returned.
            delayedHits.PublishReadySnapshot();
            await WaitUntilAsync(() => radioVm.IsSessionActive && radioVm.IsLivePlaying, TimeSpan.FromSeconds(4));
            Render(window);

            Assert.True(radioVm.IsAvailable);
            Assert.True(radioVm.IsSessionActive);
            Assert.True(radioVm.IsLivePlaying);
            Assert.True(playbackService.IsPlaying);
            Assert.NotNull(radioVm.CurrentTrack);
        }
        finally
        {
            page.StopSession();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task QueuePane_SwitchesToReadOnlyRadioUpcomingScheduleDuringHitsSession()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 11, 32, 0, BeijingOffset).ToUniversalTime());
        var settings = new MemorySettingsService("zh-CN", radioChannelId: "curated-fm");
        var hitsService = new DeterministicRadioHitsService(PrismRadioCatalogEngine.Default, settings, clock);
        await hitsService.RefreshAsync();

        var playbackService = new FakeRadioPlaybackService();
        var radioVm = new HitsStatusViewModel(
            hitsService,
            playbackService,
            timeProvider: clock,
            settingsService: settings);
        await radioVm.PrepareHitsSessionCommand.ExecuteAsync(null);

        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var pane = new QueuePane
        {
            DataContext = playbackVm,
            RadioViewModelOverride = radioVm
        };
        var window = SettingsPageUiTests.CreateWindow(pane);
        window.Width = 380;
        window.Height = 620;
        window.Show();
        try
        {
            Render(window);

            Assert.True(playbackVm.IsHitsSessionActive);
            Assert.True(pane.FindControl<StackPanel>("HitsQueueHeader")!.IsEffectivelyVisible);
            Assert.True(pane.FindControl<Grid>("HitsUpcomingContainer")!.IsEffectivelyVisible);
            Assert.True(pane.FindControl<StackPanel>("HitsQueueFooter")!.IsEffectivelyVisible);
            Assert.False(pane.FindControl<ListBox>("QueueList")!.IsEffectivelyVisible);

            var upcomingList = pane.FindControl<ItemsControl>("HitsUpcomingList")!;
            Assert.Equal(20, upcomingList.ItemCount);
            Assert.Contains("精选综合 FM", pane.FindControl<TextBlock>("HitsQueueSubtitle")!.Text ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            radioVm.EndHitsSessionCommand.Execute(null);
            window.Close();
        }
    }

    // -------------------------------------------------------------------------
    // 3. HomePage Hidden Vertical Scrollbar vs Other Pages Preserving Scrollbars
    // -------------------------------------------------------------------------

    [AvaloniaFact]
    public void HomePage_HidesVerticalScrollBarWhileOtherPagesPreserveScrollBars()
    {
        var previousServices = App.Services;
        var services = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
        var settings = new MemorySettingsService("zh-CN");
        var playbackService = new FakeRadioPlaybackService();
        var playbackVm = new PlaybackViewModel(playbackService, new SampleLyricsService());
        var homeVm = new HomeViewModel(new EmptyOnlineHomeService(), playbackService);

        typeof(AppServices).GetProperty(nameof(AppServices.SettingsService))!.SetValue(services, settings);
        typeof(AppServices).GetProperty(nameof(AppServices.PlaybackService))!.SetValue(services, playbackService);
        typeof(AppServices).GetProperty(nameof(AppServices.Playback))!.SetValue(services, playbackVm);
        typeof(AppServices).GetProperty(nameof(AppServices.Home))!.SetValue(services, homeVm);
        typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, services);

        Window? homeWindow = null;
        Window? settingsWindow = null;
        try
        {
            var homePage = new HomePage();
            homeWindow = SettingsPageUiTests.CreateWindow(homePage);
            homeWindow.Width = 1440;
            homeWindow.Height = 900;
            homeWindow.Show();
            Render(homeWindow);

            var homeScrollViewer = homePage.FindControl<ScrollViewer>("HomeScrollViewer")!;
            Assert.Equal(ScrollBarVisibility.Hidden, homeScrollViewer.VerticalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Disabled, homeScrollViewer.HorizontalScrollBarVisibility);

            // Other pages retain visible/auto vertical scrollbars.
            var settingsPage = new SettingsPage();
            settingsWindow = SettingsPageUiTests.CreateWindow(settingsPage);
            settingsWindow.Width = 1280;
            settingsWindow.Height = 800;
            settingsWindow.Show();
            Render(settingsWindow);

            var settingsScrollViewers = settingsPage.GetVisualDescendants().OfType<ScrollViewer>().ToArray();
            Assert.NotEmpty(settingsScrollViewers);
            Assert.All(settingsScrollViewers, sv => Assert.NotEqual(ScrollBarVisibility.Hidden, sv.VerticalScrollBarVisibility));

            // Verify peer standard scrollable page XAML views keep visible/auto vertical scrollbars (not Hidden).
            var repoRoot = LocateRepoRoot();
            foreach (var relativePath in new[]
            {
                "src/PrismWave.Avalonia/Views/Home/AlbumDetailPage.axaml",
                "src/PrismWave.Avalonia/Views/Library/LocalAlbumDetailPage.axaml",
                "src/PrismWave.Avalonia/Views/Library/AlbumsPage.axaml",
                "src/PrismWave.Avalonia/Views/Library/ArtistsPage.axaml"
            })
            {
                var doc = XDocument.Load(Path.Combine(repoRoot, relativePath));
                var scrollViewers = doc.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").ToArray();
                Assert.NotEmpty(scrollViewers);
                Assert.All(scrollViewers, sv =>
                    Assert.NotEqual("Hidden", (string?)sv.Attribute("VerticalScrollBarVisibility")));
            }
        }
        finally
        {
            homeWindow?.Close();
            settingsWindow?.Close();
            typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, previousServices);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers & Deterministic Fakes
    // -------------------------------------------------------------------------

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src/PrismWave.Avalonia/Views/Home/HomePage.axaml")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static Rect BoundsInWindow(Control control, Window window)
    {
        var topLeft = control.TranslatePoint(default, window);
        var bottomRight = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window);
        Assert.NotNull(topLeft);
        Assert.NotNull(bottomRight);
        return new Rect(topLeft!.Value, bottomRight!.Value);
    }

    private static void AssertWithinWindow(Control control, Window window, double width, double height)
    {
        Assert.True(control.IsEffectivelyVisible, $"Expected '{control.Name ?? control.GetType().Name}' to be visible.");
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0,
            $"Expected '{control.Name ?? control.GetType().Name}' to have positive bounds, got {control.Bounds}.");
        var rect = BoundsInWindow(control, window);
        Assert.True(rect.Left >= -0.5, $"Control '{control.Name ?? control.GetType().Name}' overflows left: {rect.Left}");
        Assert.True(rect.Top >= -0.5, $"Control '{control.Name ?? control.GetType().Name}' overflows top: {rect.Top}");
        Assert.True(rect.Right <= width + 0.5, $"Control '{control.Name ?? control.GetType().Name}' overflows right: {rect.Right} > {width}");
        Assert.True(rect.Bottom <= height + 0.5, $"Control '{control.Name ?? control.GetType().Name}' overflows bottom: {rect.Bottom} > {height}");
    }

    private static void AssertCenterAligned(Control control, Window window, double expectedCenterX, double tolerance)
    {
        var rect = BoundsInWindow(control, window);
        var actualCenterX = rect.Left + rect.Width / 2d;
        Assert.InRange(Math.Abs(actualCenterX - expectedCenterX), 0, tolerance);
    }

    private static void CaptureEvidence(Window window, string fileName)
    {
        Render(window);
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } directory)
        {
            return;
        }

        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, fileName));
    }

    private sealed class FixedClock(DateTimeOffset nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => nowUtc;
    }

    private sealed class TemporaryArtworkPalette : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"PrismWave.RadioArt.{Guid.NewGuid():N}");
        public string[] Paths { get; }

        public TemporaryArtworkPalette()
        {
            Directory.CreateDirectory(_directory);
            var palettes = new (SKColor Primary, SKColor Accent)[]
            {
                (SKColor.Parse("#2B1A24"), SKColor.Parse("#F4617E")),
                (SKColor.Parse("#1C2536"), SKColor.Parse("#6FA8DC")),
                (SKColor.Parse("#2A241A"), SKColor.Parse("#E6A96B")),
                (SKColor.Parse("#1B2B26"), SKColor.Parse("#5EC2A6"))
            };

            Paths = new string[palettes.Length];
            for (var i = 0; i < palettes.Length; i++)
            {
                var path = Path.Combine(_directory, $"cover-{i}.png");
                using var bitmap = new SKBitmap(256, 256);
                using var canvas = new SKCanvas(bitmap);
                canvas.Clear(palettes[i].Primary);
                using var discPaint = new SKPaint { Color = SKColor.Parse("#141418"), IsAntialias = true };
                canvas.DrawCircle(128, 128, 86, discPaint);
                using var ringPaint = new SKPaint { Color = palettes[i].Accent, Style = SKPaintStyle.Stroke, StrokeWidth = 8, IsAntialias = true };
                canvas.DrawCircle(128, 128, 60, ringPaint);
                using var labelPaint = new SKPaint { Color = palettes[i].Accent, IsAntialias = true };
                canvas.DrawCircle(128, 128, 28, labelPaint);
                using var holePaint = new SKPaint { Color = SKColor.Parse("#141418"), IsAntialias = true };
                canvas.DrawCircle(128, 128, 7, holePaint);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(path, data.ToArray());
                Paths[i] = path;
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
    }

    private sealed class StaticPaletteCoverService(TemporaryArtworkPalette palette) : ICoverService
    {
        public event EventHandler<CoverChangedEventArgs>? CoverChanged
        {
            add { }
            remove { }
        }

        public string? ResolveCoverPath(TrackModel track)
        {
            var index = Math.Abs(track.Id.GetHashCode(StringComparison.Ordinal)) % palette.Paths.Length;
            return palette.Paths[index];
        }

        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
            TrackModel track,
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CoverSearchResultModel>>(Array.Empty<CoverSearchResultModel>());

        public Task<string> ApplyOnlineCoverAsync(
            TrackModel track,
            CoverSearchResultModel result,
            CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
    }

    private sealed class MemorySettingsService : ISettingsService
    {
        public MemorySettingsService(string language = "zh-CN", string radioChannelId = "curated-fm")
        {
            Current = new SettingsSnapshot(
                language,
                false,
                true,
                AudioOutputPolicy.WasapiSharedId,
                "auto",
                true,
                220,
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<string>(),
                new FlutterPreferencesMigrationResult(string.Empty, false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()),
                RadioChannelId: radioChannelId);
        }

        public SettingsSnapshot Current { get; private set; }
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class DeterministicRadioHitsService : IHitsService
    {
        private readonly PrismRadioCatalogEngine _engine;
        private readonly ISettingsService _settings;
        private readonly TimeProvider _clock;
        private string _channelId;

        public DeterministicRadioHitsService(
            PrismRadioCatalogEngine engine,
            ISettingsService settings,
            TimeProvider clock)
        {
            _engine = engine;
            _settings = settings;
            _clock = clock;
            _channelId = _engine.ResolveChannel(settings.Current.RadioChannelId).Id;
        }

        public HitsStateSnapshot Current { get; private set; } = HitsStateSnapshot.Idle;
        public IReadOnlyList<PrismRadioChannelModel> Channels => _engine.Channels;
        public string CurrentChannelId => _channelId;
        public event EventHandler? StateChanged;

        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
        {
            Publish(_engine.CreateSnapshot(_channelId, nowUtc ?? _clock.GetUtcNow(), _settings.Current.Language));
            return Task.CompletedTask;
        }

        public void UpdatePosition(DateTimeOffset nowUtc)
            => Publish(_engine.CreateSnapshot(_channelId, nowUtc, _settings.Current.Language));

        public async Task<HitsStateSnapshot> SelectChannelAsync(string channelId, CancellationToken cancellationToken = default)
        {
            _channelId = _engine.ResolveChannel(channelId).Id;
            var snapshot = _engine.CreateSnapshot(_channelId, _clock.GetUtcNow(), _settings.Current.Language);
            Publish(snapshot);
            if (!string.Equals(_settings.Current.RadioChannelId, _channelId, StringComparison.Ordinal))
            {
                await _settings.SaveAsync(_settings.Current with { RadioChannelId = _channelId });
            }

            return snapshot;
        }

        private void Publish(HitsStateSnapshot snapshot)
        {
            Current = snapshot;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeRadioPlaybackService : IPlaybackService, IHitsPlaybackSession
    {
        private TrackModel? _hitsTrack;
        private bool _hitsActive;
        private bool _hitsPlaying;
        private double _hitsPosition;
        private double _volume = 0.78;
        private EventHandler? _hitsStateChanged;

        public AudioStreamQualityInfo? LiveAudioQuality { get; set; }

        public IReadOnlyList<TrackModel> Queue => Array.Empty<TrackModel>();
        public TrackModel? CurrentTrack => null;
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => _hitsPlaying ? PlaybackStatus.Playing : PlaybackStatus.Paused;
        public double Volume => _volume;
        public double PositionSeconds => _hitsPosition;
        public double DurationSeconds => _hitsTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => _hitsPlaying;
        public string? Error => null;
        public AudioStreamQualityInfo? CurrentAudioQuality => _hitsActive && _hitsPlaying ? LiveAudioQuality : null;
        public event EventHandler? StateChanged;

        bool IHitsPlaybackSession.IsActive => _hitsActive;
        TrackModel? IHitsPlaybackSession.CurrentTrack => _hitsTrack;
        double IHitsPlaybackSession.PositionSeconds => _hitsPosition;
        double IHitsPlaybackSession.DurationSeconds => _hitsTrack?.DurationSeconds ?? 0;
        bool IHitsPlaybackSession.IsLoading => false;
        bool IHitsPlaybackSession.IsPlaying => _hitsPlaying;
        string? IHitsPlaybackSession.Error => null;

        event EventHandler? IHitsPlaybackSession.StateChanged
        {
            add => _hitsStateChanged += value;
            remove => _hitsStateChanged -= value;
        }

        long IHitsPlaybackSession.Begin()
        {
            _hitsActive = true;
            RaiseBoth();
            return 1;
        }

        void IHitsPlaybackSession.Play(TrackModel track) => PlayHits(track, 0);
        void IHitsPlaybackSession.PlayLive(TrackModel track, double offset) => PlayHits(track, offset);

        void IHitsPlaybackSession.Pause()
        {
            _hitsPlaying = false;
            RaiseBoth();
        }

        void IHitsPlaybackSession.Resume()
        {
            _hitsPlaying = true;
            RaiseBoth();
        }

        void IHitsPlaybackSession.Seek(double seconds)
        {
            _hitsPosition = seconds;
            RaiseBoth();
        }

        void IHitsPlaybackSession.Stop()
        {
            _hitsPlaying = false;
            RaiseBoth();
        }

        void IHitsPlaybackSession.End()
        {
            _hitsActive = false;
            _hitsPlaying = false;
            _hitsTrack = null;
            RaiseBoth();
        }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void PlayFromQueue(TrackModel track) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }

        public void SetVolume(double volume)
        {
            _volume = Math.Clamp(volume, 0d, 1d);
            RaiseBoth();
        }

        public void Seek(double seconds) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }

        private void PlayHits(TrackModel track, double offset)
        {
            _hitsTrack = track;
            _hitsPosition = offset;
            _hitsPlaying = true;
            RaiseBoth();
        }

        private void RaiseBoth()
        {
            _hitsStateChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class MemoryFavoriteLibrary : ILibraryService
    {
        private readonly List<TrackModel> _favorites = new();
        public IReadOnlyList<TrackModel> Tracks => Array.Empty<TrackModel>();
        public IReadOnlyList<string> Folders => Array.Empty<string>();
        public IReadOnlyList<AlbumModel> Albums => Array.Empty<AlbumModel>();
        public IReadOnlyList<ArtistModel> Artists => Array.Empty<ArtistModel>();
        public IReadOnlyList<TrackModel> Favorites => _favorites;
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged;

        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;

        public Task ToggleFavoriteAsync(TrackModel track)
        {
            var idx = _favorites.FindIndex(t => string.Equals(t.Path, track.Path, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _favorites.RemoveAt(idx);
            else _favorites.Add(track);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId) => Array.Empty<TrackModel>();
        public IReadOnlyList<TrackModel> GetArtistTracks(string artistName) => Array.Empty<TrackModel>();
    }

    private sealed class SampleLyricsService : ILyricsService
    {
        private static readonly IReadOnlyList<LyricLineModel> SampleLines =
        [
            new LyricLineModel(10, "00:10", "First live radio lyric line"),
            new LyricLineModel(90, "01:30", "Second live radio lyric line"),
            new LyricLineModel(140, "02:20", "Third live radio lyric line")
        ];

        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default)
            => Task.FromResult(SampleLines);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default)
            => Task.FromResult(new LyricsDocumentModel(SampleLines, "online", "Online", IsSynced: true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>(Array.Empty<LyricsSearchResultModel>());
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default)
            => Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "online";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }

    private sealed class ToggleableRadioProvider(DeterministicRadioHitsService hitsService) : IOnlineProviderService
    {
        public bool AllowResolve { get; set; }
        public IReadOnlyList<string> SearchProviders => ["qq"];

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(string query, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());

        public Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(string query, string provider, CancellationToken cancellationToken = default)
        {
            if (!AllowResolve)
            {
                return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());
            }

            var current = hitsService.Current.CurrentTrack?.Track;
            if (current is null)
            {
                return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(Array.Empty<OnlineProviderTrackModel>());
            }

            return Task.FromResult<IReadOnlyList<OnlineProviderTrackModel>>(
            [
                new OnlineProviderTrackModel("qq", $"qq-{current.Id}", current.Title, current.Artist, current.Album, current.DurationSeconds)
            ]);
        }

        public Task<OnlinePlaybackResolution?> ResolveAsync(string provider, string providerTrackId, string? coverUrl = null, double durationSeconds = 0, CancellationToken cancellationToken = default)
        {
            if (!AllowResolve)
            {
                return Task.FromResult<OnlinePlaybackResolution?>(null);
            }

            return Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution(
                PlaybackUrl: $"https://cn-stream.test/{provider}/{providerTrackId}.mp3",
                Provider: provider,
                ProviderTrackId: providerTrackId,
                CoverUrl: coverUrl,
                DurationSeconds: durationSeconds));
        }

        public Task<OnlinePlaybackResolution?> SearchAndResolveAsync(TrackModel track, string? preferredProvider = null, CancellationToken cancellationToken = default)
            => AllowResolve
                ? Task.FromResult<OnlinePlaybackResolution?>(new OnlinePlaybackResolution($"https://cn-stream.test/qq/{track.Id}.mp3", "qq", $"qq-{track.Id}", DurationSeconds: track.DurationSeconds))
                : Task.FromResult<OnlinePlaybackResolution?>(null);

        public void InvalidatePlaybackUrl(string playbackUrl) { }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private sealed class SwitchablePaletteCoverService(TemporaryArtworkPalette palette) : ICoverService
    {
        public bool Enabled { get; set; }
        public event EventHandler<CoverChangedEventArgs>? CoverChanged;

        public string? ResolveCoverPath(TrackModel track)
        {
            if (!Enabled)
            {
                return null;
            }

            var index = Math.Abs(track.Id.GetHashCode(StringComparison.Ordinal)) % palette.Paths.Length;
            return palette.Paths[index];
        }

        public void NotifyChanged(TrackModel track)
        {
            var resolved = ResolveCoverPath(track) ?? string.Empty;
            CoverChanged?.Invoke(this, new CoverChangedEventArgs(track.Id, track.Path, resolved, track.Title, track.Artist));
        }

        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(
            TrackModel track,
            string query,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CoverSearchResultModel>>(Array.Empty<CoverSearchResultModel>());

        public Task<string> ApplyOnlineCoverAsync(
            TrackModel track,
            CoverSearchResultModel result,
            CancellationToken cancellationToken = default)
            => Task.FromResult(string.Empty);
    }

    private sealed class DelayedAvailabilityHitsService(
        PrismRadioCatalogEngine engine,
        ISettingsService settings,
        TimeProvider clock) : IHitsService
    {
        private readonly string _channelId = engine.ResolveChannel(settings.Current.RadioChannelId).Id;
        public bool RefreshCalled { get; private set; }
        public HitsStateSnapshot Current { get; private set; } = HitsStateSnapshot.Idle;
        public IReadOnlyList<PrismRadioChannelModel> Channels => engine.Channels;
        public string CurrentChannelId => _channelId;
        public event EventHandler? StateChanged;

        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default)
        {
            RefreshCalled = true;
            // Intentionally keep Current == Idle when RefreshAsync finishes so availability arrives later.
            return Task.CompletedTask;
        }

        public void UpdatePosition(DateTimeOffset nowUtc)
        {
            if (Current.IsAvailable)
            {
                PublishReadySnapshot(nowUtc);
            }
        }

        public void PublishReadySnapshot(DateTimeOffset? nowUtc = null)
        {
            Current = engine.CreateSnapshot(_channelId, nowUtc ?? clock.GetUtcNow(), settings.Current.Language);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class EmptyOnlineHomeService : IOnlineHomeService
    {
        public HomeSectionModel TopPlaylist { get; } = new("top-playlist", "今日趋势", "", Array.Empty<HomeTrackModel>());
        public IReadOnlyList<HomeSectionModel> Sections => Array.Empty<HomeSectionModel>();
        public IReadOnlyList<AlbumModel> Albums => Array.Empty<AlbumModel>();
        public DateTimeOffset GeneratedAt => DateTimeOffset.UtcNow;
        public bool RecommendationsUnavailable => false;
        public bool RecommendationsPendingGeneration => false;
        public bool IsRefreshing => false;
        public string? Error => null;
        public string? SourcePath => "test";
        public string? SourceDescription => "Test";
        public event EventHandler? HomeChanged { add { } remove { } }
        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<HomeTrackModel>> LoadAlbumTracksAsync(string albumId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<HomeTrackModel>>(Array.Empty<HomeTrackModel>());
    }
}
