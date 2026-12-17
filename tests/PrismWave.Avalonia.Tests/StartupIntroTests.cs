using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave.Avalonia.Tests;

public sealed class StartupIntroTests(ITestOutputHelper output)
{
    [AvaloniaTheory]
    [InlineData(1280, false)] [InlineData(1280, true)]
    [InlineData(1440, false)] [InlineData(1440, true)]
    [InlineData(1600, false)] [InlineData(1600, true)]
    [InlineData(1920, false)] [InlineData(1920, true)]
    public void WordmarkEntersFromLeftAndTopJoinsThenExitsRight(int width, bool sidebarOpen)
    {
        var callbacks = new Queue<Action<TimeSpan>>();
        var intro = new StartupIntro { AnimationsEnabledOverride = true, AnimationFrameSchedulerOverride = callbacks.Enqueue };
        var grid = new Grid();
        grid.Children.Add(new Border { Width = sidebarOpen ? 252 : 76, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left, Background = Brushes.DarkGray });
        grid.Children.Add(intro);
        var window = new Window { Width = width, Height = 900, Background = Brushes.Black, Content = grid };
        window.Show();
        try
        {
            Render(window);
            var words = intro.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var prism = words.Single(x => x.Text == "Prism");
            var wave = words.Single(x => x.Text == "Wave");
            Assert.Equal(88, prism.FontSize);
            Assert.Equal(88, wave.FontSize);
            var typeface = new Typeface(prism.FontFamily, prism.FontStyle, prism.FontWeight).GlyphTypeface;
            var lyricsTypeface = new Typeface("Segoe UI Variable Display,Segoe UI", FontStyle.Normal, FontWeight.Bold).GlyphTypeface;
            Assert.Equal(lyricsTypeface.FamilyName, typeface.FamilyName);
            Assert.Equal(FontWeight.Bold, typeface.Weight);
            var wordmark = Assert.IsType<StackPanel>(prism.Parent);
            var prismOffset = Assert.IsType<TranslateTransform>(prism.RenderTransform);
            var waveOffset = Assert.IsType<TranslateTransform>(wave.RenderTransform);
            var exitOffset = Assert.IsType<TranslateTransform>(wordmark.RenderTransform);
            var completed = 0;
            intro.Completed += (_, _) => completed++;
            intro.Start();
            var frameCosts = new List<double>();
            for (var ms = 0; ms <= 1600; ms += 10)
            {
                Assert.Single(callbacks);
                var start = Stopwatch.GetTimestamp();
                callbacks.Dequeue()(TimeSpan.FromMilliseconds(ms));
                frameCosts.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (ms is 0 or 300 or 500 or 600 or 970 or 1120 or 1360 or 1500 or 1600)
                    Capture(window, $"startup-{width}-{sidebarOpen}-{ms:0000}");
                if (ms == 0)
                {
                    Assert.True(prismOffset.X < -width / 2d);
                    Assert.True(waveOffset.Y < -450);
                }
                if (ms == 300)
                {
                    Assert.True(prismOffset.X < 0);
                    Assert.True(waveOffset.Y < 0);
                    Assert.Equal(0, exitOffset.X);
                }
                if (ms <= 530)
                {
                    Assert.Equal(0, wave.Opacity);
                    Assert.True(waveOffset.Y < -450);
                }
                if (ms >= 490) Assert.Equal(0, prismOffset.X);
                if (ms == 600)
                {
                    Assert.InRange(waveOffset.Y, -450, -1);
                    Assert.InRange(wave.Opacity, 0.01, 0.99);
                }
                if (ms == 970)
                {
                    Assert.Equal(0, prismOffset.X);
                    Assert.Equal(0, waveOffset.Y);
                    Assert.Equal(1, prism.Opacity);
                    Assert.Equal(1, wave.Opacity);
                    var left = prism.TranslatePoint(default, window)!.Value;
                    var right = wave.TranslatePoint(default, window)!.Value;
                    Assert.InRange(left.X, 0, width);
                    Assert.InRange(right.X + wave.Bounds.Width, 0, width);
                    Assert.Equal(left.Y, right.Y, 4);
                    Assert.Equal(left.X + prism.Bounds.Width, right.X, 4);
                    Assert.InRange(Math.Abs(width / 2d - (left.X + wordmark.Bounds.Width / 2)), 0, 0.5); // Layout rounding at odd pixel widths.
                }
                if (ms == 1360) Assert.True(exitOffset.X > 0);
            }
            Assert.False(intro.IsRunning);
            Assert.False(intro.IsVisible);
            Assert.False(intro.IsHitTestVisible);
            Assert.Empty(callbacks);
            Assert.Equal(1, completed);
            intro.Start();
            Assert.Empty(callbacks);
            output.WriteLine($"{width}px sidebar={sidebarOpen}: update p95={frameCosts.Order().ElementAt((int)(frameCosts.Count * .95)):F4}ms; frames={frameCosts.Count}");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void StalledFrameRetainsSequenceAndClosingDiscardsQueuedCallbacks()
    {
        var frames = new Queue<Action<TimeSpan>>();
        var intro = new StartupIntro { AnimationsEnabledOverride = true, AnimationFrameSchedulerOverride = frames.Enqueue };
        var window = new Window { Content = intro };
        window.Show();
        intro.Start();
        frames.Dequeue()(TimeSpan.Zero);
        frames.Dequeue()(TimeSpan.FromSeconds(5));
        Assert.InRange(intro.ElapsedMilliseconds, 33, 34);
        Assert.True(intro.IsRunning);
        window.Close();
        Assert.False(intro.IsRunning);
        frames.Dequeue()(TimeSpan.FromSeconds(6));
        Assert.Empty(frames);
    }

    [AvaloniaFact]
    public void ReducedMotionRevealsPageWithoutSchedulingFrames()
    {
        var intro = new StartupIntro { AnimationsEnabledOverride = false, AnimationFrameSchedulerOverride = _ => throw new InvalidOperationException() };
        var completed = 0;
        intro.Completed += (_, _) => completed++;
        intro.Start();
        Assert.False(intro.IsVisible);
        Assert.False(intro.IsRunning);
        Assert.Equal(1, completed);
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window window, string name)
    {
        Render(window);
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, name + ".png"));
    }
}
