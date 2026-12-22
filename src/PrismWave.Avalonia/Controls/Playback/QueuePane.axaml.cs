using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.ViewModels.Hits;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Controls.Playback;

public partial class QueuePane : UserControl
{
    private const double DragThreshold = 8;
    private const double TouchMoveCancelThreshold = 8;
    private const double EdgeScrollZone = 28;

    private readonly DispatcherTimer _longPressTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private readonly DispatcherTimer _edgeScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private IPointer? _activePointer;
    private PlaybackViewModel? _gestureViewModel;
    private PlaybackViewModel? _observedPlaybackViewModel;
    private HitsStatusViewModel? _observedRadioViewModel;
    private HitsStatusViewModel? _radioViewModelOverride;
    private PlaybackQueueItemViewModel? _pressedItem;
    private PlaybackQueueItemViewModel[] _originalOrder = Array.Empty<PlaybackQueueItemViewModel>();
    private Point _pressPosition;
    private Point _lastPointerPosition;
    private bool _isTouchPress;
    private bool _longPressTriggered;
    private bool _isDragging;
    private bool _dragChanged;
    private double _dragGrabOffset;
    private readonly DispatcherTimer _rowMotionTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _rowMotionClock = new();
    private readonly Dictionary<ListBoxItem, (PlaybackQueueItemViewModel Item, double Offset)> _rowOffsets = [];
    internal bool? AnimationsEnabledOverride { get; set; }
    internal bool IsDragVisualVisible => QueueDragGhost.IsVisible;
    internal bool IsRowMotionRunning => _rowMotionTimer.IsEnabled;
    internal Func<Control, PlaybackQueueItemViewModel, ContextMenu>? ContextMenuFactory { get; set; }

    internal HitsStatusViewModel? RadioViewModelOverride
    {
        get => _radioViewModelOverride;
        set
        {
            _radioViewModelOverride = value;
            SyncHitsScheduleBinding();
        }
    }

    private bool IsHitsRadioMode => DataContext is PlaybackViewModel { IsHitsSessionActive: true };

    public event EventHandler? CloseRequested;

    public QueuePane()
    {
        InitializeComponent();
        TrackContextInput.Attach(QueueList, (row, source) => {
            var item = (PlaybackQueueItemViewModel)source;
            if (IsHitsRadioMode)
            {
                return new ContextMenu();
            }

            return ContextMenuFactory?.Invoke(row, item) ?? TrackContextMenu.Create(row, item, () => {
                if (DataContext is PlaybackViewModel vm && !vm.IsHitsSessionActive) vm.RemoveQueueItem(item);
            });
        });
        // Observe input before ListBoxItem consumes it for selection/capture.
        QueueList.AddHandler(PointerPressedEvent, QueueList_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.AddHandler(PointerMovedEvent, QueueList_PointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.AddHandler(PointerReleasedEvent, QueueList_PointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, QueueList_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.AddHandler(PointerCaptureLostEvent, QueueList_PointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.ContainerClearing += (_, e) => {
            if (e.Container is ListBoxItem row) ResetRowVisual(row);
        };
        QueueList.ContainerPrepared += (_, e) => {
            if (e.Container is not ListBoxItem row) return;
            ResetRowVisual(row);
            if (_isDragging && ReferenceEquals(row.DataContext, _pressedItem)) row.Opacity = .24;
        };
        Loaded += (_, _) =>
        {
            MotionPreferences.Changed += MotionPreferences_Changed;
            AttachPlaybackObserver();
            SyncHitsScheduleBinding();
        };
        Unloaded += (_, _) =>
        {
            MotionPreferences.Changed -= MotionPreferences_Changed;
            DetachPlaybackObserver();
            DetachRadioObserver();
            FinishGesture(commit: false);
        };
        DataContextChanged += (_, _) =>
        {
            FinishGesture(commit: false);
            AttachPlaybackObserver();
            SyncHitsScheduleBinding();
        };
        _longPressTimer.Tick += LongPressTimer_Tick;
        _edgeScrollTimer.Tick += EdgeScrollTimer_Tick;
        _rowMotionTimer.Tick += (_, _) => AdvanceRowMotion();
    }

    private void AttachPlaybackObserver()
    {
        var next = DataContext as PlaybackViewModel;
        if (ReferenceEquals(_observedPlaybackViewModel, next))
        {
            return;
        }

        DetachPlaybackObserver();
        _observedPlaybackViewModel = next;
        if (_observedPlaybackViewModel is not null)
        {
            _observedPlaybackViewModel.PropertyChanged += PlaybackViewModel_PropertyChanged;
        }
    }

    private void DetachPlaybackObserver()
    {
        if (_observedPlaybackViewModel is not null)
        {
            _observedPlaybackViewModel.PropertyChanged -= PlaybackViewModel_PropertyChanged;
            _observedPlaybackViewModel = null;
        }
    }

    private void PlaybackViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackViewModel.IsHitsSessionActive))
        {
            return;
        }

        void Update()
        {
            if (IsHitsRadioMode)
            {
                FinishGesture(commit: false);
            }

            SyncHitsScheduleBinding();
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Update();
        }
        else
        {
            Dispatcher.UIThread.Post(Update);
        }
    }

    private void SyncHitsScheduleBinding()
    {
        if (!IsHitsRadioMode)
        {
            DetachRadioObserver();
            HitsUpcomingList.ItemsSource = null;
            HitsUpcomingEmptyState.IsVisible = false;
            return;
        }

        var radio = _radioViewModelOverride ?? (App.Services is { } services ? services.Hits : null);
        if (!ReferenceEquals(_observedRadioViewModel, radio))
        {
            DetachRadioObserver();
            _observedRadioViewModel = radio;
            if (_observedRadioViewModel is not null)
            {
                _observedRadioViewModel.PropertyChanged += RadioViewModel_PropertyChanged;
                _observedRadioViewModel.UpcomingTracks.CollectionChanged += RadioUpcoming_CollectionChanged;
            }
        }

        HitsUpcomingList.ItemsSource = radio?.UpcomingTracks;
        UpdateHitsScheduleText(radio);
    }

    private void DetachRadioObserver()
    {
        if (_observedRadioViewModel is not null)
        {
            _observedRadioViewModel.PropertyChanged -= RadioViewModel_PropertyChanged;
            _observedRadioViewModel.UpcomingTracks.CollectionChanged -= RadioUpcoming_CollectionChanged;
            _observedRadioViewModel = null;
        }
    }

    private void RadioViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(HitsStatusViewModel.ChannelName)
            or nameof(HitsStatusViewModel.TodayDateLabel)
            or nameof(HitsStatusViewModel.HasUpcomingTracks)))
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateHitsScheduleText(_observedRadioViewModel);
        }
        else
        {
            Dispatcher.UIThread.Post(() => UpdateHitsScheduleText(_observedRadioViewModel));
        }
    }

    private void RadioUpcoming_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            UpdateHitsScheduleText(_observedRadioViewModel);
        }
        else
        {
            Dispatcher.UIThread.Post(() => UpdateHitsScheduleText(_observedRadioViewModel));
        }
    }

    private void UpdateHitsScheduleText(HitsStatusViewModel? radio)
    {
        var lang = App.Services?.SettingsService?.Current.Language;
        HitsQueueTitle.Text = lang switch
        {
            "zh-TW" => "接下來播出",
            "en-US" => "Up Next",
            _ => "接下来播出"
        };
        HitsQueueFooterLabel.Text = lang switch
        {
            "zh-TW" => "電台直播排程 · 無法手動切歌或排序",
            "en-US" => "Live radio schedule · read-only",
            _ => "电台直播排期 · 不可手动切歌或排序"
        };
        HitsUpcomingEmptyLabel.Text = lang switch
        {
            "zh-TW" => "暫無後續電台節目",
            "en-US" => "No upcoming radio tracks",
            _ => "暂无后续电台节目"
        };

        var channel = radio?.ChannelName;
        var date = radio?.TodayDateLabel;
        HitsQueueSubtitle.Text = !string.IsNullOrWhiteSpace(channel) && !string.IsNullOrWhiteSpace(date)
            ? $"{channel} · {date}"
            : !string.IsNullOrWhiteSpace(channel)
                ? channel
                : lang == "en-US" ? "HITS Radio" : "HITS 电台";

        HitsUpcomingEmptyState.IsVisible = radio is null || radio.UpcomingTracks.Count == 0;
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled) return;
        _rowMotionTimer.Stop();
        _rowMotionClock.Reset();
        foreach (var row in _rowOffsets.Keys.ToArray()) ResetRowVisual(row);
        if (_isDragging) UpdateDragVisual(_lastPointerPosition);
    }

    internal void CancelPendingInteraction() => FinishGesture(commit: false);

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        FinishGesture(commit: false);
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Remove_Click(object? sender, RoutedEventArgs e)
    {
        if (IsHitsRadioMode)
        {
            return;
        }

        if (sender is Control { Tag: PlaybackQueueItemViewModel item } &&
            DataContext is PlaybackViewModel viewModel)
        {
            viewModel.RemoveQueueItem(item);
        }
    }

    private void QueueList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetGesture(releaseCapture: false);
        if (IsHitsRadioMode)
        {
            return;
        }

        var point = e.GetCurrentPoint(QueueList);
        _isTouchPress = e.Pointer.Type == PointerType.Touch;
        if (!_isTouchPress && !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (FindQueueItem(e.Source) is not { } item || DataContext is not PlaybackViewModel viewModel)
        {
            return;
        }

        _activePointer = e.Pointer;
        _gestureViewModel = viewModel;
        _pressedItem = item;
        _originalOrder = viewModel.QueueItems.ToArray();
        _pressPosition = point.Position;
        _lastPointerPosition = point.Position;

        _longPressTimer.Start();
    }

    private void QueueList_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (IsHitsRadioMode)
        {
            FinishGesture(commit: false);
            return;
        }

        if (_activePointer is null || !ReferenceEquals(e.Pointer, _activePointer))
        {
            return;
        }

        _lastPointerPosition = e.GetPosition(QueueList);
        var deltaX = _lastPointerPosition.X - _pressPosition.X;
        var deltaY = _lastPointerPosition.Y - _pressPosition.Y;
        var distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));

        if (!_isDragging)
        {
            if (_isTouchPress)
            {
                if (!_longPressTriggered && distance > TouchMoveCancelThreshold)
                {
                    ResetGesture(releaseCapture: false);
                    return;
                }

                if (!_longPressTriggered)
                {
                    return;
                }
            }
            else if (distance < DragThreshold)
            {
                return;
            }

            StartDrag();
        }

        MoveDraggedItem(_lastPointerPosition);
        e.Handled = _isDragging;
    }

    private void QueueList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (IsHitsRadioMode)
        {
            FinishGesture(commit: false);
            return;
        }

        if (_activePointer is null || !ReferenceEquals(e.Pointer, _activePointer))
        {
            return;
        }

        var clickItem = !_isDragging && !_longPressTriggered && IsPointOverItem(_pressedItem, e.GetPosition(QueueList))
            ? _pressedItem
            : null;
        e.Handled = _isDragging;
        FinishGesture(commit: true);

        if (clickItem is not null && DataContext is PlaybackViewModel viewModel && !viewModel.IsHitsSessionActive)
        {
            viewModel.PlayQueueItem(clickItem);
            QueueList.SelectedIndex = -1;
        }
    }

    private void QueueList_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_activePointer is not null && _activePointer.Captured != QueueList)
        {
            FinishGesture(commit: false);
        }
    }

    private void QueueList_KeyDown(object? sender, KeyEventArgs e)
    {
        if (IsHitsRadioMode)
        {
            return;
        }

        if (e.Key == Key.Escape && _activePointer is not null)
        {
            FinishGesture(commit: false);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Enter or Key.Space && QueueList.SelectedItem is PlaybackQueueItemViewModel item &&
            DataContext is PlaybackViewModel viewModel && !viewModel.IsHitsSessionActive)
        {
            viewModel.PlayQueueItem(item);
            e.Handled = true;
        }
    }

    private void LongPressTimer_Tick(object? sender, EventArgs e)
    {
        _longPressTimer.Stop();
        if (IsHitsRadioMode || _activePointer is null || _pressedItem is null)
        {
            return;
        }

        _longPressTriggered = true;
        StartDrag();
    }

    private void EdgeScrollTimer_Tick(object? sender, EventArgs e)
    {
        if (IsHitsRadioMode || !_isDragging || _activePointer is null)
        {
            _edgeScrollTimer.Stop();
            return;
        }

        var y = _lastPointerPosition.Y;
        var height = QueueList.Bounds.Height;
        var direction = y < EdgeScrollZone ? -1 : y > height - EdgeScrollZone ? 1 : 0;
        if (direction == 0)
        {
            return;
        }

        var scrollViewer = QueueList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scrollViewer is null)
        {
            return;
        }

        var maxOffset = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
        var nextOffset = Math.Clamp(scrollViewer.Offset.Y + (direction * 18), 0, maxOffset);
        if (Math.Abs(nextOffset - scrollViewer.Offset.Y) > double.Epsilon)
        {
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, nextOffset);
            MoveDraggedItem(_lastPointerPosition);
        }
    }

    private void StartDrag()
    {
        if (IsHitsRadioMode || _isDragging || _pressedItem is null || DataContext is not PlaybackViewModel viewModel)
        {
            return;
        }

        _longPressTimer.Stop();
        _isDragging = true;
        viewModel.BeginQueueReorder();
        QueueList.Focus(NavigationMethod.Pointer);
        QueueList.SelectedIndex = -1;
        QueueList.Cursor = new Cursor(StandardCursorType.SizeAll);
        _activePointer?.Capture(QueueList);
        _edgeScrollTimer.Start();
        ShowDragVisual();
    }

    private void MoveDraggedItem(Point position)
    {
        if (!_isDragging || _pressedItem is null || DataContext is not PlaybackViewModel viewModel)
        {
            return;
        }

        UpdateDragVisual(position);
        var items = viewModel.QueueItems;
        var sourceIndex = items.IndexOf(_pressedItem);
        if (sourceIndex < 0 || items.Count < 2)
        {
            return;
        }

        var insertionIndex = position.Y <= 0 ? 0 : position.Y >= QueueList.Bounds.Height ? items.Count : items.Count - 1;
        var containers = QueueRows()
            .Select(container => new { Container = container, Index = QueueList.IndexFromContainer(container) })
            .OrderBy(entry => entry.Index);

        foreach (var entry in containers)
        {
            var topLeft = LayoutTop(entry.Container);
            if (topLeft is not { } top)
            {
                continue;
            }

            var index = entry.Index;
            if (index < 0)
            {
                continue;
            }

            var midpoint = top.Y + (entry.Container.Bounds.Height / 2);
            if (position.Y < midpoint)
            {
                insertionIndex = index;
                break;
            }

            insertionIndex = index + 1;
        }

        var targetIndex = insertionIndex > sourceIndex ? insertionIndex - 1 : insertionIndex;
        targetIndex = Math.Clamp(targetIndex, 0, items.Count - 1);
        if (targetIndex != sourceIndex)
        {
            var oldPositions = CaptureRowPositions();
            items.Move(sourceIndex, targetIndex);
            QueueList.UpdateLayout();
            if (!_isDragging || !ReferenceEquals(_gestureViewModel, viewModel)) return;
            AnimateReorderedRows(oldPositions);
            UpdateDragVisual(position);
            _dragChanged = true;
        }
    }

    // The visual tree also contains recycled containers during a move. Only the
    // generator's current container/item mapping can be used for input or motion.
    private PlaybackQueueItemViewModel? CurrentRowItem(ListBoxItem row)
    {
        if (DataContext is not PlaybackViewModel viewModel) return null;
        var index = QueueList.IndexFromContainer(row);
        if (index < 0 || index >= viewModel.QueueItems.Count ||
            !ReferenceEquals(QueueList.ContainerFromIndex(index), row)) return null;
        var item = viewModel.QueueItems[index];
        return ReferenceEquals(row.DataContext, item) ? item : null;
    }

    private ListBoxItem[] QueueRows() => QueueList.GetRealizedContainers().OfType<ListBoxItem>()
        .Where(row => row.IsVisible && CurrentRowItem(row) is not null).ToArray();

    private Dictionary<PlaybackQueueItemViewModel, double> CaptureRowPositions()
    {
        var positions = new Dictionary<PlaybackQueueItemViewModel, double>(ReferenceEqualityComparer.Instance);
        foreach (var row in QueueRows())
        {
            if (CurrentRowItem(row) is { } item && row.TranslatePoint(default, QueueList) is { } point &&
                double.IsFinite(point.Y))
                positions.TryAdd(item, point.Y);
        }
        return positions;
    }

    private Point? LayoutTop(ListBoxItem row)
    {
        if (row.TranslatePoint(default, QueueList) is not { } point) return null;
        if (row.RenderTransform is TranslateTransform offset)
            point = new Point(point.X - offset.X, point.Y - offset.Y);
        return double.IsFinite(point.X) && double.IsFinite(point.Y) ? point : null;
    }

    private void ShowDragVisual()
    {
        if (_pressedItem is null) return;
        var row = QueueRows().FirstOrDefault(row => ReferenceEquals(row.DataContext, _pressedItem));
        var top = row is null ? _pressPosition.Y - 32 : LayoutTop(row)?.Y ?? 0;
        _dragGrabOffset = Math.Clamp(_pressPosition.Y - top, 0, 64);
        QueueGhostTitle.Text = _pressedItem.Track.Title;
        QueueGhostArtist.Text = _pressedItem.Track.Artist;
        QueueGhostCover.SourcePath = _pressedItem.Track.CoverPath;
        QueueDragGhost.IsVisible = true;
        QueueDropIndicator.IsVisible = true;
        UpdateDragVisual(_lastPointerPosition);
    }

    private void UpdateDragVisual(Point position)
    {
        if (!_isDragging) return;
        ((TranslateTransform)QueueDragGhost.RenderTransform!).Y = Math.Clamp(position.Y - _dragGrabOffset, 0, Math.Max(0, QueueList.Bounds.Height - 64));
        foreach (var row in QueueRows())
        {
            var dragging = ReferenceEquals(row.DataContext, _pressedItem);
            row.Opacity = dragging ? .24 : 1;
            if (dragging && LayoutTop(row) is { } top)
                ((TranslateTransform)QueueDropIndicator.RenderTransform!).Y = Math.Clamp(top.Y, 0, Math.Max(0, QueueList.Bounds.Height - 2));
        }
    }

    private void AnimateReorderedRows(IReadOnlyDictionary<PlaybackQueueItemViewModel, double> oldPositions)
    {
        _rowMotionTimer.Stop();
        foreach (var row in _rowOffsets.Keys.ToArray()) ResetRowVisual(row);
        foreach (var row in QueueRows())
        {
            var offset = row.RenderTransform as TranslateTransform ?? new TranslateTransform();
            row.RenderTransform = offset;
            offset.X = offset.Y = 0;
            if ((AnimationsEnabledOverride ?? MotionPreferences.AnimationsEnabled) &&
                CurrentRowItem(row) is { } item && !ReferenceEquals(item, _pressedItem) &&
                oldPositions.TryGetValue(item, out var oldY) && LayoutTop(row) is { } top)
            {
                var delta = oldY - top.Y;
                if (double.IsFinite(delta) && Math.Abs(delta) > .1)
                {
                    offset.Y = delta;
                    _rowOffsets[row] = (item, delta);
                }
            }
        }
        if (_rowOffsets.Count == 0) return;
        _rowMotionClock.Restart();
        _rowMotionTimer.Start();
    }

    private void AdvanceRowMotion()
    {
        var progress = Math.Clamp(_rowMotionClock.Elapsed.TotalMilliseconds / 170, 0, 1);
        var remainder = Math.Pow(1 - progress, 3);
        foreach (var (row, motion) in _rowOffsets.ToArray())
        {
            if (!ReferenceEquals(CurrentRowItem(row), motion.Item))
            {
                ResetRowVisual(row);
                continue;
            }
            if (row.RenderTransform is TranslateTransform offset) offset.Y = motion.Offset * remainder;
        }
        if (progress < 1 && _rowOffsets.Count > 0) return;
        _rowMotionTimer.Stop();
        _rowMotionClock.Reset();
        _rowOffsets.Clear();
    }

    private void HideDragVisual()
    {
        QueueDragGhost.IsVisible = false;
        QueueDropIndicator.IsVisible = false;
        _rowMotionTimer.Stop();
        _rowMotionClock.Reset();
        foreach (var row in _rowOffsets.Keys.Concat(QueueList.GetRealizedContainers().OfType<ListBoxItem>()).Distinct().ToArray())
            ResetRowVisual(row);
        QueueGhostCover.SourcePath = null;
    }

    private void ResetRowVisual(ListBoxItem row)
    {
        _rowOffsets.Remove(row);
        row.Opacity = 1;
        if (row.RenderTransform is TranslateTransform offset) offset.X = offset.Y = 0;
    }

    private void FinishGesture(bool commit)
    {
        HideDragVisual();
        var pointer = _activePointer;
        var wasDragging = _isDragging;
        var changed = _dragChanged;
        var originalOrder = _originalOrder;
        var viewModel = _gestureViewModel;

        _longPressTimer.Stop();
        _edgeScrollTimer.Stop();
        _activePointer = null;
        _gestureViewModel = null;
        QueueList.ClearValue(CursorProperty);
        _pressedItem = null;
        _originalOrder = Array.Empty<PlaybackQueueItemViewModel>();
        _isTouchPress = false;
        _longPressTriggered = false;
        _isDragging = false;
        _dragChanged = false;

        if (wasDragging && viewModel is not null)
        {
            if (!commit || !changed)
            {
                RestoreQueueOrder(viewModel, originalOrder);
            }

            // Completing an unchanged order also clears the VM's reorder-active state.
            viewModel.CompleteQueueReorder();
        }

        pointer?.Capture(null);
    }

    private void ResetGesture(bool releaseCapture)
    {
        if (_isDragging)
        {
            FinishGesture(commit: false);
            return;
        }

        var pointer = _activePointer;
        _longPressTimer.Stop();
        _edgeScrollTimer.Stop();
        _activePointer = null;
        _gestureViewModel = null;
        QueueList.ClearValue(CursorProperty);
        _pressedItem = null;
        _originalOrder = Array.Empty<PlaybackQueueItemViewModel>();
        _isTouchPress = false;
        _longPressTriggered = false;
        _dragChanged = false;
        if (releaseCapture)
        {
            pointer?.Capture(null);
        }
    }

    private static void RestoreQueueOrder(
        PlaybackViewModel viewModel,
        IReadOnlyList<PlaybackQueueItemViewModel> originalOrder)
    {
        for (var targetIndex = 0; targetIndex < originalOrder.Count; targetIndex++)
        {
            var currentIndex = viewModel.QueueItems.IndexOf(originalOrder[targetIndex]);
            if (currentIndex >= 0 && currentIndex != targetIndex)
            {
                viewModel.QueueItems.Move(currentIndex, targetIndex);
            }
        }
    }

    private bool IsPointOverItem(PlaybackQueueItemViewModel? item, Point position)
    {
        if (item is null)
        {
            return false;
        }

        var container = QueueRows().FirstOrDefault(candidate => ReferenceEquals(CurrentRowItem(candidate), item));
        var topLeft = container?.TranslatePoint(default, QueueList);
        return container is not null && topLeft is { } top &&
               position.X >= top.X && position.X <= top.X + container.Bounds.Width &&
               position.Y >= top.Y && position.Y <= top.Y + container.Bounds.Height;
    }

    private PlaybackQueueItemViewModel? FindQueueItem(object? source)
    {
        for (var visual = source as Visual; visual is not null && visual != QueueList; visual = visual.GetVisualParent())
        {
            if (visual is ListBoxItem row) return CurrentRowItem(row);
        }
        return null;
    }
}
