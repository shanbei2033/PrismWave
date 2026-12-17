using Avalonia;
using PrismWave.Avalonia.Controls.Media;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class CoverFlightMotionTests
{
    [Fact]
    public void PerspectiveProjectionPinsTheRotationAxisAtTheCoverCenter()
    {
        var center = CoverFlightMotion.ProjectPoint(0, 0, 0, Math.PI / 3, 420 * 4.5);
        var upright = CoverFlightMotion.ProjectPoint(140, -100, 0, 0, 420 * 4.5);
        var rotated = CoverFlightMotion.ProjectPoint(140, -100, 0, Math.PI / 3, 420 * 4.5);

        Assert.Equal(0, center.X, 8);
        Assert.Equal(0, center.Y, 8);
        Assert.InRange(rotated.X, 0, upright.X);
        Assert.NotEqual(upright.X, rotated.X);
        Assert.True(rotated.Y > upright.Y && rotated.Y < 0);
    }

    [Fact]
    public void ReversalInterpolationPreservesStartingVelocityAndSettlesAtTarget()
    {
        const double from = 12;
        const double to = 0;
        const double velocity = 3;
        const double duration = .4;
        var start = CoverFlightMotion.Hermite(from, to, velocity, duration, 0);
        var middle = CoverFlightMotion.Hermite(from, to, velocity, duration, .01);
        var end = CoverFlightMotion.Hermite(from, to, velocity, duration, 1);

        Assert.Equal(from, start.Value, 8);
        Assert.Equal(velocity, start.Velocity, 8);
        Assert.True(middle.Value > from); // momentum carries into the reversal for a beat
        Assert.Equal(to, end.Value, 8);
        Assert.Equal(0, end.Velocity, 8);
    }

    [Fact]
    public void FastAngularReversalDoesNotClampTheStartingVelocity()
    {
        const double from = 1.6;
        const double to = 0;
        const double velocity = 20.9;
        const double duration = .25;
        var start = CoverFlightMotion.Hermite(from, to, velocity, duration, 0);
        var next = CoverFlightMotion.Hermite(from, to, velocity, duration, .01);

        Assert.Equal(from, start.Value, 8);
        Assert.Equal(velocity, start.Velocity, 8);
        Assert.True(next.Value > from);
    }

    [Fact]
    public void TwoDimensionalReversalKeepsVelocityAcrossTheWholePath()
    {
        var from = new Point(80, 120);
        var to = new Point(400, 20);
        var velocity = new Vector(-7, 18);
        var start = CoverFlightMotion.Hermite(from, to, velocity, .3, 0);
        var next = CoverFlightMotion.Hermite(from, to, velocity, .3, .001);

        Assert.Equal(from, start.Position);
        Assert.Equal(velocity.X, start.Velocity.X, 8);
        Assert.Equal(velocity.Y, start.Velocity.Y, 8);
        Assert.True(next.Position.X < from.X);
        Assert.True(next.Position.Y > from.Y);
    }

    [Theory]
    [InlineData(true, 6.283185307179586)]
    [InlineData(false, 0)]
    public void MotionSettlesOnTheFrontFacingArtwork(bool expanding, double target)
    {
        Assert.Equal(target, CoverFlightMotion.RotationTarget(expanding), 8);
    }
}
