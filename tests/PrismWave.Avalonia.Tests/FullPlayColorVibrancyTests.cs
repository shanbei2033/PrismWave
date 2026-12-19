using System.Numerics;
using PrismWave.Avalonia.Controls.Media;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayColorVibrancyTests
{
    [Fact]
    public void BoostChroma_IncreasesColoredPixelsWithoutChangingTheirLuminance()
    {
        var original = new Vector3(.65f, .2f, .12f);
        var boosted = FullPlayColorField.BoostChroma(original);

        Assert.True(Chroma(boosted) > Chroma(original));
        Assert.InRange(Math.Abs(Luminance(boosted) - Luminance(original)), 0, .00001f);
        Assert.True(boosted.X > boosted.Y && boosted.Y > boosted.Z);
    }

    [Theory]
    [InlineData(.3f)]
    [InlineData(.6f)]
    [InlineData(.9f)]
    public void BoostChroma_LeavesNeutralPixelsUnchanged(float gray)
    {
        var neutral = new Vector3(gray);

        Assert.Equal(neutral, FullPlayColorField.BoostChroma(neutral));
    }

    private static float Luminance(Vector3 color) =>
        Vector3.Dot(color, new Vector3(.213f, .715f, .072f));

    private static float Chroma(Vector3 color) =>
        Math.Max(color.X, Math.Max(color.Y, color.Z)) - Math.Min(color.X, Math.Min(color.Y, color.Z));
}
