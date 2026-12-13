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
    private readonly TrackContextInput _contextInput;
    internal ContextMenu? OpenMenu => _contextInput.OpenMenu;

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
        _contextInput = TrackContextInput.Attach(list, (row, item) => _menu(row, item));
        list.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel, true);
        list.DetachedFromVisualTree += (_, _) => _pressed = null;
    }

    private (Control? Row, object? Item, bool Button) Hit(object? source)
    {
        return TrackContextInput.Hit(_list, source);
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
        if (_list is ListBox list && PlaybackRowSelection.GetPlaybackOnly(list))
        {
            hit.Row?.Focus();
            e.Handled = true;
        }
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

    private void KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Source is Button || _list is not ListBox list) return;
        var hit = Hit(e.Source);
        if (hit.Item is null && global::Avalonia.Controls.TopLevel.GetTopLevel(list)?.FocusManager?.GetFocusedElement() is { } focused)
            hit = Hit(focused);
        var item = hit.Item ?? list.SelectedItem;
        if (item is null) return;
        _play(item);
        e.Handled = true;
    }

}
