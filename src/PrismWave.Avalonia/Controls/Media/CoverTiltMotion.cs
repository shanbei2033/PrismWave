using Avalonia;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Pressure points into the screen. Unit length is the maximum tilt at a corner.</summary>
internal sealed class CoverTiltMotion
{
    private const double MaxAngle = 10 * Math.PI / 180;
    private Vector _velocity;
    private double _releaseTime;

    internal Vector Position { get; private set; }

    internal static Vector PressureAt(Point point, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return default;
        return new Vector(Math.Clamp(2 * point.X / size.Width - 1, -1, 1),
                          Math.Clamp(2 * point.Y / size.Height - 1, -1, 1)) / Math.Sqrt(2);
    }

    internal static Matrix Project(Vector pressure, Size size)
    {
        var length = pressure.Length;
        var side = Math.Max(size.Width, size.Height);
        if (length == 0 || side <= 0) return Matrix.Identity;

        // Rotate a rigid plane around the axis perpendicular to the pressure.
        // Its component along the pressure foreshortens by cos(angle), while
        // positive depth increases the perspective divisor at the pressed edge.
        var axis = pressure / length;
        var angle = MaxAngle * Math.Min(1, length);
        var shrink = Math.Cos(angle) - 1;
        var depth = Math.Sin(angle) / (3.2 * side);
        var xy = shrink * axis.X * axis.Y;
        return new Matrix(1 + shrink * axis.X * axis.X, xy, depth * axis.X,
                          xy, 1 + shrink * axis.Y * axis.Y, depth * axis.Y,
                          0, 0, 1);
    }

    // Exact damped spring step. Preserve velocity when the pointer changes direction.
    internal bool Advance(Vector target, bool releasing, double seconds)
    {
        _releaseTime = releasing ? _releaseTime + seconds : 0;
        var offset = Position - target;
        var decay = releasing ? 18.5 : 32;
        var attenuation = Math.Exp(-decay * seconds);
        var speed = _velocity + decay * offset;
        // Critical damping follows the mouse. Release peaks at ~5% after 160 ms.
        const double frequency = Math.PI / 0.16;
        var cos = releasing ? Math.Cos(frequency * seconds) : 1;
        var sin = releasing ? Math.Sin(frequency * seconds) / frequency : seconds;
        var next = (offset * cos + speed * sin) * attenuation;
        _velocity = (speed * cos - offset * (releasing ? frequency * frequency * sin : 0)) * attenuation - decay * next;
        if (_releaseTime >= 0.32 || (next.Length < 0.0005 && _velocity.Length < 0.02))
        {
            Reset();
            Position = target;
            return false;
        }
        Position = target + next;
        return true;
    }

    internal void Reset()
    {
        _releaseTime = 0;
        _velocity = Position = default;
    }
}
