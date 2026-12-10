using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class QueuePaneInteractionTests
{
    [AvaloniaFact]
    public void SingleClickPlaysOnlyOnRelease()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var point = RowPoint(pane, window, 1);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            Assert.Equal(0, service.PlayCalls);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, service.PlayCalls);
            Assert.Equal("b", service.CurrentTrack!.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void MouseDragCommitsOrderWithoutStartingPlayback()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var start = RowPoint(pane, window, 0);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "b", "c", "a" }, service.Queue.Select(x => x.Id));
            Assert.Equal(1, service.ReorderCalls);
            Assert.Equal(0, service.PlayCalls);
            Assert.Equal("a", service.CurrentTrack!.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DragIgnoresDuplicateDataContextFromRecycledQueueContainer()
    {
        var (window, pane, service) = CreateQueue(isPlaying: true);
        try
        {
            var viewModel = (PlaybackViewModel)pane.DataContext!;
            var list = pane.FindControl<ListBox>("QueueList")!;
            var originalTracks = service.Queue.ToArray();
            var currentTrack = service.CurrentTrack;
            var start = RowPoint(pane, window, 0);
            var end = RealizedRowPoint(pane, window, 2, .85);

            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(new Point(start.X, start.Y + 12), RawInputModifiers.LeftMouseButton);
            Render(window);
            Assert.True(pane.IsDragVisualVisible);

            // Reproduce a virtualized ListBoxItem briefly retaining another row's item.
            var recycledRow = RealizedRows(list).Single(row => list.IndexFromContainer(row) == 1);
            recycledRow.DataContext = viewModel.QueueItems[0];

            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            window.MouseUp(end, MouseButton.Left);

            Assert.Equal(1, service.ReorderCalls);
            Assert.Equal(0, service.PlayCalls);
            Assert.Same(currentTrack, service.CurrentTrack);
            Assert.Equal(originalTracks.Length, service.Queue.Count);
            Assert.Equal(originalTracks.Length, service.Queue.Select(track => track.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(originalTracks, track => Assert.Equal(1, service.Queue.Count(queued => ReferenceEquals(queued, track))));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PlayingFortyTrackQueueSurvivesRepeatedDragScrollAndPositionRefresh()
    {
        var (window, pane, service) = CreateQueue(trackCount: 40, isPlaying: true);
        try
        {
            pane.AnimationsEnabledOverride = true;
            var viewModel = (PlaybackViewModel)pane.DataContext!;
            var list = pane.FindControl<ListBox>("QueueList")!;
            var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var originalTracks = service.Queue.ToArray();
            var currentTrack = service.CurrentTrack;
            var draggedTrack = service.Queue[1];

            var start = RealizedRowPoint(pane, window, 1);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);

            var firstTarget = RealizedRowPoint(pane, window, 4, .85);
            window.MouseMove(firstTarget, RawInputModifiers.LeftMouseButton);
            Render(window);
            service.ReportPosition(37);
            Assert.Equal(37, viewModel.PositionSeconds);
            Assert.True(viewModel.IsPlaying);
            Assert.Same(currentTrack, viewModel.CurrentTrack);

            var returnToTop = RealizedRowPoint(pane, window, 0, .2);
            window.MouseMove(returnToTop, RawInputModifiers.LeftMouseButton);
            Render(window);
            service.ReportPosition(64);

            var maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            Assert.True(maxOffset > 0, "The 40-row queue should have a scrollable extent.");
            scroll.Offset = new Vector(scroll.Offset.X, maxOffset * .45);
            Render(window);
            var scrolledRows = RealizedRows(list);
            Assert.InRange(scrolledRows.Length, 1, 39);

            var deepTarget = PointOnRow(scrolledRows[^1], window, .8);
            window.MouseMove(deepTarget, RawInputModifiers.LeftMouseButton);
            Render(window);
            service.ReportPosition(82);

            scroll.Offset = new Vector(scroll.Offset.X, 0);
            Render(window);
            var topRows = RealizedRows(list);
            var backRow = topRows.First(row => !ReferenceEquals(row.DataContext, viewModel.QueueItems.Single(item => ReferenceEquals(item.Track, draggedTrack))));
            var backPoint = PointOnRow(backRow, window, .2);
            window.MouseMove(backPoint, RawInputModifiers.LeftMouseButton);
            Render(window);
            service.ReportPosition(103);
            window.MouseUp(backPoint, MouseButton.Left);

            Assert.Equal(1, service.ReorderCalls);
            Assert.Equal(0, service.PlayCalls);
            Assert.True(service.IsPlaying);
            Assert.Equal(103, service.PositionSeconds);
            Assert.Same(currentTrack, service.CurrentTrack);
            Assert.Same(currentTrack, viewModel.CurrentTrack);
            Assert.Equal(originalTracks.Length, service.Queue.Count);
            Assert.Equal(originalTracks.Length, service.Queue.Select(track => track.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(originalTracks, track => Assert.Equal(1, service.Queue.Count(queued => ReferenceEquals(queued, track))));
            Assert.All(originalTracks, track => Assert.Contains(viewModel.QueueItems, item => ReferenceEquals(item.Track, track)));
            Assert.False(pane.IsDragVisualVisible);
            Assert.False(pane.IsRowMotionRunning);
            Assert.All(RealizedRows(list), row =>
            {
                Assert.Equal(1, row.Opacity);
                if (row.RenderTransform is TranslateTransform offset) Assert.Equal(0, offset.Y, 3);
            });
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EscapeRestoresOriginalOrderAndPreventsAccidentalPlayback()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var start = RowPoint(pane, window, 0);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            Assert.Equal(new[] { "b", "c", "a" }, ((PlaybackViewModel)pane.DataContext!).QueueItems.Select(x => x.Track.Id));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "a", "b", "c" }, service.Queue.Select(x => x.Id));
            Assert.Equal(0, service.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task HoldingThenDraggingReordersWithoutPlaying()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var point = RowPoint(pane, window, 0);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            await Task.Delay(450);
            Render(window);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "b", "c", "a" }, service.Queue.Select(x => x.Id));
            Assert.Equal(1, service.ReorderCalls);
            Assert.Equal(0, service.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DragShowsLiftedCardDropTargetAndAnimatedNeighbourRows()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            pane.AnimationsEnabledOverride = true;
            var start = RowPoint(pane, window, 0);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            await Task.Delay(450);
            Render(window);
            Assert.True(pane.IsDragVisualVisible);
            Assert.True(pane.FindControl<Border>("QueueDropIndicator")!.IsVisible);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            Assert.True(pane.IsDragVisualVisible);
            Assert.True(pane.IsRowMotionRunning);
            Assert.Contains(Rows(pane), row => row.RenderTransform is TranslateTransform { Y: not 0 });
            Assert.Contains(Rows(pane), row => row.Opacity < .5);
            var folder = Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE");
            if (!string.IsNullOrWhiteSpace(folder))
            {
                Directory.CreateDirectory(folder);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(folder, "queue-drag-feedback.png"));
            }
            await Task.Delay(80);
            Render(window);
            Assert.True(pane.IsRowMotionRunning);
            window.MouseUp(end, MouseButton.Left);
            Assert.False(pane.IsDragVisualVisible);
            Assert.False(pane.IsRowMotionRunning);
            Assert.All(Rows(pane), row => Assert.Equal(1, row.Opacity));
            Assert.Equal(new[] { "b", "c", "a" }, service.Queue.Select(x => x.Id));
            Assert.Equal(0, service.PlayCalls);
        }
        finally { window.Close(); }
    }
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetachingOrChangingDataContextCancelsDragAndAllowsFutureReorders(bool changeDataContext)
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var vm = (PlaybackViewModel)pane.DataContext!;
            var start = RowPoint(pane, window, 0);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            Assert.Equal(new[] { "b", "c", "a" }, vm.QueueItems.Select(x => x.Track.Id));
            if (changeDataContext) pane.DataContext = null;
            else window.Content = null;
            Render(window);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "a", "b", "c" }, service.Queue.Select(x => x.Id));
            Assert.Equal(0, service.PlayCalls);
            if (changeDataContext) pane.DataContext = vm;
            else window.Content = pane;
            Render(window);
            start = RowPoint(pane, window, 0);
            end = RowPoint(pane, window, 2, .85);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "b", "c", "a" }, service.Queue.Select(x => x.Id));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    public void RightClickRemovesOnlyTheChosenQueueEntry(int index)
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var rows = Rows(pane);
            var row = rows[index];
            var point = RowPoint(pane, window, index);
            ContextMenu? menu = null;
            var builds = 0;
            pane.ContextMenuFactory = (_, entry) => {
                builds++;
                menu = new ContextMenu();
                var remove = new MenuItem { Name = "RemoveFromQueue", Header = "从播放队列移除", Tag = entry };
                remove.Click += (_, _) => ((PlaybackViewModel)pane.DataContext!).RemoveQueueItem(entry);
                menu.Items.Add(remove);
                return menu;
            };
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Render(window);
            Assert.Equal(1, builds);
            Assert.NotNull(menu);
            Assert.True(menu.IsOpen);
            var remove = menu.Items.OfType<MenuItem>().Single(x => x.Name == "RemoveFromQueue");
            Assert.Same(((PlaybackViewModel)pane.DataContext!).QueueItems[index], remove.Tag);
            var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(remove));
            popup.UpdateLayout();
            var menuPoint = remove.TranslatePoint(new Point(remove.Bounds.Width / 2, remove.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(menuPoint);
            popup.MouseDown(menuPoint, MouseButton.Left);
            popup.MouseUp(menuPoint, MouseButton.Left);
            Render(window);
            Assert.Equal(1, service.RemoveCalls);
            Assert.Equal(index == 0 ? "a" : "b", service.LastRemovedId);
            Assert.Equal(2, service.Queue.Count);
            Assert.Equal(3, service.LibraryTracks.Count);
            Assert.Equal(0, service.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void KeyboardEnterPlaysSelectedSong()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var list = pane.FindControl<ListBox>("QueueList")!;
            list.SelectedIndex = 1;
            Assert.True(Rows(pane)[1].Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Assert.Equal(1, service.PlayCalls);
            Assert.Equal("b", service.CurrentTrack!.Id);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ClosingQueueDuringDragRestoresOrder()
    {
        var (window, pane, service) = CreateQueue();
        try
        {
            var start = RowPoint(pane, window, 0);
            var end = RowPoint(pane, window, 2, .85);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Render(window);
            pane.CancelPendingInteraction();
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(new[] { "a", "b", "c" }, service.Queue.Select(x => x.Id));
            Assert.Equal(0, service.PlayCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(980, 620)]
    [InlineData(1440, 900)]
    public async Task ProductionShellQueueLayoutAndBindingsAvoidCaptionAndPlayerBar(int width, int height)
    {
        var (window, pane, _) = CreateQueue();
        try
        {
            // Read the production AXAML rather than hard-coding a substitute overlay layout.
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "src/PrismWave.Avalonia/Views/Shell/ShellPage.axaml"))) folder = folder.Parent;
            Assert.NotNull(folder);
            var document = System.Xml.Linq.XDocument.Load(Path.Combine(folder!.FullName, "src/PrismWave.Avalonia/Views/Shell/ShellPage.axaml"));
            var x = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
            var overlayNode = document.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "QueueOverlay");
            var revealNode = overlayNode.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "QueuePaneReveal");
            var paneNode = revealNode.Elements().Single();
            var rootNode = document.Root!.Elements().Single();
            double Number(System.Xml.Linq.XElement element, string name) => double.Parse((string)element.Attribute(name)!, System.Globalization.CultureInfo.InvariantCulture);
            var caption = System.Xml.Linq.XDocument.Load(Path.Combine(folder.FullName, "src/PrismWave.Avalonia/MainWindow.axaml"));
            var captionHeight = Number(caption.Root!, "ExtendClientAreaTitleBarHeightHint");
            Assert.Equal("{Binding IsQueuePaneOpen}", (string?)overlayNode.Attribute("IsExpanded"));
            Assert.Equal("{Binding IsQueuePaneOpen}", (string?)revealNode.Attribute("IsExpanded"));
            Assert.Equal("{Binding #QueueOverlay.Bounds.Width}", (string?)paneNode.Attribute("Width"));
            Assert.Equal("{Binding Playback}", (string?)paneNode.Attribute("DataContext"));
            var state = new OverlayState();
            window.Content = null;
            Render(window);
            var reveal = new PrismWave.Avalonia.Controls.Media.AnimatedReveal
            {
                ClosedOffsetX = Number(revealNode, "ClosedOffsetX"), ClosedOffsetY = Number(revealNode, "ClosedOffsetY"),
                AnimationsEnabledOverride = true,
                HorizontalAlignment = Enum.Parse<global::Avalonia.Layout.HorizontalAlignment>((string)revealNode.Attribute("HorizontalAlignment")!),
                Child = pane
            };
            var overlay = new PrismWave.Avalonia.Controls.Media.AnimatedReveal
            {
                Margin = Thickness.Parse((string)overlayNode.Attribute("Margin")!),
                ClosedOffsetX = Number(overlayNode, "ClosedOffsetX"), ClosedOffsetY = Number(overlayNode, "ClosedOffsetY"),
                AnimationsEnabledOverride = true,
                Child = new Grid { Children = { new Border { Background = Brushes.Transparent }, reveal } }
            };
            pane.MaxWidth = Number(paneNode, "MaxWidth");
            pane.HorizontalAlignment = Enum.Parse<global::Avalonia.Layout.HorizontalAlignment>((string)paneNode.Attribute("HorizontalAlignment")!);
            pane.Bind(Control.WidthProperty, new global::Avalonia.Data.Binding("Bounds.Width") { Source = overlay });
            overlay.Bind(PrismWave.Avalonia.Controls.Media.AnimatedReveal.IsExpandedProperty, new global::Avalonia.Data.Binding("IsQueuePaneOpen") { Source = state });
            reveal.Bind(PrismWave.Avalonia.Controls.Media.AnimatedReveal.IsExpandedProperty, new global::Avalonia.Data.Binding("IsQueuePaneOpen") { Source = state });
            var playerBar = new BottomPlayerBar { DataContext = pane.DataContext };
            var host = new Grid { RowDefinitions = new RowDefinitions((string)rootNode.Attribute("RowDefinitions")!) };
            Grid.SetRow(playerBar, 1);
            Grid.SetRow(overlay, int.Parse((string)overlayNode.Attribute("Grid.Row")!));
            window.Content = null;
            host.Children.Add(playerBar);
            host.Children.Add(overlay);
            window.Width = width; window.Height = height;
            window.Content = host;
            Render(window);
            state.IsQueuePaneOpen = true;
            Render(window);
            await Task.Delay(65);
            Render(window);
            Assert.InRange(overlay.Opacity, .001, .999);
            Assert.InRange(reveal.Opacity, .001, .999);
            await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
            Render(window);
            Assert.True(overlay.IsHitTestVisible);
            Assert.Equal(captionHeight, overlay.Bounds.Y, 2);
            Assert.Equal(playerBar.Bounds.Top, overlay.Bounds.Bottom, 2);
            Assert.Equal(380, pane.Bounds.Width, 2);
            var top = pane.FindControl<Button>("QueueCloseButton")!.TranslatePoint(default, window)!.Value;
            Assert.True(top.Y >= captionHeight);
            if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(output, $"queue-shell-{width}x{height}.png"));
            }
            state.IsQueuePaneOpen = false;
            Assert.False(overlay.IsHitTestVisible);
            await Task.WhenAll(overlay.TransitionTask, reveal.TransitionTask);
            Assert.False(overlay.IsVisible);
        }
        finally { window.Close(); }
    }

    private sealed class OverlayState : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _isQueuePaneOpen;
        public bool IsQueuePaneOpen
        {
            get => _isQueuePaneOpen;
            set { _isQueuePaneOpen = value; PropertyChanged?.Invoke(this, new(nameof(IsQueuePaneOpen))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    private static (Window Window, QueuePane Pane, QueueService Service) CreateQueue(int trackCount = 3, bool isPlaying = false)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var service = new QueueService(trackCount, isPlaying);
        var pane = new QueuePane { DataContext = new PlaybackViewModel(service, new EmptyLyrics()) };
        var window = new Window { Width = 380, Height = 580, Content = pane, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        Render(window);
        return (window, pane, service);
    }

    private static ListBoxItem[] Rows(QueuePane pane) => pane.FindControl<ListBox>("QueueList")!
        .GetVisualDescendants().OfType<ListBoxItem>()
        .OrderBy(x => ((PlaybackViewModel)pane.DataContext!).QueueItems.IndexOf((PlaybackQueueItemViewModel)x.DataContext!)).ToArray();
    private static ListBoxItem[] RealizedRows(ListBox list) => list.GetRealizedContainers().OfType<ListBoxItem>()
        .Where(row => list.IndexFromContainer(row) >= 0)
        .OrderBy(list.IndexFromContainer).ToArray();
    private static Point RealizedRowPoint(QueuePane pane, Window window, int index, double heightFraction = .5)
    {
        var list = pane.FindControl<ListBox>("QueueList")!;
        var row = RealizedRows(list).Single(item => list.IndexFromContainer(item) == index);
        return PointOnRow(row, window, heightFraction);
    }
    private static Point PointOnRow(ListBoxItem row, Window window, double heightFraction = .5) =>
        row.TranslatePoint(new Point(row.Bounds.Width * .6, row.Bounds.Height * heightFraction), window)!.Value;
    private static Point RowPoint(QueuePane pane, Window window, int index, double heightFraction = .5)
    {
        var row = Rows(pane)[index];
        return PointOnRow(row, window, heightFraction);
    }
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class QueueService : IPlaybackService
    {
        private readonly List<TrackModel> _queue;
        private readonly bool _isPlaying;
        private double _positionSeconds;
        public QueueService(int trackCount = 3, bool isPlaying = false)
        {
            var ids = Enumerable.Range(0, trackCount).Select(index => index switch
            {
                0 => "a",
                1 => "b",
                2 => "c",
                _ => $"track-{index:00}"
            });
            LibraryTracks = ids.Select(id => new TrackModel(id, id + ".flac", "歌曲 " + id, "测试歌手", "专辑", "03:00", null)).ToArray();
            _queue = LibraryTracks.ToList();
            CurrentTrack = _queue[0];
            _isPlaying = isPlaying;
        }
        public IReadOnlyList<TrackModel> LibraryTracks { get; }
        public IReadOnlyList<TrackModel> Queue => _queue;
        public TrackModel? CurrentTrack { get; private set; }
        public long QueueRevision { get; private set; } = 1;
        public int PlayCalls { get; private set; }
        public int ReorderCalls { get; private set; }
        public int RemoveCalls { get; private set; }
        public string? LastRemovedId { get; private set; }
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => IsPlaying ? PlaybackStatus.Playing : PlaybackStatus.Paused;
        public double Volume => .5;
        public double PositionSeconds => _positionSeconds;
        public double DurationSeconds => 180;
        public bool IsLoading => false;
        public bool IsPlaying => _isPlaying;
        public string? Error => null;
        public event EventHandler? StateChanged;
        public void ReportPosition(double seconds) { _positionSeconds = seconds; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void PlayFromQueue(TrackModel track) { PlayCalls++; CurrentTrack = track; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { ReorderCalls++; _queue.Clear(); _queue.AddRange(tracks); QueueRevision++; StateChanged?.Invoke(this, EventArgs.Empty); }
        public void RemoveFromQueue(TrackModel track)
        {
            RemoveCalls++; LastRemovedId = track.Id; _queue.Remove(track);
            if (ReferenceEquals(CurrentTrack, track)) CurrentTrack = _queue.FirstOrDefault();
            QueueRevision++; StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void RemoveQueueItemAt(int index)
        {
            RemoveCalls++;
            LastRemovedId = _queue[index].Id;
            _queue.RemoveAt(index);
            QueueRevision++;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void ClearQueue() { }
    }
    private sealed class EmptyLyrics : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }
}