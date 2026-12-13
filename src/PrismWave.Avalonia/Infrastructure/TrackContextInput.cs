using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>One context-menu owner for list containers and virtualized search rows.</summary>
internal sealed class TrackContextInput
{
    private static readonly ConditionalWeakTable<Control, TrackContextInput> Instances = new();
    private readonly Control _list;
    private Func<Control, object, ContextMenu> _create;
    private Control? _host;
    private object? _pressedItem;
    private Point _pressPoint;
    private bool _openingFromPointer;
    internal ContextMenu? OpenMenu { get; private set; }

    internal static TrackContextInput Attach(Control list, Func<Control, object, ContextMenu> create)
    {
        if (Instances.TryGetValue(list, out var existing))
        {
            existing._create = create;
            return existing;
        }
        var input = new TrackContextInput(list, create);
        Instances.Add(list, input);
        return input;
    }

    private TrackContextInput(Control list, Func<Control, object, ContextMenu> create)
    {
        _list = list;
        _create = create;
        list.AddHandler(InputElement.PointerPressedEvent, (_, e) => {
            _pressedItem = null;
            // ListBox selection is also the current playback surface. A context click
            // must not move it to a song which has not started playing.
            if (!e.GetCurrentPoint(list).Properties.IsRightButtonPressed) return;
            var hit = Hit(list, list.InputHitTest(e.GetPosition(list)));
            _pressedItem = hit.Item;
            _pressPoint = e.GetPosition(list);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        list.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, true);
        list.AddHandler(Control.ContextRequestedEvent, Requested, RoutingStrategies.Bubble, true);
        list.AddHandler(InputElement.KeyDownEvent, (_, e) => {
            if (e.Key != Key.Apps && !(e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift))) return;
            Requested(list, new ContextRequestedEventArgs { Source = e.Source });
            e.Handled = true;
        }, RoutingStrategies.Tunnel, true);
        list.DetachedFromVisualTree += (_, _) => { _pressedItem = null; _openingFromPointer = false; Close(); };
    }

    internal static (Control? Row, object? Item, bool Button) Hit(Control list, object? source)
    {
        var button = false;
        for (var visual = source as Visual; visual is not null && visual != list; visual = visual.GetVisualParent())
        {
            if (visual is Button) button = true;
            if (visual is ListBoxItem row && row.DataContext is { } item) return (row, item, button);
            if (visual is Grid { Tag: PrismWave_WinUI.Models.SearchResultModel result } tagged)
                return (tagged, result, button);
        }
        return (null, null, button);
    }

    private void Requested(object? sender, ContextRequestedEventArgs e)
    {
        if (_openingFromPointer) { e.Handled = true; return; }
        var pointerRequest = e.TryGetPosition(_list, out var point);
        var hit = pointerRequest ? Hit(_list, _list.InputHitTest(point)) : Hit(_list, e.Source);
        // Pointer requests must hit a real row. Only a keyboard request may use selection.
        if (!pointerRequest && hit.Item is null && TopLevel.GetTopLevel(_list)?.FocusManager?.GetFocusedElement() is { } focused)
            hit = Hit(_list, focused);
        if (!pointerRequest && hit.Item is null && _list is ListBox { SelectedIndex: >= 0 } list)
            hit = (list.ContainerFromIndex(list.SelectedIndex) as Control, list.SelectedItem, false);
        if (hit.Row is not { } row || hit.Item is not { } item) return;
        Show(row, item);
        e.Handled = true;
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        var pressed = _pressedItem;
        _pressedItem = null;
        if (e.InitialPressMouseButton != MouseButton.Right) return;
        // Control.OnPointerReleased only raises ContextRequested for an unhandled
        // release whose Source is that exact Control. Native capture, templates and
        // child controls can prevent this; own the gesture before those handlers.
        e.Handled = true;
        var point = e.GetPosition(_list);
        var hit = Hit(_list, _list.InputHitTest(point));
        if (pressed is null || !ReferenceEquals(pressed, hit.Item) || hit.Row is not { } row ||
            Math.Pow(point.X - _pressPoint.X, 2) + Math.Pow(point.Y - _pressPoint.Y, 2) > 64) return;
        _openingFromPointer = true;
        Dispatcher.UIThread.Post(() => {
            try
            {
                if (_list.IsAttachedToVisualTree() && ReferenceEquals(Hit(_list, row).Item, pressed))
                    Show(row, pressed);
            }
            finally { _openingFromPointer = false; }
        }, DispatcherPriority.Input);
    }

    private void Show(Control row, object item)
    {
        Close();
        _host = row;
        OpenMenu = _create(row, item);
        var menu = OpenMenu;
        menu.Closed += (_, _) => {
            if (ReferenceEquals(row.ContextMenu, menu)) row.ContextMenu = null;
        };
        row.ContextFlyout = null;
        row.ContextMenu = OpenMenu;
        OpenMenu.Open(row);
    }

    private void Close()
    {
        OpenMenu?.Close();
        if (_host is not null && ReferenceEquals(_host.ContextMenu, OpenMenu)) _host.ContextMenu = null;
        _host = null;
        OpenMenu = null;
    }
}
