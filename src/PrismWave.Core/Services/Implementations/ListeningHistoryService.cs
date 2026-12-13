using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>Serialize playback state and queued history updates without doing file I/O on the player thread.</summary>
public sealed class ListeningHistoryService : IListeningHistoryService
{
    private readonly TimeProvider _clock;
    private readonly string _file;
    private readonly object _gate = new();
    private Task _pending = Task.CompletedTask;
    private List<ListeningEntry>? _entries;
    private MusicSeed? _current;
    private bool _manual;
    private double? _position;
    private long _timestamp;
    private double _listened;
    private int _awarded;
    private DateOnly Today => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    public ListeningHistoryService(string? directory = null, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _file = Path.Combine(directory ?? RecommendationFile.DirectoryPath, "listening.json");
    }

    public void Select(TrackModel? track, bool manual)
    {
        lock (_gate)
        {
            var next = track is null ? null : MusicSeed.FromTrack(track);
            if (manual && next is not null && _current is not null && _listened is > 0 and < 15 && _awarded == 0
                && RecommendationIdentity.Key(next) != RecommendationIdentity.Key(_current))
                Record(_current, 0, skipped: true, replayEligible: false);

            _current = next;
            _manual = manual;
            _listened = 0;
            _awarded = 0;
            _position = null;
        }
    }

    public void ResetPosition() { lock (_gate) _position = null; }

    public void Sample(double position, double duration, bool playing)
    {
        lock (_gate)
        {
            if (_current is null || !playing || !double.IsFinite(position) || position < 0)
            {
                _position = null;
                return;
            }

            var now = _clock.GetTimestamp();
            var previous = _position;
            var elapsed = _clock.GetElapsedTime(_timestamp, now).TotalSeconds;
            _position = position;
            _timestamp = now;
            if (previous is null) return;
            var delta = position - previous.Value;
            // A discontinuity is a seek, a device restart or a delayed backend callback.
            if (delta <= 0 || delta > elapsed + 0.75 || elapsed > 5) return;
            _listened += delta;
            var length = duration > 0 ? duration : _current.Seconds;
            var threshold = length > 0 ? Math.Min(30, length * .5) : 30;
            var points = length > 0 && _listened >= length * .8 ? 3 : _listened >= threshold ? 1 : 0;
            if (points <= _awarded) return;
            Record(_current, points - _awarded, skipped: false, replayEligible: _manual && _awarded == 0);
            _awarded = points;
        }
    }

    private void Record(MusicSeed song, int points, bool skipped, bool replayEligible)
    {
        var day = Today;
        _ = Serialize(async () =>
        {
            var entries = await LoadAsync(day).ConfigureAwait(false);
            var key = RecommendationIdentity.Key(song);
            var previous = entries.Where(e => e.Day >= day.AddDays(-6) && RecommendationIdentity.Key(e.Song) == key).ToList();
            var replay = replayEligible && previous.Any(e => e.Points > 0);
            var remaining = 10 - previous.Where(e => e.Day == day).Sum(e => e.Points);
            var value = Math.Clamp(points + (replay ? 4 : 0), 0, Math.Max(0, remaining));
            if (value <= 0 && !skipped) return;
            entries.Add(new(song, day, value, skipped));
            await RecommendationFile.WriteAsync(_file, entries).ConfigureAwait(false);
        });
    }

    public async Task<IReadOnlyList<ListeningEntry>> ReadAsync()
    {
        ListeningEntry[] result = [];
        await Serialize(async () => result = (await LoadAsync(Today).ConfigureAwait(false)).ToArray()).ConfigureAwait(false);
        return result;
    }

    public Task ClearAsync()
    {
        lock (_gate)
        {
            _manual = false;
            _listened = 0;
            _awarded = 0;
            _position = null;
            return Serialize(() =>
            {
                if (File.Exists(_file)) File.Delete(_file);
                _entries = [];
                return Task.CompletedTask;
            });
        }
    }

    public Task FlushAsync() { lock (_gate) return _pending; }

    private Task Serialize(Func<Task> operation)
    {
        lock (_gate)
        {
            _pending = _pending.ContinueWith(_ => operation(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            return _pending;
        }
    }

    private async Task<List<ListeningEntry>> LoadAsync(DateOnly day)
    {
        _entries ??= await RecommendationFile.ReadAsync<List<ListeningEntry>>(_file).ConfigureAwait(false) ?? [];
        var removed = _entries.RemoveAll(e => e?.Song is not { Title.Length: > 0, Artist.Length: > 0 }
            || e.Day.DayNumber <= day.DayNumber - 90 || e.Day > day || e.Points is < 0 or > 10);
        if (removed != 0) await RecommendationFile.WriteAsync(_file, _entries).ConfigureAwait(false);
        return _entries;
    }
}
