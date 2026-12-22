using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Contracts;

public interface IPlaybackService
{
    TrackModel? CurrentTrack { get; }
    IReadOnlyList<TrackModel> Queue { get; }
    int CurrentQueueIndex
    {
        get
        {
            if (CurrentTrack is null)
            {
                return -1;
            }

            for (var index = 0; index < Queue.Count; index++)
            {
                if (ReferenceEquals(Queue[index], CurrentTrack)) return index;
            }

            for (var index = 0; index < Queue.Count; index++)
            {
                if (string.Equals(Queue[index].Id, CurrentTrack.Id, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }
    }
    long QueueRevision => 0;
    PlaybackMode Mode { get; }
    PlaybackStatus Status { get; }
    double Volume { get; }
    double PositionSeconds { get; }
    double DurationSeconds { get; }
    bool IsLoading { get; }
    bool IsPlaying { get; }
    string? Error { get; }
    string ActiveAudioOutputModeLabel => string.Empty;
    string? AudioOutputFallbackReason => null;
    AudioStreamQualityInfo? CurrentAudioQuality => null;
    event EventHandler? StateChanged;
    void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null);
    void Stop();
    void TogglePlayPause();
    void Next();
    void Previous();
    void CycleMode();
    void SetVolume(double volume);
    void Seek(double seconds);
    void PlayFromQueue(TrackModel track);
    void PlayQueueItemAt(int index)
    {
        if (index >= 0 && index < Queue.Count)
        {
            PlayFromQueue(Queue[index]);
        }
    }
    void AddToQueue(TrackModel track) { }
    void PlayNext(TrackModel track) { }
    void ReorderQueue(IReadOnlyList<TrackModel> tracks);
    void ReorderQueue(IReadOnlyList<TrackModel> tracks, int currentQueueIndex) => ReorderQueue(tracks);
    void RemoveFromQueue(TrackModel track);
    void RemoveQueueItemAt(int index)
    {
        if (index >= 0 && index < Queue.Count)
        {
            RemoveFromQueue(Queue[index]);
        }
    }
    void ClearQueue();
}