using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;

namespace PrismWave.Avalonia.Controls.Playback;

// Reserve the last scroll position, not the viewport. Rows still travel behind the dock.
public sealed class DockInset : AvaloniaObject
{
    private const double BottomInset = 118;

    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<DockInset, ScrollViewer, bool>("Enabled");
    private static readonly AttachedProperty<Control?> AdjustedChild =
        AvaloniaProperty.RegisterAttached<DockInset, ScrollViewer, Control?>("AdjustedChild");
    public static bool GetEnabled(ScrollViewer viewer) => viewer.GetValue(EnabledProperty);
    public static void SetEnabled(ScrollViewer viewer, bool value) => viewer.SetValue(EnabledProperty, value);

    static DockInset()
    {
        EnabledProperty.Changed.AddClassHandler<ScrollViewer>((viewer, _) =>
        {
            if (GetEnabled(viewer))
            {
                viewer.Loaded -= OnLoaded;
                viewer.Unloaded -= OnUnloaded;
                viewer.Loaded += OnLoaded;
                viewer.Unloaded += OnUnloaded;
                if (viewer.IsLoaded) Apply(viewer);
            }
            else
            {
                viewer.Loaded -= OnLoaded;
                viewer.Unloaded -= OnUnloaded;
                Clear(viewer);
            }
        });
    }

    private static void OnLoaded(object? sender, EventArgs e) => Apply((ScrollViewer)sender!);
    private static void OnUnloaded(object? sender, EventArgs e) => Clear((ScrollViewer)sender!);

    /// <summary>
    /// Excludes popups, overlay layers, menus, flyouts, dialogs, text inputs, and nested scroll viewers.
    /// Avalonia descendant styles follow the logical tree, so popups opened from a docked page inherit
    /// <see cref="EnabledProperty"/> even though their visual tree lives in a separate <see cref="PopupRoot"/>
    /// or <see cref="OverlayLayer"/> above the bottom dock.
    /// </summary>
    private static bool IsExcluded(ScrollViewer viewer)
    {
        if (viewer.TemplatedParent is TextBox or ComboBox or ContextMenu or MenuBase or MenuItem
            or MenuFlyoutPresenter or FAMenuFlyoutPresenter or FlyoutPresenter or ContentDialog)
            return true;

        if (TopLevel.GetTopLevel(viewer) is PopupRoot)
            return true;

        foreach (var ancestor in viewer.GetVisualAncestors())
        {
            if (ancestor is TextBox or ScrollViewer or IPopupHost or OverlayLayer
                or ContextMenu or MenuBase or MenuItem
                or MenuFlyoutPresenter or FAMenuFlyoutPresenter or FlyoutPresenter or ContentDialog)
                return true;
        }

        return false;
    }

    private static void Apply(ScrollViewer viewer)
    {
        if (viewer.GetValue(AdjustedChild) is not null || viewer.Content is not Control child ||
            viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled ||
            IsExcluded(viewer))
            return;
        viewer.SetValue(AdjustedChild, child);
        child.SetCurrentValue(Control.MarginProperty, child.Margin + new Thickness(0, 0, 0, BottomInset));
    }

    private static void Clear(ScrollViewer viewer)
    {
        if (viewer.GetValue(AdjustedChild) is not { } child) return;
        child.SetCurrentValue(Control.MarginProperty, child.Margin - new Thickness(0, 0, 0, BottomInset));
        viewer.ClearValue(AdjustedChild);
    }
}
