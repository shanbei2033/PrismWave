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
    public void SoftEdgesKeepMovingRowsSeparatedAndAlignedWithHitTesting()
    {
        var stage = new LyricsStage { SoftEdges = true, SingleLine = true, LyricFontSize = 48, ActiveLineVerticalOffset = 56 };
        var window = Window(stage, 760, 760);
        try
        {
            string[] words = ["风吹过长长的街", "月亮落在窗台", "听见远方的海", "清晨醒过来",
                "云在天边慢慢散开", "路灯一盏一盏地熄灭，清晨的第一缕阳光照进了窗台"];
            stage.SetLyrics(Enumerable.Range(0, 28).Select(i => new LyricLineModel(i, "", words[i % words.Length])).ToArray(), 1);
            var scene = Field<LyricsSceneController>(stage, "_scene");
            scene.UpdatePlaybackSample(8, true, LyricsPositionUpdateKind.TrackChanged, 0, stage.Bounds.Height);
            var update = typeof(LyricsStage).GetMethod("UpdateVisuals", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var clock in new[] { 0, 1, 1.08, 1.16, 1.24, 1.34, 2, 2.34, 3, 3.16, 3.50 })
            {
                scene.Advance(clock, stage.Bounds.Height);
                update.Invoke(stage, null);
                Render(window);
                Save(window, $"rows-{clock:0.00}.png");
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var peaks = new byte[frame.Size.Height];
                for (var y = 0; y < peaks.Length; y++)
                for (var x = 30; x < 200; x++)
                    peaks[y] = Math.Max(peaks[y], System.Runtime.InteropServices.Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4));
                for (var i = scene.ActiveIndex - 3; i <= scene.ActiveIndex + 3; i++)
                {
                    var center = (int)Math.Round(stage.Bounds.Height / 2 - 56 + scene.GetLineCenter(i) - scene.ScrollOffset);
                    if (center < 55 || center > peaks.Length - 55) continue;
                    Assert.Equal(i, scene.HitTest(center + 56, stage.Bounds.Height));
                    Assert.True(peaks[(center - 12)..(center + 12)].Max() > 8, $"Missing row {i} at {clock}s, y={center}");
                    var gap = (int)Math.Round(center + scene.GetLineBounds(i).Height / 2);
                    Assert.True(peaks[gap] < 5, $"Overlapping row {i} at {clock}s, y={gap}");
                }
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void RightFadePreservesBrightnessOfInactiveLineAtTheLeft()
    {
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48 };
        var window = Window(stage, 720, 600);
        try
        {
            const string text = "长长的街灯沿着河岸一直延伸到城市的另一端";
            stage.SetLyrics(Enumerable.Range(0, 6).Select(i => new LyricLineModel(i, "", text)).ToArray(), 1);
            Sample(stage, 2.5);
            int Peak(bool soft)
            {
                stage.SoftEdges = soft;
                Render(window);
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var peak = 0;
                for (var y = 135; y < 180; y++)
                for (var x = 30; x < 240; x++)
                    peak = Math.Max(peak, (int)System.Runtime.InteropServices.Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4));
                return peak;
            }
            var baseline = Peak(false);
            Assert.True(baseline > 20);
            Assert.InRange(Peak(true), baseline - 2, baseline + 2);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void SoftEdgesFadeScrolledTextAndSpreadInkBeyondTheGlyphs()
    {
        const int width = 720, height = 600;
        var stage = new LyricsStage { SingleLine = true, LyricFontSize = 48, InactiveLineBlurEnabled = false };
        var window = Window(stage, width, height);
        try
        {
            stage.SetLyrics(Enumerable.Range(0, 17).Select(i => new LyricLineModel(i, "", new string('H', 40))).ToArray(), 1);
            Sample(stage, 8.45);
            stage.SetManualBrowsing(true);
            Render(window);
            var scene = Field<LyricsSceneController>(stage, "_scene");
            var linePitch = scene.GetLineCenter(9) - scene.GetLineCenter(8);
            window.Height = Math.Round(linePitch * 8);
            Render(window);
            byte[] Capture(bool soft)
            {
                stage.SoftEdges = soft;
                Render(window);
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var pixels = new byte[frame.RowBytes * frame.Size.Height];
                System.Runtime.InteropServices.Marshal.Copy(frame.Address, pixels, 0, pixels.Length);
                return pixels;
            }
            var original = Capture(false);
            var faded = Capture(true);
            var h = faded.Length / (width * 4);
            int Peak(byte[] pixels, int x, int y, int w, int rows)
            {
                int peak = 0;
                for (var j = y; j < y + rows; j++)
                for (var i = x; i < x + w; i++)
                    peak = Math.Max(peak, (int)pixels[(j * width + i) * 4]);
                return peak;
            }
            Assert.True(Peak(original, 0, h / 2 - 20, 32, 40) > 150);
            Assert.InRange(Peak(faded, 0, h / 2 - 20, 3, 40), 0, 2);
            Assert.InRange(Peak(faded, 12, h / 2 - 20, 16, 40), 12, 160);
            Assert.InRange(Peak(faded, 0, 0, width, 3), 0, 2);
            Assert.InRange(Peak(faded, 0, h - 3, width, 3), 0, 2);
            Assert.InRange(Peak(faded, width - 3, 0, 3, h), 0, 2);
            Assert.InRange(Peak(faded, 0, 8, width, 8), 1, 60);
            Assert.InRange(Peak(faded, 0, h - 8, width, 8), 0, 2);
            Assert.InRange(Peak(faded, width - 28, h / 2 - 22, 16, 44), 12, 160);
            // A pure opacity ramp cannot put ink in the gaps between previously sharp strokes.
            foreach (var start in new[] { 10, width - 38 })
                Assert.Contains(Enumerable.Range(start, 28), x =>
                    Enumerable.Range(h / 2 - 20, 40).Any(y =>
                        original[(y * width + x) * 4] == 0 && faded[(y * width + x) * 4] > 5));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LeftFadeFollowsHorizontalTravelAndResetsForTheNextLine()
    {
        var stage = new LyricsStage { SingleLine = true, SoftEdges = true, LyricFontSize = 48 };
        var window = Window(stage, 800, 600);
        try
        {
            const string words = "Morning light fills the street as the city slowly wakes up";
            stage.SetLyrics([new(0, "", words), new(10, "", "Morning"), new(20, "", words)], 1);
            byte[] LeftPixels(string name)
            {
                Render(window);
                Save(window, $"left-{name}.png");
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var pixels = new byte[60 * 60];
                for (var y = 0; y < 60; y++)
                for (var x = 0; x < 60; x++)
                    pixels[y * 60 + x] = System.Runtime.InteropServices.Marshal.ReadByte(frame.Address,
                        (270 + y) * frame.RowBytes + x * 4);
                return pixels;
            }
            Sample(stage, 0);
            var start = LeftPixels("start");
            stage.SoftEdges = false;
            var baseline = LeftPixels("baseline");
            Assert.True(baseline.Max() > 150);
            void AssertFullInitial(byte[] pixels)
            {
                // Masked text uses grayscale rather than subpixel antialiasing.
                // Verify the first letter's strokes in three bands, allowing for edge coverage.
                for (var x = 30; x < 60; x += 10)
                {
                    int Ink(byte[] data) => data.Where((_, i) => i % 60 >= x && i % 60 < x + 10).Sum(b => (int)b);
                    var expected = Ink(baseline);
                    Assert.InRange(Ink(pixels), expected * 0.94, expected * 1.06);
                }
                Assert.Equal(baseline.Max(), pixels.Max());
            }
            AssertFullInitial(start);
            stage.SoftEdges = true;
            Sample(stage, 5);
            var shifted = LeftPixels("shifted");
            Assert.True(Field<double>(Line(stage, 0), "_horizontalOffset") > 28);
            Assert.True(shifted.Max() > 150);
            Assert.All(shifted.Where((_, i) => i % 60 < 3), value => Assert.InRange(value, 0, 2));
            stage.UpdatePlaybackSample(5, false, LyricsPositionUpdateKind.PauseResume);
            Assert.Equal(shifted, LeftPixels("paused"));
            Sample(stage, 10);
            AssertFullInitial(LeftPixels("next"));
            Sample(stage, 20);
            Assert.Equal(start, LeftPixels("reset"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ClippedInactiveLineDisappearsBeforeBottomAtFractionalScale()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var stage = new LyricsStage
        {
            Width = 832, Height = 762, SoftEdges = true, SingleLine = true,
            LyricFontSize = 48, ActiveLineVerticalOffset = 56
        };
        var window = Window(new Viewbox { Child = stage, Stretch = Stretch.Fill }, 1040, 953);
        try
        {
            const string words = "Night after night we watched the morning light fill the avenue";
            stage.SetLyrics(Enumerable.Range(0, 16).Select(i => new LyricLineModel(i, "", words)).ToArray(), 1);
            Sample(stage, 2.5);
            Render(window);
            var scene = Field<LyricsSceneController>(stage, "_scene");
            var delta = scene.GetLineCenter(8) - scene.ScrollOffset - stage.Height / 2 - 56;
            window.MouseWheel(new Point(200, 350), new Vector(0, -delta / 38));
            Render(window);
            Save(window, "bottom-crossing.png");
            int Peak(int first, int last)
            {
                using var image = window.CaptureRenderedFrame()!;
                using var frame = image.Lock();
                var peak = 0;
                for (var y = frame.Size.Height - last; y < frame.Size.Height - first; y++)
                for (var x = 40; x < 900; x++)
                    peak = Math.Max(peak, (int)System.Runtime.InteropServices.Marshal.ReadByte(frame.Address, y * frame.RowBytes + x * 4));
                return peak;
            }
            Assert.Equal(0, Peak(0, 14));
            Assert.InRange(Peak(80, 110), 15, 175);
            Assert.True(Peak(165, 210) > 175);
            stage.SoftEdges = false;
            Render(window);
            Assert.True(Peak(0, 14) > 5, "The control frame must have visible strokes at the clipping edge.");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void OnlyTheCurrentLyricKeepsSharpEdgesUnlessBrowsing()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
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
                    if (i == active || stage.IsManualBrowsing) Assert.Equal(sharp[i], actual[i]);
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
            Save(window, "browse-sharp.png");
            var browseOffset = scene.ScrollOffset;
            scene.Advance(14.01, stage.Bounds.Height);
            scene.Advance(14.40, stage.Bounds.Height);
            Assert.Equal(browseOffset, scene.ScrollOffset);
            Check(5);
            stage.EndManualBrowse();
            Check(5);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FullPlayBrowsingStaysSharpUntilIdleOrLyricClickWhilePaused()
    {
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var playback = new PlaybackViewModel(Stub<IPlaybackService>(), Stub<ILyricsService>());
        for (var i = 0; i < 20; i++)
            playback.Lyrics.Add(new LyricLineDisplayModel(new LyricLineModel(i * 10, "", $"第 {i} 行，听见远方的海")));
        var page = new FullPlayPage(playback, new MemorySettings());
        var window = Window(page, 1440, 900);
        try
        {
            await Task.Delay(350);
            Render(window);
            var stage = page.FindControl<LyricsStage>("LyricsStageHost")!;
            var scene = Field<LyricsSceneController>(stage, "_scene");
            var point = stage.TranslatePoint(new Point(100, stage.Bounds.Height / 2 - stage.ActiveLineVerticalOffset), window)!.Value;
            var pitch = scene.GetLineCenter(1) - scene.GetLineCenter(0);
            double Blur(int i) => Field<double>(Line(stage, i), "_blurMix");
            var samples = new List<double>();
            Line(stage, 1).PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.OpacityProperty) samples.Add(Blur(1));
            };
            Assert.Equal(1, Blur(1));
            window.MouseWheel(point, new Vector(0, -pitch / 38));
            Assert.True(stage.IsManualBrowsing);
            await Task.Delay(250);
            Render(window);
            Assert.Contains(samples, mix => mix > 0 && mix < 1);
            Assert.Equal(0, Blur(1));
            Assert.Equal(0, Blur(3));
            window.MouseWheel(point, new Vector(0, -pitch / 38));
            Assert.Equal(0, Blur(3));
            Save(window, "browse-wheel.png");
            Assert.Equal(TimeSpan.FromSeconds(4), Field<DispatcherTimer>(page, "_lyricsReturnTimer").Interval);
            await Task.Delay(1000);
            window.MouseWheel(point, new Vector(0, -pitch / 38));
            await Task.Delay(3250);
            Assert.True(stage.IsManualBrowsing);
            Assert.Equal(0, Blur(3));
            await Task.Delay(1100);
            Render(window);
            Assert.False(stage.IsManualBrowsing);
            Assert.Equal(scene.GetLineCenter(0), scene.ScrollOffset, 3);
            Assert.Equal(1, Blur(1));
            Save(window, "browse-idle.png");

            window.MouseDown(point, MouseButton.Left);
            var end = new Point(point.X, point.Y - pitch * 2);
            window.MouseMove(end);
            window.MouseUp(end, MouseButton.Left);
            await Task.Delay(250);
            Render(window);
            Assert.True(stage.IsManualBrowsing);
            Assert.Equal(0, Blur(2));
            samples.Clear();
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.False(stage.IsManualBrowsing);
            Assert.Equal(20, playback.PositionSeconds);
            await Task.Delay(250);
            Render(window);
            Assert.Contains(samples, mix => mix > 0 && mix < 1);
            Assert.Equal(2, scene.ActiveIndex);
            Assert.Equal(0, Blur(2));
            Assert.Equal(1, Blur(1));
            Save(window, "browse-click.png");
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
