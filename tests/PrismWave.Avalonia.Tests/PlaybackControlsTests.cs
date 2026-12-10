using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class PlaybackControlsTests
{
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(25)]
    [InlineData(100)]
    public void FilledProgressHasAccurateRoundEndedFillAndNoKnob(double value)
    {
        var slider = CreateSlider(value);
        var window = CreateWindow(slider, 400, 80);
        window.Show();
        try
        {
            Render(window);
            var rail = slider.GetVisualDescendants().OfType<Border>().Single(v => v.Name == "ProgressRail");
            var fill = slider.GetVisualDescendants().OfType<Border>().Single(v => v.Name == "ProgressFill");
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            Assert.Equal(6, rail.Bounds.Height);
            Assert.Equal(3, rail.CornerRadius.TopLeft);
            Assert.Equal(rail.Bounds.Width * value / 100, fill.Bounds.Width, 2);
            Assert.Equal(0, thumb.Bounds.Width);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var center = slider.TranslatePoint(new Point(0, slider.Bounds.Height / 2), window)!.Value;
            var x = (int)center.X;
            var y = (int)center.Y;
            Assert.Equal(Colors.Black, PixelAt(frame, x + 70, y - 5));
            Assert.Equal(Colors.Black, PixelAt(frame, x + 70, y + 5));
            var expected = value == 0 ? Color.Parse("#393940") : Color.Parse("#F5F5F7");
            Assert.Equal(expected, PixelAt(frame, x + 20, y));
            if (value == 25)
                Assert.Equal(Color.Parse("#393940"), PixelAt(frame, x + 150, y));
            SaveFrame(frame, $"filled-progress-{value:0}.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void FilledProgressSupportsClickDragOutsideTrackAndKeyboard()
    {
        var slider = CreateSlider(0);
        var window = CreateWindow(slider, 400, 80);
        window.Show();
        try
        {
            Render(window);
            Click(window, Position(slider, window, .75));
            Assert.Equal(75, slider.Value, 2);
            window.MouseDown(Position(slider, window, .2), MouseButton.Left);
            window.MouseMove(Position(slider, window, .85), RawInputModifiers.LeftMouseButton);
            Assert.Equal(85, slider.Value, 2);
            window.MouseMove(Position(slider, window, 1.1), RawInputModifiers.LeftMouseButton);
            Assert.Equal(100, slider.Value);
            window.MouseUp(Position(slider, window, 1.1), MouseButton.Left);
            Assert.True(slider.Focus());
            Press(window, Key.Home);
            Assert.Equal(0, slider.Value);
            Press(window, Key.Right);
            Assert.Equal(1, slider.Value);
            Press(window, Key.End);
            Assert.Equal(100, slider.Value);
            Press(window, Key.Left);
            Assert.Equal(99, slider.Value);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void FilledProgressRespectsDisabledStateAndResizesItsFill()
    {
        var slider = CreateSlider(50);
        var window = CreateWindow(slider, 400, 80);
        window.Show();
        try
        {
            Render(window);
            slider.IsEnabled = false;
            Click(window, Position(slider, window, .9));
            Assert.Equal(50, slider.Value);
            slider.Width = 200;
            Render(window);
            var fill = slider.GetVisualDescendants().OfType<Border>().Single(v => v.Name == "ProgressFill");
            Assert.Equal(100, fill.Bounds.Width, 2);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothPlayersCommitPointerAndKeyboardSeekingToPlaybackService(bool fullPlay)
    {
        var service = new PlaybackStub();
        var vm = new PlaybackViewModel(service, new LyricsStub());
        Control player = fullPlay ? new FullPlayPage(vm) : new BottomPlayerBar { DataContext = vm };
        var window = CreateWindow(player, 1200, fullPlay ? 760 : 140);
        window.Show();
        try
        {
            Render(window);
            var slider = player.FindControl<Slider>("SeekSlider")!;
            Assert.Contains("filledProgress", slider.Classes);
            Assert.True(slider.IsEnabled);
            Click(window, Position(slider, window, .6));
            Assert.Equal(1, service.SeekCalls);
            Assert.Equal(144, service.PositionSeconds, 1);
            window.MouseDown(Position(slider, window, .3), MouseButton.Left);
            window.MouseMove(Position(slider, window, .8), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Position(slider, window, .8), MouseButton.Left);
            Assert.Equal(2, service.SeekCalls);
            Assert.Equal(192, service.PositionSeconds, 1);
            Assert.True(slider.Focus());
            Press(window, Key.End);
            Assert.Equal(3, service.SeekCalls);
            Assert.Equal(240, service.PositionSeconds);
            Press(window, Key.Home);
            Assert.Equal(4, service.SeekCalls);
            Assert.Equal(0, service.PositionSeconds);
            Assert.Equal(0, vm.PositionSeconds);
            service.Unload();
            Render(window);
            Assert.False(slider.IsEnabled);
            Assert.Equal(1, slider.Maximum);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LyricsMenuAnimatesInBothDirectionsAndKeepsToggleInPlace()
    {
        var vm = new PlaybackViewModel(new PlaybackStub(), new LyricsStub());
        var page = new FullPlayPage(vm);
        var window = CreateWindow(page, 1200, 760);
        window.Show();
        try
        {
            Render(window);
            var reveal = page.FindControl<AnimatedReveal>("LyricsToolActions")!;
            reveal.AnimationsEnabledOverride = true;
            var toggle = page.FindControl<Button>("LyricsToolsToggleButton")!;
            var tools = page.FindControl<AnimatedReveal>("LyricsToolsReveal")!;
            tools.AnimationsEnabledOverride = false;
            window.MouseMove(new Point(1180, 740));
            Render(window);
            var origin = toggle.TranslatePoint(default, window)!.Value;
            Assert.False(reveal.IsVisible);
            Click(window, toggle.TranslatePoint(new Point(22, 22), window)!.Value);
            Assert.True(reveal.IsExpanded);
            await Task.Delay(70);
            Render(window);
            Assert.InRange(reveal.Opacity, .001, .999);
            Assert.InRange(((TranslateTransform)reveal.RenderTransform!).Y, .001, 11.999);
            Assert.Equal(origin, toggle.TranslatePoint(default, window)!.Value);
            await reveal.TransitionTask;
            Render(window);
            using (var frame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                SaveFrame(frame, "fullplay-menu-expanded.png");
            }
            Assert.Equal(1, reveal.Opacity);
            Assert.Equal(0, ((TranslateTransform)reveal.RenderTransform!).Y);
            var offset = page.FindControl<Button>("LyricsOffsetToolButton")!;
            var flyout = Assert.IsType<Flyout>(offset.Flyout);
            flyout.ShowAt(offset);
            Render(window);
            Assert.True(flyout.IsOpen);
            Assert.True(offset.Focus());
            toggle.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(reveal.IsHitTestVisible);
            Assert.True(toggle.IsFocused);
            Assert.False(flyout.IsOpen);
            await Task.Delay(55);
            Render(window);
            Assert.True(reveal.IsVisible);
            Assert.InRange(reveal.Opacity, .001, .999);
            await reveal.TransitionTask;
            Assert.False(reveal.IsVisible);
            Assert.Equal(origin, toggle.TranslatePoint(default, window)!.Value);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RevealRendersIntermediatePixelsAndLatestRapidToggleWins()
    {
        var reveal = new AnimatedReveal
        {
            Width = 80, Height = 80, AnimationsEnabledOverride = true,
            Child = new Border { Background = Brushes.White }
        };
        var window = CreateWindow(reveal, 160, 120);
        window.Show();
        try
        {
            Render(window);
            reveal.IsExpanded = true;
            await Task.Delay(65);
            Render(window);
            using (var frame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                var pixel = PixelAt(frame, 80, 60);
                Assert.InRange(pixel.R, (byte)1, (byte)254);
                SaveFrame(frame, "lyrics-menu-transition.png");
            }
            var interrupted = reveal.TransitionTask;
            var opacity = reveal.Opacity;
            var offset = ((TranslateTransform)reveal.RenderTransform!).Y;
            reveal.IsExpanded = false;
            Assert.True(Math.Abs(reveal.Opacity - opacity) <= .025, $"Opacity jumped: {opacity} -> {reveal.Opacity}; Y: {offset} -> {((TranslateTransform)reveal.RenderTransform!).Y}");
            Assert.InRange(Math.Abs(((TranslateTransform)reveal.RenderTransform!).Y - offset), 0, .1);
            Assert.False(reveal.IsHitTestVisible);
            await Task.Delay(35);
            reveal.IsExpanded = true;
            await Task.WhenAll(interrupted, reveal.TransitionTask);
            Assert.True(reveal.IsVisible);
            Assert.True(reveal.IsHitTestVisible);
            Assert.Equal(1, reveal.Opacity);
            Assert.Equal(0, ((TranslateTransform)reveal.RenderTransform!).Y);
            reveal.IsExpanded = false;
            await reveal.TransitionTask;
            Assert.False(reveal.IsVisible);
            Assert.Equal(0, reveal.Opacity);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RevealSettlesWhenMotionIsDisabledOrViewIsDetached()
    {
        var reveal = new AnimatedReveal { Child = new Button(), AnimationsEnabledOverride = false };
        var window = CreateWindow(reveal, 160, 120);
        window.Show();
        try
        {
            reveal.IsExpanded = true;
            Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
            Assert.Equal(1, reveal.Opacity);
            reveal.IsExpanded = false;
            Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
            Assert.False(reveal.IsVisible);
            reveal.AnimationsEnabledOverride = true;
            reveal.IsExpanded = true;
            await Task.Delay(50);
            var transition = reveal.TransitionTask;
            window.Content = null;
            await transition;
            Assert.True(transition.IsCompletedSuccessfully);
            Assert.Equal(1, reveal.Opacity);
            Assert.Equal(0, ((TranslateTransform)reveal.RenderTransform!).Y);
            window.Content = reveal;
            reveal.IsExpanded = false;
            await reveal.TransitionTask;
            Assert.False(reveal.IsVisible);
        }
        finally { window.Close(); }
    }

    private static Slider CreateSlider(double value) => new()
    {
        Classes = { "filledProgress" }, Width = 300, Minimum = 0, Maximum = 100, Value = value,
        SmallChange = 1, VerticalAlignment = VerticalAlignment.Center
    };

    private static Window CreateWindow(Control content, double width, double height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = height, Content = content,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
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

    private static Color PixelAt(Bitmap frame, int x, int y)
    {
        using var stream = new MemoryStream();
        frame.Save(stream);
        stream.Position = 0;
        using var pixels = SkiaSharp.SKBitmap.Decode(stream);
        var color = pixels.GetPixel(x, y);
        return Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
    }

    private static void SaveFrame(Bitmap frame, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        frame.Save(Path.Combine(folder, name));
    }

    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; } = new("seek-test", "test.flac", "测试歌曲", "歌手", "专辑", "04:00", null, DurationSeconds: 240);
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => 0;
        public double PositionSeconds { get; private set; } = 60;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public int SeekCalls { get; private set; }
        public event EventHandler? StateChanged;
        public void Seek(double seconds) { SeekCalls++; PositionSeconds = seconds; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Unload() { CurrentTrack = null; PositionSeconds = 0; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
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