using CommunityToolkit.Mvvm.Input;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.ViewModels.Home;

public sealed partial class HomeViewModel
{
    private CancellationTokenSource? _albumRequest;
    private DailyAlbumModel? _dailyAlbum;
    public DailyAlbumModel? DailyAlbum
    {
        get => _dailyAlbum;
        private set
        {
            if (!SetProperty(ref _dailyAlbum, value)) return;
            OnPropertyChanged(nameof(HasDailyAlbum));
            OnPropertyChanged(nameof(DailyAlbumPreview));
            OnPropertyChanged(nameof(DailyAlbumDuration));
        }
    }

    public bool HasDailyAlbum => DailyAlbum is not null;
    public IEnumerable<HomeTrackModel> DailyAlbumPreview => DailyAlbum?.Tracks.Take(3) ?? [];
    public string DailyAlbumDuration
    {
        get
        {
            if (DailyAlbum is not { } edition) return string.Empty;
            var seconds = edition.Tracks.Select(t => TrackDuration.ParseSeconds(t.Duration)).ToArray();
            if (seconds.Any(s => s <= 0)) return string.Empty;
            var total = seconds.Sum();
            return $"  ·  {(long)(total / 60)}:{(int)(total % 60):00}";
        }
    }

    private async Task LoadDailyAlbumAsync()
    {
        if (_homeService is not IDailyAlbumSource source) return;
        _albumRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _albumRequest = request;
        try
        {
            var edition = await source.LoadDailyAlbumAsync(CanQueryOnline, request.Token);
            if (!request.IsCancellationRequested && _albumRequest == request) DailyAlbum = edition;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { StartupLog.Write($"daily.album.load.failed: {error.GetType().Name}"); }
        finally { if (_albumRequest == request) _albumRequest = null; }
    }

    [RelayCommand]
    private void PlayDailyAlbumTrack(HomeTrackModel track)
    {
        if (DailyAlbum is not { } edition) return;
        var index = edition.Tracks.ToList().IndexOf(track);
        if (index >= 0) PlayAlbumTracks(edition.Album.Id, edition.Tracks, index);
    }

    [RelayCommand]
    private void PlayDailyAlbum()
    {
        if (DailyAlbum is { } edition) PlayAlbumTracks(edition.Album.Id, edition.Tracks);
    }
}
