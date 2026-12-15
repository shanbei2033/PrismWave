using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Views.Library.Dialogs;

public sealed record PlaylistCoverChoice(bool UseCollage, IReadOnlyList<TrackModel> Tracks);

/// <summary>Edits only the cover of an existing playlist; the generated colour design remains the default.</summary>
public sealed partial class PlaylistCoverDialog : UserControl
{
    private readonly ObservableCollection<PlaylistCoverTrackChoice> _choices;
    private readonly List<PlaylistCoverTrackChoice> _selected = [];
    private readonly bool _canCollage;
    private bool _ready;
    private ContentDialog? _dialog;

    public PlaylistCoverDialog() : this(new UserPlaylist("", "", Array.Empty<TrackModel>())) { }

    private PlaylistCoverDialog(UserPlaylist playlist)
    {
        _canCollage = playlist.Tracks.Count >= 4;
        InitializeComponent();
        _choices = new ObservableCollection<PlaylistCoverTrackChoice>(
            playlist.Tracks.Select(track => new PlaylistCoverTrackChoice(track)));
        foreach (var choice in _choices) choice.PropertyChanged += Choice_PropertyChanged;
        TrackChoices.ItemsSource = _choices;
        AutoPreview.Playlist = playlist with { Cover = null };
        LimitHint.Text = UiText.Instance.Text.PlaylistCoverRequiresFour;
        LimitHint.IsVisible = !_canCollage;
        CollageOption.IsEnabled = _canCollage;
        if (_canCollage && playlist.CollageTracks.Count == 4)
        {
            foreach (var track in playlist.CollageTracks)
            {
                var choice = _choices.FirstOrDefault(item => UserPlaylistStore.SameTrack(item.Track, track));
                if (choice is not null) choice.IsSelected = true;
            }
        }
        _ready = true;
        if (_canCollage && playlist.CollageTracks.Count == 4) CollageOption.IsChecked = true;
        else DefaultOption.IsChecked = true;
    }

    public static async Task<PlaylistCoverChoice?> ShowAsync(Control host, UserPlaylist playlist)
    {
        if (TopLevel.GetTopLevel(host) is not Window owner) return null;
        var view = new PlaylistCoverDialog(playlist);
        var dialog = new ContentDialog
        {
            Title = $"{UiText.Instance.Text.ChangePlaylistCover} · {playlist.Name}",
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            Content = view,
            DefaultButton = ContentDialogButton.Primary
        };
        view._dialog = dialog;
        view.UpdateView();
        var result = await dialog.ShowAsync(owner);
        return result == ContentDialogResult.Primary ? view.BuildChoice() : null;
    }

    private void Mode_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (CollageOption.IsChecked == true && _canCollage && _selected.Count == 0)
        {
            foreach (var choice in _choices.Take(4)) choice.IsSelected = true;
        }
        UpdateView();
    }

    private void Choice_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is PlaylistCoverTrackChoice choice)
            choice.IsSelected = !choice.IsSelected;
    }

    private void Choice_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaylistCoverTrackChoice.IsSelected) ||
            sender is not PlaylistCoverTrackChoice choice) return;
        if (choice.IsSelected)
        {
            if (_selected.Contains(choice)) return;
            if (_selected.Count >= 4)
            {
                choice.IsSelected = false;
                return;
            }
            _selected.Add(choice);
        }
        else
        {
            _selected.Remove(choice);
        }
        UpdateView();
    }

    private void UpdateView()
    {
        var collage = CollageOption.IsChecked == true;
        AutoPreview.IsVisible = !collage;
        CollagePreview.IsVisible = collage;
        CollageList.IsVisible = collage;
        var slots = new[] { Slot0, Slot1, Slot2, Slot3 };
        for (var i = 0; i < slots.Length; i++)
            slots[i].SourcePath = collage && i < _selected.Count ? _selected[i].Track.CoverPath : null;
        if (!collage)
        {
            ModeHint.Text = UiText.Instance.Text.PlaylistCoverAutoHint;
            SelectionHint.Text = "";
        }
        else if (!_canCollage)
        {
            ModeHint.Text = UiText.Instance.Text.PlaylistCoverRequiresFour;
            SelectionHint.Text = "";
        }
        else
        {
            ModeHint.Text = UiText.Instance.Text.PlaylistCoverCollageHint;
            SelectionHint.Text = _selected.Count == 4
                ? UiText.Instance.Text.PlaylistCoverReady
                : UiText.Instance.Text.PlaylistCoverRemaining(4 - _selected.Count);
        }
        if (_dialog is not null) _dialog.IsPrimaryButtonEnabled = !collage || _selected.Count == 4;
    }

    private PlaylistCoverChoice BuildChoice() => CollageOption.IsChecked == true
        ? new PlaylistCoverChoice(true, _selected.Select(choice => choice.Track).ToArray())
        : new PlaylistCoverChoice(false, Array.Empty<TrackModel>());
}

public sealed class PlaylistCoverTrackChoice : INotifyPropertyChanged
{
    private bool _isSelected;

    public PlaylistCoverTrackChoice(TrackModel track) => Track = track;

    public TrackModel Track { get; }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string? CoverPath => Track.CoverPath;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
