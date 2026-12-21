using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Home;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Models;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class TrendingFlowBackdropTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "prismwave-trending-flow-" + Guid.NewGuid().ToString("N"));

    public TrendingFlowBackdropTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void MultiCoverPaletteExtraction_AssemblesDistinctContrastSafeColorsEvenForBrightCovers()
    {
        using var whiteYellowCover = CreateSolidBitmap(48, 48, new SKColor(255, 250, 220));
        using var cyanCover = CreateSolidBitmap(48, 48, new SKColor(20, 225, 240));
        using var crimsonCover = CreateSolidBitmap(48, 48, new SKColor(235, 35, 75));
        using var emeraldCover = CreateTwoToneBitmap(48, 48, new SKColor(18, 185, 115), new SKColor(125, 60, 220));

        var coverSwatches = new List<IReadOnlyList<Color>>
        {
            TrendingFlowBackdrop.ExtractCoverSwatches(whiteYellowCover),
            TrendingFlowBackdrop.ExtractCoverSwatches(cyanCover),
            TrendingFlowBackdrop.ExtractCoverSwatches(crimsonCover),
            TrendingFlowBackdrop.ExtractCoverSwatches(emeraldCover)
        };

        Assert.All(coverSwatches, s => Assert.NotEmpty(s));
        Assert.Equal(2, coverSwatches[3].Count);

        var palette = TrendingFlowBackdrop.AssembleFlowPalette(coverSwatches);
        Assert.Equal(TrendingFlowBackdrop.PaletteColorCount, palette.Length);

        // Every single palette color must maintain high contrast (>= 4.5:1) against white text.
        foreach (var color in palette)
        {
            var luminance = TrendingFlowBackdrop.ComputeRelativeLuminance(color);
            var contrastWithWhite = (1.0 + 0.05) / (luminance + 0.05);
            Assert.True(contrastWithWhite >= 4.5, $"Color {color} has luminance {luminance:F3} (contrast {contrastWithWhite:F2}:1 < 4.5:1).");
        }

        // Multi-cover assembly preserves distinct hues across covers (never collapsing to monochrome).
        Assert.True(palette.Distinct().Count() >= 4);
    }

    [Fact]
    public void SkslGpuShader_CompilesUnderM88WithExpectedBindings_AndCpuFallbackRendersDistinctFlowingPixels()
    {
        Assert.True(TrendingFlowGpuShader.IsSupported);
        var effect = TrendingFlowGpuShader.Effect!;
        foreach (var uniform in new[] { "u_size", "u_time", "u_opacity", "u_p0", "u_p1", "u_p2", "u_p3", "u_p4", "u_p5" })
        {
            Assert.Contains(uniform, effect.Uniforms);
        }

        var palette = new[]
        {
            Color.Parse("#1C4868"),
            Color.Parse("#5A2248"),
            Color.Parse("#1E5245"),
            Color.Parse("#2B2654"),
            Color.Parse("#603224"),
            Color.Parse("#1B3B55")
        };

        using var shader = TrendingFlowGpuShader.TryCreateShader(new Rect(0, 0, 180, 60), palette, seconds: 1.75, opacity: 1f);
        Assert.NotNull(shader);

        var vecPalette = palette.Select(c => new System.Numerics.Vector3(c.R / 255f, c.G / 255f, c.B / 255f)).ToArray();
        using var frame = TrendingFlowCpuField.CreateFrame(new Rect(0, 0, 180, 60), vecPalette, seconds: 1.75);

        var info = new SKImageInfo(180, 60, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        Assert.NotNull(surface);
        surface!.Canvas.DrawImage(frame.Image, new SKRect(0, 0, 180, 60));

        using var snapshot = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(snapshot);
        var leftCenter = bitmap.GetPixel(20, 30);
        var rightCenter = bitmap.GetPixel(155, 30);
        Assert.Equal(255, leftCenter.Alpha);
        Assert.Equal(255, rightCenter.Alpha);
        Assert.NotEqual(leftCenter, rightCenter);
    }

    [AvaloniaFact]
    public void PaletteTransition_CrossfadesSmoothlyOver680Milliseconds()
    {
        var originalMode = MotionPreferences.Mode;
        var originalOverride = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(_tempDir, "motion-transition.json");
        try
        {
            MotionPreferences.AnimationsEnabled = true;
            var nowMs = 1000d;
            var backdrop = new TrendingFlowBackdrop
            {
                ElapsedMillisecondsOverride = () => nowMs
            };

            var nextPalette = new[]
            {
                Color.Parse("#1E3C5C"),
                Color.Parse("#23495E"),
                Color.Parse("#1F4B43"),
                Color.Parse("#1D2E4F"),
                Color.Parse("#2E3A5E"),
                Color.Parse("#1A3A48")
            };

            backdrop.ApplyPalette(nextPalette);
            Assert.True(backdrop.IsTransitionActive);
            Assert.Equal(0d, backdrop.ComputeTransitionProgress(out var doneAtStart), 5);
            Assert.False(doneAtStart);

            nowMs = 1340d; // 340ms = midpoint of 680ms smoothstep -> 0.5
            Assert.Equal(0.5d, backdrop.ComputeTransitionProgress(out var doneAtMid), 3);
            Assert.False(doneAtMid);

            nowMs = 1680d; // 680ms -> complete
            Assert.Equal(1d, backdrop.ComputeTransitionProgress(out var doneAtEnd), 5);
            Assert.True(doneAtEnd);
        }
        finally
        {
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalOverride;
        }
    }

    [AvaloniaFact]
    public async Task Lifecycle_PausesWhenHiddenMinimizedDetachedOrAnimationsDisabled_AndRendersCpuFallback()
    {
        var originalMode = MotionPreferences.Mode;
        var originalOverride = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(_tempDir, "motion-lifecycle.json");

        var cover1 = WritePng("cover1.png", new SKColor(22, 130, 210));
        var cover2 = WritePng("cover2.png", new SKColor(210, 55, 110));
        var cover3 = WritePng("cover3.png", new SKColor(35, 175, 120));

        MotionPreferences.AnimationsEnabled = true;
        var nowMs = 1000d;
        Action<TimeSpan>? nextFrame = null;
        var backdrop = new TrendingFlowBackdrop
        {
            CoverOneUrl = cover1,
            CoverTwoUrl = cover2,
            CoverThreeUrl = cover3,
            ElapsedMillisecondsOverride = () => nowMs,
            AnimationFrameSchedulerOverride = cb => nextFrame = cb
        };
        var host = new Border { Child = backdrop };
        var window = new Window { Width = 780, Height = 260, Content = host };
        window.Show();
        try
        {
            await Until(window, () => backdrop.HasExtractedCoverPalette && backdrop.HasCachedFrame);
            Assert.True(backdrop.IsAnimationRunning);
            Assert.False(backdrop.LastFrameBuiltOnUiThread);

            // Finish 680ms transition deterministically then verify 30 Hz steady throttling (33ms).
            nowMs += 720d;
            nextFrame?.Invoke(TimeSpan.FromMilliseconds(1000));
            Render(window);
            await Until(window, () => !backdrop.IsTransitionActive);
            var framesAtSteady = backdrop.FramesBuilt;
            nextFrame?.Invoke(TimeSpan.FromMilliseconds(1010)); // < 33ms -> skipped
            Render(window);
            Assert.Equal(framesAtSteady, backdrop.FramesBuilt);

            nextFrame?.Invoke(TimeSpan.FromMilliseconds(1040)); // >= 33ms -> builds frame
            await Until(window, () => backdrop.FramesBuilt > framesAtSteady);

            // Headless CPU fallback renders without throwing.
            using var renderedFrame = window.CaptureRenderedFrame();
            Assert.NotNull(renderedFrame);

            // MotionPreferences.AnimationsEnabled == false pauses animation cleanly.
            MotionPreferences.AnimationsEnabled = false;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);

            // Re-enabling resumes animation.
            MotionPreferences.AnimationsEnabled = true;
            Render(window);
            Assert.True(backdrop.IsAnimationRunning);

            // Hidden ancestor pauses animation.
            host.IsVisible = false;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);
            host.IsVisible = true;
            Render(window);
            Assert.True(backdrop.IsAnimationRunning);

            // Occluded ancestor (Opacity == 0, matching ShellPage.SetUnderlyingShellOccluded) pauses & resumes animation.
            host.Opacity = 0;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);
            host.Opacity = 1;
            Render(window);
            Assert.True(backdrop.IsAnimationRunning);

            // Disabling animations mid-crossfade settles CPU fallback onto the target palette rather than freezing half-blended.
            var snapPalette = new[]
            {
                Color.Parse("#1F4C3A"),
                Color.Parse("#1D3E5A"),
                Color.Parse("#4C2042"),
                Color.Parse("#224438"),
                Color.Parse("#233354"),
                Color.Parse("#452236")
            };
            backdrop.ApplyPalette(snapPalette);
            Assert.True(backdrop.IsTransitionActive);
            var framesBeforeSnap = backdrop.FramesBuilt;
            MotionPreferences.AnimationsEnabled = false;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);
            Assert.False(backdrop.IsTransitionActive);
            await Until(window, () => backdrop.FramesBuilt > framesBeforeSnap);
            MotionPreferences.AnimationsEnabled = true;
            Render(window);
            Assert.True(backdrop.IsAnimationRunning);

            // Minimized window pauses animation.
            window.WindowState = WindowState.Minimized;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);
            window.WindowState = WindowState.Normal;
            Render(window);
            Assert.True(backdrop.IsAnimationRunning);

            // Detaching stops animation and releases cached frame cleanly.
            host.Child = null;
            Render(window);
            Assert.False(backdrop.IsAnimationRunning);
            Assert.False(backdrop.HasCachedFrame);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalOverride;
        }
    }

    [AvaloniaFact]
    public async Task TrendingBanner_BindsFourCoverSlotsToFlowBackdropAndUsesTranslucentGlassButton()
    {
        var originalMode = MotionPreferences.Mode;
        var originalOverride = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(_tempDir, "motion-banner.json");

        var c1 = WritePng("b1.png", new SKColor(30, 120, 220));
        var c2 = WritePng("b2.png", new SKColor(220, 60, 120));
        var c3 = WritePng("b3.png", new SKColor(35, 180, 130));
        var c4 = WritePng("b4.png", new SKColor(215, 140, 35));

        var tracks = new ObservableCollection<HomeTrackModel>
        {
            new("Song 1", "Artist 1", "Album 1", "03:20", "netease", c1),
            new("Song 2", "Artist 2", "Album 2", "03:30", "qq", c2),
            new("Song 3", "Artist 3", "Album 3", "03:40", "kuwo", c3),
            new("Song 4", "Artist 4", "Album 4", "03:50", "kugou", c4)
        };

        MotionPreferences.AnimationsEnabled = false; // Static gradient still renders & extracts covers.
        var banner = new TrendingBanner
        {
            Title = "今日趋势",
            Subtitle = "4 tracks",
            Tracks = tracks
        };
        var window = new Window { Width = 860, Height = 300, Content = banner };
        window.Show();
        try
        {
            Render(window);
            Assert.Equal(c1, banner.Backdrop.CoverOneUrl);
            Assert.Equal(c2, banner.Backdrop.CoverTwoUrl);
            Assert.Equal(c3, banner.Backdrop.CoverThreeUrl);
            Assert.Equal(c4, banner.Backdrop.CoverFourUrl);

            Assert.Contains("trendingGlass", banner.ChartButton.Classes);
            var glassBg = Assert.IsAssignableFrom<ISolidColorBrush>(banner.ChartButton.Background);
            Assert.Equal(Color.Parse("#28FFFFFF"), glassBg.Color);
            var glassBorder = Assert.IsAssignableFrom<ISolidColorBrush>(banner.ChartButton.BorderBrush);
            Assert.Equal(Color.Parse("#38FFFFFF"), glassBorder.Color);

            await Until(window, () => banner.Backdrop.HasExtractedCoverPalette && banner.Backdrop.HasCachedFrame);
            Assert.False(banner.Backdrop.IsAnimationRunning);

            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalOverride;
        }
    }

    private string WritePng(string fileName, SKColor color)
    {
        var path = Path.Combine(_tempDir, fileName);
        using var bmp = CreateSolidBitmap(48, 48, color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    private static SKBitmap CreateSolidBitmap(int width, int height, SKColor color)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(color);
        return bitmap;
    }

    private static SKBitmap CreateTwoToneBitmap(int width, int height, SKColor left, SKColor right)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, x < width / 2 ? left : right);
            }
        }

        return bitmap;
    }

    private static async Task Until(Window window, Func<bool> ready)
    {
        for (var i = 0; i < 120 && !ready(); i++)
        {
            await Task.Delay(20);
            Render(window);
        }

        Assert.True(ready());
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
