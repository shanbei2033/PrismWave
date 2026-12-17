namespace PrismWave_WinUI.Services.Implementations;

// In-memory only: network conditions and routes can change between sessions.
internal sealed class SourcePriority(TimeProvider clock)
{
    private sealed record Sample(double? Milliseconds, int Failures, DateTimeOffset Updated, DateTimeOffset? RetryAt);
    private readonly Dictionary<string, Sample> _samples = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public void Ready(string key, double milliseconds)
    {
        lock (_gate)
        {
            var previous = _samples.GetValueOrDefault(key)?.Milliseconds;
            var latency = previous is double old ? old * 0.65 + milliseconds * 0.35 : milliseconds;
            _samples[key] = new(latency, 0, clock.GetUtcNow(), null);
        }
    }

    public void Failed(string key, int threshold = 2)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            var previous = _samples.GetValueOrDefault(key);
            if (previous?.RetryAt > now) return;
            var failures = previous == null || now - previous.Updated > TimeSpan.FromMinutes(5)
                ? 1 : Math.Min(5, previous.Failures + 1);
            _samples[key] = new(previous?.Milliseconds, failures, now,
                failures < threshold ? null : now.AddSeconds(5 << (failures - threshold)));
        }
    }

    // Lower is better. A cooled route gets a trial after backoff, not a permanent demotion.
    public double Rank(string key)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (!_samples.TryGetValue(key, out var sample) || now - sample.Updated > TimeSpan.FromMinutes(5)) return 1500;
            if (sample.RetryAt is { } retry) return retry > now ? double.PositiveInfinity : -1;
            if (sample.Failures > 0) return 15000;
            return sample.Milliseconds ?? 1500;
        }
    }

    public void Reset(string key) { lock (_gate) _samples.Remove(key); }
    public void Reset() { lock (_gate) _samples.Clear(); }
}
