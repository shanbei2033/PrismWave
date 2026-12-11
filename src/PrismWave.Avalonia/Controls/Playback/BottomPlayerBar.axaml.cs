using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using PrismWave_WinUI.ViewModels.Player;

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
        if (width >= 1120)
        {
            ApplyWide();
        }
        else if (width >= 760)
        {
            ApplyMedium();
        }
        else
        {
            ApplyCompact();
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
