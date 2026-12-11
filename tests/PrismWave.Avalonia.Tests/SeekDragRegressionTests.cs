using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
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

public sealed class SeekDragRegressionTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlaybackTicksIncludingZeroCannotOverwritePointerPreview(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        player.Window.MouseDown(player.At(.3), MouseButton.Left);
        player.Window.MouseMove(player.At(.8), RawInputModifiers.LeftMouseButton);
        Assert.Equal(192, player.Slider.Value, 2);
        foreach (var sample in new[] { 61d, 0d, 62d, 63d })
        {
            player.Service.Sample(sample);
            Render(player.Window);
            Assert.Equal(192, player.Slider.Value, 2);
            Assert.Empty(player.Service.Seeks);
        }
        // The last release coordinate must win even if no final move event was delivered.
        player.Window.MouseUp(player.At(.9), MouseButton.Left);
        Assert.Equal(216, Assert.Single(player.Service.Seeks), 2);
        Assert.Equal(216, player.Slider.Value, 2);
    }

    [AvaloniaTheory]
    [InlineData(false, .8, 61)]
    [InlineData(true, .8, 61)]
    [InlineData(false, .1, 61)]
    [InlineData(true, .1, 61)]
    public void OptimisticSeekAcknowledgementDoesNotAllowLateOldSamplesInEitherDirection(
        bool fullPlay, double fraction, double oldSample)
    {
        using var player = new PlayerFixture(fullPlay);
        var target = 240 * fraction;
        player.Click(fraction);
        Assert.Equal(target, player.ViewModel.PositionSeconds, 2);
        Assert.Equal(target, Assert.Single(player.Service.Seeks), 2);
        player.Service.Sample(oldSample);
        Render(player.Window);
        Assert.Equal(target, player.Slider.Value, 2);
        player.Service.Sample(target + .25);
        Render(player.Window);
        Assert.Equal(target + .25, player.Slider.Value, 2);
        player.Service.Sample(oldSample + 1);
        Render(player.Window);
        Assert.Equal(target + .25, player.Slider.Value, 2);
        Assert.Single(player.Service.Seeks);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReleaseAndRepeatedCaptureLostCommitOnlyOnceAndUnrelatedKeysDoNotSeek(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        IPointer? pointer = null;
        player.Slider.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        player.Click(.65);
        Assert.NotNull(pointer);
        Assert.Single(player.Service.Seeks);
        for (var i = 0; i < 3; i++)
            player.Slider.RaiseEvent(new PointerCaptureLostEventArgs(player.Slider, pointer!));
        player.Press(Key.LeftShift);
        player.Press(Key.A);
        player.Window.KeyRelease(Key.End, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Single(player.Service.Seeks);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureStolenDuringDragCancelsWithoutSeeking(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        IPointer? pointer = null;
        player.Slider.AddHandler(InputElement.PointerPressedEvent, (_, e) => pointer = e.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        player.Window.MouseDown(player.At(.2), MouseButton.Left);
        player.Window.MouseMove(player.At(.8), RawInputModifiers.LeftMouseButton);
        player.Service.Sample(64);
        Assert.NotNull(pointer);
        pointer!.Capture(player.Window);
        Render(player.Window);
        Assert.Equal(64, player.Slider.Value, 2);
        player.Window.MouseUp(player.At(.8), MouseButton.Left);
        Assert.Empty(player.Service.Seeks);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeyboardRepeatKeepsPreviewThroughTicksAndCommitsOnlyOnMatchingKeyUp(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        Assert.True(player.Slider.Focus());
        player.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
        var first = player.Slider.Value;
        player.Service.Sample(90);
        Render(player.Window);
        Assert.Equal(first, player.Slider.Value);
        player.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
        var preview = player.Slider.Value;
        Assert.True(preview > first);
        player.Window.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Empty(player.Service.Seeks);
        player.Window.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
        Assert.Equal(preview, Assert.Single(player.Service.Seeks));
        player.Service.Sample(91);
        Render(player.Window);
        Assert.Equal(preview, player.Slider.Value);
        player.Press(Key.End);
        Assert.Equal(240, player.Service.Seeks[^1]);
        player.Press(Key.Home);
        Assert.Equal(0, player.Service.Seeks[^1]);
        Assert.Equal(3, player.Service.Seeks.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASecondDragSupersedesThePreviousPendingSeekAndClampsOutsideTrack(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        player.Click(.8);
        player.Window.MouseDown(player.At(.3), MouseButton.Left);
        player.Service.Sample(192);
        Render(player.Window);
        Assert.Equal(72, player.Slider.Value, 2);
        player.Window.MouseMove(player.At(-.1), RawInputModifiers.LeftMouseButton);
        Assert.Equal(0, player.Slider.Value);
        player.Window.MouseMove(player.At(1.1), RawInputModifiers.LeftMouseButton);
        Assert.Equal(240, player.Slider.Value);
        player.Window.MouseUp(player.At(.1), MouseButton.Left);
        Assert.Equal(24, player.Service.Seeks[^1], 2);
        player.Service.Sample(192.25);
        Render(player.Window);
        Assert.Equal(24, player.Slider.Value, 2);
        Assert.Equal(2, player.Service.Seeks.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrackChangeWhileDraggingCancelsTheOldGesture(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        player.Window.MouseDown(player.At(.8), MouseButton.Left);
        player.Service.ChangeTrack("next", 12);
        Render(player.Window);
        Assert.Equal(12, player.Slider.Value, 2);
        player.Window.MouseUp(player.At(.8), MouseButton.Left);
        Assert.Empty(player.Service.Seeks);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrackChangeClearsPendingGuardAndDoesNotPostAnObsoleteZeroReset(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        player.Click(.8);
        player.Service.ChangeTrack("next", 0);
        player.Service.Sample(17);
        Render(player.Window);
        Assert.Equal(17, player.Slider.Value, 2);
        Assert.Single(player.Service.Seeks);
        player.Service.Unload();
        Render(player.Window);
        Assert.False(player.Slider.IsEnabled);
        Assert.Equal(1, player.Slider.Maximum);
        Assert.Equal(0, player.Slider.Value);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnloadDuringDragCancelsTheGesture(bool fullPlay)
    {
        using var player = new PlayerFixture(fullPlay);
        player.Window.MouseDown(player.At(.8), MouseButton.Left);
        player.Service.Unload();
        Render(player.Window);
        player.Window.MouseUp(player.At(.8), MouseButton.Left);
        Assert.Empty(player.Service.Seeks);
        Assert.Equal(0, player.Slider.Value);
    }

    [AvaloniaFact]
    public void ExpiredGuardAcceptsActualPlaybackWhenTheEngineRejectsASeek()
    {
        var clock = new ManualClock();
        var slider = new PlaybackSeekSlider(clock)
        {
            Width = 300, Maximum = 240, PlaybackPosition = 60, Classes = { "filledProgress" }
        };
        var seeks = new List<double>();
        slider.SeekRequested += (_, e) => seeks.Add(e.PositionSeconds);
        var window = CreateWindow(slider, 400, 100);
        window.Show();
        try
        {
            Render(window);
            window.MouseDown(At(slider, window, .8), MouseButton.Left);
            window.MouseUp(At(slider, window, .8), MouseButton.Left);
            slider.PlaybackPosition = 61;
            Assert.Equal(192, slider.Value, 2);
            clock.Advance(PlaybackSeekSlider.SeekSettleTimeout + TimeSpan.FromMilliseconds(1));
            slider.PlaybackPosition = 62;
            Assert.Equal(62, slider.Value);
            Assert.Single(seeks);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DetachCancelsPreviewAndPendingSeekBeforeReattachment()
    {
        using var player = new PlayerFixture(false);
        player.Click(.8);
        player.Window.Content = null;
        player.Service.Sample(62);
        player.Window.Content = player.Player;
        Render(player.Window);
        Assert.Equal(62, player.Slider.Value, 2);
        player.Window.MouseDown(player.At(.8), MouseButton.Left);
        player.Window.Content = null;
        player.Window.MouseUp(new Point(10, 10), MouseButton.Left);
        player.Window.Content = player.Player;
        Render(player.Window);
        Assert.Equal(62, player.Slider.Value, 2);
        Assert.Single(player.Service.Seeks);
    }

    [AvaloniaFact]
    public void ReplacingBottomPlayerDataContextCancelsOldTrackPreview()
    {
        using var player = new PlayerFixture(false);
        player.Window.MouseDown(player.At(.8), MouseButton.Left);
        var replacement = new PlaybackStub();
        replacement.Sample(18);
        player.Player.DataContext = new PlaybackViewModel(replacement, new LyricsStub());
        Render(player.Window);
        player.Window.MouseUp(player.At(.8), MouseButton.Left);
        Assert.Equal(18, player.Slider.Value, 2);
        Assert.Empty(player.Service.Seeks);
        Assert.Empty(replacement.Seeks);
        player.Click(.5);
        Assert.Equal(120, Assert.Single(replacement.Seeks), 2);
    }

    [AvaloniaFact]
    public void BackButtonKeepsTransparentSurfaceAndVisibleKeyboardFocus()
    {
        using var player = new PlayerFixture(true);
        var button = player.Player.FindControl<Button>("FullPlayBackButton")!;
        var icon = Assert.IsType<TextBlock>(button.Content);
        var surface = button.GetVisualDescendants().OfType<RoundedSurface>()
            .Single(control => control.Name == "ButtonSurface");
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
        Assert.Equal(new Thickness(0), surface.BorderThickness);
        var point = button.TranslatePoint(new Point(20, 20), player.Window)!.Value;
        player.Window.MouseMove(point);
        Render(player.Window);
        Assert.Equal(.8, icon.Opacity);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
        player.Window.MouseDown(point, MouseButton.Left);
        Render(player.Window);
        Assert.Equal(.6, icon.Opacity);
        Assert.Equal(new Thickness(0), surface.BorderThickness);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(surface.Background).Color);
        // Release outside the button to avoid executing BackButton_Click in a projectless test host.
        player.Window.MouseUp(new Point(1190, 750), MouseButton.Left);
        // MouseDown already focused the button via pointer. Refocusing the same element
        // does not raise GotFocus or change its navigation method in Avalonia.
        Assert.True(player.Slider.Focus(NavigationMethod.Tab));
        Assert.False(button.IsFocused);
        Assert.True(button.Focus(NavigationMethod.Tab));
        Assert.Contains(":focus-visible", button.Classes);
        player.Window.MouseMove(point);
        Render(player.Window);
        Assert.Equal(new Thickness(2), surface.BorderThickness);
        Assert.Equal(Color.Parse("#8AB9FF"), Assert.IsAssignableFrom<ISolidColorBrush>(surface.BorderBrush).Color);
    }

    private sealed class PlayerFixture : IDisposable
    {
        public PlaybackStub Service { get; } = new();
        public PlaybackViewModel ViewModel { get; }
        public Control Player { get; }
        public PlaybackSeekSlider Slider { get; }
        public Window Window { get; }

        public PlayerFixture(bool fullPlay)
        {
            ViewModel = new PlaybackViewModel(Service, new LyricsStub());
            Player = fullPlay ? new FullPlayPage(ViewModel) : new BottomPlayerBar { DataContext = ViewModel };
            Window = CreateWindow(Player, 1200, fullPlay ? 760 : 140);
            Window.Show();
            Render(Window);
            Slider = Player.FindControl<PlaybackSeekSlider>("SeekSlider")!;
            Assert.NotNull(Slider);
            Assert.Equal(60, Slider.Value);
        }

        public Point At(double fraction) => SeekDragRegressionTests.At(Slider, Window, fraction);
        public void Click(double fraction)
        {
            Window.MouseMove(At(fraction));
            Window.MouseDown(At(fraction), MouseButton.Left);
            Window.MouseUp(At(fraction), MouseButton.Left);
        }
        public void Press(Key key)
        {
            Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            Window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        }
        public void Dispose() => Window.Close();
    }

    private static Point At(Control control, Window window, double fraction) =>
        control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window)!.Value;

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

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }

    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; } = NewTrack("seek");
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => .5;
        public double PositionSeconds { get; private set; } = 60;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public List<double> Seeks { get; } = [];
        public event EventHandler? StateChanged;

        // Deliberately asynchronous: the service continues reporting old engine samples.
        // PlaybackViewModel.Seek still publishes its immediate optimistic target.
        public void Seek(double seconds) => Seeks.Add(seconds);
        public void Sample(double seconds) { PositionSeconds = seconds; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void ChangeTrack(string id, double seconds) { CurrentTrack = NewTrack(id); Sample(seconds); }
        public void Unload() { CurrentTrack = null; Sample(0); }
        private static TrackModel NewTrack(string id) =>
            new(id, id + ".flac", "Seek regression", "Artist", "Album", "04:00", null, DurationSeconds: 240);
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
