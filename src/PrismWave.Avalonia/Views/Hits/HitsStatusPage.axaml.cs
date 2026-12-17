using System.ComponentModel;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PrismWave_WinUI.ViewModels.Hits;
using PrismWave.Avalonia.Controls.Media;

namespace PrismWave.Avalonia.Views.Hits;

/// <summary>
/// HITS 电台沉浸页（对齐 WinUI HitsStatusPage：背景封面 + 居中封面开关 + LIVE 状态 + 曲目信息）。
/// Esc 返回由 ShellPage 统一处理（沉浸覆盖层可见时）。
/// </summary>
public partial class HitsStatusPage : UserControl
{
    private readonly HitsStatusViewModel _viewModel;
    private DispatcherTimer? _tickTimer;
    private CancellationTokenSource? _loadCancellation;
    private readonly ScaleTransform _coverScale = new();
    private readonly ScaleTransform _pulseScale = new();
    private readonly DispatcherTimer _pulseTimer;
    private double _pulse;

    public HitsStatusPage() : this(App.Services.Hits) { }

    internal HitsStatusPage(HitsStatusViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;
        RadioBackdrop.RenderTransform = _pulseScale;
        RadioBackdrop.MotionActive = false;
        _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _pulseTimer.Tick += (_, _) => PulseFrame();
        ConfigureCoverTransitions();
        CoverButton.RenderTransform = _coverScale;
        Loaded += HitsStatusPage_Loaded;
        Unloaded += HitsStatusPage_Unloaded;
    }

    private async void HitsStatusPage_Loaded(object? sender, RoutedEventArgs e)
        => await StartSessionAsync();

    internal async Task StartSessionAsync()
    {
        if (_loadCancellation is not null)
            return;
        var cancellation = _loadCancellation = new CancellationTokenSource();
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        MotionPreferences.Changed += CoverMotionPreferences_Changed;
        ConfigureCoverTransitions();
        UpdateCoverScale();
        _tickTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _viewModel.Tick());
        _tickTimer.Start();

        try
        {
            await _viewModel.InitializeAsync(cancellation.Token);
            if (!ReferenceEquals(_loadCancellation, cancellation) || cancellation.IsCancellationRequested)
                return;
            if (_viewModel.IsAvailable && !_viewModel.IsSessionActive)
            {
                await _viewModel.PrepareHitsSessionCommand.ExecuteAsync(null);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write("HITS page init failed", exception);
        }
    }

    private void HitsStatusPage_Unloaded(object? sender, RoutedEventArgs e) => StopSession();

    internal void StopSession()
    {
        var cancellation = _loadCancellation;
        _loadCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        _viewModel.EndHitsSessionCommand.Execute(null);
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        MotionPreferences.Changed -= CoverMotionPreferences_Changed;
        _tickTimer?.Stop();
        _tickTimer = null;
        UpdatePulseState();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HitsStatusViewModel.IsPaused) or nameof(HitsStatusViewModel.IsSessionActive))
            Dispatcher.UIThread.Post(UpdateCoverScale);
        if (e.PropertyName is nameof(HitsStatusViewModel.ShowLiveDot) or nameof(HitsStatusViewModel.CurrentCoverPath))
            Dispatcher.UIThread.Post(UpdatePulseState);
    }

    private void ConfigureCoverTransitions()
    {
        _coverScale.Transitions ??= new Transitions();
        _coverScale.Transitions.Clear();
        if (!MotionPreferences.AnimationsEnabled) return;
        foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            _coverScale.Transitions.Add(new DoubleTransition
            {
                Property = property,
                Duration = TimeSpan.FromMilliseconds(270),
                Easing = new SplineEasing(0.2, 0.7, 0.2, 1)
            });
    }

    private void CoverMotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => CoverMotionPreferences_Changed(sender, e));
            return;
        }
        ConfigureCoverTransitions();
        UpdateCoverScale();
    }

    private void UpdateCoverScale()
    {
        UpdatePulseState();
        var scale = _viewModel.IsSessionActive && !_viewModel.IsPaused ? 1.0 : 0.93;
        _coverScale.ScaleX = scale;
        _coverScale.ScaleY = scale;
    }

    private void UpdatePulseState()
    {
        var active = _loadCancellation is not null && _viewModel.ShowLiveDot && !_viewModel.HasSessionError
            && MotionPreferences.AnimationsEnabled && !string.IsNullOrWhiteSpace(_viewModel.CurrentCoverPath);
        RadioBackdrop.MotionActive = active;
        if (active)
        {
            if (!_pulseTimer.IsEnabled) _pulseTimer.Start();
            return;
        }
        _pulseTimer.Stop();
        _pulse = 0;
        _pulseScale.ScaleX = _pulseScale.ScaleY = 1;
        RadioBackdrop.Opacity = .82;
    }

    private void PulseFrame()
    {
        if (!RadioBackdrop.IsEffectivelyVisible || !RadioBackdrop.IsArtworkLoaded) return;
        var level = _viewModel.AudioLevel;
        // Short attack and a longer release keep the artwork responsive without flashing.
        _pulse += (level - _pulse) * (level > _pulse ? .58 : .16);
        _pulseScale.ScaleX = _pulseScale.ScaleY = 1 + .065 * _pulse;
        RadioBackdrop.Opacity = .82 + .16 * _pulse;
    }

    private void BackButton_Click(object? sender, RoutedEventArgs e)
    {
        App.Services.Shell.GoBackCommand.Execute(null);
    }
}
