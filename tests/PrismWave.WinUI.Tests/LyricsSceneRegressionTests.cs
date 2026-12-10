using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class LyricsSceneRegressionTests
{
    [Fact]
    public void PlaybackLineChange_DoesNotSnapManualBrowseOnTransitionCompletion()
    {
        var scene = CreateScene();
        scene.UpdatePlaybackSample(0.9, true, LyricsPositionUpdateKind.TrackChanged, 0, 600);
        scene.ScrollBy(400, 600);
        var browseOffset = scene.ScrollOffset;

        scene.Advance(0.2, 600);
        scene.Advance(0.6, 600);

        Assert.True(scene.IsManualBrowsing);
        Assert.Equal(browseOffset, scene.ScrollOffset);
        Assert.Equal(1, scene.ActiveIndex);
        scene.EndManualBrowse(0.6, 600);
        scene.Advance(0.8, 600);
        Assert.Equal(scene.GetLineCenter(1), scene.ScrollOffset, 6);
    }

    [Fact]
    public void LongSeek_DoesNotRebaseScrollWhileManuallyBrowsing()
    {
        var scene = CreateScene();
        scene.UpdatePlaybackSample(0, false, LyricsPositionUpdateKind.TrackChanged, 0, 600);
        scene.ScrollBy(200, 600);
        var browseOffset = scene.ScrollOffset;

        scene.UpdatePlaybackSample(8, false, LyricsPositionUpdateKind.Seek, 1, 600);
        scene.Advance(2, 600);

        Assert.Equal(browseOffset, scene.ScrollOffset);
    }

    [Fact]
    public void VisibleRangeAndHitTest_MatchLinearReferenceAcrossVariableHeightLines()
    {
        var random = new Random(173);
        var scene = new LyricsSceneController();
        scene.SetLyrics(Enumerable.Range(0, 2000).Select(i => new LyricLineModel(i, "", "Line")).ToArray(), 1);
        scene.SetLineMetrics(Enumerable.Range(0, 2000).Select(_ => random.Next(20, 220) * 1d).ToArray(), 2);
        for (var sample = 0; sample < 500; sample++)
        {
            scene.ScrollBy(random.Next(-4000, 8000), 900);
            var height = random.Next(1, 1500);
            var (start, end) = scene.GetVisibleRange(height, 32);
            var expected = Enumerable.Range(0, scene.LineCount).Where(i =>
            {
                var bounds = scene.GetLineBounds(i);
                return bounds.Bottom >= scene.ScrollOffset - height / 2d - 32
                    && bounds.Top <= scene.ScrollOffset + height / 2d + 32;
            }).ToArray();
            Assert.Equal(expected, Enumerable.Range(start, end - start));
            var y = random.Next(-200, height + 200);
            var sceneY = scene.ScrollOffset + y - height / 2d;
            var hit = Enumerable.Range(0, scene.LineCount).FirstOrDefault(i =>
                sceneY >= scene.GetLineBounds(i).Top && sceneY <= scene.GetLineBounds(i).Bottom, -1);
            Assert.Equal(hit, scene.HitTest(y, height));
        }
    }

    [Fact]
    public void EmptyAndInvalidViewports_ReturnEmptyRanges()
    {
        var scene = new LyricsSceneController();
        Assert.Equal((0, 0), scene.GetVisibleRange(900));
        Assert.Equal(-1, scene.HitTest(450, 900));
        scene = CreateScene();
        Assert.Equal((0, 0), scene.GetVisibleRange(double.NaN));
        Assert.Equal((0, 0), scene.GetVisibleRange(900, double.PositiveInfinity));
        Assert.Equal(-1, scene.HitTest(double.NaN, 900));
    }

    [Fact]
    public void KaraokeCache_PreservesOriginalSemanticsIncludingUnorderedAndEmptySegments()
    {
        LyricSegmentModel[][] cases =
        [
            [new(0, 1, "a "), new(2, 3, "bbb"), new(3, 3, "z"), new(4, 5, "中 文")],
            [new(2, 4, "abc"), new(0, 1, "def"), new(5, 6, "x")],
            [new(0, 1, "  "), new(1, 2, "\t")],
            [new(0, double.NaN, "a"), new(2, 3, "bc")]
        ];
        var scene = new LyricsSceneController();
        foreach (var segments in cases)
        {
            scene.SetLyrics([new(0, "", "test", segments)], 1);
            for (var t = 0d; t <= 7; t += 0.125)
            {
                scene.UpdatePlaybackSample(t, false, LyricsPositionUpdateKind.Seek, t, 900);
                var total = segments.Sum(s => s.Text.Count(c => !char.IsWhiteSpace(c)));
                var completed = 0d;
                foreach (var segment in segments)
                {
                    var length = segment.Text.Count(c => !char.IsWhiteSpace(c));
                    if (t >= segment.EndSeconds) { completed += length; continue; }
                    if (t > segment.StartSeconds)
                        completed += length * Math.Clamp((t - segment.StartSeconds) / Math.Max(0.001, segment.EndSeconds - segment.StartSeconds), 0, 1);
                    break;
                }
                var expected = total == 0 ? 0 : Math.Clamp(completed / total, 0, 1);
                Assert.Equal(expected, scene.GetLineVisualState(0).KaraokeProgress, 12);
            }
        }
    }

    private static LyricsSceneController CreateScene()
    {
        var scene = new LyricsSceneController();
        scene.SetLyrics(Enumerable.Range(0, 10).Select(i => new LyricLineModel(i, "", $"Line {i}")).ToArray(), 1);
        scene.SetLineMetrics(Enumerable.Repeat(52d, 10).ToArray(), 2);
        return scene;
    }
}
