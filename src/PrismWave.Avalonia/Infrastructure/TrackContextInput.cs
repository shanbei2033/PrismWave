using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia;

namespace PrismWave.Avalonia.Infrastructure;

internal static class TrackContextInput
{
    internal static void Attach(ListBox list, Func<Control, object, ContextMenu> create)
    {
        ContextMenu? open = null;
        list.AddHandler(Control.ContextRequestedEvent, (_, e) => {
            if (e.Handled) return;
            var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
            row ??= list.SelectedIndex >= 0 ? list.ContainerFromIndex(list.SelectedIndex) as ListBoxItem : null;
            if (row?.DataContext is not { } item) return;
            open?.Close();
            open = create(row, item);
            row.ContextFlyout = null;
            open.Open(row);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        list.DetachedFromVisualTree += (_, _) => open?.Close();
    }
}
