using Avalonia;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Small, deterministic pieces of the shared-cover rigid-body motion.</summary>
internal static class CoverFlightMotion
{
    internal const double ArtworkSide = 420;
    internal const double LayerSide = 560;
    internal const double LayerCenter = LayerSide / 2;
    // Desired visible slab width in DIP; keep the physical depth constant as the
    // cover travels between the dock and FullPlay so the side remains obvious.
    internal const double CardThickness = 13;

    internal static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// Hermite interpolation with velocity in units per second. The end settles at rest;
    /// the starting velocity survives a mid-flight reversal.
    /// </summary>
    internal static (double Value, double Velocity) Hermite(
        double from, double to, double startingVelocity, double durationSeconds, double t)
    {
        t = Math.Clamp(t, 0, 1);
        durationSeconds = Math.Max(.001, durationSeconds);
        var tangent = startingVelocity * durationSeconds;
        var t2 = t * t;
        var t3 = t2 * t;
        var h10 = t3 - 2 * t2 + t;
        var h01 = -2 * t3 + 3 * t2;
        var value = from + h10 * tangent + h01 * (to - from);
        var derivative = (3 * t2 - 4 * t + 1) * tangent
            + (-6 * t2 + 6 * t) * (to - from);
        return (value, derivative / durationSeconds);
    }

    internal static (Point Position, Vector Velocity) Hermite(
        Point from, Point to, Vector startingVelocity, double durationSeconds, double t)
    {
        t = Math.Clamp(t, 0, 1);
        durationSeconds = Math.Max(.001, durationSeconds);
        var tangent = startingVelocity * durationSeconds;
        var t2 = t * t;
        var t3 = t2 * t;
        var h10 = t3 - 2 * t2 + t;
        var h01 = -2 * t3 + 3 * t2;
        var delta = to - from;
        var position = from + tangent * h10 + delta * h01;
        var derivative = tangent * (3 * t2 - 4 * t + 1)
            + delta * (-6 * t2 + 6 * t);
        return (position, derivative / durationSeconds);
    }

    internal static Point ProjectPoint(double x, double y, double z, double angle, double focalLength)
    {
        var sine = Math.Sin(angle);
        var cosine = Math.Cos(angle);
        var rotatedX = x * cosine + z * sine;
        var rotatedZ = -x * sine + z * cosine;
        var denominator = Math.Max(focalLength * .45, focalLength - rotatedZ);
        return new Point(focalLength * rotatedX / denominator, focalLength * y / denominator);
    }

    internal static double RotationTarget(bool expanding) => expanding ? Math.Tau : 0;
}
