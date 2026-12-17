using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayArtworkProcessorTests
{
    [AvaloniaFact]
    public void Create_ExtractsCoverColorAndProducesRealBlurredTexture()
    {
        using var source = CreateSplitCover();
        var output = FullPlayArtworkProcessor.Create(source, 3);
        using var blurred = output.Texture;
        Assert.Equal(source.PixelSize, blurred.PixelSize);
        Assert.Equal(6, output.Palette.Length);
        Assert.NotEqual(output.Palette[0], output.Palette[1]);
        using var pixels = blurred.Lock();
        var left = Marshal.ReadByte(pixels.Address, 12 * pixels.RowBytes + 17 * 4 + 2);
        var right = Marshal.ReadByte(pixels.Address, 12 * pixels.RowBytes + 18 * 4 + 2);
        Assert.InRange(left, 20, 235);
        Assert.InRange(right, 20, 235);
        Assert.NotEqual(left, right);
        Assert.True(File.Exists(ExportFixture(blurred)));
    }

    [Fact]
    public void WaterPaletteKeepsSixDistinctHuesAndFindsSmallAccents()
    {
        using var source = new SKBitmap(96, 96);
        SKColor[] colors = [SKColors.Red, SKColors.Yellow, SKColors.Lime, SKColors.Cyan, SKColors.Blue, SKColors.Magenta];
        using var canvas = new SKCanvas(source);
        using var paint = new SKPaint();
        for (var i = 0; i < colors.Length; i++)
        {
            paint.Color = colors[i];
            canvas.DrawRect(i % 3 * 32, i / 3 * 48, 32, 48, paint);
        }
        var palette = FullPlayArtworkProcessor.ExtractFlowPalette(source);
        Assert.Equal(6, palette.Distinct().Count());
        for (var i = 0; i < colors.Length; i++)
        {
            Assert.Equal(colors[i].Red > 128, palette[i].R > 128);
            Assert.Equal(colors[i].Green > 128, palette[i].G > 128);
            Assert.Equal(colors[i].Blue > 128, palette[i].B > 128);
        }

        canvas.Clear(SKColors.DimGray);
        paint.Color = SKColors.Red;
        canvas.DrawRect(70, 70, 10, 10, paint);
        Assert.Contains(FullPlayArtworkProcessor.ExtractFlowPalette(source), c => c.R > c.G + 80);
        canvas.Clear(SKColors.Gray);
        Assert.All(FullPlayArtworkProcessor.ExtractFlowPalette(source), c => Assert.True(c.R == c.G && c.G == c.B));
    }

    [AvaloniaFact]
    public void ExtractPalette_UsesSeparateArtworkRegions()
    {
        using var source = CreateSplitCover();
        var output = FullPlayArtworkProcessor.Create(source, 1);
        using var texture = output.Texture;
        Assert.True(ColorDistance(output.Palette[0], output.Palette[1]) > 30);
        Assert.All(output.Palette, color => Assert.True(color.R + color.G + color.B > 70));
    }

    private static WriteableBitmap CreateSplitCover()
    {
        const int width = 36, height = 24;
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var frame = bitmap.Lock();
        var data = new byte[frame.RowBytes * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = y * frame.RowBytes + x * 4;
            data[offset] = (byte)(x < width / 2 ? 25 : 220);
            data[offset + 1] = (byte)(y < height / 2 ? 190 : 35);
            data[offset + 2] = (byte)(x < width / 2 ? 210 : 45);
            data[offset + 3] = 255;
        }
        Marshal.Copy(data, 0, frame.Address, data.Length);
        return bitmap;
    }

    private static string ExportFixture(Bitmap bitmap)
    {
        var path = Path.Combine(Path.GetTempPath(), "PrismWave-FullPlay-blurred-fixture.png");
        using var output = File.Create(path);
        bitmap.Save(output);
        return path;
    }

    private static int ColorDistance(global::Avalonia.Media.Color a, global::Avalonia.Media.Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
}
