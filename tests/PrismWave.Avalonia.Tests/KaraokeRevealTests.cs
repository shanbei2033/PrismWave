using System.Globalization;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using PrismWave.Avalonia.Controls.Lyrics;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class KaraokeRevealTests
{
    [AvaloniaFact]
    public void RevealFollowsProportionalGlyphsAndWrappedLines()
    {
        const string text = "Wi WWW iii";
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Arial"), 32, Brushes.White) { MaxTextWidth = 100 };
        var reveal = new LyricsKaraokeReveal(text, formatted);
        var firstGlyph = formatted.BuildHighlightGeometry(default, 0, 1)!.Bounds;
        var halfwayFirst = reveal.Resolve(0.5 / 8);
        Assert.Equal(firstGlyph.Width / 2, halfwayFirst.Partial.Width, 5);
        Assert.Null(halfwayFirst.Completed);
        var halfwaySecond = reveal.Resolve(1.5 / 8);
        var secondGlyph = formatted.BuildHighlightGeometry(default, 1, 1)!.Bounds;
        Assert.Equal(secondGlyph.Width / 2, halfwaySecond.Partial.Width, 5);
        Assert.True(firstGlyph.Width > secondGlyph.Width);
        var last = reveal.Resolve(7.5 / 8);
        Assert.True(last.Partial.Y > firstGlyph.Y, "Progress must reach a wrapped line instead of clipping every row at the same x.");
        Assert.NotNull(last.Completed);
        Assert.True(last.Completed!.Bounds.Height > firstGlyph.Height);
    }
}
