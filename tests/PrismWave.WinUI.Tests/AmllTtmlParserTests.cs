using System.Xml;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class AmllTtmlParserTests
{
    private static string Wrap(string lines) => $"""
        <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
        <head><metadata><p begin="0">ignore</p></metadata></head><body><div>{lines}</div></body></tt>
        """;

    [Fact]
    public void PreservesSongClockAndPausesBetweenWords()
    {
        var doc = AmllTtmlParser.Parse(Wrap("""
            <p begin="00:00:01.000" end="00:00:02.000"><span begin="00:00:01.000" end="00:00:01.350">甲</span><span begin="00:00:01.600" end="00:00:02.000">乙</span></p>
            """));
        var line = Assert.Single(doc.Lines);
        Assert.Equal("甲乙", line.Text);
        Assert.Equal(1, line.TimeSeconds);
        Assert.Equal([(1d, 1.35), (1.6, 2d)], line.TimedSegments.Select(x => (x.StartSeconds, x.EndSeconds)));
        var scene = new LyricsSceneController();
        scene.SetLyrics(doc.Lines, 1);
        scene.SetLineMetrics([68], 28);
        foreach (var position in new[] { 1.35, 1.51, 1.6 })
        {
            scene.UpdatePlaybackSample(position, false, LyricsPositionUpdateKind.TrackChanged, 0, 600);
            Assert.Equal(.5, scene.GetLineVisualState(0).KaraokeProgress, 5);
        }
    }

    [Fact]
    public void KeepsLeadSpacesPunctuationAndOverlappingSyllablesOnly()
    {
        var doc = AmllTtmlParser.Parse(Wrap("""
            <p begin="1m" end="1:02.1"><span begin="60.000" end="61001ms">one</span> <span begin="61s" end="62s">two</span>!<span ttm:role="x-bg"><span begin="61" end="62">bg</span></span><span ttm:role="x-translation">trans</span><span ttm:role="x-roman">roma</span></p>
            <p begin="0.1h">chorus</p><p begin="360" ttm:agent="v2">second</p>
            """));
        Assert.Equal(["one two!", "chorus", "second"], doc.Lines.Select(l => l.Text));
        var first = doc.Lines[0];
        Assert.Equal(first.Text, string.Concat(first.TimedSegments.Select(t => t.Text)));
        Assert.Equal(61.001, first.TimedSegments[0].EndSeconds, 6);
        Assert.Equal(61, first.TimedSegments[1].StartSeconds);
        Assert.Equal(360, doc.Lines[1].TimeSeconds);
        Assert.True(doc.Lines[1].HighlightWholeLine);
    }

    [Fact]
    public void InvalidAndUntimedSpansNeverCreateTiming()
    {
        var doc = AmllTtmlParser.Parse(Wrap("""
            <p begin="1"><span begin="1" end="1">a</span><span begin="1" end="2f">b</span></p>
            <p begin="00:67:00">invalid</p><p begin="1:01:02.5">line</p>
            """));
        Assert.False(doc.HasTimedSegments);
        Assert.Equal([1, 3662.5], doc.Lines.Select(l => l.TimeSeconds));
    }

    [Fact]
    public void RejectsDtdBrokenXmlForeignNamespaceAndExcessiveComplexity()
    {
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse("<!DOCTYPE tt [<!ENTITY e 'x'>]>" + Wrap("&e;")));
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse(Wrap("<p>")));
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse("<tt><body/></tt>"));
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse(Wrap(string.Concat(Enumerable.Repeat("<div>", 40)))));
        Assert.Throws<XmlException>(() => AmllTtmlParser.Parse(Wrap(new string('x', 1_048_576))));
    }
}
