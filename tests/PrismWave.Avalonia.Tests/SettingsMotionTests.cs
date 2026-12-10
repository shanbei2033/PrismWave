using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class SettingsMotionTests
{
    [AvaloniaFact]
    public async Task SwitchingMotionOffSettlesActiveTransitionsAndSwitchingOnRestartsLoadingRing()
    {
        using var preference = new IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var first = new Border();
        var second = new Border();
        var host = new PageTransitionHost { Content = first };
        var reveal = new AnimatedReveal { Child = new Button(), Width = 80, Height = 40 };
        var icon = new PlaybackButtonIcon { IsLoading = true };
        var root = new Grid();
        root.Children.Add(host);
        root.Children.Add(reveal);
        root.Children.Add(icon);
        var window = new Window { Width = 300, Height = 200, Content = root };
        window.Show();
        try
        {
            await Task.Delay(30);
            Render(window);
            Assert.True(icon.IsAnimationRunning);
            reveal.IsExpanded = true;
            host.Content = second;
            var revealMotion = reveal.TransitionTask;
            var pageMotion = host.TransitionTask;
            Assert.False(revealMotion.IsCompleted);
            Assert.Equal(2, host.Children.Count);

            MotionPreferences.AnimationsEnabled = false;
            Assert.False(icon.IsAnimationRunning);
            Assert.Equal(0, icon.SpinnerAngle);
            Assert.True(revealMotion.IsCompleted);
            Assert.Equal(1, reveal.Opacity);
            Assert.Equal(0, Assert.IsType<TranslateTransform>(reveal.RenderTransform).Y);
            Assert.Same(second, Assert.IsType<Decorator>(Assert.Single(host.Children)).Child);
            await pageMotion;
            reveal.IsExpanded = false;
            host.Content = first;
            Assert.True(reveal.TransitionTask.IsCompletedSuccessfully);
            Assert.True(host.TransitionTask.IsCompletedSuccessfully);
            Assert.False(reveal.IsVisible);
            Assert.Null(second.Parent);

            MotionPreferences.AnimationsEnabled = true;
            Assert.True(icon.IsAnimationRunning);
            reveal.IsExpanded = true;
            Assert.False(reveal.TransitionTask.IsCompleted);
            await reveal.TransitionTask;
        }
        finally { window.Close(); }
        Assert.False(icon.IsAnimationRunning);
    }

    [AvaloniaFact]
    public void BinaryPreferencePersistsAndLegacyOrInvalidFilesHaveDefinedDefaults()
    {
        using var preference = new IsolatedMotionPreference();
        var notifications = 0;
        void Changed(object? sender, EventArgs args) => notifications++;
        MotionPreferences.Changed += Changed;
        try
        {
            MotionPreferences.AnimationsEnabled = true;
            var before = notifications;
            MotionPreferences.AnimationsEnabled = false;
            Assert.Equal(before + 1, notifications);
            Assert.Equal("2", File.ReadAllText(preference.FilePath));
            Assert.Equal(PageMotionMode.Off, MotionPreferences.ReadMode(preference.FilePath));
            MotionPreferences.AnimationsEnabled = false;
            Assert.Equal(before + 1, notifications);
            MotionPreferences.AnimationsEnabled = true;
            Assert.Equal("0", File.ReadAllText(preference.FilePath));
            Assert.Equal(PageMotionMode.Enabled, MotionPreferences.ReadMode(preference.FilePath));
            File.WriteAllText(preference.FilePath, "1");
            Assert.Contains(MotionPreferences.ReadMode(preference.FilePath), new[] { PageMotionMode.Enabled, PageMotionMode.Off });
            File.WriteAllText(preference.FilePath, "999");
            Assert.Equal(PageMotionMode.Enabled, MotionPreferences.ReadMode(preference.FilePath));
            File.WriteAllText(preference.FilePath, "invalid");
            Assert.Equal(PageMotionMode.Enabled, MotionPreferences.ReadMode(preference.FilePath));
        }
        finally { MotionPreferences.Changed -= Changed; }
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    internal sealed class IsolatedMotionPreference : IDisposable
    {
        private readonly PageMotionMode _original = MotionPreferences.Mode;
        private readonly string? _oldOverride = MotionPreferences.PersistencePathOverride;
        internal string FilePath { get; } = Path.Combine(Path.GetTempPath(), "PrismWave-motion-" + Guid.NewGuid().ToString("N"), "preference.json");
        public IsolatedMotionPreference() => MotionPreferences.PersistencePathOverride = FilePath;
        public void Dispose()
        {
            MotionPreferences.Mode = _original;
            MotionPreferences.PersistencePathOverride = _oldOverride;
            if (File.Exists(FilePath)) File.Delete(FilePath);
            if (Directory.Exists(Path.GetDirectoryName(FilePath))) Directory.Delete(Path.GetDirectoryName(FilePath)!);
        }
    }
}
