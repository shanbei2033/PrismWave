using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using SkiaSharp;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayBackdropLifecycleTests
{
    [AvaloniaFact]
    public async Task ArtworkFlowsHonorsMotionSwitchAndStopsWhenAncestorIsHiddenOrDetached()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prismwave-backdrop-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var originalMode = MotionPreferences.Mode;
        var originalOverride = MotionPreferences.PersistencePathOverride;
        MotionPreferences.PersistencePathOverride = Path.Combine(folder, "motion.json");
        var cover = Path.Combine(folder, "cover.png");
        using (var bitmap = new SKBitmap(64, 64))
        {
            bitmap.Erase(SKColors.Coral);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(cover);
            data.SaveTo(file);
        }
        MotionPreferences.AnimationsEnabled = true;
        var background = new FullPlayBackdrop { SourcePath = cover };
        var host = new Border { Child = background };
        var window = new Window { Width = 480, Height = 300, Content = host };
        window.Show();
        try
        {
            await Until(window, () => background.IsArtworkLoaded);
            Assert.True(background.IsAnimationRunning);
            await Task.Delay(750);
            var first = Capture(window);
            await Task.Delay(600);
            var flowing = Capture(window);
            Assert.False(first.SequenceEqual(flowing));
            if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                File.WriteAllBytes(Path.Combine(output, "flow-start.png"), first);
                File.WriteAllBytes(Path.Combine(output, "flow-later.png"), flowing);
            }
            MotionPreferences.AnimationsEnabled = false;
            var still = Capture(window);
            Assert.False(background.IsAnimationRunning);
            await Task.Delay(100);
            Assert.Equal(still, Capture(window));
            MotionPreferences.AnimationsEnabled = true;
            Assert.True(background.IsAnimationRunning);
            host.IsVisible = false;
            Render(window);
            Assert.False(background.IsAnimationRunning);
            host.IsVisible = true;
            Render(window);
            Assert.True(background.IsAnimationRunning);
            background.SourcePath = Path.Combine(folder, "missing.png");
            await Until(window, () => !background.IsArtworkLoaded);
            background.SourcePath = cover;
            await Until(window, () => background.IsArtworkLoaded);
            background.SourcePath = null;
            Assert.False(background.IsArtworkLoaded);
            host.Child = null;
            Assert.False(background.IsAnimationRunning);
        }
        finally
        {
            window.Close();
            MotionPreferences.Mode = originalMode;
            MotionPreferences.PersistencePathOverride = originalOverride;
            foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }

    private static async Task Until(Window window, Func<bool> ready)
    {
        for (var attempt = 0; attempt < 100 && !ready(); attempt++)
        {
            await Task.Delay(20);
            Render(window);
        }
        Assert.True(ready());
    }

    private static byte[] Capture(Window window)
    {
        Render(window);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var data = new MemoryStream();
        frame.Save(data);
        return data.ToArray();
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
