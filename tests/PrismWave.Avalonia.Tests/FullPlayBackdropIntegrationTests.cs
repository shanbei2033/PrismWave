using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayBackdropIntegrationTests
{
    [AvaloniaTheory]
    [InlineData(1280)]
    [InlineData(1440)]
    [InlineData(1600)]
    [InlineData(1920)]
    public async Task FullPlayBindsCoverAndKeepsBackgroundBehindControlsAtAllWindowWidths(int width)
    {
        var coverPath = Path.Combine(Path.GetTempPath(), "prismwave-backdrop-" + Guid.NewGuid() + ".png");
        using (var artwork = new SKBitmap(128, 128))
        using (var canvas = new SKCanvas(artwork))
        using (var paint = new SKPaint())
        {
            canvas.Clear(new SKColor(210, 85, 42));
            paint.Color = new SKColor(44, 102, 188);
            canvas.DrawRect(64, 0, 64, 128, paint);
            using var data = artwork.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(coverPath);
            data.SaveTo(file);
        }
        var vm = new PlaybackViewModel(new PlaybackStub(coverPath), new LyricsStub());
        var page = new FullPlayPage(vm);
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = 900, Content = page,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        try
        {
            Render(window);
            var background = page.FindControl<FullPlayBackdrop>("FullPlayBackdrop")!;
            Assert.NotNull(background);
            Assert.False(background.IsHitTestVisible);
            Assert.False(page.FindControl<LyricsStage>("LyricsStageHost")!.InactiveLineBlurEnabled);
            Assert.Equal(vm.CurrentCoverPath, background.SourcePath);
            Assert.Equal(page.Bounds.Size, background.Bounds.Size);
            var parent = Assert.IsAssignableFrom<Panel>(background.Parent);
            Assert.Same(background, parent.Children[0]);
            var play = page.FindControl<Button>("PlayPauseButton")!;
            Assert.True(play.IsEffectivelyVisible);
            var origin = play.TranslatePoint(default, page)!.Value;
            Assert.InRange(origin.X, 0, page.Bounds.Width - play.Bounds.Width);
            Assert.InRange(origin.Y, 0, page.Bounds.Height - play.Bounds.Height);
            // Let the asynchronous background preparation and first crossfade settle.
            for (var attempt = 0; attempt < 80 && !background.IsArtworkLoaded; attempt++)
            {
                await Task.Delay(20);
                Render(window);
            }
            Assert.True(background.IsArtworkLoaded);
            await Task.Delay(700);
            Render(window);
            if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(output, $"fullplay-background-{width}.png"));
            }
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    [AvaloniaTheory]
    [InlineData(980)]
    [InlineData(1440)]
    public async Task ActualFullPlayPageRetainsItsBackgroundAndControlsThroughTheExit(int width)
    {
        var folder = Path.Combine(Path.GetTempPath(), "prismwave-page-exit-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var originalMode = MotionPreferences.Mode;
        var originalPath = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(folder, "motion.json");
        MotionPreferences.AnimationsEnabled = false;
        var coverPath = Path.Combine(folder, "cover.png");
        using (var artwork = new SKBitmap(96, 96))
        {
            artwork.Erase(SKColors.Coral);
            using var data = artwork.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(coverPath);
            data.SaveTo(file);
        }
        var page = new FullPlayPage(new PlaybackViewModel(new PlaybackStub(coverPath), new LyricsStub()));
        var host = new PageTransitionHost();
        var callbacks = new Queue<Action<TimeSpan>>();
        var overlay = new AnimatedReveal { Child = host, ExitDuration = TimeSpan.FromMilliseconds(280),
            AnimationsEnabledOverride = false, AnimationFrameSchedulerOverride = callbacks.Enqueue };
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = 900, Content = overlay,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        try
        {
            PrismWave.Avalonia.Views.Shell.ShellPage.ShowImmersive(overlay, host, page);
            Render(window);
            var backdrop = page.FindControl<FullPlayBackdrop>("FullPlayBackdrop")!;
            for (var i = 0; i < 150 && (!backdrop.HasCachedFrame || backdrop.PendingFrameCount != 0); i++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.True(backdrop.HasCachedFrame);
            // Include the real lyric layout and controls in the exit rather than
            // validating only a stand-alone backdrop control.
            await Task.Delay(400);
            Render(window);
            overlay.AnimationsEnabledOverride = true;
            var exit = PrismWave.Avalonia.Views.Shell.ShellPage.HideFullPlayAsync(overlay, host);
            SKColor baseline = default;
            var matte = Assert.IsType<SolidColorBrush>(Assert.IsType<Grid>(page.Content).Background).Color;
            for (var elapsed = 0; elapsed <= 280; elapsed += 10)
            {
                Assert.Single(callbacks);
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(elapsed));
                Render(window);
                if (elapsed is not (0 or 80 or 140 or 200 or 260 or 280)) continue;
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                using var encoded = new MemoryStream();
                frame.Save(encoded);
                encoded.Position = 0;
                using var pixels = SKBitmap.Decode(encoded);
                var pixel = pixels.GetPixel(width - 20, 130);
                if (elapsed == 0) baseline = pixel;
                // Avalonia applies opacity to each overlapping draw: the page matte
                // also contributes behind the translucent custom background.
                var alpha = overlay.Opacity;
                Assert.InRange(Math.Abs(pixel.Red - (baseline.Red + matte.R * (1 - alpha)) * alpha), 0, 3);
                Assert.InRange(Math.Abs(pixel.Green - (baseline.Green + matte.G * (1 - alpha)) * alpha), 0, 3);
                Assert.InRange(Math.Abs(pixel.Blue - (baseline.Blue + matte.B * (1 - alpha)) * alpha), 0, 3);
                if (elapsed < 280)
                {
                    Assert.True(overlay.IsVisible);
                    Assert.Same(page, host.Content);
                    Assert.NotNull(page.Parent);
                    Assert.False(exit.IsCompleted);
                }
                if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } evidence)
                {
                    Directory.CreateDirectory(evidence);
                    frame.Save(Path.Combine(evidence, $"fullplay-exit-{width}-{elapsed:000}ms.png"));
                }
            }
            await exit.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(overlay.IsVisible);
            Assert.Null(host.Content);
            Assert.Null(page.Parent);
            Assert.Empty(callbacks);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalPath;
            Directory.Delete(folder, true);
        }
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
    private sealed class PlaybackStub(string coverPath) : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; } = new("controls-test", "test.flac", "测试歌曲", "歌手", "专辑", "04:00", coverPath, DurationSeconds: 240);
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
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) => Task.FromResult(new LyricsDocumentModel([
            new LyricLineModel(0, "00:00", "风穿过城市的夜色"),
            new LyricLineModel(30, "00:30", "把这首歌慢慢唱给你"),
            new LyricLineModel(60, "01:00", "此刻的旋律如此清晰"),
            new LyricLineModel(90, "01:30", "下一句仍在等你聆听"),
            new LyricLineModel(120, "02:00", "让色彩随音乐轻轻流动")], "local", "fixture", true));
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }
}
