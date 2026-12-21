using System.Net;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>
/// Thread-safe per-host circuit breaker with single-flight post-expiry probing.
/// Trips on transport failures, HTTP 429, and HTTP 5xx; clears on HTTP 2xx;
/// and NEVER trips on HTTP 404 or caller cancellation.
/// </summary>
public sealed class HostCooldownGuard
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(180);
    private static readonly TimeSpan MaximumOverrideCooldown = TimeSpan.FromHours(24);

    private readonly TimeSpan _cooldown;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly Dictionary<string, HostState> _states = new(StringComparer.Ordinal);

    private sealed class HostState
    {
        public DateTimeOffset BlockedUntil { get; set; }
        public bool ProbeInFlight { get; set; }
    }

    public HostCooldownGuard(TimeSpan? cooldown = null, TimeProvider? timeProvider = null)
    {
        var resolvedCooldown = cooldown ?? DefaultCooldown;
        if (resolvedCooldown <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cooldown), "Cooldown must be positive.");
        }

        _cooldown = resolvedCooldown;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns true if the host is currently cooling down or has a recovery probe in flight.
    /// </summary>
    public bool IsDegraded(string host)
    {
        var key = NormalizeHost(host);
        if (key is null)
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            if (!_states.TryGetValue(key, out var state))
            {
                return false;
            }

            return state.ProbeInFlight || state.BlockedUntil > now;
        }
    }

    /// <summary>
    /// Attempts to acquire permission to issue a request to <paramref name="host"/>.
    /// When a cooldown window has elapsed, exactly one caller receives <c>true</c> with
    /// <paramref name="isProbe"/> set to <c>true</c>; concurrent callers are rejected until
    /// that probe resolves or calls <see cref="ReleaseProbe"/>.
    /// </summary>
    public bool TryAcquireRequest(string host, out bool isProbe)
    {
        isProbe = false;
        var key = NormalizeHost(host);
        if (key is null)
        {
            return true;
        }

        var now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            if (!_states.TryGetValue(key, out var state))
            {
                return true;
            }

            if (state.BlockedUntil > now || state.ProbeInFlight)
            {
                return false;
            }

            state.ProbeInFlight = true;
            isProbe = true;
            return true;
        }
    }

    /// <summary>
    /// Releases an in-flight expiry probe slot without tripping cooldown (e.g., on cancellation).
    /// </summary>
    public void ReleaseProbe(string host)
    {
        var key = NormalizeHost(host);
        if (key is null)
        {
            return;
        }

        lock (_sync)
        {
            if (_states.TryGetValue(key, out var state))
            {
                state.ProbeInFlight = false;
            }
        }
    }

    /// <summary>
    /// Marks <paramref name="host"/> healthy, clearing any active cooldown or probe flag.
    /// </summary>
    public void RecordSuccess(string host)
    {
        var key = NormalizeHost(host);
        if (key is null)
        {
            return;
        }

        lock (_sync)
        {
            _states.Remove(key);
        }
    }

    /// <summary>
    /// Trips or extends the host cooldown after a transport/DNS/TLS/timeout failure.
    /// </summary>
    public void RecordTransportFailure(string host, TimeSpan? overrideCooldown = null)
    {
        var key = NormalizeHost(host);
        if (key is null)
        {
            return;
        }

        var duration = ResolveDuration(overrideCooldown);
        var now = _timeProvider.GetUtcNow();
        var nextBlockedUntil = now + duration;

        lock (_sync)
        {
            if (!_states.TryGetValue(key, out var state))
            {
                state = new HostState();
                _states[key] = state;
            }

            state.ProbeInFlight = false;
            if (nextBlockedUntil > state.BlockedUntil)
            {
                state.BlockedUntil = nextBlockedUntil;
            }
        }
    }

    /// <summary>
    /// Updates host health from an HTTP status code: clears on 2xx, trips on 429 and 5xx,
    /// and NEVER trips on HTTP 404 (or other non-429 4xx/3xx statuses).
    /// </summary>
    public void RecordHttpStatus(string host, HttpStatusCode statusCode, TimeSpan? retryAfter = null)
    {
        var code = (int)statusCode;
        if (code is >= 200 and <= 299)
        {
            RecordSuccess(host);
            return;
        }

        if (statusCode == HttpStatusCode.TooManyRequests || code >= 500)
        {
            RecordTransportFailure(host, retryAfter is { } ra && ra > TimeSpan.Zero ? ra : null);
            return;
        }

        // Non-tripping HTTP responses (including 404 Not Found):
        // If cooldown already expired, the HTTP response proves the host is reachable again,
        // so restore healthy state instead of leaving future parallel callers stuck in probe mode.
        var key = NormalizeHost(host);
        if (key is null)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            if (!_states.TryGetValue(key, out var state))
            {
                return;
            }

            if (state.BlockedUntil <= now)
            {
                _states.Remove(key);
            }
            else
            {
                state.ProbeInFlight = false;
            }
        }
    }

    /// <summary>
    /// Resets all tracked host states.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _states.Clear();
        }
    }

    private TimeSpan ResolveDuration(TimeSpan? overrideCooldown)
    {
        if (overrideCooldown is not { } duration || duration <= TimeSpan.Zero)
        {
            return _cooldown;
        }

        return duration > MaximumOverrideCooldown ? MaximumOverrideCooldown : duration;
    }

    private static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        return host.Trim().ToLowerInvariant();
    }
}
