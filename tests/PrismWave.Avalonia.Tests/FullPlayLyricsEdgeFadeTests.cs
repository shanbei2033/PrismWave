using PrismWave.Avalonia.Controls.Lyrics;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayLyricsEdgeFadeTests
{
    [Fact]
    public void EdgeFadeIsSmoothSymmetricAndKeepsTheViewportCenterFullyVisible()
    {
        const double viewport = 600;
        const double lineHeight = 52;

        var center = LyricsStage.EdgeFadeOpacity(viewport / 2, lineHeight, viewport);
        var nearTop = LyricsStage.EdgeFadeOpacity(8, lineHeight, viewport);
        var nearerTop = LyricsStage.EdgeFadeOpacity(-8, lineHeight, viewport);
        var nearBottom = LyricsStage.EdgeFadeOpacity(viewport - 8, lineHeight, viewport);
        var nearerBottom = LyricsStage.EdgeFadeOpacity(viewport + 8, lineHeight, viewport);

        Assert.Equal(1, center);
        Assert.InRange(nearTop, 0, 1);
        Assert.True(nearTop < center);
        Assert.True(nearerTop < nearTop);
        Assert.Equal(nearTop, nearBottom, 10);
        Assert.Equal(nearerTop, nearerBottom, 10);
        Assert.Equal(0, LyricsStage.EdgeFadeOpacity(-lineHeight / 2, lineHeight, viewport));
        Assert.Equal(0, LyricsStage.EdgeFadeOpacity(viewport + lineHeight / 2, lineHeight, viewport));
    }
}
