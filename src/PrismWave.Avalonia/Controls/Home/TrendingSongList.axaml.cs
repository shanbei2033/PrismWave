using PrismWave.Avalonia.Infrastructure;
using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Controls.Home;

/// <summary>
/// 首页推荐歌曲。
/// 宽度 ≥900 双列，否则上下两列。
/// </summary>
public sealed partial class TrendingSongList : UserControl
{
    private INotifyCollectionChanged? _observableItems;

    private double _lastResponsiveWidth = -1;

    public TrendingSongList()
    {
        InitializeComponent();
        void Play(object item)
        {
            if (item is RecommendationItem { Track: { } track } && PlayCommand?.CanExecute(track) != false)
                PlayCommand?.Execute(track);
        }
        TrackListInteraction.Attach(LeftList, Play);
        TrackListInteraction.Attach(RightList, Play);
        LayoutUpdated += OnSelfLayoutUpdated;
    }

    private void OnSelfLayoutUpdated(object? sender, EventArgs e)
    {
        var width = Bounds.Width;
        if (double.IsNaN(width) || width <= 0 || Math.Abs(width - _lastResponsiveWidth) < 0.5)
        {
            return;
        }

        _lastResponsiveWidth = width;
        var wide = width >= 900;
        ListGrid.ColumnDefinitions[1].Width =
            new GridLength(wide ? 1 : 0, wide ? GridUnitType.Star : GridUnitType.Pixel);
        ListGrid.ColumnSpacing = wide ? 24 : 0;
        ListGrid.RowSpacing = wide ? 0 : 2;
        Grid.SetRow(RightList, wide ? 0 : 1);
        Grid.SetColumn(RightList, wide ? 1 : 0);
    }

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty = StyledProperty<IEnumerable?>.Register<
        TrendingSongList, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<ICommand?> PlayCommandProperty = StyledProperty<ICommand?>.Register<
        TrendingSongList, ICommand?>(nameof(PlayCommand));

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ICommand? PlayCommand
    {
        get => GetValue(PlayCommandProperty);
        set => SetValue(PlayCommandProperty, value);
    }

    public ObservableCollection<RecommendationItem> LeftTracks { get; } = new();

    public ObservableCollection<RecommendationItem> RightTracks { get; } = new();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
        {
            AttachItems(change.OldValue as IEnumerable, change.NewValue as IEnumerable);
        }
    }

    private void AttachItems(IEnumerable? oldItems, IEnumerable? newItems)
    {
        if (_observableItems is not null)
        {
            _observableItems.CollectionChanged -= Items_CollectionChanged;
        }

        _observableItems = newItems as INotifyCollectionChanged;
        if (_observableItems is not null)
        {
            _observableItems.CollectionChanged += Items_CollectionChanged;
        }

        RefreshTracks();
    }

    private void Items_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshTracks();
    }

    private void RefreshTracks()
    {
        var items = ItemsSource?
            .OfType<HomeTrackModel>()
            .Take(10)
            .Select(track => new RecommendationItem(track))
            .ToArray() ?? [];

        Replace(LeftTracks, items.Take(5));
        Replace(RightTracks, items.Skip(5).Take(5));
    }

    private static void Replace(
        ObservableCollection<RecommendationItem> target,
        IEnumerable<RecommendationItem> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    public sealed record RecommendationItem(HomeTrackModel Track);
}
