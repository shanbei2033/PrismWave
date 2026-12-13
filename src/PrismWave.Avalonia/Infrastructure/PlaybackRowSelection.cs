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
    public static readonly AttachedProperty<bool> PlaybackOnlyProperty =
        AvaloniaProperty.RegisterAttached<PlaybackRowSelection, ListBox, bool>("PlaybackOnly");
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
                list.Classes.Add("playback-rows");
                list.Items.CollectionChanged += (_, _) =>
                {
                    Synchronize(list);
                    // SelectionModel can process a collection reset after this handler.
                    Dispatcher.UIThread.Post(() => Synchronize(list), DispatcherPriority.Loaded);
                };
                list.ContainerPrepared += (_, args) => UpdateContainer(list, args.Container);
                list.ContainerIndexChanged += (_, args) => UpdateContainer(list, args.Container);
                list.ContainerClearing += (_, args) => SetPlaybackRowContainer(args.Container, false);
                list.SelectionChanged += (_, _) =>
                {
                    if (GetPlaybackOnly(list) && list.SelectedIndex >= 0)
                        list.SetCurrentValue(ListBox.SelectedIndexProperty, -1);
                };
                list.AttachedToVisualTree += (_, _) => Synchronize(list);
                Synchronize(list);
            }
            else
            {
                list.Classes.Remove("playback-rows");
            }
        });
        CurrentIdProperty.Changed.AddClassHandler<ListBox>((list, _) => Synchronize(list));
        CurrentPathProperty.Changed.AddClassHandler<ListBox>((list, _) => Synchronize(list));
        PlaybackOnlyProperty.Changed.AddClassHandler<ListBox>((list, change) =>
        {
            if (change.GetNewValue<bool>()) list.Classes.Add("playback-only-rows");
            else list.Classes.Remove("playback-only-rows");
            Synchronize(list);
        });
    }

    public static void SetEnabled(ListBox list, bool value) => list.SetValue(EnabledProperty, value);
    public static bool GetEnabled(ListBox list) => list.GetValue(EnabledProperty);
    public static void SetPlaybackOnly(ListBox list, bool value) => list.SetValue(PlaybackOnlyProperty, value);
    public static bool GetPlaybackOnly(ListBox list) => list.GetValue(PlaybackOnlyProperty);
    public static void SetCurrentId(ListBox list, string? value) => list.SetValue(CurrentIdProperty, value);
    public static string? GetCurrentId(ListBox list) => list.GetValue(CurrentIdProperty);
    public static void SetCurrentPath(ListBox list, string? value) => list.SetValue(CurrentPathProperty, value);
    public static string? GetCurrentPath(ListBox list) => list.GetValue(CurrentPathProperty);

    private static void Synchronize(ListBox list)
    {
        if (!GetEnabled(list)) return;
        var selectedIndex = FindCurrentIndex(list);

        if (GetPlaybackOnly(list))
        {
            list.SetCurrentValue(ListBox.SelectedIndexProperty, -1);
        }
        else
        {
            var selected = selectedIndex >= 0 ? list.Items[selectedIndex] : null;
            // Restore keyboard selection from the current Items view.
            if (list.SelectedIndex != selectedIndex || !ReferenceEquals(list.SelectedItem, selected))
            {
                list.SetCurrentValue(ListBox.SelectedIndexProperty, -1);
            }
            list.SetCurrentValue(ListBox.SelectedIndexProperty, selectedIndex);
        }
        for (var index = 0; index < list.ItemCount; index++)
        {
            if (list.ContainerFromIndex(index) is { } container) UpdateContainer(list, container);
        }
    }

    private static int FindCurrentIndex(ListBox list)
    {
        var id = GetCurrentId(list);
        var path = GetCurrentPath(list);
        if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(path)) return -1;

        if (!string.IsNullOrEmpty(path))
        {
            var pathIndex = FindUniqueIndex(list, track =>
                string.Equals(track.Path, path, StringComparison.OrdinalIgnoreCase));
            if (pathIndex >= 0) return pathIndex;
        }

        if (!string.IsNullOrEmpty(id))
        {
            var idIndex = FindUniqueIndex(list, track => string.Equals(track.Id, id, StringComparison.Ordinal));
            if (idIndex >= 0) return idIndex;
        }

        return -1;
    }

    private static int FindUniqueIndex(ListBox list, Func<TrackModel, bool> matches)
    {
        var foundIndex = -1;
        for (var index = 0; index < list.Items.Count; index++)
        {
            var track = GetTrack(list.Items[index]);
            if (track is null || !matches(track)) continue;
            if (foundIndex >= 0) return -1;
            foundIndex = index;
        }
        return foundIndex;
    }

    private static TrackModel? GetTrack(object? item) => item switch
    {
        TrackModel model => model,
        IndexedTrack indexed => indexed.Track,
        _ => null
    };

    private static void UpdateContainer(ListBox list, Control container)
    {
        SetPlaybackRowContainer(container, true);
        var item = list.ItemFromContainer(container);
        SetPlaybackCurrent(container, IsCurrentItem(list, item));
    }

    private static bool IsCurrentItem(ListBox list, object? item)
    {
        var currentIndex = FindCurrentIndex(list);
        if (currentIndex < 0 || item is null) return false;
        var current = list.Items[currentIndex];
        if (ReferenceEquals(current, item)) return true;
        var currentTrack = GetTrack(current);
        var itemTrack = GetTrack(item);
        if (currentTrack is null || itemTrack is null) return false;

        if (!string.IsNullOrEmpty(currentTrack.Path) && !string.IsNullOrEmpty(itemTrack.Path))
        {
            return string.Equals(itemTrack.Path, currentTrack.Path, StringComparison.OrdinalIgnoreCase)
                && FindUniqueIndex(list, track =>
                    string.Equals(track.Path, currentTrack.Path, StringComparison.OrdinalIgnoreCase)) == currentIndex;
        }

        return !string.IsNullOrEmpty(currentTrack.Id)
            && string.Equals(itemTrack.Id, currentTrack.Id, StringComparison.Ordinal)
            && FindUniqueIndex(list, track => string.Equals(track.Id, currentTrack.Id, StringComparison.Ordinal)) == currentIndex;
    }

    private static void SetPlaybackCurrent(Control container, bool value)
    {
        const string className = "playback-current";
        if (value)
        {
            if (!container.Classes.Contains(className)) container.Classes.Add(className);
        }
        else
        {
            container.Classes.Remove(className);
        }
    }

    private static void SetPlaybackRowContainer(Control container, bool value)
    {
        const string className = "playback-row-container";
        if (value)
        {
            if (!container.Classes.Contains(className)) container.Classes.Add(className);
        }
        else
        {
            container.Classes.Remove(className);
            container.Classes.Remove("playback-current");
        }
    }
}
