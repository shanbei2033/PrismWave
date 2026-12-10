using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Controls.Lyrics;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class LyricsBlurTests
{
    [AvaloniaTheory]
    [InlineData(41, 25)]
    [InlineData(25, 41)]
    public void Blur_SpreadsSymmetricallyAlongBothAxesOnNonSquareImages(int width, int height)
    {
        using var source = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var frame = source.Lock())
        {
            var pixels = new byte[frame.RowBytes * height];
            var center = (height / 2) * frame.RowBytes + (width / 2) * 4;
            Array.Fill(pixels, (byte)255, center, 4);
            Marshal.Copy(pixels, 0, frame.Address, pixels.Length);
        }
        using var blurred = LyricsBitmapBlur.Create(source, 1.9);
        Assert.Equal(source.PixelSize, blurred.PixelSize);
        using var result = blurred.Lock();
        byte Alpha(int x, int y) => Marshal.ReadByte(result.Address, y * result.RowBytes + x * 4 + 3);
        var cx = width / 2;
        var cy = height / 2;
        Assert.True(Alpha(cx, cy + 2) > 0, "Vertical neighbors must receive Gaussian alpha.");
        for (var radius = 1; radius <= 5; radius++)
        {
            Assert.InRange(Math.Abs(Alpha(cx + radius, cy) - Alpha(cx, cy + radius)), 0, 1);
            Assert.InRange(Math.Abs(Alpha(cx + radius, cy) - Alpha(cx - radius, cy)), 0, 1);
            Assert.InRange(Math.Abs(Alpha(cx, cy + radius) - Alpha(cx, cy - radius)), 0, 1);
        }
        Assert.Equal(0, Alpha(0, 0));
        var mass = 0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var offset = y * result.RowBytes + x * 4;
                var alpha = Alpha(x, y);
                mass += alpha;
                Assert.InRange(Marshal.ReadByte(result.Address, offset), 0, alpha);
            }
        Assert.InRange(mass, 180, 300); // Raster blur rounds low-alpha tails to bytes.
    }
}
