using Avalonia.Headless.XUnit;
using PrismWave.Avalonia.Views.Hits;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Hits;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class HitsLifecycleTests
{
    [AvaloniaFact]
    public async Task LeavingDuringRefreshDoesNotStartPlaybackWhenRefreshCompletes()
    {
        var service = new FakeHitsService(ReadySnapshot(ScheduleItem("race", "Test", 0), 0));
        var session = new FakeHitsPlaybackSession();
        var page = new HitsStatusPage(new HitsStatusViewModel(service, session));
        var loading = page.StartSessionAsync();
        page.StopSession();
        Assert.True(service.Token.IsCancellationRequested);
        service.Completion.SetResult(); // A provider may finish even after cancellation.
        await loading;
        Assert.Equal(0, session.BeginCount);
        Assert.Equal(0, session.PlayCount);
        Assert.False(session.IsActive);
        await page.StartSessionAsync();
        Assert.Equal(1, session.BeginCount);
        Assert.Equal(1, session.PlayCount);
        page.StopSession();
    }

    private static HitsScheduleItemModel ScheduleItem(string id, string title, double offset)
    {
        var start = DateTimeOffset.UtcNow.AddSeconds(-offset);
        return new HitsScheduleItemModel(
            1,
            id,
            "HITS",
            start,
            start.AddMinutes(4),
            new TrackModel(
                id,
                $"hits://direct/{id}",
                title,
                "Artist",
                "Album",
                "04:00",
                null,
                true,
                "direct",
                $"https://audio.test/{id}.flac",
                DurationSeconds: 240));
    }

    private static HitsStateSnapshot ReadySnapshot(HitsScheduleItemModel item, double offset) => new(
        HitsStatusKind.Ready,
        "On air",
        "2026-07-17",
        DateTimeOffset.UtcNow,
        new[] { item },
        item,
        null,
        offset,
        false,
        false);



    private sealed class FakeHitsService(HitsStateSnapshot state) : IHitsService
    {
        public HitsStateSnapshot Current { get; private set; } = state;
        public event EventHandler? StateChanged;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public Task RefreshAsync(DateTimeOffset? nowUtc = null, CancellationToken cancellationToken = default) { Token = cancellationToken; return Completion.Task; }
        public void UpdatePosition(DateTimeOffset nowUtc) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeHitsPlaybackSession : IHitsPlaybackSession
    {
        public int BeginCount { get; private set; }
        public int PlayCount { get; private set; }
        public int PauseCount { get; private set; }
        public int ResumeCount { get; private set; }
        public int EndCount { get; private set; }
        public bool IsActive { get; private set; }
        public TrackModel? CurrentTrack { get; private set; }
        public double PositionSeconds { get; private set; }
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying { get; private set; }
        public string? Error => null;
        public event EventHandler? StateChanged;

        public long Begin()
        {
            BeginCount++;
            IsActive = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return BeginCount;
        }

        public void Play(TrackModel track)
        {
            PlayCount++;
            CurrentTrack = track;
            IsPlaying = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Pause()
        {
            PauseCount++;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Resume()
        {
            ResumeCount++;
            IsPlaying = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Seek(double seconds) => PositionSeconds = seconds;
        public void Stop() => IsPlaying = false;

        public void End()
        {
            EndCount++;
            IsActive = false;
            CurrentTrack = null;
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
