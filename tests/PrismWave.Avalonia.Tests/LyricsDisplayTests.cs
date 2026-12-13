using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Player;
using PrismWave.Avalonia.Views.Settings;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Settings;
using PrismWave_WinUI.ViewModels.Shell;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class LyricsDisplayTests
{
    private static T Stub<T>() where T : class => SettingsPageUiTests.Stub<T>.Create();
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;
    private static LyricsLinePresenter Line(LyricsStage stage, int index) => Field<List<LyricsLinePresenter>>(stage, "_presenters")[index];
    private static readonly LyricLineModel[] Lyrics = [
        new(0, "00:00", "这一句很长的歌词在夜色中缓缓流淌，直到远方的星光照亮回家的路 🌙 Keep every word on one line"),
        new(10, "00:10", "短句"),
        new(20, "00:20", "Another very long lyric with words that continue all the way to the right hand edge and beyond 🎵"),
        new(30, "00:30", "尾声")];

    [AvaloniaFact]
    public void OnlyTheCurrentLyricKeepsSharpEdgesBeforeAndAfterALineChange()
    {
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48 };
        var window = Window(stage, 680, 660);
        try
        {
            stage.SetLyrics([new(0, "00:00", "月亮落在窗台"), new(10, "00:10", "风吹过长长的街"),
                new(20, "00:20", "听见远方的海"), new(30, "00:30", "听见远方的海"),
                new(40, "00:40", "听见远方的海"), new(50, "00:50", "云在天边慢慢散开"),
                new(60, "01:00", "清晨醒过来")], 1);
            var scene = Field<LyricsSceneController>(stage, "_scene");
            scene.UpdatePlaybackSample(36, true, LyricsPositionUpdateKind.TrackChanged, 0, stage.Bounds.Height);
            void Check(int active)
            {
                // Compare each row to itself with blur disabled, keeping its opacity and scale unchanged.
                stage.InactiveLineBlurEnabled = false;
                var sharp = EdgeStrengths();
                stage.InactiveLineBlurEnabled = true;
                var actual = EdgeStrengths();
                Assert.Equal(active, scene.ActiveIndex);
                for (var i = 0; i < actual.Length; i++)
                {
                    Assert.True(actual[i] > 0);
                    if (i == active) Assert.Equal(sharp[i], actual[i]);
                    else Assert.True(actual[i] < sharp[i] * 0.65, $"Row {i} edge strength {actual[i]} vs {sharp[i]}");
                }
            }
            int[] EdgeStrengths()
            {
                Render(window);
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var pixels = new byte[frame.RowBytes * frame.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(frame.Address, pixels, 0, pixels.Length);
                var peaks = new int[scene.LineCount];
                for (var i = 0; i < peaks.Length; i++)
                {
                    var center = (int)(stage.Bounds.Height / 2 + scene.GetLineCenter(i) - scene.ScrollOffset);
                    for (var y = center - 15; y <= center + 15; y++)
                    for (var x = 1; x < frame.Size.Width; x++)
                    {
                        var p = y * frame.RowBytes + x * 4;
                        peaks[i] = Math.Max(peaks[i], Math.Abs(pixels[p] - pixels[p - 4]));
                    }
                }
                return peaks;
            }
            Check(3);
            Save(window, "soft-focus.png");
            scene.Advance(4.01, stage.Bounds.Height);
            scene.Advance(4.40, stage.Bounds.Height);
            Check(4);
            stage.SetManualBrowsing(true);
            Check(4);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LongLyricsStaySingleLineScrollRevealTailAndResetOnSeek()
    {
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48, ActiveLineVerticalOffset = 56, InactiveLineBlurEnabled = false };
        var window = Window(stage, 600, 700);
        try
        {
            stage.SetLyrics(Lyrics, 1);
            Sample(stage, 0); Render(window);
            var text = Field<FormattedText>(Line(stage, 0), "_baseText");
            Assert.True(text.Width > stage.Bounds.Width, $"text={text.Width}x{text.Height}, max={text.MaxTextWidth}, stage={stage.Bounds}, single={stage.SingleLine}");
            Assert.True(text.Height < 100, $"Long lyric wrapped to height {text.Height}");
            Assert.Equal(0, Field<double>(Line(stage, 0), "_horizontalOffset"));
            Sample(stage, 9.8); Render(window);
            Assert.Equal(text.Width - (stage.Bounds.Width - 56), Field<double>(Line(stage, 0), "_horizontalOffset"), 2);
            var pausedOffset = Field<double>(Line(stage, 0), "_horizontalOffset");
            Field<LyricsSceneController>(stage, "_scene").Advance(100, stage.Bounds.Height);
            typeof(LyricsStage).GetMethod("UpdateVisuals", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(stage, null);
            Assert.Equal(pausedOffset, Field<double>(Line(stage, 0), "_horizontalOffset"));
            Sample(stage, 0); Render(window);
            Assert.Equal(0, Field<double>(Line(stage, 0), "_horizontalOffset"));
            Sample(stage, 19.8); Render(window);
            Assert.Equal(0, Field<double>(Line(stage, 1), "_horizontalOffset"));
            Sample(stage, 29.8); Render(window);
            Assert.True(Field<double>(Line(stage, 2), "_horizontalOffset") > 0);
            var beforeHeight = Line(stage, 2).LineHeight;
            stage.LyricFontSize = 72; Render(window);
            Assert.True(Line(stage, 2).LineHeight > beforeHeight);
            Assert.Equal(2, Field<LyricsSceneController>(stage, "_scene").ActiveIndex);
            Assert.True(Field<double>(Line(stage, 2), "_horizontalOffset") > 0);
            Save(window, "long-lyric-tail-72.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PlayingWordSyncedLyricsScrollWithTimingAndEmbeddedBreaksRemainSingleLine()
    {
        const string content = "Long lyrics\r\nwith embedded breaks\u2028that continue across the viewport 🌙 一直向远方延伸直到句末";
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48, InactiveLineBlurEnabled = false };
        var window = Window(stage, 500, 700);
        try
        {
            stage.SetLyrics([new LyricLineModel(0, "00:00", content, [new LyricSegmentModel(0, 10, content)])], 1);
            var scene = Field<LyricsSceneController>(stage, "_scene");
            void Update(double seconds)
            {
                scene.Advance(seconds, stage.Bounds.Height);
                typeof(LyricsStage).GetMethod("UpdateVisuals", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(stage, null);
            }
            scene.UpdatePlaybackSample(0, true, LyricsPositionUpdateKind.TrackChanged, 0, stage.Bounds.Height);
            Update(0);
            var line = Line(stage, 0);
            Assert.DoesNotContain('\n', Field<string>(line, "_text"));
            Assert.DoesNotContain('\u2028', Field<string>(line, "_text"));
            Assert.True(line.LineHeight < 100);
            Update(3);
            var firstOffset = Field<double>(line, "_horizontalOffset");
            Update(8);
            Assert.True(Field<double>(line, "_horizontalOffset") > firstOffset);
            Assert.True(firstOffset > 0);
            scene.UpdatePlaybackSample(0, false, LyricsPositionUpdateKind.Seek, 8, stage.Bounds.Height);
            Update(9);
            Assert.Equal(0, Field<double>(line, "_horizontalOffset"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void RaisedAnchorKeepsPointerSeekingAndManualBrowsingAligned()
    {
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48, ActiveLineVerticalOffset = 56, InactiveLineBlurEnabled = false };
        var window = Window(stage, 640, 700);
        try
        {
            stage.SetLyrics(Lyrics, 1); Sample(stage, 15); Render(window);
            var line = Line(stage, 1);
            var center = Field<MatrixTransform>(line, "_transform").Matrix.Transform(new Point(0, line.LineHeight / 2));
            Assert.Equal(stage.Bounds.Height / 2 - 56, center.Y, 2);
            int invoked = -1;
            stage.LyricInvoked += (_, e) => invoked = e.LineIndex;
            var point = stage.TranslatePoint(new Point(90, center.Y), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, invoked);
            window.MouseWheel(point, new Vector(0, -2)); Render(window);
            Assert.True(stage.IsManualBrowsing);
            stage.EndManualBrowse();
            Assert.False(stage.IsManualBrowsing);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1280, true)] [InlineData(1280, false)]
    [InlineData(1440, true)] [InlineData(1440, false)]
    [InlineData(1600, true)] [InlineData(1600, false)]
    [InlineData(1920, true)] [InlineData(1920, false)]
    public async Task FullPlayAndLyricsSettingsRenderAndUpdateAcrossWindowSizes(int width, bool expanded)
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings();
        var playback = new PlaybackViewModel(Stub<IPlaybackService>(), Stub<ILyricsService>());
        foreach (var lyric in Lyrics) playback.Lyrics.Add(new LyricLineDisplayModel(lyric));
        var library = Stub<ILibraryService>(); var folders = Stub<IMusicFolderPicker>();
        var vm = new SettingsViewModel(settings, new LibraryFolderManagerViewModel(library, folders, settings),
            Stub<IPlaybackService>(), Stub<IThemeService>(), Stub<IDeveloperLogService>(), Stub<IOnlineAccountService>(), folders, Stub<IOnlineAudioCache>());
        var settingsPage = new SettingsPage(vm);
        var shellVm = new ShellViewModel(settings, library, playback);
        var shell = new ShellPage(shellVm, route => route == "FullPlay" ? new FullPlayPage(playback, settings) : settingsPage);
        var window = Window(shell, width, 900);
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
            Render(window);
            settingsPage.FindControl<TabControl>("SettingsTabs")!.SelectedItem = settingsPage.FindControl<TabItem>("LyricsSettingsTab");
            shellVm.Navigate("Settings"); Render(window);
            var slider = settingsPage.FindControl<Slider>("LyricsFontSizeSlider")!;
            Assert.Equal(48, slider.Value);
            Assert.True(slider.Bounds.Width > 0);
            var origin = slider.TranslatePoint(default, window)!.Value;
            Assert.InRange(origin.X + slider.Bounds.Width, 0, width);
            slider.Value = 64; Render(window);
            Assert.Equal(64, settings.Current.LyricsFontSize);
            Save(window, $"lyrics-settings-{width}-{expanded}.png");
            shellVm.Navigate("FullPlay");
            await Task.Delay(330); Render(window);
            var page = Assert.IsType<FullPlayPage>(shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            var stage = page.FindControl<LyricsStage>("LyricsStageHost")!;
            Assert.Equal(64, stage.LyricFontSize);
            Assert.True(stage.SingleLine);
            Assert.Equal(56, stage.ActiveLineVerticalOffset);
            foreach (var size in new[] { 32d, 48d, 72d })
            {
                slider.Value = size; Render(window);
                Assert.Equal(size, stage.LyricFontSize);
                stage.SetLyrics(Lyrics, (int)size); Sample(stage, 25); Render(window);
                var line = Line(stage, 2);
                Assert.True(line.LineHeight < size * 2);
                Assert.True(Field<double>(line, "_horizontalOffset") > 0, $"size={size}, text={Field<FormattedText>(line, "_baseText").Width}, stage={stage.Bounds}, active={Field<LyricsSceneController>(stage, "_scene").ActiveIndex}");
                Save(window, $"fullplay-{width}-{expanded}-{size}.png");
            }
            shellVm.Navigate("Settings"); Render(window);
            await settings.SaveAsync(settings.Current with { LyricsFontSize = 56 });
            Assert.Equal(72, stage.LyricFontSize); // Unloaded pages release their settings subscription.
            shellVm.Navigate("FullPlay"); await Task.Delay(330); Render(window);
            page = Assert.IsType<FullPlayPage>(shell.FindControl<PageTransitionHost>("FullPlayHost")!.Content);
            Assert.Equal(56, page.FindControl<LyricsStage>("LyricsStageHost")!.LyricFontSize);
        }
        finally { window.Close(); vm.OnlineAccounts.Dispose(); }
    }

    private static void Sample(LyricsStage stage, double position)
    {
        // TrackChanged settles immediately so assertions do not depend on wall-clock animations.
        stage.UpdatePlaybackSample(position, false, LyricsPositionUpdateKind.TrackChanged);
    }
    private static Window Window(Control content, int width, int height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Content = content, Width = width, Height = height, Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show(); Render(window); return window;
    }
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
    }
    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder); using var frame = window.CaptureRenderedFrame(); Assert.NotNull(frame); frame.Save(Path.Combine(folder, name));
    }
    private sealed class MemorySettings : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new("zh-CN", false, true, "wasapi_shared", "auto", true, 220,
            [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }
}
