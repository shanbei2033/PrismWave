using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Media;

public sealed partial class CoverTiltPresenter : Panel
{
    public Control? Artwork { get => ArtworkHost.Child; set => ArtworkHost.Child = value; }
    public CornerRadius CornerRadius { get => Plate.CornerRadius; set => Plate.CornerRadius = Glare.CornerRadius = value; }
    public bool LiftOnHover { get; set; }
    public bool ShadowOnHover { get; set; } = true;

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
    private bool _motionSuppressed;
    internal bool MotionSuppressed => _motionSuppressed;
    private double TargetLift => LiftOnHover && !_releasing ? 1 : 0;
    private Action<TimeSpan>? _activeFrame;
    internal Action<Action<TimeSpan>>? AnimationFrameSchedulerOverride { get; set; }

    public CoverTiltPresenter()
    {
        InitializeComponent();
        Plate.RenderTransform = _projection;
        Glare.Background = _reflection;
        // ItemsRepeater can rebind a still-attached card to a different album or artist.
        DataContextChanged += (_, _) =>
        {
            if (LiftOnHover && (_activeFrame != null || _motion.Lift != 0)) Reset();
        };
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
        if (!_motionSuppressed && e.Pointer.Type == PointerType.Mouse)
            SetTarget(CoverTiltMotion.PressureAt(e.GetPosition(this), Bounds.Size), releasing: false);
    }

    internal void SetMotionSuppressed(bool suppressed)
    {
        if (_motionSuppressed == suppressed) return;
        _motionSuppressed = suppressed;
        if (suppressed) Reset();
    }

    private void SetTarget(Vector target, bool releasing)
    {
        if (_motionSuppressed || !MotionPreferences.AnimationsEnabled || !IsEffectivelyVisible) return;
        _target = target;
        _releasing = releasing;
        if (_activeFrame is not null || (target == _motion.Position && TargetLift == _motion.Lift)
            || TopLevel.GetTopLevel(this) is not { } top) return;

        TimeSpan? previous = null;
        Action<Action<TimeSpan>> schedule = AnimationFrameSchedulerOverride ?? top.RequestAnimationFrame;
        void Tick(TimeSpan timestamp)
        {
            if (_activeFrame != Tick) return;
            if (_motionSuppressed || !IsEffectivelyVisible || !MotionPreferences.AnimationsEnabled)
            {
                Reset();
                return;
            }
            var seconds = previous is { } last ? Math.Clamp((timestamp - last).TotalSeconds, 0, 1d / 30) : 1d / 120;
            previous = timestamp;
            var moving = _motion.Advance(_target, _releasing, seconds, TargetLift);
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
        var scale = 1 + 0.05 * _motion.Lift;
        _projection.Matrix = CoverTiltMotion.Project(tilt, Bounds.Size) * Matrix.CreateScale(scale, scale);
        var lift = Math.Clamp(_motion.Lift, 0, 1);
        var strength = Math.Min(1, tilt.Length);
        Glare.Opacity = (LiftOnHover ? 0.13 : 0.08) * strength;
        if (strength == 0 && lift == 0)
        {
            Plate.BoxShadow = default;
            return;
        }

        if (!ShadowOnHover)
        {
            Plate.BoxShadow = default;
            return;
        }

        // Cast the shadow toward the lifted side. The highlight tracks the same edge.
        var direction = strength > 0 ? tilt / tilt.Length : default;
        if (strength > 0)
        {
            _reflection.StartPoint = new RelativePoint(0.5 - direction.X / 2, 0.5 - direction.Y / 2, RelativeUnit.Relative);
            _reflection.EndPoint = new RelativePoint(0.5 + direction.X / 2, 0.5 + direction.Y / 2, RelativeUnit.Relative);
        }
        var offset = (LiftOnHover ? 6 : 12) * strength;
        Plate.BoxShadow = new BoxShadows(new BoxShadow
        {
            OffsetX = -offset * direction.X,
            OffsetY = 4 * lift - offset * direction.Y,
            Blur = LiftOnHover ? 14 : 24,
            Color = Color.FromArgb((byte)(LiftOnHover ? 78 * lift + 55 * strength : 90 * strength), 0, 0, 0)
        });
    }
}
