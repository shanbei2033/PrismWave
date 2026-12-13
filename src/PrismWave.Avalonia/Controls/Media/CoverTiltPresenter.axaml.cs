using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Media;

public sealed partial class CoverTiltPresenter : Panel
{
    private readonly CoverTiltMotion _motion = new();
    private readonly MatrixTransform _projection = new();
    private readonly LinearGradientBrush _reflection = new()
    {
        GradientStops =
        [
            new GradientStop(Colors.White, 0),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.78)
        ]
    };
    private Vector _target;
    private bool _releasing;
    private Action<TimeSpan>? _activeFrame;
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }

    public CoverTiltPresenter()
    {
        InitializeComponent();
        Plate.RenderTransform = _projection;
        Glare.Background = _reflection;
        AttachedToVisualTree += (_, _) => MotionPreferences.Changed += MotionChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            MotionPreferences.Changed -= MotionChanged;
            Reset();
        };
        PointerEntered += Follow;
        PointerMoved += Follow;
        PointerExited += (_, e) =>
        {
            if (e.Pointer.Type == PointerType.Mouse) SetTarget(default, releasing: true);
        };
    }

    private void MotionChanged(object? sender, EventArgs e)
    {
        if (MotionPreferences.AnimationsEnabled) return;
        if (Dispatcher.UIThread.CheckAccess()) Reset();
        else Dispatcher.UIThread.Post(Reset);
    }

    private void Reset()
    {
        _activeFrame = null;
        _target = default;
        _releasing = false;
        _motion.Reset();
        ApplyPose();
    }

    private void Follow(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse)
            SetTarget(CoverTiltMotion.PressureAt(e.GetPosition(this), Bounds.Size), releasing: false);
    }

    private void SetTarget(Vector target, bool releasing)
    {
        if (!MotionPreferences.AnimationsEnabled || !IsEffectivelyVisible) return;
        _target = target;
        _releasing = releasing;
        if (_activeFrame is not null || target == _motion.Position || TopLevel.GetTopLevel(this) is not { } top) return;

        TimeSpan? previous = null;
        Action<Action<TimeSpan>> schedule = AnimationFrameSchedulerOverride ?? top.RequestAnimationFrame;
        void Tick(TimeSpan timestamp)
        {
            if (_activeFrame != Tick) return;
            if (!IsEffectivelyVisible || !MotionPreferences.AnimationsEnabled)
            {
                Reset();
                return;
            }
            var seconds = previous is { } last ? Math.Clamp((timestamp - last).TotalSeconds, 0, 1d / 30) : 1d / 120;
            previous = timestamp;
            var moving = _motion.Advance(_target, _releasing, seconds);
            ApplyPose();
            if (moving) schedule(_activeFrame);
            else _activeFrame = null;
        }
        _activeFrame = Tick;
        schedule(_activeFrame);
    }

    private void ApplyPose()
    {
        var tilt = _motion.Position;
        _projection.Matrix = CoverTiltMotion.Project(tilt, Bounds.Size);
        var strength = Math.Min(1, tilt.Length);
        Glare.Opacity = 0.08 * strength;
        if (strength == 0)
        {
            Plate.BoxShadow = default;
            return;
        }

        // Cast the shadow toward the lifted side. The highlight tracks the same edge.
        var direction = tilt / tilt.Length;
        _reflection.StartPoint = new RelativePoint(0.5 - direction.X / 2, 0.5 - direction.Y / 2, RelativeUnit.Relative);
        _reflection.EndPoint = new RelativePoint(0.5 + direction.X / 2, 0.5 + direction.Y / 2, RelativeUnit.Relative);
        Plate.BoxShadow = new BoxShadows(new BoxShadow
        {
            OffsetX = -12 * direction.X * strength,
            OffsetY = -12 * direction.Y * strength,
            Blur = 24,
            Color = Color.FromArgb((byte)(90 * strength), 0, 0, 0)
        });
    }
}
