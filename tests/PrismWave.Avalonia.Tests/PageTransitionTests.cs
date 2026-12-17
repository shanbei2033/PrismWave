using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class PageTransitionTests
{
    [AvaloniaFact]
    public async Task RapidReturnReusesPageAndOnlyLatestTransitionCanRemoveOutgoingView()
    {
        var first = new Border { Background = Brushes.DarkRed };
        var second = new Border { Background = Brushes.DarkBlue };
        var host = new PageTransitionHost { AnimationsEnabledOverride = true, Content = first };
        var window = new Window { Width = 180, Height = 120, Content = host };
        window.Show();
        await Task.Delay(30);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        try
        {
            Assert.True(host.IsLoaded);
            host.Content = second;
            var firstTransition = host.TransitionTask;
            if (firstTransition.IsCompleted) await firstTransition;
            Assert.Equal(2, host.Children.Count);
            await Task.Delay(50);
            host.Content = first;
            await firstTransition;
            await host.TransitionTask;
            var surviving = Assert.IsType<Decorator>(Assert.Single(host.Children));
            Assert.Same(first, surviving.Child);
            Assert.Equal(1, surviving.Opacity);
            Assert.Equal(0, Assert.IsType<TranslateTransform>(surviving.RenderTransform).Y);
            Assert.True(surviving.IsHitTestVisible);
            Assert.Null(second.Parent);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ExitRetainsPageUntilAnimationFinishesAndSupportsReopen()
    {
        var first = new Border();
        var second = new Border();
        var host = new PageTransitionHost { AnimationsEnabledOverride = true, Content = first, AnimateInitialContent = true };
        var window = new Window { Width = 180, Height = 120, Content = host };
        window.Show();
        await Task.Delay(30);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        try
        {
            host.Content = null;
            if (host.TransitionTask.IsCompleted) await host.TransitionTask;
            Assert.Single(host.Children);
            var leaving = host.TransitionTask;
            host.Content = second;
            await leaving;
            await host.TransitionTask;
            Assert.Same(second, Assert.IsType<Decorator>(Assert.Single(host.Children)).Child);
            host.Content = null;
            await host.TransitionTask;
            Assert.Empty(host.Children);
            Assert.Null(first.Parent);
            Assert.Null(second.Parent);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CrossFadeActuallyRendersAnIntermediateFrame()
    {
        var host = new PageTransitionHost { AnimationsEnabledOverride = true, Content = new Border { Background = Brushes.Red } };
        var window = new Window { Width = 160, Height = 120, Content = host };
        window.Show();
        await Task.Delay(30);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        try
        {
            host.Content = new Border { Background = Brushes.Blue };
            if (host.TransitionTask.IsCompleted) await host.TransitionTask;
            await Task.Delay(75);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var pixel = PixelAt(frame, 80, 60);
            Assert.InRange(pixel.R, (byte)1, (byte)254);
            Assert.InRange(pixel.B, (byte)1, (byte)254);
            await host.TransitionTask;
            Assert.Single(host.Children);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DockSamplesCrossfadeBeforeNavigationSettles()
    {
        var host = new PageTransitionHost { AnimationsEnabledOverride = true, Content = new Border { Background = Brushes.Red } };
        var glass = new DockGlass();
        var window = new Window { Width = 320, Height = 120, Content = new Grid { Children = { host, glass } } };
        var updates = 0;
        host.BackdropChanged += () => { updates++; glass.InvalidateVisual(); };
        window.Show();
        try
        {
            await Task.Delay(30);
            using var initial = window.CaptureRenderedFrame();
            var red = PixelAt(initial!, 160, 60).R;
            Assert.InRange(red, (byte)100, (byte)160);
            host.Content = new Border { Background = Brushes.Blue };
            updates = 0;
            await Task.Delay(75);
            using var middle = window.CaptureRenderedFrame();
            Assert.False(host.TransitionTask.IsCompleted);
            Assert.True(updates > 0);
            Assert.InRange(PixelAt(middle!, 160, 60).B, (byte)1, (byte)(red - 1));
            await host.TransitionTask;
            using var final = window.CaptureRenderedFrame();
            Assert.Equal(red, PixelAt(final!, 160, 60).B);
            var settled = updates;
            await Task.Delay(40);
            Assert.Equal(settled, updates);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DisabledMotionSettlesImmediatelyWithoutRetainingPages()
    {
        var first = new Border();
        var second = new Border();
        var host = new PageTransitionHost { AnimationsEnabledOverride = false, Content = first };
        var window = new Window { Width = 160, Height = 120, Content = host };
        window.Show();
        await Task.Delay(30);
        try
        {
            host.Content = second;
            Assert.True(host.TransitionTask.IsCompletedSuccessfully);
            Assert.Same(second, Assert.IsType<Decorator>(Assert.Single(host.Children)).Child);
            Assert.Null(first.Parent);
            host.Content = null;
            Assert.Empty(host.Children);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task InitialImmersivePageAnimatesWhenHostLoads()
    {
        var host = new PageTransitionHost { AnimationsEnabledOverride = true, AnimateInitialContent = true, Content = new Border() };
        var window = new Window { Width = 160, Height = 120, Content = host };
        window.Show();
        await Task.Delay(35);
        try
        {
            Assert.True(host.IsLoaded);
            if (host.TransitionTask.IsCompleted) await host.TransitionTask;
            Assert.False(host.TransitionTask.IsCompleted);
            Assert.InRange(Assert.IsType<Decorator>(Assert.Single(host.Children)).Opacity, 0, 0.99);
            await host.TransitionTask;
            Assert.Equal(1, Assert.Single(host.Children).Opacity);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RoundedArtworkClipsRealPixelsAndRecalculatesAfterResize()
    {
        using var source = new WriteableBitmap(new PixelSize(40, 40), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var pixels = source.Lock())
        {
            for (var y = 0; y < 40; y++)
                for (var x = 0; x < 40; x++) System.Runtime.InteropServices.Marshal.WriteInt32(pixels.Address, y * pixels.RowBytes + x * 4, unchecked((int)0xFFFF0000));
        }
        var key = "rounded-test-" + Guid.NewGuid();
        CoverBitmapCache.Put(key, 40, source);
        var cover = new StableCoverImage { SourcePath = key, DecodeMaxEdge = 40, CornerRadius = 14 };
        var surface = new RoundedSurface { Width = 40, Height = 40, CornerRadius = new CornerRadius(14), Background = Brushes.Red, Child = cover };
        var window = new Window { Width = 100, Height = 100, Background = Brushes.Blue, Content = surface };
        window.Show();
        await Task.Delay(30);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        try
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal(Colors.Red, PixelAt(frame, 50, 50));
            Assert.Equal(Colors.Blue, PixelAt(frame, 30, 30));
            var before = surface.Clip;
            surface.Width = 20;
            window.UpdateLayout();
            Assert.NotSame(before, surface.Clip);
        }
        finally { window.Close(); }
    }

    private static Color PixelAt(Bitmap image, int x, int y)
    {
        using var encoded = new MemoryStream();
        image.Save(encoded);
        encoded.Position = 0;
        using var decoded = SkiaSharp.SKBitmap.Decode(encoded);
        var color = decoded.GetPixel(x, y);
        return Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
    }
}
