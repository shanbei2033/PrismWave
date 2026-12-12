using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>Move the existing row selection surface with playback, including recycled/filterable lists.</summary>
public sealed class PlaybackRowSelection : AvaloniaObject
{
    public static readonly AttachedProperty<bool> EnabledProperty =
        AvaloniaProperty.RegisterAttached<PlaybackRowSelection, ListBox, bool>("Enabled");
    public static readonly AttachedProperty<string?> CurrentIdProperty =
        AvaloniaProperty.RegisterAttached<PlaybackRowSelection, ListBox, string?>("CurrentId");
    public static readonly AttachedProperty<string?> CurrentPathProperty =
        AvaloniaProperty.RegisterAttached<PlaybackRowSelection, ListBox, string?>("CurrentPath");

    static PlaybackRowSelection()
    {
        EnabledProperty.Changed.AddClassHandler<ListBox>((list, change) =>
        {
            if (change.GetNewValue<bool>())
            {
                list.Items.CollectionChanged += (_, _) =>
                {
                    Synchronize(list);
                    // SelectionModel can process a collection reset after this handler.
                    Dispatcher.UIThread.Post(() => Synchronize(list), DispatcherPriority.Loaded);
                };
                list.AttachedToVisualTree += (_, _) => Synchronize(list);
                Synchronize(list);
            }
        });
        CurrentIdProperty.Changed.AddClassHandler<ListBox>((list, _) => Synchronize(list));
        CurrentPathProperty.Changed.AddClassHandler<ListBox>((list, _) => Synchronize(list));
    }

    public static void SetEnabled(ListBox list, bool value) => list.SetValue(EnabledProperty, value);
    public static bool GetEnabled(ListBox list) => list.GetValue(EnabledProperty);
    public static void SetCurrentId(ListBox list, string? value) => list.SetValue(CurrentIdProperty, value);
    public static string? GetCurrentId(ListBox list) => list.GetValue(CurrentIdProperty);
    public static void SetCurrentPath(ListBox list, string? value) => list.SetValue(CurrentPathProperty, value);
    public static string? GetCurrentPath(ListBox list) => list.GetValue(CurrentPathProperty);

    private static void Synchronize(ListBox list)
    {
        if (!GetEnabled(list)) return;
        var id = GetCurrentId(list);
        var path = GetCurrentPath(list);
        var selected = list.Items.FirstOrDefault(item =>
        {
            var track = item switch { TrackModel model => model, IndexedTrack indexed => indexed.Track, _ => null };
            return track is not null &&
                ((!string.IsNullOrEmpty(id) && string.Equals(track.Id, id, StringComparison.Ordinal)) ||
                 (!string.IsNullOrEmpty(path) && string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase)));
        });
        // Selection does not play: TrackListInteraction owns pointer release and Enter.
        list.SetCurrentValue(ListBox.SelectedItemProperty, selected);
    }
}
