using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Home;

namespace PrismWave.Avalonia.Views.Home;

public sealed partial class AlbumDetailPage : UserControl
{
    private readonly HomeViewModel _viewModel;
    private readonly List<HomeTrackModel> _sourceTracks = new();
    private IPlaybackService? _playbackService;
    private bool _subscribed;

    public AlbumDetailPage() : this(App.Services.Home) { }

    internal AlbumDetailPage(HomeViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        TrackListInteraction.Attach(
            TracksList,
            PlayTrackItem,
            (row, item) => TrackContextMenu.Create(row, ResolveHomeTrack(item) ?? item));
        DataContext = viewModel;
        AttachedToVisualTree += (_, _) => AttachSubscriptions();
        DetachedFromVisualTree += (_, _) => DetachSubscriptions();
        RebuildIndexedTracks();
        UpdateMetadata();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.NewSize.Height > 0)
        {
            HeroSection.Height = Math.Clamp(Math.Round(e.NewSize.Height * 0.44), 340, 420);
        }
    }

    private void AttachSubscriptions()
    {
        if (_subscribed)
        {
            return;
        }

        _subscribed = true;
        _viewModel.SelectedAlbumTracks.CollectionChanged += SelectedAlbumTracks_CollectionChanged;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        UiText.Instance.PropertyChanged += UiText_PropertyChanged;

        _playbackService = App.Services?.PlaybackService;
        if (_playbackService is not null)
        {
            _playbackService.StateChanged += PlaybackService_StateChanged;
        }

        RebuildIndexedTracks();
        UpdateMetadata();
        SyncPlaybackSelection();
    }

    private void DetachSubscriptions()
    {
        if (!_subscribed)
        {
            return;
        }

        _subscribed = false;
        _viewModel.SelectedAlbumTracks.CollectionChanged -= SelectedAlbumTracks_CollectionChanged;
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        UiText.Instance.PropertyChanged -= UiText_PropertyChanged;

        if (_playbackService is not null)
        {
            _playbackService.StateChanged -= PlaybackService_StateChanged;
            _playbackService = null;
        }
    }

    private void SelectedAlbumTracks_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildIndexedTracks();
        UpdateMetadata();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HomeViewModel.SelectedAlbum) or nameof(HomeViewModel.SelectedAlbumTracks))
        {
            UpdateMetadata();
        }
    }

    private void UiText_PropertyChanged(object? sender, PropertyChangedEventArgs e) => UpdateMetadata();

    private void PlaybackService_StateChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            SyncPlaybackSelection();
        }
        else
        {
            Dispatcher.UIThread.Post(SyncPlaybackSelection);
        }
    }

    private void RebuildIndexedTracks()
    {
        _sourceTracks.Clear();
        var indexed = new List<IndexedTrack>(_viewModel.SelectedAlbumTracks.Count);
        for (var i = 0; i < _viewModel.SelectedAlbumTracks.Count; i++)
        {
            var homeTrack = _viewModel.SelectedAlbumTracks[i];
            _sourceTracks.Add(homeTrack);
            var trackModel = TrackContextMenu.ToTrack(homeTrack)!;
            indexed.Add(new IndexedTrack(i + 1, trackModel));
        }

        TracksList.ItemsSource = indexed;
    }

    private void UpdateMetadata()
    {
        var count = _viewModel.SelectedAlbumTracks.Count;
        if (count == 0 && _viewModel.SelectedAlbum is { TrackCount: > 0 } selected)
        {
            count = selected.TrackCount;
        }

        string? provider = null;
        for (var i = 0; i < _sourceTracks.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(_sourceTracks[i].Provider))
            {
                provider = _sourceTracks[i].Provider;
                break;
            }
        }

        var parts = new List<string>(2);
        if (count > 0)
        {
            parts.Add($"{count} {UiText.Instance.Text.SongCountUnit}");
        }

        if (!string.IsNullOrWhiteSpace(provider))
        {
            parts.Add(provider.Trim());
        }

        var metadata = string.Join(" · ", parts);
        AlbumMetadataText.Text = metadata;
        AlbumMetadataText.IsVisible = !string.IsNullOrWhiteSpace(metadata);
    }

    private void SyncPlaybackSelection()
    {
        var current = _playbackService?.CurrentTrack;
        PlaybackRowSelection.SetCurrentId(TracksList, current?.Id);
        PlaybackRowSelection.SetCurrentPath(TracksList, current?.Path);
    }

    private HomeTrackModel? ResolveHomeTrack(object? item) => item switch
    {
        HomeTrackModel home => home,
        IndexedTrack indexed when indexed.Index >= 1 && indexed.Index <= _sourceTracks.Count =>
            _sourceTracks[indexed.Index - 1],
        _ => null
    };

    private void PlayTrackItem(object? item)
    {
        if (ResolveHomeTrack(item) is { } track)
        {
            _viewModel.PlaySelectedAlbumTrackCommand.Execute(track);
        }
    }

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        App.Services?.Shell.GoBackCommand.Execute(null);
    }
}
