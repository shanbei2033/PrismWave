using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Controls.Home;

/// <summary>
/// 首页频道/流派探索入口（对齐 WinUI GenreExplorer，UniformGridLayout → WrapPanel）。
/// </summary>
public sealed partial class GenreExplorer : UserControl
{
    private INotifyCollectionChanged? _channelCollection;
    private INotifyCollectionChanged? _genreCollection;

    public GenreExplorer()
    {
        InitializeComponent();
    }

    public event EventHandler<SectionOpenRequestedEventArgs>? OpenRequested;

    public static readonly StyledProperty<IEnumerable?> ChannelSectionsProperty = StyledProperty<IEnumerable?>.Register<
        GenreExplorer, IEnumerable?>(nameof(ChannelSections));

    public static readonly StyledProperty<IEnumerable?> GenreSectionsProperty = StyledProperty<IEnumerable?>.Register<
        GenreExplorer, IEnumerable?>(nameof(GenreSections));

    public IEnumerable? ChannelSections
    {
        get => GetValue(ChannelSectionsProperty);
        set => SetValue(ChannelSectionsProperty, value);
    }

    public IEnumerable? GenreSections
    {
        get => GetValue(GenreSectionsProperty);
        set => SetValue(GenreSectionsProperty, value);
    }

    public ObservableCollection<GenreExplorerEntry> ChannelItems { get; } = new();

    public ObservableCollection<GenreExplorerEntry> GenreItems { get; } = new();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChannelSectionsProperty)
        {
            ObserveCollection(ref _channelCollection, change.NewValue, ChannelSections_CollectionChanged);
            RefreshItems(ChannelSections, ChannelItems);
        }
        else if (change.Property == GenreSectionsProperty)
        {
            ObserveCollection(ref _genreCollection, change.NewValue, GenreSections_CollectionChanged);
            RefreshItems(GenreSections, GenreItems);
        }
    }

    private void ObserveCollection(
        ref INotifyCollectionChanged? observedCollection,
        object? source,
        NotifyCollectionChangedEventHandler handler)
    {
        if (observedCollection is not null)
        {
            observedCollection.CollectionChanged -= handler;
        }

        observedCollection = source as INotifyCollectionChanged;
        if (observedCollection is not null)
        {
            observedCollection.CollectionChanged += handler;
        }
    }

    private void ChannelSections_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshItems(ChannelSections, ChannelItems);
    }

    private void GenreSections_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshItems(GenreSections, GenreItems);
    }

    private void RefreshItems(
        IEnumerable? source,
        ObservableCollection<GenreExplorerEntry> target)
    {
        target.Clear();
        if (source is null)
        {
            return;
        }

        foreach (var section in source.OfType<HomeSectionModel>())
        {
            target.Add(new GenreExplorerEntry
            {
                Title = section.Title,
                Subtitle = string.IsNullOrWhiteSpace(section.Subtitle)
                    ? "打开此分类"
                    : section.Subtitle,
                IconGlyph = ResolveIconGlyph(section.Id),
                IconPath = target == GenreItems ? ResolveGenreIcon(section.Id) : null,
                Section = section
            });
        }
    }

    private void ExplorerEntry_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is GenreExplorerEntry { Section: { } section })
        {
            OpenRequested?.Invoke(this, new SectionOpenRequestedEventArgs(section));
        }
    }

    private static Geometry ResolveGenreIcon(string id) => Geometry.Parse(id.ToLowerInvariant() switch
    {
        "style-pop" => "M12 2 L15 8.6 22 9.5 17 14.5 18.2 21.5 12 18 5.8 21.5 7 14.5 2 9.5 9 8.6Z",
        "style-rock" => "M13 8 C10 5 7 7 7 10 C0 10 1 17 5 20 C9 23 14 22 14 17 C18 17 19 13 16 11Z M14 9 L20 3 22 5 16 11 M7 15 L9 17 M11 13 L12 12",
        "style-electronic" => "M13 2 L4 14 H11 L10 22 20 9 H13Z",
        "style-indie" => "M2 12 A10 10 0 1 0 22 12 A10 10 0 1 0 2 12 M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12 M5.5 12 Q6 6 12 5.5 M18.5 12 Q18 18 12 18.5",
        "style-hiphop" => "M3 15 V11 A9 9 0 0 1 21 11 V15 M3 13 H8 V21 H6 Q3 21 3 18Z M21 13 H16 V21 H18 Q21 21 21 18Z",
        "style-rnb" => "M12 21 L4 13 C-2 6 7 0 12 6 C17 0 26 6 20 13Z M6 12 H9 L11 9 13 15 15 12 H18",
        "style-jazz" => "M2 10 H14 L22 5 V17 L14 12 H5 V16 Q5 20 9 20 H13 Q16 20 16 17 V14 M7 7 V10 M11 7 V10",
        "style-ambient" => "M20 16 A10 10 0 0 1 8 3 A10 10 0 1 0 20 16Z M17 3 V9 M14 6 H20",
        _ => "M9 17 V6 L20 3 V14 M9 17 A3 3 0 1 1 3 17 A3 3 0 1 1 9 17 M20 14 A3 3 0 1 1 14 14 A3 3 0 1 1 20 14"
    });

    private static string ResolveIconGlyph(string sectionId)
    {
        return sectionId.ToLowerInvariant() switch
        {
            "world-charts" => "\uE774",
            "audius-trending" => "\uE720",
            _ => "\uE8D6"
        };
    }
}

public sealed class GenreExplorerEntry
{
    public string Title { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public Geometry? IconPath { get; init; }

    public string IconGlyph { get; set; } = string.Empty;

    public HomeSectionModel? Section { get; set; }
}

public sealed class SectionOpenRequestedEventArgs(HomeSectionModel section) : EventArgs
{
    public HomeSectionModel Section { get; } = section;
}
