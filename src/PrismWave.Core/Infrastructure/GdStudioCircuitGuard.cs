using System.Net;
using System.Net.Http.Headers;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>
/// Thread-safe shared concurrency limiter and circuit breaker for <c>music-api.gdstudio.xyz</c>.
/// Enforces a global concurrency cap across playback, search, cover, and lyrics callers while keeping
/// playback (<c>types=url</c>) and metadata/lyrics deferral windows isolated so metadata throttling
/// does not block active playback resolution.
/// </summary>
public sealed class GdStudioCircuitGuard
{
    public const string Host = "music-api.gdstudio.xyz";
    public const int DefaultMaxConcurrency = 2;
    public static readonly TimeSpan DefaultRateLimitCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultTransientFailureCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumRateLimitCooldown = TimeSpan.FromMinutes(15);

    public static GdStudioCircuitGuard Shared { get; } = new();

    private readonly SemaphoreSlim _slots;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private long _playbackDeferUntilTicks;
    private long _metadataDeferUntilTicks;

    public GdStudioCircuitGuard(
        int maxConcurrency = DefaultMaxConcurrency,
        TimeProvider? timeProvider = null)
    {
        if (maxConcurrency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Max concurrency must be positive.");
        }

        _slots = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns true if <paramref name="uri"/> targets the GDStudio compatibility API host.
    /// </summary>
    public static bool IsGdStudioHost(Uri? uri) => uri is not null && IsGdStudioHost(uri.Host);

    /// <summary>
    /// Returns true if <paramref name="host"/> is the GDStudio compatibility API host.
    /// </summary>
    public static bool IsGdStudioHost(string? host) =>
        string.Equals(host, Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns true if <paramref name="uri"/> is an active playback stream resolution request (<c>types=url</c>).
    /// </summary>
    public static bool IsPlaybackRequest(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var query = uri.Query.TrimStart('?');
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals("types=url", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if requests for the specified lane (playback vs metadata/lyrics) are currently deferred.
    /// </summary>
    public bool IsDeferred(bool isPlayback = false)
    {
        var nowTicks = _timeProvider.GetUtcNow().UtcTicks;
        var untilTicks = isPlayback
            ? Interlocked.Read(ref _playbackDeferUntilTicks)
            : Interlocked.Read(ref _metadataDeferUntilTicks);
        return nowTicks < untilTicks;
    }

    /// <summary>
    /// Returns true if the lane corresponding to <paramref name="uri"/> is currently deferred.
    /// </summary>
    public bool IsDeferred(Uri uri) => IsDeferred(IsPlaybackRequest(uri));

    /// <summary>
    /// Acquires one concurrency slot against <c>music-api.gdstudio.xyz</c>.
    /// Dispose the returned lease to release the slot (safe against multiple disposal).
    /// </summary>
    public async Task<IDisposable> AcquireSlotAsync(CancellationToken cancellationToken = default)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new SlotLease(_slots);
    }

    /// <summary>
    /// Trips or extends the circuit breaker after an HTTP 429 or 503 response,
    /// honoring <c>Retry-After</c> when present and defaulting to 30 seconds.
    /// </summary>
    public void RecordRateLimit(
        bool isPlayback = false,
        RetryConditionHeaderValue? retryAfter = null,
        TimeSpan? minimumCooldown = null)
    {
        var now = _timeProvider.GetUtcNow();
        var delay = ResolveRetryAfterDelay(now, retryAfter);
        if (minimumCooldown is { } min && min > delay)
        {
            delay = min;
        }

        if (delay > MaximumRateLimitCooldown)
        {
            delay = MaximumRateLimitCooldown;
        }

        DeferUntil(isPlayback, now + delay);
    }

    /// <summary>
    /// Trips or extends the circuit breaker for the lane matching <paramref name="uri"/> after HTTP 429/503.
    /// </summary>
    public void RecordRateLimit(
        Uri uri,
        RetryConditionHeaderValue? retryAfter = null,
        TimeSpan? minimumCooldown = null) =>
        RecordRateLimit(IsPlaybackRequest(uri), retryAfter, minimumCooldown);

    /// <summary>
    /// Trips or extends the circuit breaker after HTTP 429/503 using an explicit optional retry delay.
    /// </summary>
    public void RecordRateLimit(bool isPlayback, TimeSpan? retryAfter)
    {
        var delay = retryAfter is { } value && value > TimeSpan.Zero
            ? value
            : DefaultRateLimitCooldown;
        if (delay > MaximumRateLimitCooldown)
        {
            delay = MaximumRateLimitCooldown;
        }

        DeferUntil(isPlayback, _timeProvider.GetUtcNow() + delay);
    }

    /// <summary>
    /// Trips or extends a short transient cooldown (default 5s) after a 5xx or transport/timeout failure.
    /// </summary>
    public void RecordTransientFailure(bool isPlayback = false, TimeSpan? cooldown = null)
    {
        var delay = cooldown is { } value && value > TimeSpan.Zero
            ? value
            : DefaultTransientFailureCooldown;
        if (delay > MaximumRateLimitCooldown)
        {
            delay = MaximumRateLimitCooldown;
        }

        DeferUntil(isPlayback, _timeProvider.GetUtcNow() + delay);
    }

    /// <summary>
    /// Trips or extends a short transient cooldown (default 5s) for the lane matching <paramref name="uri"/>.
    /// </summary>
    public void RecordTransientFailure(Uri uri, TimeSpan? cooldown = null) =>
        RecordTransientFailure(IsPlaybackRequest(uri), cooldown);

    /// <summary>
    /// Applies standard HTTP status classification: 429/503 trip rate-limit cooldown (30s or Retry-After);
    /// other 5xx statuses trip transient failure cooldown (5s).
    /// </summary>
    public void RecordHttpStatus(
        bool isPlayback,
        HttpStatusCode statusCode,
        RetryConditionHeaderValue? retryAfter = null)
    {
        if (statusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            RecordRateLimit(isPlayback, retryAfter);
        }
        else if ((int)statusCode >= 500)
        {
            RecordTransientFailure(isPlayback);
        }
    }

    /// <summary>
    /// Applies standard HTTP status classification for the lane matching <paramref name="uri"/>.
    /// </summary>
    public void RecordHttpStatus(
        Uri uri,
        HttpStatusCode statusCode,
        RetryConditionHeaderValue? retryAfter = null) =>
        RecordHttpStatus(IsPlaybackRequest(uri), statusCode, retryAfter);

    /// <summary>
    /// Clears all active playback and metadata deferral timestamps (intended for deterministic unit tests).
    /// </summary>
    public void ResetForTests()
    {
        lock (_gate)
        {
            Interlocked.Exchange(ref _playbackDeferUntilTicks, 0);
            Interlocked.Exchange(ref _metadataDeferUntilTicks, 0);
        }
    }

    private static TimeSpan ResolveRetryAfterDelay(DateTimeOffset now, RetryConditionHeaderValue? retryAfter)
    {
        TimeSpan? candidate = null;
        if (retryAfter?.Date is { } retryDate)
        {
            candidate = retryDate - now;
        }
        else if (retryAfter?.Delta is { } retryDelta)
        {
            candidate = retryDelta;
        }

        return candidate is { } resolved && resolved > TimeSpan.Zero
            ? resolved
            : DefaultRateLimitCooldown;
    }

    private void DeferUntil(bool isPlayback, DateTimeOffset until)
    {
        var targetTicks = until.UtcTicks;
        lock (_gate)
        {
            if (isPlayback)
            {
                if (targetTicks > _playbackDeferUntilTicks)
                {
                    Interlocked.Exchange(ref _playbackDeferUntilTicks, targetTicks);
                }
            }
            else if (targetTicks > _metadataDeferUntilTicks)
            {
                Interlocked.Exchange(ref _metadataDeferUntilTicks, targetTicks);
            }
        }
    }

    private sealed class SlotLease(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? _semaphore = semaphore;

        public void Dispose()
        {
            Interlocked.Exchange(ref _semaphore, null)?.Release();
        }
    }
}
