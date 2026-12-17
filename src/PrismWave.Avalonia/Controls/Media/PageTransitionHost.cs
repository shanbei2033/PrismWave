using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Retains outgoing content until the next view settles, including interrupted navigation.</summary>
public sealed class PageTransitionHost : Panel
{
    public static readonly StyledProperty<Control?> ContentProperty =
        AvaloniaProperty.Register<PageTransitionHost, Control?>(nameof(Content));
    private Decorator? _current;
    private CancellationTokenSource? _motion;
    private bool _animateOnLoad;
    internal bool? AnimationsEnabledOverride { get; set; }
    private bool MotionEnabled => AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled;
    public Control? Content { get => GetValue(ContentProperty); set => SetValue(ContentProperty, value); }
    public TimeSpan TransitionDuration { get; set; } = TimeSpan.FromMilliseconds(240);
    public bool AnimateInitialContent { get; set; }
    internal event Action? BackdropChanged;
    internal Task TransitionTask { get; private set; } = Task.CompletedTask;

    public PageTransitionHost()
    {
        ClipToBounds = true;
        AttachedToVisualTree += (_, _) => MotionPreferences.Changed += MotionPreferences_Changed;
        DetachedFromVisualTree += (_, _) =>
        {
            MotionPreferences.Changed -= MotionPreferences_Changed;
            Settle();
        };
        Loaded += (_, _) =>
        {
            if (!_animateOnLoad || _current is null) return;
            _animateOnLoad = false;
            _current.Opacity = 0;
            ((TranslateTransform)_current.RenderTransform!).Y = 10;
            Show(Content);
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ContentProperty) Show(change.GetNewValue<Control?>());
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (!MotionEnabled) { _animateOnLoad = false; Settle(); }
    }

    private void Show(Control? page)
    {
        _animateOnLoad = !IsLoaded && page is not null && AnimateInitialContent && MotionEnabled;
        var states = Children.OfType<Decorator>().ToDictionary(
            view => view, view => (Opacity: view.Opacity, Y: ((TranslateTransform)view.RenderTransform!).Y));
        var previousMotion = _motion;
        _motion = null;
        previousMotion?.Cancel();
        foreach (var (view, state) in states)
        {
            view.Opacity = state.Opacity;
            ((TranslateTransform)view.RenderTransform!).Y = state.Y;
        }
        var outgoing = _current;
        var incoming = Children.OfType<Decorator>().FirstOrDefault(view => ReferenceEquals(view.Child, page));
        if (incoming is null && page is not null)
        {
            incoming = new Decorator
            {
                Child = page,
                RenderTransform = new TranslateTransform(0, 10),
                Opacity = 0
            };
            incoming.PropertyChanged += OnViewChanged;
            Children.Add(incoming);
        }
        _current = incoming;
        foreach (var stale in Children.OfType<Decorator>().Where(view => view != incoming && view != outgoing).ToArray()) Remove(stale);
        if (outgoing is not null) outgoing.IsHitTestVisible = false;
        if (incoming is not null) incoming.IsHitTestVisible = true;
        if ((outgoing is null && incoming is not null && !AnimateInitialContent) || !IsLoaded || !IsEffectivelyVisible || TransitionDuration <= TimeSpan.Zero
            || !MotionEnabled)
        {
            Settle();
            TransitionTask = Task.CompletedTask;
            return;
        }
        var motion = new CancellationTokenSource();
        _motion = motion;
        TransitionTask = AnimateAsync(outgoing, incoming, motion);
    }

    private async Task AnimateAsync(Decorator? outgoing, Decorator? incoming, CancellationTokenSource motion)
    {
        try
        {
            var tasks = new List<Task>();
            if (outgoing is not null && outgoing != incoming) AnimateView(outgoing, 0, -4, motion.Token, tasks);
            if (incoming is not null) AnimateView(incoming, 1, 0, motion.Token, tasks);
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (motion.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_motion, motion))
            {
                _motion = null;
                Settle();
            }
            motion.Dispose();
        }
    }

    private void AnimateView(Decorator view, double opacity, double offset, CancellationToken token, List<Task> tasks)
    {
        var transform = (TranslateTransform)view.RenderTransform!;
        var startOpacity = view.Opacity;
        var startOffset = transform.Y;
        view.Opacity = opacity;
        transform.Y = offset;
        tasks.Add(Animate(view, Visual.OpacityProperty, startOpacity, opacity, token));
        tasks.Add(Animate(view, TranslateTransform.YProperty, startOffset, offset, token));
    }

    private Task Animate(Animatable target, AvaloniaProperty property, double from, double to, CancellationToken token)
    {
        var animation = new Animation
        {
            Duration = TransitionDuration,
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Backward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, from) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, to) } }
            }
        };
        return animation.RunAsync(target, token);
    }

    private void Settle()
    {
        var motion = _motion;
        _motion = null;
        motion?.Cancel();
        foreach (var view in Children.OfType<Decorator>().Where(view => view != _current).ToArray()) Remove(view);
        if (_current is not null)
        {
            _current.Opacity = 1;
            ((TranslateTransform)_current.RenderTransform!).Y = 0;
            _current.IsHitTestVisible = true;
        }
        BackdropChanged?.Invoke();
    }

    private void OnViewChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        // Opacity and translation use the same animation clock. Follow it even
        // when a new navigation reverses an in-flight crossfade.
        if (change.Property == OpacityProperty && ReferenceEquals(sender, _current))
            BackdropChanged?.Invoke();
    }

    private void Remove(Decorator view)
    {
        view.PropertyChanged -= OnViewChanged;
        view.Child = null;
        Children.Remove(view);
    }
}
