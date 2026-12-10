using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>Handle row input before ListBoxItem consumes it. Right clicks never start playback.</summary>
internal sealed class TrackListInteraction
{
    private static readonly ConditionalWeakTable<Control, TrackListInteraction> Instances = new();
    private readonly Control _list;
    private readonly Action<object> _play;
    private Func<Control, object, ContextMenu> _menu;
    private object? _pressed;
    private Point _origin;
    private ContextMenu? _openMenu;
    internal ContextMenu? OpenMenu => _openMenu;

    internal static TrackListInteraction Attach(Control list, Action<object> play,
        Func<Control, object, ContextMenu>? menu = null)
    {
        if (Instances.TryGetValue(list, out var existing))
        {
            if (menu is not null) existing._menu = menu;
            return existing;
        }
        var instance = new TrackListInteraction(list, play, menu ?? TrackContextMenu.Create);
        Instances.Add(list, instance);
        return instance;
    }

    private TrackListInteraction(Control list, Action<object> play, Func<Control, object, ContextMenu> menu)
    {
        _list = list; _play = play; _menu = menu;
        list.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel, true);
        list.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, true);
        list.AddHandler(Control.ContextRequestedEvent, ContextRequested, RoutingStrategies.Tunnel, true);
        list.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel, true);
        list.DetachedFromVisualTree += (_, _) => { _pressed = null; _openMenu?.Close(); };
    }

    private (Control? Row, object? Item, bool Button) Hit(object? source)
    {
        var button = false;
        for (var visual = source as Visual; visual is not null && visual != _list; visual = visual.GetVisualParent())
        {
            if (visual is Button) button = true;
            if (visual is ListBoxItem row) return (row, row.DataContext, button);
            if (visual is Grid { Tag: PrismWave_WinUI.Models.SearchResultModel result } tagged) return (tagged, result, button);
        }
        return (null, null, button);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        var hit = Hit(e.Source);
        if (hit.Item is null) return;
        var point = e.GetCurrentPoint(_list);
        if (point.Properties.IsRightButtonPressed) return;
        if (!point.Properties.IsLeftButtonPressed || hit.Button) return;
        _pressed = hit.Item;
        _origin = point.Position;
        // Keep selection for keyboard use; playback belongs to release, not selection changes.
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        var hit = Hit(e.Source);
        var pressed = _pressed; _pressed = null;
        if (e.InitialPressMouseButton == MouseButton.Left && !hit.Button && pressed is not null &&
            ReferenceEquals(pressed, hit.Item) && Math.Pow(e.GetPosition(_list).X - _origin.X, 2) + Math.Pow(e.GetPosition(_list).Y - _origin.Y, 2) <= 64)
        {
            _play(pressed); e.Handled = true;
        }
    }

    private void ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled) return;
        var hit = Hit(e.Source);
        var list = _list as ListBox;
        var item = hit.Item ?? list?.SelectedItem;
        var row = hit.Row ?? (list?.SelectedIndex >= 0 ? list.ContainerFromIndex(list.SelectedIndex) : null);
        if (row is not null && item is not null) { ShowMenu(row, item); e.Handled = true; }
    }

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is not Button && _list is ListBox { SelectedItem: { } item })
        { _play(item); e.Handled = true; }
    }

    private void ShowMenu(Control row, object item)
    {
        _openMenu?.Close();
        _openMenu = _menu(row, item);
        // Open explicitly from this one routed ContextRequested handler. Do not also
        // attach it to the row: Control's default handler would open it a second time.
        row.ContextFlyout = null;
        _openMenu.Open(row);
    }
}
