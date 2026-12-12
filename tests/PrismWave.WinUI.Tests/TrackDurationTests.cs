using System.Reflection;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Library;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class TrackDurationTests
{
    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("--:--", 0)]
    [InlineData("03:60", 0)]
    [InlineData("-1:30", 0)]
    [InlineData("1:60:00", 0)]
    [InlineData("1:2:3:4", 0)]
    [InlineData("9223372036854775807:59", 0)]
    [InlineData(" 03:00 ", 180)]
    [InlineData("125:30", 7530)]
    [InlineData("1:02:03", 3723)]
    public void ParsesMusicDurationAndRejectsInvalidOrUnrepresentableValues(string? value, double expected) =>
        Assert.Equal(expected, TrackDuration.ParseSeconds(value));

    [Fact]
    public void AlbumDurationCombinesFallbackTextWithPreciseMetadata()
    {
        TrackModel Track(string id, string duration, double seconds = 0) => new(id, id, id, "Artist", "Album", duration, null, DurationSeconds: seconds);
        var tracks = new[] { Track("1", "03:00"), Track("2", "125:30"), Track("3", "bad", 30) };
        var format = typeof(AlbumsViewModel).GetMethod("FormatTotalDuration", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Equal("2 小时 9 分钟", format.Invoke(null, new object[] { tracks }));
    }
}
