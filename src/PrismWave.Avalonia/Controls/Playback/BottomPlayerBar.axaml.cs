using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.ViewModels.Player;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Playback;

public partial class BottomPlayerBar : UserControl
{
    public BottomPlayerBar()
    {
        InitializeComponent();
    }

    public static readonly StyledProperty<ICommand?> FullPlayCommandProperty =
        StyledProperty<ICommand?>.Register<BottomPlayerBar, ICommand?>(nameof(FullPlayCommand));

    public static readonly StyledProperty<ICommand?> QueueCommandProperty =
        StyledProperty<ICommand?>.Register<BottomPlayerBar, ICommand?>(nameof(QueueCommand));

    public static readonly StyledProperty<ICommand?> DockCommandProperty =
        AvaloniaProperty.Register<BottomPlayerBar, ICommand?>(nameof(DockCommand));
    public static readonly StyledProperty<string?> DockLabelProperty =
        AvaloniaProperty.Register<BottomPlayerBar, string?>(nameof(DockLabel));
    public ICommand? DockCommand { get => GetValue(DockCommandProperty); set => SetValue(DockCommandProperty, value); }
    public string? DockLabel { get => GetValue(DockLabelProperty); set => SetValue(DockLabelProperty, value); }

    private enum ResponsiveMode
    {
        None,
        Wide,
        Medium,
        NarrowMedium,
        Compact
    }

    private static readonly Color DefaultDockedBackground = Color.Parse("#FF212126");
    private static readonly Color FloatingBackground = Color.Parse("#3823232D");
    private static readonly Color DefaultDockedBorder = Color.Parse("#FF393940");
    private static readonly Color FloatingBorder = Color.Parse("#1FFFFFFF");

    private ResponsiveMode _responsiveMode;
    private bool _revealTransitioning;
    private bool _dockMorphing;
    private readonly SolidColorBrush _morphBackgroundBrush = new(DefaultDockedBackground);
    private readonly SolidColorBrush _morphBorderBrush = new(DefaultDockedBorder);

    internal RoundedSurface CoverSurface => CoverButton;
    internal StableCoverImage Artwork => BarArtwork;

    internal void RefreshBackdrop()
    {
        if (Glass.IsEffectivelyVisible && !Glass.FreezeBackdrop) Glass.InvalidateVisual();
    }

    internal void SetRevealTransition(bool active, bool expanding, SKRectI? restingCaptureArea)
    {
        _revealTransitioning = active;
        UpdateTransitionFreeze(discardStale: active && expanding, restingCaptureArea: active ? restingCaptureArea : null);
    }

    internal void SetDockProgress(double progress, SKRectI? morphCaptureArea = null)
    {
        var floating = progress > 0;
        var morphing = progress is > 0 and < 1;
        var startedMorph = morphing && !_dockMorphing;
        _dockMorphing = morphing;

        var floatingChanged = CollapseDock.IsVisible != floating;
        Classes.Set("floating", floating);
        Shadow.IsVisible = floating;
        Glass.IsVisible = floating;
        CollapseDock.IsVisible = floating;
        if (floatingChanged && Bounds.Width > 0) ApplyResponsiveState(Bounds.Width);
        Shadow.Opacity = progress * progress;
        Glass.Opacity = CollapseDock.Opacity = progress;
        if (morphing)
        {
            CollapseDock.Width = 34 * progress;
            CollapseDock.Margin = new Thickness(-VolumeRegion.Spacing * (1 - progress), 0, 0, 0);
            var dockedBg = ResolveThemeColor("PrismGlassBrush", DefaultDockedBackground);
            var dockedBorder = ResolveThemeColor("PrismCardBorderBrush", DefaultDockedBorder);
            _morphBackgroundBrush.Color = LerpColor(dockedBg, FloatingBackground, progress);
            _morphBorderBrush.Color = LerpColor(dockedBorder, FloatingBorder, progress);
            PlayerSurface.Background = _morphBackgroundBrush;
            PlayerSurface.BorderBrush = _morphBorderBrush;
            PlayerSurface.BorderThickness = new Thickness(progress, 1, progress, progress);
        }
        else
        {
            CollapseDock.ClearValue(WidthProperty);
            CollapseDock.ClearValue(MarginProperty);
            PlayerSurface.ClearValue(Border.BackgroundProperty);
            PlayerSurface.ClearValue(Border.BorderBrushProperty);
            PlayerSurface.ClearValue(Border.BorderThicknessProperty);
        }
        PlayerSurface.MinHeight = 100 - 8 * progress;
        PlayerSurface.Padding = new Thickness(22, 10 - 2 * progress);
        var radius = DockGlass.Radius * progress;
        Glass.CornerRadius = radius;
        Shadow.CornerRadius = morphing ? DockGlass.Radius : radius;
        PlayerSurface.CornerRadius = new CornerRadius(radius);
        var artworkRadius = 9 + 3 * progress;
        CoverButton.CornerRadius = new CornerRadius(artworkRadius);
        if (!morphing || Math.Abs(BarArtwork.CornerRadius - artworkRadius) >= 0.5)
            BarArtwork.CornerRadius = artworkRadius;
        VolumeDivider.Opacity = 1 - .45 * progress;
        TransportControls.Spacing = 12 - 2 * progress;

        UpdateTransitionFreeze(
            discardStale: startedMorph,
            restingCaptureArea: morphing ? morphCaptureArea : null);
    }

    private Color ResolveThemeColor(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is ISolidColorBrush brush
            ? brush.Color
            : fallback;

    private static Color LerpColor(Color from, Color to, double t) => Color.FromArgb(
        (byte)Math.Round(from.A + (to.A - from.A) * t),
        (byte)Math.Round(from.R + (to.R - from.R) * t),
        (byte)Math.Round(from.G + (to.G - from.G) * t),
        (byte)Math.Round(from.B + (to.B - from.B) * t));

    private void UpdateTransitionFreeze(bool discardStale, SKRectI? restingCaptureArea)
    {
        var frozen = _revealTransitioning || _dockMorphing;
        Glass.SetTransitionFreeze(frozen, discardStale: discardStale, restingCaptureArea: restingCaptureArea);
        Shadow.SetTransitionFreeze(frozen);
    }

    public ICommand? FullPlayCommand
    {
        get => GetValue(FullPlayCommandProperty);
        set => SetValue(FullPlayCommandProperty, value);
    }

    public ICommand? QueueCommand
    {
        get => GetValue(QueueCommandProperty);
        set => SetValue(QueueCommandProperty, value);
    }

    private void BottomPlayerBar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveState(e.NewSize.Width);
    }

    private void ApplyResponsiveState(double width)
    {
        ResponsiveMode target;
        if (width >= 1120) target = ResponsiveMode.Wide;
        else if (width >= 760 || (width >= 700 && CollapseDock.IsVisible))
            target = width < 840 && CollapseDock.IsVisible ? ResponsiveMode.NarrowMedium : ResponsiveMode.Medium;
        else target = ResponsiveMode.Compact;

        if (_responsiveMode == target) return;
        _responsiveMode = target;

        switch (target)
        {
            case ResponsiveMode.Wide:
                ApplyWide();
                break;
            case ResponsiveMode.Medium:
                ApplyMedium();
                break;
            case ResponsiveMode.NarrowMedium:
                ApplyMedium();
                PlayerLayout.ColumnDefinitions[1].Width = new GridLength(280);
                VolumeSlider.Width = 54;
                VolumeRegion.Spacing = 4;
                break;
            case ResponsiveMode.Compact:
                ApplyCompact();
                break;
        }
    }

    private void ApplyCompact()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = GridLength.Auto;
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 8;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(0);
        CoverButton.IsVisible = false;
        FavoriteButton.IsVisible = false;
        SubtitleText.IsVisible = false;
        ErrorText.IsVisible = false;
        ModeButton.IsVisible = false;
        QueueButton.IsVisible = false;
        VolumeSlider.IsVisible = false;
        VolumeRegion.Spacing = 0;
    }

    private void ApplyMedium()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = new GridLength(340);
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 14;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(54);
        CoverButton.IsVisible = true;
        FavoriteButton.IsVisible = false;
        SubtitleText.IsVisible = true;
        ErrorText.IsVisible = false;
        ModeButton.IsVisible = true;
        QueueButton.IsVisible = true;
        VolumeSlider.IsVisible = true;
        VolumeSlider.Width = 80;
        VolumeRegion.Spacing = 8;
    }

    private void ApplyWide()
    {
        PlayerLayout.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnDefinitions[1].Width = new GridLength(440);
        PlayerLayout.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        PlayerLayout.ColumnSpacing = 18;
        TrackLayout.ColumnDefinitions[0].Width = new GridLength(54);
        CoverButton.IsVisible = true;
        FavoriteButton.IsVisible = true;
        SubtitleText.IsVisible = true;
        ErrorText.IsVisible = true;
        ModeButton.IsVisible = true;
        QueueButton.IsVisible = true;
        VolumeSlider.IsVisible = true;
        VolumeSlider.Width = 108;
        VolumeRegion.Spacing = 8;
    }

    private void VolumeSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (DataContext is PlaybackViewModel viewModel)
        {
            viewModel.SetVolume(e.NewValue);
        }
    }

    private void SeekSlider_SeekRequested(object? sender, SeekRequestedEventArgs e)
    {
        if (DataContext is PlaybackViewModel viewModel)
        {
            viewModel.Seek(e.PositionSeconds);
        }
    }
}
