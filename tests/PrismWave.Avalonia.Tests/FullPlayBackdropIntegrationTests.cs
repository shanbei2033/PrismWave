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
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Views.Player;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Shell;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayBackdropIntegrationTests
{
    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(1280, false)]
    [InlineData(1440, true)]
    [InlineData(1440, false)]
    [InlineData(1600, true)]
    [InlineData(1600, false)]
    [InlineData(1920, true)]
    [InlineData(1920, false)]
    public async Task SharedCoverFlightLandsOnTheLiveFullPlayCoverAcrossWindowLayouts(int width, bool sidebarExpanded)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = Path.Combine(Path.GetTempPath(), "prismwave-cover-flight-" + Guid.NewGuid().ToString("N") + ".png");
        using (var artwork = new SKBitmap(420, 420))
        using (var canvas = new SKCanvas(artwork))
        using (var blue = new SKPaint { Color = SKColors.Blue })
        {
            canvas.Clear(SKColors.Red);
            canvas.DrawRect(210, 0, 210, 420, blue);
            using var data = artwork.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(coverPath);
            data.SaveTo(file);
        }

        var playback = new PlaybackStub(coverPath);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var shellViewModel = new ShellViewModel(
            new MemorySettings(),
            SettingsPageUiTests.Stub<ILibraryService>.Create(),
            viewModel);
        var shell = new ShellPage(shellViewModel,
            route => route == "FullPlay" ? new FullPlayPage(viewModel) : new Panel());
        var callbacks = new Queue<Action<TimeSpan>>();
        var playerReveal = shell.FindControl<AnimatedReveal>("PlayerReveal")!;
        playerReveal.AnimationsEnabledOverride = false;
        var reveal = shell.FindControl<AnimatedReveal>("FullPlayOverlay")!;
        reveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(shell, width);

        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = sidebarExpanded;
            Render(window);
            var dock = shell.FindControl<BottomPlayerBar>("ShellBottomPlayerBar")!;
            for (var attempt = 0; attempt < 100 && dock.Artwork.Artwork is null; attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.NotNull(dock.Artwork.Artwork);

            shellViewModel.Navigate("FullPlay");
            Render(window);
            var page = Assert.IsType<FullPlayPage>(shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            var source = dock.CoverSurface;
            var target = page.CoverSurface;
            var layer = shell.FindControl<SharedCoverLayer>("CoverFlight")!;
            Assert.True(layer.Active);
            for (var attempt = 0; attempt < 100 && page.Artwork.Artwork is null; attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.NotNull(page.Artwork.Artwork);

            Assert.Single(callbacks);
            callbacks.Dequeue()(TimeSpan.Zero);
            Render(window);
            var sourceCenter = source.TranslatePoint(
                new Point(source.Bounds.Width / 2, source.Bounds.Height / 2), window)!.Value;
            var layerCenter = layer.TranslatePoint(new Point(layer.Width / 2, layer.Height / 2), window)!.Value;
            Assert.InRange(((Vector)(layerCenter - sourceCenter)).Length, 0, 1);

            Point targetCenter = default;
            var timestampMilliseconds = 0d;
            for (var frame = 1; frame <= 60 && callbacks.Count > 0; frame++)
            {
                // A one-second dispatcher stall may consume only the bounded recovery
                // step. Later display frames continue the same flight to its endpoint.
                timestampMilliseconds += frame == 20 ? 1000 : 16;
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestampMilliseconds));
                Render(window);
                if (frame == 12)
                {
                    // Force a live destination re-layout during the flight. The next
                    // sampled frame must continue from the retained pose.
                    window.Width = width + 80;
                    Render(window);
                }
                if (frame == 12 && Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    using var image = window.CaptureRenderedFrame();
                    Assert.NotNull(image);
                    image.Save(Path.Combine(folder, $"cover-flight-shell-{width}-{(sidebarExpanded ? "open" : "closed")}.png"));
                }
                if (frame == 36)
                {
                    targetCenter = target.TranslatePoint(
                        new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
                    layerCenter = layer.TranslatePoint(
                        new Point(layer.Width / 2, layer.Height / 2), window)!.Value;
                    Assert.InRange(((Vector)(layerCenter - targetCenter)).Length, 0, 5);
                    Assert.NotNull(layer.Current);
                    Assert.InRange(Math.Abs(layer.Current!.Value.Angle - Math.Tau), 0, .1);
                }
            }

            Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
            Assert.Empty(callbacks);
            Assert.False(layer.Active);
            Assert.Equal(1, source.Opacity);
            Assert.Equal(1, target.Opacity);
            targetCenter = target.TranslatePoint(
                new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            layerCenter = layer.TranslatePoint(
                new Point(layer.Width / 2, layer.Height / 2), window)!.Value;
            Assert.InRange(((Vector)(layerCenter - targetCenter)).Length, 0, 1);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    [AvaloniaFact]
    public async Task QuickCloseAndReopenRetainsTheLiveCoverPoseAndSettlesThroughTheShell()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.Mode = PageMotionMode.Enabled;
        var coverPath = Path.Combine(Path.GetTempPath(), "prismwave-cover-reverse-" + Guid.NewGuid().ToString("N") + ".png");
        using (var artwork = new SKBitmap(420, 420))
        using (var canvas = new SKCanvas(artwork))
        using (var blue = new SKPaint { Color = SKColors.Blue })
        {
            canvas.Clear(SKColors.Red);
            canvas.DrawRect(210, 0, 210, 420, blue);
            using var data = artwork.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(coverPath);
            data.SaveTo(file);
        }

        var playback = new PlaybackStub(coverPath);
        var viewModel = new PlaybackViewModel(playback, new LyricsStub());
        var shellViewModel = new ShellViewModel(
            new MemorySettings(),
            SettingsPageUiTests.Stub<ILibraryService>.Create(),
            viewModel);
        var shell = new ShellPage(shellViewModel,
            route => route == "FullPlay" ? new FullPlayPage(viewModel) : new Panel());
        var callbacks = new Queue<Action<TimeSpan>>();
        shell.FindControl<AnimatedReveal>("PlayerReveal")!.AnimationsEnabledOverride = false;
        var reveal = shell.FindControl<AnimatedReveal>("FullPlayOverlay")!;
        reveal.AnimationFrameSchedulerOverride = callbacks.Enqueue;
        var window = CreateWindow(shell, 1280);

        try
        {
            Render(window);
            var dock = shell.FindControl<BottomPlayerBar>("ShellBottomPlayerBar")!;
            for (var attempt = 0; attempt < 100 && dock.Artwork.Artwork is null; attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.NotNull(dock.Artwork.Artwork);

            shellViewModel.Navigate("FullPlay");
            Render(window);
            var page = Assert.IsType<FullPlayPage>(shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            for (var attempt = 0; attempt < 100 && page.Artwork.Artwork is null; attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.NotNull(page.Artwork.Artwork);
            var layer = shell.FindControl<SharedCoverLayer>("CoverFlight")!;
            Assert.Single(callbacks);
            callbacks.Dequeue()(TimeSpan.Zero);
            Render(window);

            var timestamp = 0d;
            for (var frame = 1; frame <= 12; frame++)
            {
                timestamp += 16;
                Assert.Single(callbacks);
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }
            var beforeClose = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);

            shellViewModel.Navigate("Search");
            Render(window);
            Assert.True(layer.Active);
            DrainPendingFrames(callbacks, TimeSpan.FromMilliseconds(timestamp));
            Render(window);
            for (var frame = 0; frame < 5; frame++)
            {
                timestamp += 16;
                DrainPendingFrames(callbacks, TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }
            var beforeReopen = Assert.IsType<SharedCoverLayer.Pose>(layer.Current);
            Assert.NotEqual(beforeClose, beforeReopen);

            shellViewModel.Navigate("FullPlay");
            Render(window);
            Assert.True(reveal.IsExpanded);
            Assert.Same(page, shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            AssertPoseNear(beforeReopen, layer.Current!.Value);

            DrainPendingFrames(callbacks, TimeSpan.FromMilliseconds(timestamp));
            Render(window);
            AssertPoseNear(beforeReopen, layer.Current!.Value);
            timestamp += 16;
            DrainPendingFrames(callbacks, TimeSpan.FromMilliseconds(timestamp));
            Render(window);
            var continued = layer.Current!.Value;
            Assert.True(
                ((Vector)(continued.Center - beforeReopen.Center)).Length > .001 ||
                Math.Abs(continued.Angle - beforeReopen.Angle) > .001,
                "The reopened FullPlay cover must resume moving on the next display frame.");

            for (var frame = 0; frame < 60 && !reveal.TransitionTask.IsCompleted; frame++)
            {
                timestamp += 16;
                DrainPendingFrames(callbacks, TimeSpan.FromMilliseconds(timestamp));
                Render(window);
            }

            Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
            Assert.Empty(callbacks);
            Assert.False(layer.Active);
            Assert.Equal(1, dock.CoverSurface.Opacity);
            Assert.Equal(1, page.CoverSurface.Opacity);
            var targetCenter = page.CoverSurface.TranslatePoint(
                new Point(page.CoverSurface.Bounds.Width / 2, page.CoverSurface.Bounds.Height / 2), window)!.Value;
            var layerCenter = layer.TranslatePoint(new Point(layer.Width / 2, layer.Height / 2), window)!.Value;
            Assert.InRange(((Vector)(layerCenter - targetCenter)).Length, 0, 1);
        }
        finally
        {
            window.Close();
            File.Delete(coverPath);
        }
    }

    private static void DrainPendingFrames(Queue<Action<TimeSpan>> callbacks, TimeSpan timestamp)
    {
        var pending = callbacks.Count;
        Assert.True(pending > 0, "The active FullPlay reveal must request another frame.");
        while (pending-- > 0) callbacks.Dequeue()(timestamp);
    }

    private static void AssertPoseNear(SharedCoverLayer.Pose expected, SharedCoverLayer.Pose actual)
    {
        Assert.InRange(((Vector)(expected.Center - actual.Center)).Length, 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Side - actual.Side), 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Radius - actual.Radius), 0, 1e-6);
        Assert.InRange(Math.Abs(expected.Angle - actual.Angle), 0, 1e-6);
    }

    [AvaloniaTheory]
    [InlineData(1280)]
    [InlineData(1440)]
    [InlineData(1600)]
    [InlineData(1920)]
    public async Task FullPlayCoverTiltKeepsCenterAndPlaybackScaleInBothSidebarStates(int width)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var path = Path.Combine(Path.GetTempPath(), $"tilt-{Guid.NewGuid():N}.png");
        var nextPath = Path.ChangeExtension(path, "light.png");
        using (var bitmap = new SKBitmap(420, 420))
        using (var canvas = new SKCanvas(bitmap))
        using (var ink = new SKPaint { Color = SKColors.MistyRose, IsAntialias = true })
        {
            canvas.Clear(new SKColor(34, 30, 82));
            canvas.DrawCircle(210, 210, 157, ink);
            ink.Color = SKColors.Coral;
            canvas.DrawCircle(210, 210, 108, ink);
            ink.Color = new SKColor(34, 30, 82);
            canvas.DrawCircle(210, 210, 36, ink);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            data.SaveTo(file);
            canvas.Clear(SKColors.AntiqueWhite);
            using var light = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var nextFile = File.Create(nextPath);
            light.SaveTo(nextFile);
        }
        var playback = new PlaybackStub(path);
        var vm = new PlaybackViewModel(playback, new LyricsStub());
        var shellVm = new ShellViewModel(new MemorySettings(), SettingsPageUiTests.Stub<ILibraryService>.Create(), vm);
        var shell = new ShellPage(shellVm, route => route == "FullPlay" ? new FullPlayPage(vm) : new Panel());
        var window = CreateWindow(shell, width);
        try
        {
            Render(window);
            shellVm.Navigate("FullPlay");
            Render(window);
            var cover = shell.GetVisualDescendants().OfType<CoverTiltPresenter>().Single();
            var image = cover.GetVisualDescendants().OfType<StableCoverImage>().Single();
            var scale = Assert.IsType<ScaleTransform>(Assert.IsType<Border>(cover.Parent).RenderTransform);
            var plate = cover.FindControl<Border>("Plate")!;
            var transform = Assert.IsType<MatrixTransform>(plate.RenderTransform);
            Assert.False(cover.ShadowOnHover);
            Assert.Equal(path, image.SourcePath);
            for (var i = 0; i < 100 && !image.Children.OfType<Image>().Any(c => c.Source != null); i++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.Contains(image.Children.OfType<Image>(), c => c.Source != null);
            Assert.Equal(0.93, scale.ScaleX, 4);
            MotionPreferences.AnimationsEnabled = true;
            foreach (var expanded in new[] { true, false })
            {
                shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
                Render(window);
                // The pause transition retracts the edge by 14.7 DIP under a stationary mouse.
                var p = expanded ? new Point(9, 9) : new Point(398, 398);
                window.MouseMove(cover.TranslatePoint(p, window)!.Value);
                playback.TogglePlayPause();
                var sign = expanded ? -1 : 1;
                for (var i = 0; i < 50; i++)
                {
                    await Task.Delay(10);
                    Render(window);
                    if (sign * transform.Matrix.M13 > 0.000075 && scale.ScaleX == (expanded ? 1 : 0.93)) break;
                }
                Assert.Equal(expanded ? 1 : 0.93, scale.ScaleX, 4);
                Assert.Equal(sign, Math.Sign(transform.Matrix.M13));
                Assert.Equal(sign, Math.Sign(transform.Matrix.M23));
                Assert.Equal(0, plate.BoxShadow.Count);
                var center = new Point(210, 210);
                var delta = plate.TranslatePoint(center, window)!.Value - cover.TranslatePoint(center, window)!.Value;
                Assert.InRange(((Vector)delta).Length, 0, 0.01);
                Assert.True(cover.IsPointerOver);
                if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } folder)
                {
                    Directory.CreateDirectory(folder);
                    using var frame = window.CaptureRenderedFrame()!;
                    frame.Save(Path.Combine(folder, $"cover-tilt-{width}-{expanded}.png"));
                }
                if (expanded)
                {
                    var oldBitmap = image.Children.OfType<Image>().Single().Source;
                    playback.Play(playback.CurrentTrack! with { Id = "light", Path = "light.flac", CoverPath = nextPath });
                    for (var i = 0; i < 80 && (image.Children.Count != 1 || ReferenceEquals(((Image)image.Children[0]).Source, oldBitmap)); i++)
                    {
                        await Task.Delay(10);
                        Render(window);
                    }
                    Assert.Equal(nextPath, image.SourcePath);
                    var newBitmap = Assert.Single(image.Children.OfType<Image>()).Source;
                    Assert.NotNull(newBitmap);
                    Assert.NotSame(oldBitmap, newBitmap);
                    Assert.True(transform.Matrix.M13 < 0 && transform.Matrix.M23 < 0);
                }
            }
        }
        finally
        {
            window.Close();
            File.Delete(path);
            File.Delete(nextPath);
        }
    }

    private sealed class MemorySettings : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new("zh-CN", false, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }

    private static Window CreateWindow(Control content, int width)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = 900, Content = content,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        return window;
    }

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
        var window = CreateWindow(page, width);
        try
        {
            Render(window);
            var background = page.FindControl<FullPlayBackdrop>("FullPlayBackdrop")!;
            Assert.NotNull(background);
            Assert.False(background.IsHitTestVisible);
            Assert.True(page.FindControl<LyricsStage>("LyricsStageHost")!.InactiveLineBlurEnabled);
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
        var window = CreateWindow(overlay, width);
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
        public TrackModel? CurrentTrack { get; private set; } = new("controls-test", "test.flac", "测试歌曲", "歌手", "专辑", "04:00", coverPath, DurationSeconds: 240);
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
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { CurrentTrack = track; StateChanged?.Invoke(this, EventArgs.Empty); }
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
