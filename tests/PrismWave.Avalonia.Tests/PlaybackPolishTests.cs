using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class PlaybackPolishTests
{
    [AvaloniaFact]
    public async Task MotionSwitchImmediatelyDisablesAndRestoresFullPlayCoverTransitions()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var playback = new PlaybackStub();
        var page = new FullPlayPage(new PlaybackViewModel(playback, new LyricsStub()));
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            await Task.Delay(30);
            Render(window);
            var transform = Assert.IsType<ScaleTransform>(page.FindControl<Border>("FullPlayCover")!.RenderTransform);
            Assert.Equal(2, transform.Transitions!.Count);
            MotionPreferences.AnimationsEnabled = false;
            Assert.Empty(transform.Transitions);
            playback.TogglePlayPause();
            Render(window);
            Assert.Equal(1, transform.ScaleX);
            playback.TogglePlayPause();
            Render(window);
            Assert.Equal(.93, transform.ScaleX);
            MotionPreferences.AnimationsEnabled = true;
            Assert.Equal(2, transform.Transitions.Count);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void VolumeUsesWhiteFillAndRetainsPointerAndKeyboardAdjustment(bool fullPlay)
    {
        var playback = new PlaybackStub();
        var vm = new PlaybackViewModel(playback, new LyricsStub());
        Control player = fullPlay ? new FullPlayPage(vm) : new BottomPlayerBar { DataContext = vm };
        var window = CreateWindow(player, 1200, fullPlay ? 760 : 140);
        window.Show();
        try
        {
            Render(window);
            var slider = player.FindControl<Slider>("VolumeSlider")!;
            Assert.Contains("filledProgress", slider.Classes);
            var fill = slider.GetVisualDescendants().OfType<Border>().Single(v => v.Name == "ProgressFill");
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);
            Assert.Equal(slider.Bounds.Width / 2, fill.Bounds.Width, 2);
            Assert.Equal(0, slider.GetVisualDescendants().OfType<Thumb>().Single().Bounds.Width);
            Click(window, Position(slider, window, .8));
            Assert.Equal(.8, playback.Volume, 2);
            Assert.True(playback.VolumeCalls > 0);
            window.MouseDown(Position(slider, window, .25), MouseButton.Left);
            window.MouseMove(Position(slider, window, .7), RawInputModifiers.LeftMouseButton);
            Assert.Equal(.7, playback.Volume, 2);
            window.MouseMove(Position(slider, window, 1.1), RawInputModifiers.LeftMouseButton);
            Assert.Equal(1, playback.Volume);
            window.MouseUp(Position(slider, window, 1.1), MouseButton.Left);
            Assert.True(slider.Focus());
            Press(window, Key.Home);
            Assert.Equal(0, playback.Volume);
            Press(window, Key.End);
            Assert.Equal(1, playback.Volume);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void BothPlayButtonsKeepDarkGlyphsOnLightSurfacesDuringHoverPressAndLoading()
    {
        var playback = new PlaybackStub();
        var vm = new PlaybackViewModel(playback, new LyricsStub());
        var full = new FullPlayPage(vm);
        var bottom = new BottomPlayerBar { DataContext = vm };
        var host = new Grid { RowDefinitions = new RowDefinitions("*,140") };
        host.Children.Add(full);
        Grid.SetRow(bottom, 1);
        host.Children.Add(bottom);
        var window = CreateWindow(host, 1200, 900);
        window.Show();
        try
        {
            Render(window);
            foreach (var player in new Control[] { full, bottom })
            {
                var button = player.FindControl<Button>("PlayPauseButton")!;
                Assert.Contains("transportPlay", button.Classes);
                var surface = button.GetVisualDescendants().OfType<RoundedSurface>().Single(v => v.Name == "TransportPlaySurface");
                var glyph = button.GetVisualDescendants().OfType<PlaybackButtonIcon>().Single();
                Assert.True(glyph.IsVisible);
                Assert.Equal(Color.Parse("#202027"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color);
                var point = Position(button, window, .5);
                window.MouseMove(point);
                Render(window);
                Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
                Assert.Equal(Color.Parse("#202027"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color);
                window.MouseDown(point, MouseButton.Left);
                Render(window);
                Assert.Equal(Color.Parse("#D8D8E1"), Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
                Assert.Equal(Color.Parse("#202027"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color);
                var wasPlaying = playback.IsPlaying;
                window.MouseUp(point, MouseButton.Left);
                Render(window);
                Assert.Equal(!wasPlaying, playback.IsPlaying);
                Assert.Equal(playback.IsPlaying, glyph.IsPlaying);
                Assert.Equal(Color.Parse("#202027"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color);
                playback.SetLoading(true);
                Render(window);
                Assert.True(glyph.IsVisible);
                Assert.True(glyph.IsLoading);
                Assert.Empty(button.GetVisualDescendants().OfType<ProgressBar>());
                Assert.Equal(Color.Parse("#202027"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Foreground).Color);
                playback.SetLoading(false);
            }
            Render(window);
            SaveFrame(window, "play-buttons-and-white-volume.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadingRingStaysInsideTransportButtonAndSwitchesBackWithoutOverlappingGlyphs(bool fullPlay)
    {
        var playback = new PlaybackStub();
        var vm = new PlaybackViewModel(playback, new LyricsStub());
        Control player = fullPlay ? new FullPlayPage(vm) : new BottomPlayerBar { DataContext = vm };
        var window = CreateWindow(player, 1200, fullPlay ? 760 : 140);
        window.Show();
        try
        {
            Render(window);
            var button = player.FindControl<Button>("PlayPauseButton")!;
            var icon = player.FindControl<PlaybackButtonIcon>("PlayPauseIcon")!;
            icon.AnimationsEnabledOverride = true;
            Assert.False(icon.IsLoading);
            Assert.False(icon.IsAnimationRunning);
            Assert.Empty(button.GetVisualDescendants().OfType<ProgressBar>());
            Assert.Empty(button.GetVisualDescendants().OfType<TextBlock>());
            for (var attempt = 0; attempt < 3; attempt++)
            {
                playback.SetLoading(true);
                Render(window);
                Assert.True(icon.IsLoading);
                Assert.True(icon.IsAnimationRunning);
                var origin = icon.TranslatePoint(default, button)!.Value;
                Assert.InRange(origin.X, 0, button.Bounds.Width - icon.Bounds.Width);
                Assert.InRange(origin.Y, 0, button.Bounds.Height - icon.Bounds.Height);
                var startAngle = icon.SpinnerAngle;
                await Task.Delay(90);
                Render(window);
                Assert.NotEqual(startAngle, icon.SpinnerAngle);
                if (attempt == 0)
                    SaveFrame(window, fullPlay ? "fullplay-loading-ring.png" : "bottom-loading-ring.png");
                playback.TogglePlayPause();
                Render(window);
                Assert.True(icon.IsLoading);
                Assert.Equal(playback.IsPlaying, icon.IsPlaying);
                playback.SetLoading(false);
                Render(window);
                Assert.False(icon.IsLoading);
                Assert.False(icon.IsAnimationRunning);
                Assert.Equal(0, icon.SpinnerAngle);
                Assert.Equal(playback.IsPlaying, icon.IsPlaying);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LoadingRingStopsWhenHiddenOrDetachedAndHonorsReducedMotion()
    {
        var icon = new PlaybackButtonIcon { IsLoading = true, AnimationsEnabledOverride = true };
        var host = new Border { Child = icon };
        var window = CreateWindow(host, 120, 100);
        window.Show();
        try
        {
            Render(window);
            Assert.True(icon.IsAnimationRunning);
            host.IsVisible = false;
            Render(window);
            Assert.False(icon.IsAnimationRunning);
            host.IsVisible = true;
            Render(window);
            Assert.True(icon.IsAnimationRunning);
            icon.AnimationsEnabledOverride = false;
            Render(window);
            await Task.Delay(50);
            Render(window);
            Assert.False(icon.IsAnimationRunning);
            Assert.Equal(0, icon.SpinnerAngle);
            icon.AnimationsEnabledOverride = true;
            Render(window);
            Assert.True(icon.IsAnimationRunning);
            host.Child = null;
            Render(window);
            Assert.False(icon.IsAnimationRunning);
            host.Child = icon;
            Render(window);
            Assert.True(icon.IsAnimationRunning);
        }
        finally { window.Close(); }
        Assert.False(icon.IsAnimationRunning);
    }
    [AvaloniaFact]
    public async Task LyricsToolsStayHiddenUntilNearbyAndHideAfterLeaving()
    {
        var page = new FullPlayPage(new PlaybackViewModel(new PlaybackStub(), new LyricsStub()));
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            Render(window);
            var tools = page.FindControl<AnimatedReveal>("LyricsToolsReveal")!;
            var actions = page.FindControl<AnimatedReveal>("LyricsToolActions")!;
            tools.AnimationsEnabledOverride = true;
            actions.AnimationsEnabledOverride = false;
            window.MouseMove(new Point(100, 100));
            Render(window);
            Assert.False(tools.IsExpanded);
            Assert.Equal(0, tools.Opacity);
            Assert.False(tools.IsHitTestVisible);
            window.MouseMove(new Point(1180, 740));
            Render(window);
            Assert.True(tools.IsExpanded);
            await tools.TransitionTask;
            var toggle = page.FindControl<Button>("LyricsToolsToggleButton")!;
            Click(window, Position(toggle, window, .5));
            Render(window);
            Assert.True(actions.IsExpanded);
            SaveFrame(window, "lyrics-tools-nearby.png");
            window.MouseMove(new Point(100, 100));
            // Movement elsewhere must not postpone hiding indefinitely.
            await Task.Delay(200);
            window.MouseMove(new Point(150, 100));
            await Task.Delay(200);
            window.MouseMove(new Point(200, 100));
            await Task.Delay(200);
            Render(window);
            Assert.False(tools.IsExpanded);
            Assert.False(actions.IsExpanded);
            Assert.False(tools.IsHitTestVisible);
            await tools.TransitionTask;
            Assert.Equal(0, tools.Opacity);
            SaveFrame(window, "lyrics-tools-away.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LyricsToolFlyoutAndKeyboardFocusKeepToolsAvailable()
    {
        var page = new FullPlayPage(new PlaybackViewModel(new PlaybackStub(), new LyricsStub()));
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            Render(window);
            var tools = page.FindControl<AnimatedReveal>("LyricsToolsReveal")!;
            var actions = page.FindControl<AnimatedReveal>("LyricsToolActions")!;
            tools.AnimationsEnabledOverride = false;
            actions.AnimationsEnabledOverride = false;
            var toggle = page.FindControl<Button>("LyricsToolsToggleButton")!;
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            Render(window);
            Assert.True(tools.IsExpanded);
            Click(window, Position(toggle, window, .5));
            Render(window);
            var offset = page.FindControl<Button>("LyricsOffsetToolButton")!;
            var flyout = Assert.IsType<Flyout>(offset.Flyout);
            flyout.ShowAt(offset);
            Render(window);
            window.MouseMove(new Point(100, 100));
            await Task.Delay(600);
            Render(window);
            Assert.True(flyout.IsOpen);
            Assert.True(tools.IsExpanded);
            Assert.True(actions.IsExpanded);
            flyout.Hide();
            Assert.True(page.FindControl<Button>("QueueButton")!.Focus(NavigationMethod.Tab));
            Render(window);
            await Task.Delay(600);
            Render(window);
            Assert.False(tools.IsExpanded);
            Assert.False(actions.IsExpanded);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FullPlayQueueUsesSharedInteractivePaneAndAnimatesOpenAndClose()
    {
        var page = new FullPlayPage(new PlaybackViewModel(new PlaybackStub(), new LyricsStub()));
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            Render(window);
            var button = page.FindControl<Button>("QueueButton")!;
            Assert.Null(button.Flyout);
            var overlay = page.FindControl<AnimatedReveal>("FullPlayQueueOverlay")!;
            var reveal = page.FindControl<AnimatedReveal>("FullPlayQueueReveal")!;
            overlay.AnimationsEnabledOverride = reveal.AnimationsEnabledOverride = true;
            var callbacks = new Queue<Action<TimeSpan>>();
            overlay.AnimationFrameSchedulerOverride = reveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;
            var timestamp = TimeSpan.Zero;
            void Tick(double milliseconds)
            {
                timestamp += TimeSpan.FromMilliseconds(milliseconds);
                var frame = callbacks.ToArray();
                callbacks.Clear();
                foreach (var callback in frame) callback(timestamp);
                Render(window);
            }
            void Finish()
            {
                for (var i = 0; i < 30 && (!overlay.TransitionTask.IsCompleted || !reveal.TransitionTask.IsCompleted); i++) Tick(20);
                Assert.True(overlay.TransitionTask.IsCompleted);
                Assert.True(reveal.TransitionTask.IsCompleted);
            }
            Assert.IsType<QueuePane>(reveal.Child);
            Click(window, Position(button, window, .5));
            Render(window);
            Assert.True(reveal.IsExpanded);
            Tick(0);
            Tick(30);
            Tick(30);
            Assert.InRange(reveal.Opacity, .001, .999);
            SaveFrame(window, "fullplay-queue-opening.png");
            Finish();
            await reveal.TransitionTask;
            Assert.Equal(1, reveal.Opacity);
            var close = page.FindControl<QueuePane>("FullPlayQueuePane")!.FindControl<Button>("QueueCloseButton")!;
            Click(window, Position(close, window, .5));
            Assert.True(overlay.IsVisible);
            Assert.False(reveal.IsExpanded);
            Assert.False(reveal.IsHitTestVisible);
            Tick(0);
            Tick(30);
            Tick(25);
            Assert.InRange(reveal.Opacity, .001, .999);
            SaveFrame(window, "fullplay-queue-closing.png");
            Finish();
            await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
            Render(window);
            Assert.False(overlay.IsVisible);
            await Task.Delay(300);
            Render(window);
            Assert.False(overlay.IsVisible);
            Assert.False(reveal.IsExpanded);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FullPlayQueueRapidReversalsBackdropAndEscapeDoNotReopen()
    {
        var page = new FullPlayPage(new PlaybackViewModel(new PlaybackStub(), new LyricsStub()));
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            Render(window);
            var button = page.FindControl<Button>("QueueButton")!;
            var overlay = page.FindControl<AnimatedReveal>("FullPlayQueueOverlay")!;
            var reveal = page.FindControl<AnimatedReveal>("FullPlayQueueReveal")!;
            overlay.AnimationsEnabledOverride = reveal.AnimationsEnabledOverride = true;
            var close = page.FindControl<QueuePane>("FullPlayQueuePane")!.FindControl<Button>("QueueCloseButton")!;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                Click(window, Position(button, window, .5));
                Render(window);
                Assert.True(reveal.IsExpanded);
                await Task.Delay(45);
                Render(window);
                Click(window, Position(close, window, .5));
                Assert.False(reveal.IsExpanded);
                await Task.Delay(25);
                Render(window);
                // Check the actual input/state race here. Frame-perfect reversal continuity
                // is asserted separately in QueueOverlayMotionTests without pointer-dispatch time.
                Click(window, Position(button, window, .5));
                Assert.True(reveal.IsExpanded);
                Assert.True(overlay.IsHitTestVisible);
                Assert.True(reveal.IsHitTestVisible);
                await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
                Press(window, Key.Escape);
                Assert.False(reveal.IsExpanded);
                await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
                Assert.False(overlay.IsVisible);
                await Task.Delay(300);
                Render(window);
                Assert.False(overlay.IsVisible);
                Assert.False(reveal.IsExpanded);
            }
            Click(window, Position(button, window, .5));
            await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
            Click(window, new Point(100, 200));
            Assert.False(reveal.IsExpanded);
            await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
            await Task.Delay(300);
            Assert.False(overlay.IsVisible);
        }
        finally { window.Close(); }
    }
    [AvaloniaFact]
    public async Task CollapsedFocusRevealKeepsKeyboardLayoutAndReducedMotionSettlesImmediately()
    {
        var reveal = new AnimatedReveal
        {
            KeepVisibleWhenCollapsed = true, ClosedOffsetX = 32, ClosedOffsetY = 0,
            AnimationsEnabledOverride = false, Width = 100, Height = 80,
            Child = new Button { Content = "键盘工具" }
        };
        var window = CreateWindow(reveal, 300, 200);
        window.Show();
        try
        {
            Render(window);
            Assert.True(reveal.IsVisible);
            Assert.Equal(100, reveal.Bounds.Width);
            Assert.Equal(0, reveal.Opacity);
            Assert.False(reveal.IsHitTestVisible);
            Assert.Equal(32, Assert.IsType<TranslateTransform>(reveal.RenderTransform).X);
            reveal.IsExpanded = true;
            await reveal.TransitionTask;
            Assert.Equal(1, reveal.Opacity);
            Assert.Equal(0, Assert.IsType<TranslateTransform>(reveal.RenderTransform).X);
            Assert.True(reveal.IsHitTestVisible);
            reveal.IsExpanded = false;
            await reveal.TransitionTask;
            Assert.True(reveal.IsVisible);
            Assert.Equal(0, reveal.Opacity);
            Assert.False(reveal.IsHitTestVisible);
            Assert.Equal(32, Assert.IsType<TranslateTransform>(reveal.RenderTransform).X);
            Assert.True(Assert.IsType<Button>(reveal.Child).Focus(NavigationMethod.Tab));
        }
        finally { window.Close(); }
    }

    private static Window CreateWindow(Control content, double width, double height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = height, Content = content,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        // Match the real app's theme order to catch hover foreground/background collisions.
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

    private static Point Position(Control control, Window window, double fraction) =>
        control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window)!.Value;
    private static void Click(Window window, Point point)
    {
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
    }
    private static void SaveFrame(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(folder, name));
    }

    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; } = new("controls-test", "test.flac", "测试歌曲", "歌手", "专辑", "04:00", null, DurationSeconds: 240);
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume { get; private set; } = .5;
        public double PositionSeconds => 60;
        public double DurationSeconds => 240;
        public bool IsLoading { get; private set; }
        public bool IsPlaying { get; private set; }
        public string? Error => null;
        public int VolumeCalls { get; private set; }
        public event EventHandler? StateChanged;
        public void SetVolume(double volume) { VolumeCalls++; Volume = volume; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void SetLoading(bool loading) { IsLoading = loading; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Seek(double seconds) { }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { IsPlaying = !IsPlaying; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }

    private sealed class LyricsStub : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }
}
