using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using PrismWave.Avalonia.Controls.Media;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class QueueOverlayMotionTests
{
    [AvaloniaFact]
    public async Task OverlayAvoidsCaptionAndPlaybackBarAtCompactWindowSize()
    {
        var (overlay, paneReveal, pane) = CreateOverlay(animationsEnabled: false, expanded: true);
        pane.Width = 320;

        var root = new Grid { RowDefinitions = new RowDefinitions("*,64") };
        var playerBar = new Border { Height = 64, Background = Brushes.DimGray };
        Grid.SetRow(playerBar, 1);
        root.Children.Add(overlay);
        root.Children.Add(playerBar);

        var window = new Window { Width = 320, Height = 260, Content = root };
        window.Show();
        try
        {
            await Task.Delay(25);
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.UpdateLayout();

            Assert.Equal(46, overlay.Bounds.Y, 1);
            Assert.Equal(playerBar.Bounds.Top, overlay.Bounds.Bottom, 1);
            Assert.Equal(320, pane.Bounds.Width, 1);
            Assert.True(overlay.IsVisible);
            Assert.True(paneReveal.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OverlayShowsIntermediateMotionStopsInputOnCloseAndReversesFromCurrentFrame()
    {
        var (overlay, paneReveal, pane) = CreateOverlay(animationsEnabled: true, expanded: false);
        var window = new Window { Width = 420, Height = 300, Content = overlay };
        window.Show();
        try
        {
            await Task.Delay(25);
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();

            overlay.IsExpanded = true;
            paneReveal.IsExpanded = true;
            await Task.Delay(75);
            window.UpdateLayout();

            var paneOffset = Assert.IsType<TranslateTransform>(paneReveal.RenderTransform);
            Assert.InRange(overlay.Opacity, 0.01, 0.99);
            Assert.InRange(paneReveal.Opacity, 0.01, 0.99);
            Assert.InRange(paneOffset.X, 0.01, 31.99);
            Assert.True(overlay.IsHitTestVisible);
            Assert.True(paneReveal.IsHitTestVisible);

            overlay.IsExpanded = false;
            paneReveal.IsExpanded = false;
            Assert.False(overlay.IsHitTestVisible);
            Assert.False(paneReveal.IsHitTestVisible);
            Assert.True(overlay.IsVisible);
            Assert.True(paneReveal.IsVisible);

            await Task.Delay(55);
            var opacityAtReverse = paneReveal.Opacity;
            var offsetAtReverse = paneOffset.X;
            paneReveal.IsExpanded = true;
            Assert.Equal(opacityAtReverse, paneReveal.Opacity);
            Assert.Equal(offsetAtReverse, paneOffset.X);
            overlay.IsExpanded = true;
            await Task.WhenAll(overlay.TransitionTask, paneReveal.TransitionTask);

            Assert.True(overlay.IsVisible);
            Assert.True(paneReveal.IsVisible);
            Assert.Equal(1, overlay.Opacity, 3);
            Assert.Equal(1, paneReveal.Opacity, 3);
            Assert.Equal(0, paneOffset.X, 3);

            overlay.IsExpanded = false;
            paneReveal.IsExpanded = false;
            await Task.WhenAll(overlay.TransitionTask, paneReveal.TransitionTask);

            Assert.False(overlay.IsVisible);
            Assert.False(paneReveal.IsVisible);
            Assert.False(overlay.IsHitTestVisible);
            Assert.False(paneReveal.IsHitTestVisible);
            Assert.Equal(0, paneReveal.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DisabledMotionPreferenceSettlesOverlayImmediately()
    {
        var (overlay, paneReveal, _) = CreateOverlay(animationsEnabled: false, expanded: false);
        var window = new Window { Width = 420, Height = 300, Content = overlay };
        window.Show();
        try
        {
            await Task.Delay(20);
            window.UpdateLayout();

            overlay.IsExpanded = true;
            paneReveal.IsExpanded = true;
            Assert.True(overlay.TransitionTask.IsCompletedSuccessfully);
            Assert.True(paneReveal.TransitionTask.IsCompletedSuccessfully);
            Assert.Equal(1, overlay.Opacity);
            Assert.Equal(1, paneReveal.Opacity);
            Assert.True(overlay.IsHitTestVisible);
            Assert.True(paneReveal.IsHitTestVisible);

            overlay.IsExpanded = false;
            paneReveal.IsExpanded = false;
            Assert.True(overlay.TransitionTask.IsCompletedSuccessfully);
            Assert.True(paneReveal.TransitionTask.IsCompletedSuccessfully);
            Assert.False(overlay.IsVisible);
            Assert.False(paneReveal.IsVisible);
            Assert.False(overlay.IsHitTestVisible);
            Assert.False(paneReveal.IsHitTestVisible);
        }
        finally
        {
            window.Close();
        }
    }

    private static (AnimatedReveal Overlay, AnimatedReveal PaneReveal, Border Pane) CreateOverlay(
        bool animationsEnabled,
        bool expanded)
    {
        var pane = new Border
        {
            Width = 380,
            MaxWidth = 380,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
            Background = Brushes.DarkSlateGray
        };
        var paneReveal = new AnimatedReveal
        {
            ClosedOffsetX = 32,
            ClosedOffsetY = 0,
            AnimationsEnabledOverride = animationsEnabled,
            IsExpanded = expanded,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            Child = pane
        };
        var layers = new Grid
        {
            Children =
            {
                new Border { Background = Brushes.Transparent },
                paneReveal
            }
        };
        var overlay = new AnimatedReveal
        {
            Margin = new Thickness(0, 46, 0, 0),
            ClosedOffsetX = 0,
            ClosedOffsetY = 0,
            AnimationsEnabledOverride = animationsEnabled,
            IsExpanded = expanded,
            Child = layers
        };
        return (overlay, paneReveal, pane);
    }
}