using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class OnlinePlaybackResolver : IOnlinePlaybackResolver
{
    private static readonly OnlinePlaybackExclusions NoExclusions = new();
    private static readonly TimeSpan FallbackDelay = TimeSpan.FromMilliseconds(300);
    private readonly IOnlineProviderService _providerService;
    private readonly Func<IReadOnlyList<TrackModel>>? _libraryTracks;
    private readonly INavidromeService? _navidromeService;

    public OnlinePlaybackResolver()
        : this(new OnlineProviderService())
    {
    }

    public OnlinePlaybackResolver(
        IOnlineProviderService providerService,
        Func<IReadOnlyList<TrackModel>>? libraryTracks = null,
        INavidromeService? navidromeService = null)
    {
        _providerService = providerService;
        _libraryTracks = libraryTracks;
        _navidromeService = navidromeService;
    }

    public async Task<OnlinePlaybackResolution?> ResolveAsync(
        TrackModel track,
        CancellationToken cancellationToken = default)
    {
        return await ResolveCoreAsync(
            track,
            NoExclusions,
            attempt: 1,
            cancellationToken);
    }

    public async Task<OnlinePlaybackResolution?> ResolveNextAsync(
        TrackModel track,
        IReadOnlySet<string> excludedCandidateKeys,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        return await ResolveNextAsync(
            track,
            new OnlinePlaybackExclusions(excludedCandidateKeys),
            attempt,
            cancellationToken);
    }

    public async Task<OnlinePlaybackResolution?> ResolveNextAsync(
        TrackModel track,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exclusions);
        return await ResolveCoreAsync(
            track with { PlaybackUrl = null },
            exclusions,
            Math.Max(1, attempt),
            cancellationToken);
    }

    private async Task<OnlinePlaybackResolution?> ResolveCoreAsync(
        TrackModel track, OnlinePlaybackExclusions exclusions, int attempt, CancellationToken cancellationToken)
    {
        if (NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            return await ResolveNavidromeAsync(track, exclusions, attempt, cancellationToken);
        }

        var online = await ResolveOnlineAsync(track, exclusions, attempt, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (online is not null || _libraryTracks is null || !track.IsRemote || !(track.DurationSeconds > 0)
            || string.IsNullOrWhiteSpace(track.Title) || string.IsNullOrWhiteSpace(track.Artist)) return online;

        // Preserve the queue item and source identity. Do not substitute covers,
        // other languages or live versions by stripping title qualifiers.
        var matches = _libraryTracks().Where(t => !t.IsRemote && t.DurationSeconds > 0
            && Math.Abs(t.DurationSeconds - track.DurationSeconds) <= 2
            && OnlineProviderService.MatchesMix(track.Title, track.Album, t.Title, t.Album)
            && string.Equals(t.Title.Trim(), track.Title.Trim(), StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.Artist.Trim(), track.Artist.Trim(), StringComparison.OrdinalIgnoreCase)
            && Path.IsPathFullyQualified(t.Path))
            .OrderByDescending(t => string.Equals(t.Album, track.Album, StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => Math.Abs(t.DurationSeconds - track.DurationSeconds)).ToArray();
        foreach (var local in matches)
        {
            var uri = new Uri(local.Path);
            if (!uri.IsFile || uri.IsUnc || !await Task.Run(() => File.Exists(local.Path), cancellationToken)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            var key = OnlinePlaybackCandidateKey.Create(null, null, uri.AbsoluteUri);
            var result = new OnlinePlaybackResolution(uri.AbsoluteUri, track.Provider, CoverUrl: track.CoverPath,
                DurationSeconds: local.DurationSeconds, CandidateKey: key, Attempt: attempt);
            if (exclusions.Contains(result)) continue;
            StartupLog.Write($"online.resolve.library.ready: track={track.Id}, attempt={attempt}");
            return result;
        }
        return null;
    }

    private async Task<OnlinePlaybackResolution?> ResolveOnlineAsync(
        TrackModel track,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = track.PlaybackSource.Trim();
        if (IsDirectPlayableUrl(source))
        {
            var direct = new OnlinePlaybackResolution(
                source,
                OnlineProviderService.NormalizeProvider(track.Provider),
                PlaybackHeaders: track.PlaybackHeaders,
                CoverUrl: track.CoverPath,
                DurationSeconds: track.DurationSeconds,
                CandidateKey: OnlinePlaybackCandidateKey.Create(track),
                Attempt: attempt) { BackupSourceName = track.BackupSourceName };
            if (!exclusions.Contains(direct))
            {
                return direct;
            }
        }

        var descriptor = OnlineDescriptor.Parse(source, track.Provider);
        var pinnedCandidateKey = string.IsNullOrWhiteSpace(descriptor.ProviderTrackId)
            ? null
            : OnlinePlaybackCandidateKey.Create(
                descriptor.Provider,
                descriptor.ProviderTrackId!,
                playbackUrl: string.Empty);
        if (pinnedCandidateKey is null)
        {
            return await ResolveFallbackAsync(exclusions, cancellationToken);
        }

        // Preserve account and exact-ID preference, but don't wait through a stalled
        // anonymous request once a matching fallback is ready.
        using var speculative = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // A failed direct URL excludes the native attempt, not independent sources for that platform ID.
        var pinnedTask = exclusions.ContainsCandidate(pinnedCandidateKey)
            ? Task.FromResult<OnlinePlaybackResolution?>(null)
            : _providerService.ResolveAsync(descriptor.Provider, descriptor.ProviderTrackId!,
                track.CoverPath, track.DurationSeconds, speculative.Token);
        Task<OnlinePlaybackResolution?>? fallbackTask = null;
        var fallbackExclusions = new OnlinePlaybackExclusions(
            exclusions.CandidateKeys.Append(pinnedCandidateKey), exclusions.NormalizedPlaybackUrls);
        try
        {
            if (!pinnedTask.IsCompleted)
            {
                await Task.WhenAny(pinnedTask, Task.Delay(FallbackDelay, speculative.Token));
                cancellationToken.ThrowIfCancellationRequested();
                if (!pinnedTask.IsCompleted)
                {
                    fallbackTask = ResolveFallbackAsync(fallbackExclusions, speculative.Token);
                    if (_providerService is OnlineProviderService service && !service.IsAuthenticatedProvider(descriptor.Provider))
                    {
                        await Task.WhenAny(pinnedTask, Task.Delay(900, speculative.Token));
                        if (!pinnedTask.IsCompleted && await Task.WhenAny(pinnedTask, fallbackTask) == fallbackTask
                            && await fallbackTask is { } ready && !pinnedTask.IsCompleted)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            return ready;
                        }
                    }
                }
            }

            var pinned = await pinnedTask.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (pinned is not null)
            {
                var pinnedWithContext = pinned with
                {
                    CandidateKey = pinned.CandidateKey ?? pinnedCandidateKey,
                    Attempt = attempt
                };
                if (exclusions.Contains(pinnedWithContext))
                {
                    StartupLog.Write(
                        $"online.resolve.pinned.excluded: provider={descriptor.Provider}, candidate={pinnedCandidateKey}, attempt={attempt}");
                }
                else
                {
                    StartupLog.Write(
                        $"online.resolve.pinned.ready: provider={descriptor.Provider}, candidate={pinnedCandidateKey}, attempt={attempt}");
                    return pinnedWithContext;
                }
            }

            fallbackTask ??= ResolveFallbackAsync(fallbackExclusions, speculative.Token);
            if (_providerService is OnlineProviderService { BackupSources: { } sources } && sources.Groups.Any(g => g.Enabled))
            {
                var backupTask = sources.ResolveAsync(track, descriptor.Provider, descriptor.ProviderTrackId!, exclusions, speculative.Token);
                try
                {
                    if (await Task.WhenAny(fallbackTask, backupTask) == fallbackTask && await fallbackTask is { } ready)
                        return ready;
                    if (await backupTask is { } backup) return backup with { Attempt = attempt };
                }
                finally { _ = ObserveFallbackAsync(backupTask); }
            }
            return await fallbackTask;
        }
        finally
        {
            speculative.Cancel();
            _ = ObserveFallbackAsync(pinnedTask);
            if (fallbackTask is not null)
            {
                _ = ObserveFallbackAsync(fallbackTask);
            }
        }

        async Task<OnlinePlaybackResolution?> ResolveFallbackAsync(OnlinePlaybackExclusions excluded, CancellationToken token)
        {
            var fallback = await _providerService.SearchAndResolveAsync(track, descriptor.Provider, excluded, attempt, token);
            token.ThrowIfCancellationRequested();
            StartupLog.Write(
                $"online.resolve.fallback.{(fallback is null ? "failed" : "ready")}: preferred={descriptor.Provider}, resolved={fallback?.Provider ?? "none"}, candidate={fallback?.CandidateKey ?? "none"}, attempt={attempt}");
            return fallback is not null && excluded.Contains(fallback) ? null : fallback;
        }
    }

    private async Task<OnlinePlaybackResolution?> ResolveNavidromeAsync(
        TrackModel track,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_navidromeService is null
            || !NavidromeTrackIdentity.TryParseTrackPath(track.Path, out var serverId, out var songId))
        {
            return null;
        }

        var candidateKey = NavidromeTrackIdentity.CreateTrackId(serverId, songId);
        if (exclusions.ContainsCandidate(candidateKey))
        {
            return null;
        }

        try
        {
            var streamUri = await _navidromeService.BuildStreamUriAsync(serverId, songId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (streamUri is null)
            {
                StartupLog.Write($"navidrome.resolve.unavailable: server={serverId}, candidate={candidateKey}, attempt={attempt}");
                return null;
            }

            var resolution = new OnlinePlaybackResolution(
                PlaybackUrl: streamUri.AbsoluteUri,
                Provider: NavidromeTrackIdentity.ProviderKey,
                ProviderTrackId: $"{serverId}:{songId}",
                PlaybackHeaders: null,
                CoverUrl: track.CoverPath,
                DurationSeconds: track.DurationSeconds,
                CandidateKey: candidateKey,
                Quality: OnlineQualityPreference.Lossless,
                Attempt: attempt,
                IsAuthenticatedSource: true);
            if (exclusions.Contains(resolution))
            {
                return null;
            }

            StartupLog.Write($"navidrome.resolve.ready: server={serverId}, candidate={candidateKey}, attempt={attempt}");
            return resolution;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            StartupLog.Write($"navidrome.resolve.error: server={serverId}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
    }

    private static async Task ObserveFallbackAsync(Task task)
    {
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void ReportPlaybackFailure(TrackModel track)
    {
        if (NavidromeTrackIdentity.IsNavidromeTrack(track))
        {
            return;
        }

        if (_providerService is OnlineProviderService provider) provider.ReportPlaybackFailure(track);
        InvalidatePlaybackUrl(track.PlaybackSource);
    }

    public void InvalidatePlaybackUrl(string playbackUrl)
    {
        _providerService.InvalidatePlaybackUrl(playbackUrl);
    }

    private static bool IsDirectPlayableUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp
                || uri.Scheme == Uri.UriSchemeHttps
                || uri.Scheme == Uri.UriSchemeFile);
    }

    private sealed record OnlineDescriptor(string Provider, string? ProviderTrackId)
    {
        public static OnlineDescriptor Parse(string source, string fallbackProvider)
        {
            var fallback = OnlineProviderService.NormalizeProvider(fallbackProvider);
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                && (uri.Scheme.Equals("online", StringComparison.OrdinalIgnoreCase)
                    || uri.Scheme.Equals("hits", StringComparison.OrdinalIgnoreCase)))
            {
                var descriptorProvider = OnlineProviderService.NormalizeProvider(uri.Host);
                var provider = descriptorProvider == "online" ? fallback : descriptorProvider;
                var providerTrackId = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
                return new OnlineDescriptor(
                    provider,
                    string.IsNullOrWhiteSpace(providerTrackId) ? null : providerTrackId);
            }

            return new OnlineDescriptor(fallback, null);
        }
    }
}
