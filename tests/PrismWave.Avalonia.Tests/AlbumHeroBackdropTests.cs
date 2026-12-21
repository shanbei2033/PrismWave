using Avalonia;
using Avalonia.Controls;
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
using PrismWave.Avalonia.Views.Home;
using PrismWave.Avalonia.Views.Library;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Home;
using PrismWave_WinUI.ViewModels.Library;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class AlbumHeroBackdropTests
{
    private static readonly SKColor PrismBackground = new(0x17, 0x17, 0x1B, 0xFF);

    [Fact]
    public void FocusY_DefaultsToCentered050_AndRendersCenterBandOfArtwork()
    {
        var backdrop = new AlbumHeroBackdrop();
        Assert.Equal(0.50, backdrop.FocusY, precision: 4);

        // Verify ComputeCoverCrop centers vertically when focusY = 0.50.
        var bounds = new SKRect(0, 0, 800, 360);
        var crop = AlbumHeroBackdrop.ComputeCoverCrop(bounds, 600, 600, (float)backdrop.FocusY);
        Assert.Equal(bounds.MidY, crop.MidY, precision: 2);

        // Synthetic cover: dark navy top (0..25%), vivid emerald center (25..75%), deep crimson bottom (75..100%).
        using var bandedCover = CreateThreeBandCover(
            600,
            600,
            top: new SKColor(20, 26, 48),
            center: new SKColor(32, 210, 122),
            bottom: new SKColor(188, 32, 56));
        var tiers = AlbumHeroBackdrop.BuildArtworkTiers(bandedCover);
        try
        {
            using var rendered = RenderHero(800, 360, tiers, PrismBackground, (float)backdrop.FocusY);

            // Sharp visible upper hero region must show the vivid emerald CENTER band, not the dark navy top edge.
            var upperCenterPixel = rendered.GetPixel(400, 75);
            var midUpperPixel = rendered.GetPixel(400, 120);

            Assert.True(upperCenterPixel.Green > upperCenterPixel.Red + 80 &&
                        upperCenterPixel.Green > upperCenterPixel.Blue + 40,
                $"Expected centered emerald band at y=75, got {upperCenterPixel}.");
            Assert.True(midUpperPixel.Green > midUpperPixel.Red + 80 &&
                        midUpperPixel.Green > midUpperPixel.Blue + 40,
                $"Expected centered emerald band at y=120, got {midUpperPixel}.");
        }
        finally
        {
            tiers.Release();
        }
    }

    [Fact]
    public void BuildArtworkTiers_ProducesThreeProgressiveBlurTiersLuminanceAndDisposesCleanly()
    {
        using var cover = CreateHighFrequencyCover(512, 512, new SKColor(225, 58, 92), new SKColor(34, 118, 224));

        var tiers = AlbumHeroBackdrop.BuildArtworkTiers(cover);
        try
        {
            Assert.False(tiers.IsDisposed);
            Assert.Equal(512, tiers.Sharp.Width);
            Assert.Equal(512, tiers.Sharp.Height);
            Assert.InRange(tiers.BlurMid.Width, 1, 320);
            Assert.InRange(tiers.BlurDeep.Width, 1, 192);
            Assert.InRange(tiers.BlurWash.Width, 1, 144);
            Assert.InRange(tiers.AverageLuminance, 0.12f, 0.50f);
            Assert.True(tiers.EffectiveLuminance >= tiers.AverageLuminance);

            var sharpEnergy = MeasureHorizontalContrast(tiers.Sharp);
            var midEnergy = MeasureHorizontalContrast(tiers.BlurMid);
            var deepEnergy = MeasureHorizontalContrast(tiers.BlurDeep);
            var washEnergy = MeasureHorizontalContrast(tiers.BlurWash);

            Assert.True(sharpEnergy > midEnergy, $"Expected Sharp ({sharpEnergy:F2}) > BlurMid ({midEnergy:F2}).");
            Assert.True(midEnergy > deepEnergy, $"Expected BlurMid ({midEnergy:F2}) > BlurDeep ({deepEnergy:F2}).");
            Assert.True(deepEnergy > washEnergy, $"Expected BlurDeep ({deepEnergy:F2}) > BlurWash ({washEnergy:F2}).");

            // Dominant tint stays rich yet dark enough not to wash out hero typography.
            tiers.DominantTint.ToHsl(out _, out _, out var tintLightness);
            Assert.InRange(tintLightness, 10f, 26f);
        }
        finally
        {
            tiers.Release();
        }

        Assert.True(tiers.IsDisposed);
    }

    [Fact]
    public void RenderToCanvas_KeepsTopSharp_BlursLowerRegion_AndFadesSeamlesslyIntoBaseColor()
    {
        using var cover = CreateHighFrequencyCover(640, 640, new SKColor(240, 82, 110), new SKColor(42, 180, 232));
        var tiers = AlbumHeroBackdrop.BuildArtworkTiers(cover);
        try
        {
            using var output = RenderHero(800, 360, tiers, PrismBackground, 0.50f);

            var topContrast = MeasureBandHorizontalContrast(output, 35, 100);
            var midBlurContrast = MeasureBandHorizontalContrast(output, 215, 255);
            Assert.True(topContrast > 12.0, $"Expected sharp upper cover RMS edge contrast > 12, got {topContrast:F2}.");
            Assert.True(midBlurContrast < topContrast * 0.35,
                $"Expected progressive blur contrast ({midBlurContrast:F2}) << sharp top ({topContrast:F2}).");

            // Bottom row must merge seamlessly into PrismBackgroundBrush (#17171B) with zero hard seam.
            for (var x = 0; x < output.Width; x += 25)
            {
                var bottomPixel = output.GetPixel(x, output.Height - 1);
                AssertColorClose(PrismBackground, bottomPixel, tolerance: 2);

                var nearBottomPixel = output.GetPixel(x, output.Height - 10);
                AssertColorClose(PrismBackground, nearBottomPixel, tolerance: 12);
            }
        }
        finally
        {
            tiers.Release();
        }
    }

    [Fact]
    public void RenderToCanvas_PureWhiteCover_PreservesWcagContrastForWhiteHeroText()
    {
        using var whiteCover = CreateSolidCover(512, 512, SKColors.White);
        var tiers = AlbumHeroBackdrop.BuildArtworkTiers(whiteCover);
        try
        {
            Assert.True(tiers.AverageLuminance > 0.95f);

            using var output = RenderHero(800, 360, tiers, PrismBackground, 0.50f);
            var whiteText = new SKColor(0xF7, 0xF7, 0xFA, 0xFF);

            var titleZonePixel = output.GetPixel(400, (int)(360 * 0.72));
            var artistZonePixel = output.GetPixel(400, (int)(360 * 0.84));
            var titleContrast = ComputeWcagContrast(whiteText, titleZonePixel);
            var artistContrast = ComputeWcagContrast(whiteText, artistZonePixel);

            Assert.True(titleContrast >= 4.5, $"Expected WCAG AA >= 4.5 in title zone over pure white cover, got {titleContrast:F2}.");
            Assert.True(artistContrast >= 7.0, $"Expected WCAG AAA >= 7.0 in artist zone over pure white cover, got {artistContrast:F2}.");

            var bottomPixel = output.GetPixel(400, output.Height - 1);
            AssertColorClose(PrismBackground, bottomPixel, tolerance: 2);
        }
        finally
        {
            tiers.Release();
        }
    }

    [Fact]
    public void RenderToCanvas_SplitDarkTopWhiteBottomCover_PreservesWcagContrastInHeroTextZone()
    {
        using var splitCover = CreateVerticalSplitCover(512, 512, SKColors.Black, SKColors.White, splitRatio: 0.65f);
        var tiers = AlbumHeroBackdrop.BuildArtworkTiers(splitCover);
        try
        {
            // Mean luminance is modest (~0.35), while P90 blurWash luminance detects the bright lower half.
            Assert.True(tiers.AverageLuminance < 0.45f, $"Expected modest average luminance, got {tiers.AverageLuminance:F2}.");
            Assert.True(tiers.EffectiveLuminance > 0.75f, $"Expected elevated P90 effective luminance, got {tiers.EffectiveLuminance:F2}.");

            using var output = RenderHero(800, 360, tiers, PrismBackground, 0.50f);
            var whiteText = new SKColor(0xF7, 0xF7, 0xFA, 0xFF);

            foreach (var y in new[] { (int)(360 * 0.72), (int)(360 * 0.84) })
            {
                var pixel = output.GetPixel(400, y);
                var contrast = ComputeWcagContrast(whiteText, pixel);
                Assert.True(contrast >= 4.5, $"Expected WCAG AA >= 4.5 at y={y} on split black/white cover, got {contrast:F2}.");
            }

            AssertColorClose(PrismBackground, output.GetPixel(400, output.Height - 1), tolerance: 2);
        }
        finally
        {
            tiers.Release();
        }
    }

    [Fact]
    public void RenderToCanvas_NullArtwork_RendersSmoothAmbientFallbackWithoutSeam()
    {
        using var output = RenderHero(800, 360, tiers: null, PrismBackground, 0.50f);

        var topPixel = output.GetPixel(400, 12);
        var bottomPixel = output.GetPixel(400, output.Height - 1);

        Assert.True(topPixel.Red >= PrismBackground.Red && topPixel.Blue >= PrismBackground.Blue);
        AssertColorClose(PrismBackground, bottomPixel, tolerance: 2);
    }

    [AvaloniaFact]
    public async Task BackdropLifecycle_LoadsCover_DisposesOldTiersOnSwap_AndReleasesOnDetach()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PrismWave.AlbumHeroTests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var firstCover = Path.Combine(tempDir, "cover-a.png");
        var secondCover = Path.Combine(tempDir, "cover-b.png");
        try
        {
            SavePng(firstCover, CreateHighFrequencyCover(256, 256, new SKColor(220, 70, 90), new SKColor(40, 90, 210)));
            SavePng(secondCover, CreateHighFrequencyCover(256, 256, new SKColor(40, 190, 130), new SKColor(20, 60, 110)));

            var backdrop = new AlbumHeroBackdrop { SourcePath = firstCover, Height = 360 };
            var window = CreateStyledWindow(backdrop, 900, 420);
            try
            {
                await UntilAsync(window, () => backdrop.IsArtworkLoaded);
                Assert.True(backdrop.HasActiveTiers);
                Assert.Equal(3, backdrop.BlurTierCount);
                Assert.Equal(Color.Parse("#17171B"), backdrop.ResolvedBaseColor);

                var firstTiers = backdrop.CurrentTiers;
                Assert.NotNull(firstTiers);

                backdrop.SourcePath = secondCover;
                await UntilAsync(window, () => backdrop.CurrentTiers is not null && !ReferenceEquals(backdrop.CurrentTiers, firstTiers));
                Assert.True(firstTiers!.IsDisposed);

                var secondTiers = backdrop.CurrentTiers!;
                Assert.False(secondTiers.IsDisposed);

                window.Content = null;
                Render(window);

                Assert.False(backdrop.IsArtworkLoaded);
                Assert.False(backdrop.HasActiveTiers);
                Assert.Equal(0, backdrop.BlurTierCount);
                Assert.True(secondTiers.IsDisposed);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task BackdropLifecycle_RapidSwitchABA_CancelsInFlightBAndKeepsA()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "PrismWave.AlbumHeroABA." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var coverA = Path.Combine(tempDir, "cover-a.png");
        var coverB = Path.Combine(tempDir, "cover-b.png");
        try
        {
            SavePng(coverA, CreateHighFrequencyCover(320, 320, new SKColor(220, 50, 70), new SKColor(180, 30, 60)));
            SavePng(coverB, CreateHighFrequencyCover(320, 320, new SKColor(30, 200, 120), new SKColor(20, 150, 90)));

            var backdrop = new AlbumHeroBackdrop { SourcePath = coverA, Height = 360 };
            var window = CreateStyledWindow(backdrop, 900, 420);
            try
            {
                await UntilAsync(window, () => backdrop.IsArtworkLoaded);
                var tiersA = backdrop.CurrentTiers!;
                var tintA = backdrop.DominantTintColor;

                // Rapid A -> B -> A switch before B finishes decoding/blurring off-thread.
                backdrop.SourcePath = coverB;
                backdrop.SourcePath = coverA;

                for (var i = 0; i < 10; i++)
                {
                    Render(window);
                    await Task.Delay(25);
                }

                Assert.Same(tiersA, backdrop.CurrentTiers);
                Assert.False(tiersA.IsDisposed);
                Assert.Equal(coverA, backdrop.LoadedSource);
                Assert.Equal(tintA, backdrop.DominantTintColor);
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task OnlineAlbumDetailPage_UsesCleanStyleAHero_CenteredFocus_NumberedRows_AndZeroRowThumbnails()
    {
        var playback = new RecordingPlaybackService();
        var initialTracks = new[]
        {
            new HomeTrackModel("Opening Light", "Prism Ensemble", "Midnight Mirage", "03:12", "netease", "https://example.invalid/t1.jpg", ProviderTrackId: "t1"),
            new HomeTrackModel("Glass Horizon", "Prism Ensemble", "Midnight Mirage", "04:05", "netease", "https://example.invalid/t2.jpg", ProviderTrackId: "t2"),
            new HomeTrackModel("Velvet Echo", "Prism Ensemble", "Midnight Mirage", "03:48", "netease", "https://example.invalid/t3.jpg", ProviderTrackId: "t3")
        };
        var album = new AlbumModel("alb-1", "Midnight Mirage", "Prism Ensemble", initialTracks.Length, "https://example.invalid/cover.jpg");
        var homeVm = new HomeViewModel(new StubOnlineHomeService(album, initialTracks), playback);
        await homeVm.SelectAlbumCommand.ExecuteAsync(album);

        var page = new AlbumDetailPage(homeVm);
        var window = CreateStyledWindow(page, 1000, 700);
        try
        {
            // Clean single Style-A hero backdrop (no full-page PageAmbientBackdrop) with centered FocusY = 0.50.
            var hero = Assert.Single(page.GetVisualDescendants().OfType<AlbumHeroBackdrop>());
            Assert.Equal("https://example.invalid/cover.jpg", hero.SourcePath);
            Assert.Equal(0.50, hero.FocusY, precision: 4);
            Assert.Null(page.FindControl<AlbumHeroBackdrop>("PageAmbientBackdrop"));
            Assert.Null(page.FindControl<Border>("HeroTracklistDivider"));

            var backButton = page.FindControl<Button>("BackButton");
            Assert.NotNull(backButton);
            Assert.Contains("heroBack", backButton!.Classes);

            // Dynamically adding a 4th track updates the indexed list and metadata live.
            homeVm.SelectedAlbumTracks.Add(new HomeTrackModel("Afterglow", "Prism Ensemble", "Midnight Mirage", "05:01", "netease", "https://example.invalid/t4.jpg", ProviderTrackId: "t4"));
            Render(window);

            var list = page.FindControl<ListBox>("TracksList")!;
            Assert.DoesNotContain("immersiveTracks", list.Classes);
            Assert.Equal(4, list.ItemCount);

            // Online album tracklist must NOT repeat per-row StableCoverImage thumbnails or custom row dividers.
            Assert.Empty(list.GetVisualDescendants().OfType<StableCoverImage>());
            Assert.DoesNotContain(list.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("rowDivider"));

            var rowLabels = Enumerable.Range(0, 4)
                .Select(i => ((Control)list.ContainerFromIndex(i)!).GetVisualDescendants().OfType<TextBlock>().First().Text ?? string.Empty)
                .ToArray();
            Assert.Equal(new[] { "01", "02", "03", "04" }, rowLabels);

            var metadata = page.FindControl<TextBlock>("AlbumMetadataText")!;
            Assert.True(metadata.IsVisible);
            Assert.Contains("4", metadata.Text);
            Assert.Contains("netease", metadata.Text);

            // Left-clicking row index 2 plays the whole 4-track album queue starting at track 3.
            ClickRow(window, (Control)list.ContainerFromIndex(2)!);
            Assert.Equal("Velvet Echo", playback.LastPlayed?.Title);
            Assert.Equal(4, playback.LastQueue.Count);
            Assert.Equal("Velvet Echo", playback.LastQueue[2].Title);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void LocalAlbumDetailPage_UsesCleanStyleAHero_CenteredFocus_AndNativeTracklist()
    {
        var tracks = new[]
        {
            new TrackModel("loc-1", "C:\\Music\\a.flac", "Track One", "Local Artist", "Local Album", "03:20", "C:\\Music\\cover.jpg", IsFavorite: true),
            new TrackModel("loc-2", "C:\\Music\\b.flac", "Track Two", "Local Artist", "Local Album", "04:10", "C:\\Music\\cover.jpg"),
            new TrackModel("loc-3", "C:\\Music\\c.flac", "Track Three", "Local Artist", "Local Album", "02:55", "C:\\Music\\cover.jpg")
        };
        var library = new StubLibraryService(tracks);
        var playback = new RecordingPlaybackService();
        var albumsVm = new AlbumsViewModel(library, playback);
        albumsVm.SelectAlbumCommand.Execute(library.Albums[0]);

        var page = new LocalAlbumDetailPage(albumsVm);
        var window = CreateStyledWindow(page, 1000, 700);
        try
        {
            var hero = Assert.Single(page.GetVisualDescendants().OfType<AlbumHeroBackdrop>());
            Assert.Equal("C:\\Music\\cover.jpg", hero.SourcePath);
            Assert.Equal(0.50, hero.FocusY, precision: 4);
            Assert.Null(page.FindControl<AlbumHeroBackdrop>("PageAmbientBackdrop"));
            Assert.Null(page.FindControl<Border>("HeroTracklistDivider"));

            var backButton = page.FindControl<Button>("BackButton");
            Assert.NotNull(backButton);
            Assert.Contains("heroBack", backButton!.Classes);

            var list = page.FindControl<ListBox>("AlbumTracksList")!;
            Assert.DoesNotContain("immersiveTracks", list.Classes);
            Assert.Equal(3, list.ItemCount);
            Assert.Empty(list.GetVisualDescendants().OfType<StableCoverImage>());
            Assert.DoesNotContain(list.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("rowDivider"));

            var row = (Control)list.ContainerFromIndex(1)!;
            Assert.Single(row.GetVisualDescendants().OfType<Button>());
            var texts = row.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Equal("02", texts[0].Text);
            Assert.Equal("Track Two", texts[1].Text);
        }
        finally
        {
            window.Close();
        }
    }

    private static SKBitmap CreateHighFrequencyCover(int width, int height, SKColor a, SKColor b)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var stripe = (x / 32) % 2 == 0;
                bitmap.SetPixel(x, y, stripe ? a : b);
            }
        }

        return bitmap;
    }

    private static SKBitmap CreateThreeBandCover(int width, int height, SKColor top, SKColor center, SKColor bottom)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var topEnd = height / 4;
        var bottomStart = (height * 3) / 4;
        for (var y = 0; y < height; y++)
        {
            var color = y < topEnd ? top : (y < bottomStart ? center : bottom);
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color);
            }
        }

        return bitmap;
    }

    private static SKBitmap CreateVerticalSplitCover(int width, int height, SKColor top, SKColor bottom, float splitRatio)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var splitY = Math.Clamp((int)(height * splitRatio), 1, height - 1);
        for (var y = 0; y < height; y++)
        {
            var color = y < splitY ? top : bottom;
            for (var x = 0; x < width; x++)
            {
                bitmap.SetPixel(x, y, color);
            }
        }

        return bitmap;
    }

    private static SKBitmap CreateSolidCover(int width, int height, SKColor color)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(color);
        return bitmap;
    }

    private static void SavePng(string path, SKBitmap bitmap)
    {
        using (bitmap)
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var file = File.Create(path))
        {
            data.SaveTo(file);
        }
    }

    private static SKBitmap RenderHero(
        int width,
        int height,
        AlbumHeroBackdrop.HeroArtworkTiers? tiers,
        SKColor baseColor,
        float focusY)
    {
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        AlbumHeroBackdrop.RenderToCanvas(canvas, new SKRect(0, 0, width, height), tiers, baseColor, focusY);
        canvas.Flush();
        return bitmap;
    }

    private static double MeasureHorizontalContrast(SKImage image)
    {
        using var bitmap = SKBitmap.FromImage(image);
        return MeasureBandHorizontalContrast(bitmap, 0, bitmap.Height - 1);
    }

    private static double MeasureBandHorizontalContrast(SKBitmap bitmap, int yStart, int yEnd)
    {
        double sumSq = 0;
        var count = 0;
        var minY = Math.Clamp(yStart, 0, bitmap.Height - 1);
        var maxY = Math.Clamp(yEnd, minY, bitmap.Height - 1);

        for (var y = minY; y <= maxY; y += 2)
        {
            for (var x = 1; x < bitmap.Width; x++)
            {
                var left = bitmap.GetPixel(x - 1, y);
                var right = bitmap.GetPixel(x, y);
                double dr = right.Red - left.Red;
                double dg = right.Green - left.Green;
                double db = right.Blue - left.Blue;
                sumSq += (dr * dr + dg * dg + db * db) / 3.0;
                count++;
            }
        }

        return count == 0 ? 0 : Math.Sqrt(sumSq / count);
    }

    private static double ComputeWcagContrast(SKColor foreground, SKColor background)
    {
        var l1 = RelativeLuminance(foreground);
        var l2 = RelativeLuminance(background);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(SKColor color)
    {
        static double Linearize(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.03928 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.Red) +
               0.7152 * Linearize(color.Green) +
               0.0722 * Linearize(color.Blue);
    }

    private static void AssertColorClose(SKColor expected, SKColor actual, int tolerance)
    {
        Assert.InRange(Math.Abs(actual.Red - expected.Red), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Green - expected.Green), 0, tolerance);
        Assert.InRange(Math.Abs(actual.Blue - expected.Blue), 0, tolerance);
    }

    private static Window CreateStyledWindow(Control content, double width, double height)
    {
        var app = Application.Current!;
        if (!app.Styles.OfType<FluentAvaloniaTheme>().Any())
        {
            app.Styles.Add(new FluentAvaloniaTheme());
            app.Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://PrismWave.Avalonia/"))
            {
                Source = new Uri("avares://PrismWave.Avalonia/Themes/PrismTokens.axaml")
            });
            app.Styles.Add(new StyleInclude(new Uri("avares://PrismWave.Avalonia/"))
            {
                Source = new Uri("avares://PrismWave.Avalonia/Themes/MacControls.axaml")
            });
        }

        app.RequestedThemeVariant = ThemeVariant.Dark;
        var window = new Window { Width = width, Height = height, Content = content };
        window.Show();
        Render(window);
        return window;
    }

    private static void Render(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task UntilAsync(Window window, Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not satisfied before timeout.");
            }

            Render(window);
            await Task.Delay(25);
        }

        Render(window);
    }

    private static void ClickRow(Window window, Control row)
    {
        var origin = row.TranslatePoint(new Point(row.Bounds.Width * 0.5, row.Bounds.Height * 0.5), window)!.Value;
        window.MouseDown(origin, MouseButton.Left);
        window.MouseUp(origin, MouseButton.Left);
        Render(window);
    }

    private sealed class StubOnlineHomeService(AlbumModel album, IReadOnlyList<HomeTrackModel> albumTracks) : IOnlineHomeService
    {
        public HomeSectionModel TopPlaylist { get; } = new("daily-top-100", "Trending", string.Empty, []);
        public IReadOnlyList<HomeSectionModel> Sections => [];
        public IReadOnlyList<AlbumModel> Albums { get; } = [album];
        public DateTimeOffset GeneratedAt => DateTimeOffset.UtcNow;
        public bool RecommendationsUnavailable => false;
        public bool RecommendationsPendingGeneration => false;
        public bool IsRefreshing => false;
        public string? Error => null;
        public string? SourceDescription => "test";
        public event EventHandler? HomeChanged { add { } remove { } }

        public Task RefreshAsync(bool force = false, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<HomeTrackModel>> LoadAlbumTracksAsync(string albumId, CancellationToken cancellationToken = default) =>
            Task.FromResult(albumTracks);
    }

    private sealed class StubLibraryService(TrackModel[] tracks) : ILibraryService
    {
        private readonly List<TrackModel> _tracks = [.. tracks];
        private readonly List<TrackModel> _favorites = [];

        public IReadOnlyList<TrackModel> Tracks => _tracks;
        public IReadOnlyList<TrackModel> Favorites => _favorites;
        public IReadOnlyList<string> Folders => [];
        public IReadOnlyList<AlbumModel> Albums => [new("local-album-1", "Local Album", "Local Artist", _tracks.Count, "C:\\Music\\cover.jpg")];
        public IReadOnlyList<ArtistModel> Artists => [new("Local Artist", "L", _tracks.Count)];
        public bool IsScanning => false;
        public string? Error => null;
        public event EventHandler? LibraryChanged { add { } remove { } }

        public Task AddFolderAsync(string folder) => Task.CompletedTask;
        public Task RemoveFolderAsync(string folder) => Task.CompletedTask;
        public Task RescanAsync() => Task.CompletedTask;
        public Task ToggleFavoriteAsync(TrackModel track) => Task.CompletedTask;
        public Task PersistTrackOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task PersistFavoriteOrderAsync(IReadOnlyList<TrackModel> visibleTracks) => Task.CompletedTask;
        public Task RemoveTrackAsync(TrackModel track, bool deleteSourceFile) => Task.CompletedTask;
        public IReadOnlyList<TrackModel> GetAlbumTracks(string albumId) => _tracks;
        public IReadOnlyList<TrackModel> GetArtistTracks(string artistName) => _tracks;
    }

    private sealed class RecordingPlaybackService : IPlaybackService
    {
        public TrackModel? LastPlayed { get; private set; }
        public IReadOnlyList<TrackModel> LastQueue { get; private set; } = [];

        public TrackModel? CurrentTrack => LastPlayed;
        public IReadOnlyList<TrackModel> Queue => LastQueue;
        public PlaybackMode Mode { get; private set; } = PlaybackMode.Loop;
        public PlaybackStatus Status => LastPlayed is null ? PlaybackStatus.Idle : PlaybackStatus.Playing;
        public double Volume { get; private set; } = 0.8;
        public double PositionSeconds => 0;
        public double DurationSeconds => 200;
        public bool IsLoading => false;
        public bool IsPlaying => LastPlayed is not null;
        public string? Error => null;
        public event EventHandler? StateChanged;

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null)
        {
            LastPlayed = track;
            LastQueue = queue ?? [track];
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() => Mode = PlaybackMode.Loop;
        public void SetVolume(double volume) => Volume = volume;
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) => LastPlayed = track;
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) => LastQueue = tracks;
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() => LastQueue = [];
    }
}
