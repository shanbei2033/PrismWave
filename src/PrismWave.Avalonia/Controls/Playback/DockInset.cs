using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace PrismWave.Avalonia.Controls.Playback;

// Reserve the last scroll position, not the viewport. Rows still travel behind the dock.
public sealed class DockInset : AvaloniaObject
{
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

    private static void Apply(ScrollViewer viewer)
    {
        if (viewer.GetValue(AdjustedChild) is not null || viewer.Content is not Control child ||
            viewer.TemplatedParent is TextBox or ComboBox || viewer.FindAncestorOfType<TextBox>() is not null ||
            viewer.FindAncestorOfType<ScrollViewer>() is not null ||
            viewer.VerticalScrollBarVisibility == global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled)
            return;
        viewer.SetValue(AdjustedChild, child);
        child.SetCurrentValue(Control.MarginProperty, child.Margin + new Thickness(0, 0, 0, 118));
    }

    private static void Clear(ScrollViewer viewer)
    {
        if (viewer.GetValue(AdjustedChild) is not { } child) return;
        child.SetCurrentValue(Control.MarginProperty, child.Margin - new Thickness(0, 0, 0, 118));
        viewer.ClearValue(AdjustedChild);
    }
}
