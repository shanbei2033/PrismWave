using System.Net;
using System.Net.Http.Headers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class OnlineProviderService : IOnlineProviderService, IRecommendationSource
{
    private const int MaximumSearchEntries = 128;
    private const int MaximumResolutionEntries = 256;
    private const int MaximumQqMediaMidEntries = 512;
    private const int MaximumJsonResponseBytes = 2 * 1024 * 1024;
    private const string NeteasePcCookie = "os=pc; appver=3.0.18.203152; channel=netease";
    private const string TaiheAppId = "16073360";
    private const string TaiheSignSalt = "0b50b02fd0d73a9c4c8c3a781c30845f";
    private static readonly TimeSpan ProviderSearchTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan CandidateResolutionTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SecondCandidateDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ResolutionLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SearchLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PlaybackBudget = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ExpirationSafetyMargin = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AccountPreferenceGrace = TimeSpan.FromMilliseconds(250);
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Lazy<Encoding> Gb18030Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding("GB18030");
    });
    private readonly Dictionary<string, DateTimeOffset> _unsupportedGdSources = new();
    private readonly Dictionary<string, string> _qqMediaMidBySongMid = new(StringComparer.OrdinalIgnoreCase);
    private readonly SourcePriority _priority;
    private readonly GdStudioCircuitGuard _gdStudioGuard;

    static OnlineProviderService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
    private static readonly IReadOnlyList<string> Providers = Array.AsReadOnly(
        new[] { "audius", "netease", "kuwo", "migu", "qq", "kugou", "taihe" });
    private static readonly Regex BracketPattern = new(
        @"\[[^\]]*\]|\([^)]*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FeaturePattern = new(
        @"feat\.?|ft\.?|with|ver\.?|version",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NonAlphaNumericPattern = new(
        @"[^\p{L}\p{Nd}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex VariantPattern = new(
        @"\b(remix|cover|edit|live|mashup|bootleg|version|vip|flip|instrumental|karaoke|nightcore|rework|(?:\d{4}\s*)?remaster(?:ed)?)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Check the unstripped text: providers often put the only version clue in parentheses.
    private static readonly Regex AlternateMixPattern = new(
        @"(?<![a-z])(?:dj|remix(?:ed|es)?|mix|bootleg|mashup|rework|sped[ -]?up|slowed|reverb|nightcore)(?![a-z])|混音|混剪|串烧|加速版?|慢速|降速|慢摇|慢搖|变速|变调|升调|降调|混响|翻唱|伴奏|纯音乐|現場版|现场版|改编版|电音版|電子版|(?:[（(【\[][^()（）【】\[\]]*版[）)】\]])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CollaborationSuffixPattern = new(
        @"\s+(?:\+|x|×|with|feat\.?|ft\.?)\s+.+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly IReadOnlyDictionary<string, string> NeteaseHeaders = Headers(
        "https://music.163.com/");
    private static readonly IReadOnlyDictionary<string, string> PyncmdHeaders = Headers(
        "https://music.gdstudio.xyz/");
    private static readonly IReadOnlyDictionary<string, string> KuwoHeaders = Headers(
        "https://www.kuwo.cn/");
    private static readonly IReadOnlyDictionary<string, string> MiguHeaders = Headers(
        "https://m.music.migu.cn/");
    private static readonly IReadOnlyDictionary<string, string> QqHeaders = Headers(
        "https://y.qq.com/");
    private static readonly IReadOnlyDictionary<string, string> KugouHeaders = Headers(
        "https://m.kugou.com/");
    private static readonly IReadOnlyDictionary<string, string> TaiheHeaders = Headers(
        "https://music.taihe.com/");
    private static readonly IReadOnlyDictionary<string, string> AudiusHeaders = new Dictionary<string, string>
    {
        ["User-Agent"] = "PrismWave/WinUI (+https://github.com/shanbei2033/PrismWave)",
        ["Accept"] = "application/json"
    };

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly IReadOnlyDictionary<string, IOnlineMusicProviderAdapter> _adapters;
    private readonly IReadOnlyList<string> _providerKeys;
    private readonly OnlineProviderHealthTracker _healthTracker;
    private readonly IOnlineAccountService? _accountService;
    public MusicSources? BackupSources { get; init; }
    private readonly Func<OnlineQualityPreference> _qualityPreference;
    private readonly object _cacheGate = new();
    private long _accountRevision;
    private readonly Dictionary<string, CachedResolution> _resolutionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedSearch> _searchCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _kuwoTokenGate = new(1, 1);
    private string? _kuwoToken;
    private DateTimeOffset _kuwoTokenFetchedAt;

    public OnlineProviderService(
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null,
        IEnumerable<IOnlineMusicProviderAdapter>? adapters = null,
        OnlineProviderHealthTracker? healthTracker = null,
        IOnlineAccountService? accountService = null,
        Func<OnlineQualityPreference>? qualityPreference = null,
        GdStudioCircuitGuard? gdStudioGuard = null)
    {
        _httpClient = httpClient ?? new HttpClient();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _gdStudioGuard = gdStudioGuard
            ?? (timeProvider is not null && !ReferenceEquals(timeProvider, TimeProvider.System)
                ? new GdStudioCircuitGuard(timeProvider: timeProvider)
                : GdStudioCircuitGuard.Shared);
        _priority = new SourcePriority(_timeProvider);
        _healthTracker = healthTracker ?? new OnlineProviderHealthTracker(_timeProvider);
        _accountService = accountService;
        if (_accountService is not null)
        {
            _accountService.AccountChanged += OnAccountChanged;
        }
        _qualityPreference = qualityPreference ?? (() => OnlineQualityPreference.Lossless);
        var configuredAdapters = adapters?.ToList() ?? CreateBuiltInAdapters();
        _adapters = configuredAdapters.ToDictionary(
            adapter => NormalizeProvider(adapter.ProviderKey),
            StringComparer.OrdinalIgnoreCase);
        _providerKeys = Providers.Where(_adapters.ContainsKey)
            .Concat(_adapters.Keys.Where(key => !Providers.Contains(key, StringComparer.OrdinalIgnoreCase)))
            .ToList();
    }

    public IReadOnlyList<string> SearchProviders => _providerKeys.OrderBy(p => _priority.Rank("search:" + p)).ToArray();

    public async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        return await SearchAsync(query, SearchProviders, cancellationToken);
    }

    public async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAsync(
        string query,
        IReadOnlyCollection<string> providers,
        CancellationToken cancellationToken = default)
    {
        var trimmed = NormalizeSearchQuery(query);
        if (trimmed.Length == 0)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var selectedProviders = providers
            .Select(NormalizeProvider)
            .Where(_adapters.ContainsKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var searches = selectedProviders.Select(provider =>
            SearchProviderSafelyAsync(provider, trimmed, cancellationToken));
        var batches = await Task.WhenAll(searches);
        var results = batches
            .SelectMany(batch => batch)
            .Where(result => !string.IsNullOrWhiteSpace(result.ProviderTrackId))
            .GroupBy(
                result => $"{result.Provider}:{result.ProviderTrackId}",
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        StartupLog.Write(
            $"online.providers.search.complete: query=\"{trimmed}\", total={results.Count}, providers={string.Join(',', selectedProviders)}");
        return results;
    }

    public async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderAsync(
        string query,
        string provider,
        CancellationToken cancellationToken = default)
    {
        var trimmed = NormalizeSearchQuery(query);
        if (trimmed.Length == 0)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        return await SearchProviderCoreAsync(
            NormalizeProvider(provider),
            trimmed,
            suppressErrors: false,
            cancellationToken);
    }

    public async Task<OnlinePlaybackResolution?> ResolveAsync(
        string provider,
        string providerTrackId,
        string? coverUrl = null,
        double durationSeconds = 0,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedProvider = NormalizeProvider(provider);
        var normalizedId = providerTrackId.Trim();
        if (!_adapters.TryGetValue(normalizedProvider, out var adapter)
            || normalizedId.Length == 0)
        {
            return null;
        }

        using var candidateBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        candidateBudget.CancelAfter(CandidateResolutionTimeout);
        var operationToken = candidateBudget.Token;
        var quality = _qualityPreference();
        var route = "play:" + normalizedProvider;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var cacheKey = $"{normalizedProvider}:{normalizedId}:{quality}:anonymous";
        OnlinePlaybackResolution? resolution;
        try
        {
            var session = await GetSessionSafelyAsync(normalizedProvider, operationToken).WaitAsync(operationToken);
            operationToken.ThrowIfCancellationRequested();
            cacheKey = session is null
                ? $"{normalizedProvider}:{normalizedId}:{quality}:anonymous"
                : $"{normalizedProvider}:{normalizedId}:{quality}:account:{session.SessionRevision}";
            if (TryGetCachedResolution(cacheKey, out var cached))
            {
                return cached;
            }

            if (!_healthTracker.CanRequest(normalizedProvider) || (!double.IsFinite(_priority.Rank(route)) && session is null))
            {
                return null;
            }

            resolution = await ResolveWithAdapterAsync(
                adapter,
                new OnlineProviderResolveContext(normalizedId, coverUrl, durationSeconds, quality, session),
                operationToken).WaitAsync(operationToken);
            operationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _priority.Failed(route);
            resolution = null;
        }
        catch (Exception exception)
        {
            _priority.Failed(route);
            StartupLog.Write(
                $"online.providers.resolve.error: provider={normalizedProvider}, id={normalizedId}, {OnlineProviderLogSanitizer.Describe(exception)}");
            resolution = null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (resolution is not null)
        {
            _priority.Ready(route, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            resolution = resolution with
            {
                CandidateKey = resolution.CandidateKey ?? OnlinePlaybackCandidateKey.Create(
                    normalizedProvider,
                    normalizedId,
                    resolution.PlaybackUrl),
                ExpiresAt = resolution.ExpiresAt ?? _timeProvider.GetUtcNow() + ResolutionLifetime,
                Quality = resolution.Quality
            };
        }
        else
        {
            _healthTracker.ReportFailure(normalizedProvider, OnlineProviderFailureKind.TrackUnavailable);
        }

        StoreResolution(cacheKey, resolution);
        StartupLog.Write(
            $"online.providers.resolve.{(resolution is null ? "failed" : "ready")}: provider={normalizedProvider}, id={normalizedId}");
        return resolution;
    }

    public async Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
        TrackModel track,
        string? preferredProvider = null,
        CancellationToken cancellationToken = default)
    {
        return await SearchAndResolveAsync(
            track,
            preferredProvider,
            new OnlinePlaybackExclusions(),
            attempt: 1,
            cancellationToken);
    }

    public async Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
        TrackModel track,
        string? preferredProvider,
        IReadOnlySet<string> excludedCandidateKeys,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        return await SearchAndResolveAsync(
            track,
            preferredProvider,
            new OnlinePlaybackExclusions(excludedCandidateKeys),
            attempt,
            cancellationToken);
    }

    public async Task<OnlinePlaybackResolution?> SearchAndResolveAsync(
        TrackModel track,
        string? preferredProvider,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(PlaybackBudget);
        try
        {
            return await SearchAndResolveCoreAsync(
                track,
                preferredProvider,
                exclusions,
                attempt,
                budget.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<OnlinePlaybackResolution?> SearchAndResolveCoreAsync(
        TrackModel track,
        string? preferredProvider,
        OnlinePlaybackExclusions exclusions,
        int attempt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exclusions);
        cancellationToken.ThrowIfCancellationRequested();
        var query = string.Join(
            ' ',
            new[] { track.Title, track.Artist }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (query.Length == 0)
        {
            return null;
        }

        var preferred = NormalizeProvider(preferredProvider ?? track.Provider);
        var cacheKey = $"search:{track.Title.Trim()}:{track.Artist.Trim()}:{track.Album.Trim()}:{track.DurationSeconds:R}:{preferred}:{_qualityPreference()}:{Interlocked.Read(ref _accountRevision)}";
        if (TryGetCachedResolution(cacheKey, out var cached)
            && cached is not null
            && !exclusions.Contains(cached))
        {
            return cached with { Attempt = Math.Max(1, attempt) };
        }

        var attemptedCandidates = new HashSet<string>(
            exclusions.CandidateKeys,
            StringComparer.OrdinalIgnoreCase);
        var resolution = await RaceProvidersAsync(
            query,
            track,
            preferred,
            attemptedCandidates,
            exclusions,
            cancellationToken);
        if (resolution is null)
        {
            var fallbackQuery = BuildCollaborationFallbackQuery(track);
            if (!string.Equals(query, fallbackQuery, StringComparison.OrdinalIgnoreCase))
            {
                StartupLog.Write(
                    $"online.providers.search.retry-normalized: title=\"{track.Title}\", query=\"{fallbackQuery}\"");
                resolution = await RaceProvidersAsync(
                    fallbackQuery,
                    track,
                    preferred,
                    attemptedCandidates,
                    exclusions,
                    cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (resolution is not null)
        {
            if (resolution.CandidateKey?.StartsWith("backup:", StringComparison.Ordinal) != true)
                StoreResolution(cacheKey, resolution with { Attempt = 1 });
            resolution = resolution with { Attempt = Math.Max(1, attempt) };
        }
        else
        {
            InvalidateSearchCacheForQuery(query);
        }

        return resolution;
    }

    internal void ReportPlaybackFailure(TrackModel track)
    {
        if (track.PlaybackSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
        var provider = NormalizeProvider(track.Provider);
        if (track.BackupSourceName is { } group) BackupSources?.PlaybackFailed(provider, group);
        else _priority.Failed("play:" + provider);
    }

    public void InvalidatePlaybackUrl(string playbackUrl)
    {
        var normalizedUrl = playbackUrl.Trim();
        if (normalizedUrl.Length == 0)
        {
            return;
        }

        int removed;
        lock (_cacheGate)
        {
            var keys = _resolutionCache
                .Where(pair => string.Equals(
                    pair.Value.Resolution?.PlaybackUrl,
                    normalizedUrl,
                    StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .ToList();
            foreach (var key in keys)
            {
                _resolutionCache.Remove(key);
            }

            removed = keys.Count;
        }

        StartupLog.Write(
            $"online.providers.cache.invalidated: entries={removed}, candidate={OnlinePlaybackCandidateKey.Create("online", providerTrackId: null, normalizedUrl)}");
    }

    private void OnAccountChanged(object? sender, OnlineAccountSnapshot snapshot)
    {
        Interlocked.Increment(ref _accountRevision);
        var provider = NormalizeProvider(snapshot.ProviderKey);
        lock (_cacheGate)
        {
            foreach (var key in _resolutionCache
                         .Where(pair => pair.Value.Resolution is { IsAuthenticatedSource: true } resolution
                             && NormalizeProvider(resolution.Provider) == provider)
                         .Select(pair => pair.Key)
                         .ToList())
            {
                _resolutionCache.Remove(key);
            }
        }
    }

    private async Task<OnlinePlaybackResolution?> RaceProvidersAsync(
        string query,
        TrackModel track,
        string preferredProvider,
        HashSet<string> attemptedCandidates,
        OnlinePlaybackExclusions exclusions,
        CancellationToken cancellationToken)
    {
        using var raceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var attemptBudget = new CandidateAttemptBudget(attemptedCandidates);
        var taskProviders = new Dictionary<Task<OnlinePlaybackResolution?>, string>();
        var providers = _providerKeys.OrderByDescending(IsAuthenticatedProvider)
            .ThenBy(p => _priority.Rank("play:" + p)).ThenBy(p => _priority.Rank("search:" + p));
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = ResolveFromProviderAsync(
                provider,
                query,
                track,
                preferredProvider,
                attemptBudget,
                exclusions,
                raceCancellation.Token);
            taskProviders[task] = provider;
            // A synchronous cache/direct hit needs no more anonymous requests.
            // Authenticated providers are scheduled first so their grace still applies.
            if (task.IsCompletedSuccessfully && task.Result is { } ready
                && (!IsAuthenticatedProvider(provider) || IsAccountPreferredResolution(ready)))
            {
                break;
            }
        }
        var pending = taskProviders.Keys.ToList();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        OnlinePlaybackResolution? fallback = null;
        Task? grace = null;
        try
        {
            while (pending.Count > 0)
            {
                Task<OnlinePlaybackResolution?> completed;
                if (fallback is not null && grace is not null)
                {
                    var nextProvider = Task.WhenAny(pending);
                    var winner = await Task.WhenAny(nextProvider, grace);
                    if (ReferenceEquals(winner, grace))
                    {
                        return fallback;
                    }

                    completed = await nextProvider;
                }
                else
                {
                    completed = await Task.WhenAny(pending);
                }

                pending.Remove(completed);
                var resolution = await completed;
                if (resolution is null)
                {
                    if (fallback is not null && !HasPendingAuthenticatedAccount(pending, taskProviders))
                    {
                        return fallback;
                    }
                    continue;
                }

                if (_accountService is not null
                    && IsAccountPreferredResolution(resolution))
                {
                    stopwatch.Stop();
                    StartupLog.Write(
                        $"online.providers.race.ready: provider={resolution.Provider}, quality={resolution.Quality}, account=true, elapsed={stopwatch.ElapsedMilliseconds}ms");
                    return resolution;
                }

                if (HasPendingAuthenticatedAccount(pending, taskProviders)
                    && pending.Count > 0)
                {
                    fallback ??= resolution;
                    grace ??= Task.Delay(AccountPreferenceGrace, raceCancellation.Token);
                    continue;
                }

                if (fallback is not null)
                {
                    return fallback;
                }

                stopwatch.Stop();
                StartupLog.Write(
                    $"online.providers.race.ready: provider={resolution.Provider}, elapsed={stopwatch.ElapsedMilliseconds}ms");
                return resolution;
            }

            return fallback;
        }
        finally
        {
            raceCancellation.Cancel();
            _ = ObserveProviderTasksAsync(pending);
        }
    }

    private bool IsAccountPreferredResolution(OnlinePlaybackResolution resolution)
    {
        return resolution.IsAuthenticatedSource && resolution.AccountSessionRevision is not null;
    }

    internal bool IsAuthenticatedProvider(string provider) =>
        _accountService is not null && provider is "netease" or "qq"
        && _accountService.GetSnapshot(provider).State == OnlineProviderAuthState.Authenticated;

    private bool HasPendingAuthenticatedAccount(
        IReadOnlyCollection<Task<OnlinePlaybackResolution?>> pending,
        IReadOnlyDictionary<Task<OnlinePlaybackResolution?>, string> taskProviders)
    {
        if (_accountService is null)
        {
            return false;
        }

        return pending.Any(task => IsAuthenticatedProvider(taskProviders[task]));
    }

    private static string BuildCollaborationFallbackQuery(TrackModel track)
    {
        var normalizedTitle = CollaborationSuffixPattern.Replace(track.Title, string.Empty).Trim();
        return string.Join(
            ' ',
            new[] { normalizedTitle, track.Artist }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private async Task<OnlinePlaybackResolution?> ResolveFromProviderAsync(
        string provider,
        string query,
        TrackModel track,
        string preferredProvider,
        CandidateAttemptBudget attemptBudget,
        OnlinePlaybackExclusions exclusions,
        CancellationToken cancellationToken)
    {
        // Do not delay an account, a preferred platform, or a cold start. Degraded
        // alternatives get a short head start penalty while healthy results race.
        if (provider != preferredProvider && !IsAuthenticatedProvider(provider)
            && _priority.Rank("play:" + provider) >= 15000)
            await Task.Delay(150, cancellationToken);
        var candidates = await SearchProviderCoreAsync(provider, query, suppressErrors: true, cancellationToken, playback: true);
        var ranked = candidates
            .Select(candidate => new
            {
                Candidate = candidate,
                Score = ScoreCandidate(track, candidate)
                    + (candidate.Provider.Equals(preferredProvider, StringComparison.OrdinalIgnoreCase) ? 12 : 0)
                    + (IsDirectPlayableUrl(candidate.DirectAudioUrl) ? 6 : 0)
            })
            .Where(item => item.Score >= 44)
            .OrderByDescending(item => item.Score)
            .DistinctBy(
                item => CandidateKey(item.Candidate),
                StringComparer.OrdinalIgnoreCase)
            .Where(item => !exclusions.ContainsCandidate(CandidateKey(item.Candidate)))
            .Take(2)
            .ToArray();

        if (ranked.Length == 0) return null;
        if (ranked.Length == 1) return await ResolveCandidateAsync(ranked[0].Candidate, cancellationToken);

        using var race = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var first = ResolveCandidateAsync(ranked[0].Candidate, race.Token);
        Task<OnlinePlaybackResolution?>? second = null;
        try
        {
            if (!first.IsCompleted)
            {
                await Task.WhenAny(first, Task.Delay(SecondCandidateDelay, race.Token));
            }
            if (first.IsCompleted)
            {
                return await first ?? await ResolveCandidateAsync(ranked[1].Candidate, race.Token);
            }

            second = ResolveCandidateAsync(ranked[1].Candidate, race.Token);
            // Only equally ranked anonymous matches are interchangeable.
            if (ranked[0].Score == ranked[1].Score && !IsAuthenticatedProvider(provider)
                && await Task.WhenAny(first, second) == second && await second is { } ready)
            {
                return ready;
            }
            return await first ?? await second;
        }
        finally
        {
            race.Cancel();
            if (second is not null) _ = ObserveProviderTasksAsync([first, second]);
        }

        async Task<OnlinePlaybackResolution?> ResolveCandidateAsync(OnlineProviderTrackModel candidate, CancellationToken token)
        {
            if (!attemptBudget.TryAcquire(candidate, token)) return null;

            if (IsDirectPlayableUrl(candidate.DirectAudioUrl))
            {
                var direct = new OnlinePlaybackResolution(
                    candidate.DirectAudioUrl!,
                    candidate.Provider,
                    candidate.ProviderTrackId,
                    PlaybackHeaders(candidate.Provider),
                    candidate.CoverUrl ?? track.CoverPath,
                    candidate.DurationSeconds > 0 ? candidate.DurationSeconds : track.DurationSeconds,
                    CandidateKey(candidate),
                    ExpiresAt: _timeProvider.GetUtcNow() + ResolutionLifetime);
                return exclusions.Contains(direct) ? null : direct;
            }

            var resolved = await ResolveAsync(
                candidate.Provider,
                candidate.ProviderTrackId,
                candidate.CoverUrl ?? track.CoverPath,
                candidate.DurationSeconds > 0 ? candidate.DurationSeconds : track.DurationSeconds,
                token);
            if (resolved is not null && !exclusions.Contains(resolved)) return resolved;
            return BackupSources == null ? null : await BackupSources.ResolveAsync(track, candidate.Provider,
                candidate.ProviderTrackId, exclusions, token);
        }
    }

    private static string CandidateKey(OnlineProviderTrackModel candidate)
    {
        return OnlinePlaybackCandidateKey.Create(
            NormalizeProvider(candidate.Provider),
            candidate.ProviderTrackId,
            candidate.DirectAudioUrl ?? string.Empty);
    }

    private static async Task ObserveProviderTasksAsync(
        IReadOnlyCollection<Task<OnlinePlaybackResolution?>> tasks)
    {
        try
        {
            await Task.WhenAll(tasks);
        }
        catch
        {
            // Losing provider requests are cancelled after a playable source wins.
        }
    }

    public static string NormalizeProvider(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "net-ease" or "netease" or "netease cloud music" or "pyncmd" => "netease",
            "酷我" or "kuwo music" or "kuwo" => "kuwo",
            "咪咕" or "migu music" or "migu" => "migu",
            "qqmusic" or "qq music" or "qq" => "qq",
            "酷狗" or "kugou music" or "kugou" => "kugou",
            "百度" or "baidu" or "taihe" => "taihe",
            "audius" => "audius",
            { Length: > 0 } provider => provider,
            _ => "online"
        };
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderSafelyAsync(
        string provider,
        string query,
        CancellationToken cancellationToken) =>
        await SearchProviderCoreAsync(provider, query, suppressErrors: true, cancellationToken);

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchProviderCoreAsync(
        string provider,
        string query,
        bool suppressErrors,
        CancellationToken cancellationToken,
        bool playback = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_adapters.TryGetValue(provider, out var adapter))
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var normalizedQuery = NormalizeSearchQuery(query);
        if (normalizedQuery.Length == 0)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var route = "search:" + provider;
        var cacheKey = $"{provider}:{normalizedQuery}";
        var enrich = adapter is BuiltInOnlineMusicProviderAdapter && provider is "kuwo" or "qq";
        var rawKey = enrich ? $"raw:{cacheKey}" : cacheKey;
        if (TryGetCachedSearch(cacheKey, out var cached)) return cached;
        if (!_healthTracker.CanRequest(provider) || !double.IsFinite(_priority.Rank(route)))
        {
            if (suppressErrors)
            {
                return Array.Empty<OnlineProviderTrackModel>();
            }

            throw new InvalidOperationException($"Provider '{provider}' is temporarily unavailable.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProviderSearchTimeout);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!enrich || !TryGetCachedSearch(rawKey, out var results))
            {
                results = await adapter.SearchAsync(normalizedQuery, timeout.Token).WaitAsync(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                StoreSearch(rawKey, results);
            }
            if (enrich && !playback)
            {
                results = await EnrichMissingCoversAsync(results, provider, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                StoreSearch(cacheKey, results);
            }
            if (results.Count > 0) _priority.Ready(route, stopwatch.Elapsed.TotalMilliseconds);
            stopwatch.Stop();
            StartupLog.Write(
                $"online.providers.search.provider: provider={provider}, count={results.Count}, elapsed={stopwatch.ElapsedMilliseconds}ms");
            return results;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _healthTracker.ReportFailure(provider, OnlineProviderFailureKind.Cancelled);
            throw;
        }
        catch (Exception exception)
        {
            _priority.Failed(route, threshold: 3);
            StartupLog.Write(
                $"online.providers.search.failed: provider={provider}, query=\"{query}\", {OnlineProviderLogSanitizer.Describe(exception)}");
            if (suppressErrors)
            {
                return Array.Empty<OnlineProviderTrackModel>();
            }

            throw;
        }
    }

    private List<IOnlineMusicProviderAdapter> CreateBuiltInAdapters()
    {
        return
        [
            new BuiltInOnlineMusicProviderAdapter(
                "audius",
                SearchAudiusAsync,
                (context, _) => Task.FromResult<OnlinePlaybackResolution?>(ResolveAudius(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds))),
            new BuiltInOnlineMusicProviderAdapter(
                "netease",
                SearchNeteaseAsync,
                (context, token) => ResolveNeteaseAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token)),
            new BuiltInOnlineMusicProviderAdapter(
                "kuwo",
                SearchKuwoAsync,
                (context, token) => ResolveKuwoAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token)),
            new BuiltInOnlineMusicProviderAdapter(
                "migu",
                SearchMiguAsync,
                (context, token) => ResolveMiguAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token)),
            new BuiltInOnlineMusicProviderAdapter(
                "qq",
                SearchQqAsync,
                (context, token) => ResolveQqAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token)),
            new BuiltInOnlineMusicProviderAdapter(
                "kugou",
                SearchKugouAsync,
                (context, token) => ResolveKugouAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token)),
            new BuiltInOnlineMusicProviderAdapter(
                "taihe",
                SearchTaiheAsync,
                (context, token) => ResolveTaiheAsync(
                    context.ProviderTrackId,
                    context.CoverUrl,
                    context.DurationSeconds,
                    token))
        ];
    }

    private async Task<OnlineProviderSession?> GetSessionSafelyAsync(
        string provider,
        CancellationToken cancellationToken)
    {
        if (_accountService is null || (provider != "netease" && provider != "qq"))
        {
            return null;
        }

        try
        {
            return await _accountService.GetSessionAsync(provider, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<OnlinePlaybackResolution?> ResolveWithAdapterAsync(
        IOnlineMusicProviderAdapter adapter,
        OnlineProviderResolveContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            if (context.Session is not null && adapter.ProviderKey.Equals("netease", StringComparison.OrdinalIgnoreCase))
            {
                var accountResolution = await ResolveNeteaseAccountAsync(context, cancellationToken);
                if (accountResolution.Resolution is not null)
                {
                    return accountResolution.Resolution;
                }

                if (accountResolution.AuthenticationFailed)
                {
                    var refreshed = await _accountService!.HandleAuthenticationFailureAsync("netease", cancellationToken);
                    if (refreshed is not null)
                    {
                        accountResolution = await ResolveNeteaseAccountAsync(context with { Session = refreshed }, cancellationToken);
                        if (accountResolution.Resolution is not null)
                        {
                            return accountResolution.Resolution;
                        }
                    }
                }
            }
            else if (context.Session is not null && adapter.ProviderKey.Equals("qq", StringComparison.OrdinalIgnoreCase))
            {
                var accountResolution = await ResolveQqAccountAsync(context, cancellationToken);
                if (accountResolution.Resolution is not null)
                {
                    return accountResolution.Resolution;
                }

                if (accountResolution.AuthenticationFailed)
                {
                    var refreshed = await _accountService!.HandleAuthenticationFailureAsync("qq", cancellationToken);
                    if (refreshed is not null)
                    {
                        accountResolution = await ResolveQqAccountAsync(context with { Session = refreshed }, cancellationToken);
                        if (accountResolution.Resolution is not null)
                        {
                            return accountResolution.Resolution;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException)
        {
            // Account endpoints are opportunistic. A protocol failure must not block anonymous fallback.
        }

        return await adapter.ResolveAsync(context with { Session = null }, cancellationToken);
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchGdStudioAsync(
        string source,
        string provider,
        string query,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            $"https://music-api.gdstudio.xyz/api.php?types=search&source={Uri.EscapeDataString(source)}&name={Uri.EscapeDataString(query)}&count=10&pages=1");
        using var document = await GetJsonAsync(uri, PyncmdHeaders, cancellationToken);
        if (document?.RootElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var results = new List<OnlineProviderTrackModel>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = ReadString(item, "url_id") ?? ReadString(item, "id");
            var title = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var artist = ReadStringArray(item, "artist");
            if (artist.Length == 0)
            {
                artist = ReadString(item, "artist") ?? string.Empty;
            }

            results.Add(new OnlineProviderTrackModel(
                provider,
                id,
                CleanText(title),
                CleanText(artist),
                CleanText(ReadString(item, "album") ?? string.Empty),
                0,
                UpgradeCoverUrl(ReadString(item, "pic")
                    ?? ReadString(item, "pic_url")
                    ?? ReadString(item, "cover"))));
        }

        if (results.Count > 0)
        {
            StartupLog.Write(
                $"online.providers.search.compatibility: provider={provider}, source=gdstudio, count={results.Count}");
        }

        return results;
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> EnrichMissingCoversAsync(
        IReadOnlyList<OnlineProviderTrackModel> tracks,
        string source,
        CancellationToken cancellationToken)
    {
        if (tracks.Count == 0 || tracks.All(track => !string.IsNullOrWhiteSpace(track.CoverUrl)))
        {
            return tracks;
        }

        var enriched = await Task.WhenAll(tracks.Select(async track =>
        {
            if (!string.IsNullOrWhiteSpace(track.CoverUrl))
            {
                return track;
            }

            var cover = source.Equals("qq", StringComparison.OrdinalIgnoreCase)
                ? await ResolveQqCoverAsync(track.ProviderTrackId, cancellationToken)
                : await ResolveGdStudioCoverAsync(source, track.ProviderTrackId, cancellationToken);
            return string.IsNullOrWhiteSpace(cover) ? track : track with { CoverUrl = cover };
        }));
        return enriched;
    }

    private async Task<string?> ResolveQqCoverAsync(
        string songMid,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["comm"] = new Dictionary<string, object> { ["ct"] = 24, ["cv"] = 0 },
                ["songinfo"] = new Dictionary<string, object>
                {
                    ["module"] = "music.pf_song_detail_svr",
                    ["method"] = "get_song_detail_yqq",
                    ["param"] = new Dictionary<string, object>
                    {
                        ["song_mid"] = songMid,
                        ["song_id"] = 0
                    }
                }
            });
            var uri = new Uri(
                "https://u.y.qq.com/cgi-bin/musicu.fcg?format=json&data="
                + Uri.EscapeDataString(payload));
            using var document = await GetJsonAsync(uri, QqHeaders, cancellationToken);
            if (document is null
                || !document.RootElement.TryGetProperty("songinfo", out var songInfo)
                || !songInfo.TryGetProperty("data", out var data)
                || !data.TryGetProperty("track_info", out var trackInfo)
                || !trackInfo.TryGetProperty("album", out var album))
            {
                return null;
            }

            return album.TryGetProperty("mid", out var albumMid)
                ? BuildQqCover(albumMid.GetString())
                : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            StartupLog.Write($"online.providers.cover.failed: provider=qq, id={songMid}, error={exception.Message}");
            return null;
        }
    }

    private async Task<string?> ResolveGdStudioCoverAsync(
        string source,
        string trackId,
        CancellationToken cancellationToken)
    {
        try
        {
            var uri = new Uri(
                $"https://music-api.gdstudio.xyz/api.php?types=pic&source={Uri.EscapeDataString(source)}&id={Uri.EscapeDataString(trackId)}");
            using var document = await GetJsonAsync(uri, PyncmdHeaders, cancellationToken);
            if (document is null)
            {
                return null;
            }

            var root = document.RootElement;
            var value = root.ValueKind == JsonValueKind.String
                ? root.GetString()
                : ReadString(root, "url") ?? ReadString(root, "pic") ?? ReadString(root, "cover");
            return UpgradeCoverUrl(value);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            StartupLog.Write($"online.providers.cover.failed: provider={source}, id={trackId}, error={exception.Message}");
            return null;
        }
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchAudiusAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            $"https://api.audius.co/v1/tracks/search?query={Uri.EscapeDataString(query)}&limit=10");
        using var document = await GetJsonAsync(uri, AudiusHeaders, cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var results = new List<OnlineProviderTrackModel>();
        foreach (var item in data.EnumerateArray())
        {
            var id = ReadString(item, "id");
            var title = ReadString(item, "title");
            if (string.IsNullOrWhiteSpace(id)
                || string.IsNullOrWhiteSpace(title)
                || ReadBool(item, "is_streamable") == false
                || ReadBool(item, "is_available") == false)
            {
                continue;
            }

            var artist = string.Empty;
            if (item.TryGetProperty("user", out var user))
            {
                artist = ReadString(user, "name") ?? string.Empty;
            }

            var cover = item.TryGetProperty("artwork", out var artwork)
                ? UpgradeCoverUrl(AudiusArtwork.Parse(artwork))
                : null;

            var duration = ReadDouble(item, "duration");
            results.Add(new OnlineProviderTrackModel(
                "audius",
                id,
                CleanText(title),
                CleanText(artist),
                CleanText(ReadString(item, "album") ?? string.Empty),
                duration,
                cover,
                AudiusStreamUrl(id),
                Genre: ReadString(item, "genre")));
        }

        return results;
    }

    public async Task<IReadOnlyList<OnlineProviderTrackModel>> SimilarAsync(MusicSeed seed, CancellationToken cancellationToken)
    {
        if (!RecommendationIdentity.CanQuery(seed)) return [];
        if (!long.TryParse(seed.NeteaseId, out var id) || id <= 0)
        {
            var found = await SearchProviderAsync($"{seed.Title} {seed.Artist}", "netease", cancellationToken);
            var match = found.FirstOrDefault(t => RecommendationIdentity.Key(t.Title, t.Artist) == RecommendationIdentity.Key(seed)
                && (seed.Seconds <= 0 || t.DurationSeconds <= 0 || Math.Abs(t.DurationSeconds - seed.Seconds) <= 8));
            if (!long.TryParse(match?.ProviderTrackId, out id) || id <= 0) return [];
        }
        var uri = new Uri($"https://music.163.com/api/discovery/simiSong?songid={id}&limit=10&offset=0");
        using var document = await GetJsonAsync(uri, NeteaseHeaders, cancellationToken);
        if (document?.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
            return [];
        return songs.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object)
            .Select(ParseNeteaseTrack).OfType<OnlineProviderTrackModel>().Take(10).ToArray();
    }

    public async Task<IReadOnlyList<OnlineProviderTrackModel>> ByArtistAsync(string artist, CancellationToken cancellationToken)
    {
        var key = RecommendationIdentity.Artist(artist);
        // Both adapters do a single request at a time, without parallel artwork enrichment.
        foreach (var provider in new[] { "netease", "migu" })
        {
            var results = await SearchProviderSafelyAsync(provider, artist, cancellationToken);
            var matches = results.Where(t => RecommendationIdentity.Artist(t.Artist) == key).ToArray();
            if (matches.Length > 0) return matches;
        }
        return [];
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchNeteaseAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            $"https://music.163.com/api/cloudsearch/pc?s={Uri.EscapeDataString(query)}&type=1&limit=10");
        using var document = await GetJsonAsync(uri, NeteaseHeaders, cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("result", out var result)
            || !result.TryGetProperty("songs", out var songs)
            || songs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        return songs.EnumerateArray()
            .Select(ParseNeteaseTrack)
            .Where(track => track is not null)
            .Select(track => track!)
            .Take(10)
            .ToList();
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchKuwoAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var compatibilityResults = await SearchGdStudioAsync(
            "kuwo",
            "kuwo",
            query,
            cancellationToken);
        if (compatibilityResults.Count > 0)
        {
            return compatibilityResults;
        }

        var token = await GetKuwoTokenAsync(cancellationToken) ?? string.Empty;
        var uri = new Uri(
            $"https://www.kuwo.cn/api/www/search/searchMusicBykeyWord?key={Uri.EscapeDataString(query)}&pn=1&rn=15");
        using var document = await GetJsonAsync(
            uri,
            AddHeaders(KuwoHeaders, ("csrf", token), ("Cookie", $"kw_token={token}")),
            cancellationToken);
        if (document is null
            || !document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("list", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        var results = list.EnumerateArray()
            .Select(ParseKuwoTrack)
            .Where(track => track is not null)
            .Select(track => track!)
            .Take(10)
            .ToList();
        return results;
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchMiguAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var currentUri = new Uri(
            $"https://app.u.nf.migu.cn/pc/resource/song/item/search/v1.0?text={Uri.EscapeDataString(query)}&pageNo=1&pageSize=15");
        using (var currentDocument = await GetJsonAsync(currentUri, MiguHeaders, cancellationToken))
        {
            if (currentDocument?.RootElement.ValueKind == JsonValueKind.Array)
            {
                var currentResults = currentDocument.RootElement.EnumerateArray()
                    .Select(ParseMiguTrack)
                    .Where(track => track is not null)
                    .Select(track => track!)
                    .Take(10)
                    .ToList();
                if (currentResults.Count > 0)
                {
                    return currentResults;
                }
            }
        }

        var legacyUri = new Uri(
            $"https://m.music.migu.cn/migu/remoting/scr_search_tag?keyword={Uri.EscapeDataString(query)}&type=2&pgc=1&rows=15");
        using var legacyDocument = await GetJsonAsync(legacyUri, MiguHeaders, cancellationToken);
        if (legacyDocument is null
            || !legacyDocument.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("musics", out var songs)
            || songs.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        return songs.EnumerateArray()
            .Select(ParseMiguTrack)
            .Where(track => track is not null)
            .Select(track => track!)
            .Take(10)
            .ToList();
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchQqAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var encodedQuery = Uri.EscapeDataString(query);
        foreach (var host in new[] { "shc6.y.qq.com", "shc.y.qq.com" })
        {
            var searchUri = new Uri(
                $"https://{host}/soso/fcgi-bin/client_search_cp"
                + $"?ct=24&qqmusic_ver=1298&new_json=1&remoteplace=txt.yqq.song&searchid=1&t=0&aggr=1&cr=1&catZhida=1&lossless=0&flag_qc=0&p=1&n=12&w={encodedQuery}&format=json");
            using var document = await GetQqJsonAsync(searchUri, QqHeaders, cancellationToken);
            if (document is not null
                && document.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("song", out var song)
                && song.TryGetProperty("list", out var list)
                && list.ValueKind == JsonValueKind.Array)
            {
                var results = list.EnumerateArray()
                    .Select(ParseQqTrack)
                    .Where(track => track is not null)
                    .Select(track => track!)
                    .Take(10)
                    .ToList();
                if (results.Count > 0)
                {
                    return results;
                }
            }
        }

        var smartboxUri = new Uri(
            $"https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?key={encodedQuery}&format=json");
        using var smartboxDocument = await GetQqJsonAsync(smartboxUri, QqHeaders, cancellationToken);
        if (smartboxDocument is not null
            && smartboxDocument.RootElement.TryGetProperty("data", out var smartboxData)
            && smartboxData.TryGetProperty("song", out var smartboxSong)
            && smartboxSong.TryGetProperty("itemlist", out var smartboxItems)
            && smartboxItems.ValueKind == JsonValueKind.Array)
        {
            return smartboxItems.EnumerateArray()
                .Select(ParseQqSmartboxTrack)
                .Where(track => track is not null)
                .Select(track => track!)
                .Take(10)
                .ToList();
        }

        return Array.Empty<OnlineProviderTrackModel>();
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchKugouAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var currentUri = new Uri(
            $"https://songsearch.kugou.com/song_search_v2?keyword={Uri.EscapeDataString(query)}&page=1&pagesize=15&platform=WebFilter");
        using (var currentDocument = await GetJsonAsync(currentUri, KugouHeaders, cancellationToken))
        {
            if (currentDocument is not null
                && currentDocument.RootElement.TryGetProperty("data", out var currentData)
                && currentData.TryGetProperty("lists", out var currentList)
                && currentList.ValueKind == JsonValueKind.Array)
            {
                var currentResults = currentList.EnumerateArray()
                    .Select(ParseKugouCurrentTrack)
                    .Where(track => track is not null)
                    .Select(track => track!)
                    .Take(10)
                    .ToList();
                if (currentResults.Count > 0)
                {
                    return currentResults;
                }
            }
        }

        var legacyUri = new Uri(
            $"https://m.kugou.com/api/v3/search/song?keyword={Uri.EscapeDataString(query)}&page=1&pagesize=15");
        using var legacyDocument = await GetJsonAsync(legacyUri, KugouHeaders, cancellationToken);
        if (legacyDocument is null
            || !legacyDocument.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("info", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        return list.EnumerateArray()
            .Select(ParseKugouTrack)
            .Where(track => track is not null)
            .Select(track => track!)
            .Take(10)
            .ToList();
    }

    private async Task<IReadOnlyList<OnlineProviderTrackModel>> SearchTaiheAsync(
        string query,
        CancellationToken cancellationToken)
    {
        var uri = CreateTaiheUri("/search", new Dictionary<string, string>
        {
            ["word"] = query,
            ["pageNo"] = "1",
            ["type"] = "1"
        });
        using var document = await GetJsonAsync(uri, TaiheHeaders, cancellationToken);
        if (document is null)
        {
            return Array.Empty<OnlineProviderTrackModel>();
        }

        return EnumerateTaiheTracks(document.RootElement)
            .Select(ParseTaiheTrack)
            .Where(track => track is not null)
            .Select(track => track!)
            .Take(10)
            .ToList();
    }

    private static OnlinePlaybackResolution ResolveAudius(
        string trackId,
        string? coverUrl,
        double durationSeconds)
    {
        return new OnlinePlaybackResolution(
            AudiusStreamUrl(trackId),
            "audius",
            trackId,
            CoverUrl: coverUrl,
            DurationSeconds: durationSeconds);
    }

    private async Task<OnlinePlaybackResolution?> ResolveNeteaseAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var (level, encodeType) = GetNeteaseV1Level(_qualityPreference());
        var v1Headers = AddHeaders(
            NeteaseHeaders,
            ("Cookie", NeteasePcCookie),
            ("Origin", "https://music.163.com"));
        var trialRejected = false;
        var music163Unavailable = false;

        foreach (var host in new[] { "interface3.music.163.com", "music.163.com" })
        {
            var v1Uri = new Uri($"https://{host}/api/song/enhance/player/url/v1");
            var outcome = await PostFormJsonAsync(
                v1Uri,
                new Dictionary<string, string>
                {
                    ["ids"] = $"[{trackId}]",
                    ["level"] = level,
                    ["encodeType"] = encodeType
                },
                v1Headers,
                cancellationToken);
            using var document = outcome.Document;
            if (host == "music.163.com" && (outcome.TransportOrServerError || outcome.CircuitOpen))
            {
                music163Unavailable = true;
            }

            var isTrial = false;
            if (document is not null
                && TryParseNeteasePlaybackItem(
                    document.RootElement,
                    trackId,
                    coverUrl,
                    durationSeconds,
                    out var resolution,
                    out isTrial))
            {
                return resolution;
            }
            else if (isTrial)
            {
                trialRejected = true;
                break;
            }
        }

        if (!trialRejected && !music163Unavailable)
        {
            var officialUri = new Uri(
                $"https://music.163.com/api/song/enhance/player/url?id={Uri.EscapeDataString(trackId)}&ids=%5B{Uri.EscapeDataString(trackId)}%5D&br=320000");
            using var document = await GetJsonAsync(officialUri, NeteaseHeaders, cancellationToken);
            if (document is not null
                && TryParseNeteasePlaybackItem(
                    document.RootElement,
                    trackId,
                    coverUrl,
                    durationSeconds,
                    out var resolution,
                    out _))
            {
                return resolution;
            }
        }

        return await ResolveGdStudioAsync(
            "netease",
            "pyncmd",
            trackId,
            coverUrl,
            durationSeconds,
            cancellationToken);
    }

    private static (string Level, string EncodeType) GetNeteaseV1Level(OnlineQualityPreference preference) =>
        preference switch
        {
            OnlineQualityPreference.Lossless => ("lossless", "flac"),
            OnlineQualityPreference.High => ("exhigh", "mp3"),
            _ => ("standard", "mp3")
        };

    private static bool TryParseNeteasePlaybackItem(
        JsonElement root,
        string trackId,
        string? coverUrl,
        double durationSeconds,
        out OnlinePlaybackResolution? resolution,
        out bool isTrial)
    {
        resolution = null;
        isTrial = false;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var item = data.EnumerateArray().FirstOrDefault();
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (IsNeteaseTrialClip(item, durationSeconds))
        {
            isTrial = true;
            StartupLog.Write($"online.providers.trial-rejected: provider=netease, id={trackId}");
            return false;
        }

        var url = NormalizeUrl(ReadString(item, "url"));
        if (!IsDirectPlayableUrl(url))
        {
            StartupLog.Write($"online.providers.no-url: provider=netease, id={trackId}, code={ReadDouble(item, "code")}, fee={ReadDouble(item, "fee")}");
            return false;
        }

        var actualBitrate = (int)ReadDouble(item, "br");
        var actualType = ReadString(item, "type");
        var quality = actualBitrate > 0 || !string.IsNullOrWhiteSpace(actualType)
            ? MapNeteaseQuality(actualBitrate, actualType)
            : OnlineQualityPreference.Lossless;
        resolution = new OnlinePlaybackResolution(
            url!,
            "netease",
            trackId,
            PlaybackHeaders("netease"),
            coverUrl,
            durationSeconds,
            Quality: quality);
        return true;
    }

    internal static bool IsNeteaseTrialClip(JsonElement item, double durationSeconds)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (item.TryGetProperty("freeTrialInfo", out var trial))
        {
            if (trial.ValueKind == JsonValueKind.Object)
            {
                return true;
            }

            if (trial.ValueKind == JsonValueKind.String)
            {
                var raw = trial.GetString()?.Trim();
                if (!string.IsNullOrEmpty(raw) && !raw.Equals("null", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (trial.ValueKind is JsonValueKind.Array or JsonValueKind.Number or JsonValueKind.True)
            {
                return true;
            }
        }

        var returnedTimeMs = ReadDouble(item, "time");
        if (returnedTimeMs > 0)
        {
            if (durationSeconds >= AudioStreamTrialGuard.FullTrackDurationFloorSeconds && returnedTimeMs <= 45_000)
            {
                return true;
            }

            if (durationSeconds <= 0 && returnedTimeMs <= 35_000)
            {
                return true;
            }

            if (returnedTimeMs <= 35_000 && ReadDouble(item, "fee") is 1 or 4)
            {
                return true;
            }
        }

        var sizeBytes = (long)ReadDouble(item, "size");
        if (sizeBytes > 0 && AudioStreamTrialGuard.IsLikelyTrialClip(sizeBytes, durationSeconds))
        {
            return true;
        }

        return false;
    }

    private static OnlineQualityPreference MapNeteaseQuality(int actualBitrate, string? type) =>
        actualBitrate >= 900000 || string.Equals(type, "flac", StringComparison.OrdinalIgnoreCase)
            ? OnlineQualityPreference.Lossless
            : actualBitrate >= 256000
                ? OnlineQualityPreference.High
                : OnlineQualityPreference.Standard;

    private async Task<OnlinePlaybackResolution?> ResolveKuwoAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var token = await GetKuwoTokenAsync(cancellationToken) ?? string.Empty;
        var uri = new Uri(
            $"https://www.kuwo.cn/api/v1/www/music/playUrl?mid={Uri.EscapeDataString(trackId)}&type=music");
        using var document = await GetJsonAsync(
            uri,
            AddHeaders(KuwoHeaders, ("csrf", token), ("Cookie", $"kw_token={token}")),
            cancellationToken);
        if (document is not null
            && document.RootElement.TryGetProperty("data", out var data))
        {
            var url = NormalizeUrl(ReadString(data, "url"));
            if (IsDirectPlayableUrl(url))
            {
                return new OnlinePlaybackResolution(
                    url!,
                    "kuwo",
                    trackId,
                    PlaybackHeaders("kuwo"),
                    coverUrl,
                    durationSeconds);
            }
        }

        return await ResolveGdStudioAsync(
            "kuwo",
            "kuwo",
            trackId,
            coverUrl,
            durationSeconds,
            cancellationToken);
    }

    private async Task<OnlinePlaybackResolution?> ResolveMiguAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            $"https://m.music.migu.cn/migu/remoting/cms_audio_play?copyrightId={Uri.EscapeDataString(trackId)}");
        using var document = await GetJsonAsync(uri, MiguHeaders, cancellationToken);
        if (document is not null
            && document.RootElement.TryGetProperty("data", out var data))
        {
            var url = NormalizeUrl(ReadString(data, "playUrl"));
            if (IsDirectPlayableUrl(url))
            {
                return new OnlinePlaybackResolution(
                    url!,
                    "migu",
                    trackId,
                    PlaybackHeaders("migu"),
                    coverUrl,
                    durationSeconds);
            }
        }

        return await ResolveGdStudioAsync(
            "migu",
            "migu",
            trackId,
            coverUrl,
            durationSeconds,
            cancellationToken);
    }

    private async Task<OnlinePlaybackResolution?> ResolveQqAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var effectiveMid = TryGetQqMediaMid(trackId) ?? trackId;
        var filenames = BuildQqFilenameCascade(effectiveMid, _qualityPreference());
        var commAttempts = new Dictionary<string, object>[]
        {
            new()
            {
                ["ct"] = 24,
                ["cv"] = 0,
                ["platform"] = "yqq",
                ["uin"] = "0",
                ["authst"] = string.Empty,
                ["format"] = "json"
            },
            new()
            {
                ["ct"] = 11,
                ["cv"] = 13050008,
                ["platform"] = "h5",
                ["uin"] = "0",
                ["format"] = "json"
            }
        };

        var musicuUri = new Uri("https://u.y.qq.com/cgi-bin/musicu.fcg");
        var postHeaders = AddHeaders(QqHeaders, ("Origin", "https://y.qq.com"));

        foreach (var comm in commAttempts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var payload = new Dictionary<string, object> { ["comm"] = comm };
            for (var index = 0; index < filenames.Count; index++)
            {
                var param = new Dictionary<string, object>
                {
                    ["guid"] = "0",
                    ["songmid"] = new[] { trackId },
                    ["songtype"] = new[] { 0 },
                    ["uin"] = "0",
                    ["loginflag"] = 0,
                    ["platform"] = "20"
                };
                if (filenames[index] is { } filename)
                {
                    param["filename"] = new[] { filename };
                }

                payload[$"req_{index}"] = new Dictionary<string, object>
                {
                    ["module"] = "vkey.GetVkeyServer",
                    ["method"] = "CgiGetVkey",
                    ["param"] = param
                };
            }

            var jsonBody = JsonSerializer.Serialize(payload);
            var outcome = await PostStringJsonAsync(musicuUri, jsonBody, "application/json", postHeaders, cancellationToken);
            using var document = outcome.Document;
            if (document is null)
            {
                if (outcome.CircuitOpen)
                {
                    break;
                }

                continue;
            }

            var resolved = ParseQqBatchedResolution(
                document.RootElement,
                trackId,
                filenames,
                coverUrl,
                durationSeconds);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static IReadOnlyList<string?> BuildQqFilenameCascade(
        string mediaMid,
        OnlineQualityPreference preference) =>
        preference switch
        {
            OnlineQualityPreference.Lossless =>
                [$"F000{mediaMid}.flac", $"M800{mediaMid}.mp3", $"M500{mediaMid}.mp3", $"C400{mediaMid}.m4a", null],
            OnlineQualityPreference.High =>
                [$"M800{mediaMid}.mp3", $"M500{mediaMid}.mp3", $"C400{mediaMid}.m4a", null],
            _ =>
                [$"M500{mediaMid}.mp3", $"C400{mediaMid}.m4a", null]
        };

    private static OnlinePlaybackResolution? ParseQqBatchedResolution(
        JsonElement root,
        string trackId,
        IReadOnlyList<string?> requestedFilenames,
        string? coverUrl,
        double durationSeconds)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        for (var index = 0; index < Math.Max(requestedFilenames.Count, 5); index++)
        {
            if (!root.TryGetProperty($"req_{index}", out var request)
                || !request.TryGetProperty("data", out var data)
                || !data.TryGetProperty("midurlinfo", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var entry = entries.EnumerateArray().FirstOrDefault();
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var purl = ReadString(entry, "purl");
            if (string.IsNullOrWhiteSpace(purl))
            {
                continue;
            }

            var sizeBytes = (long)ReadDouble(entry, "size");
            if (sizeBytes > 0 && AudioStreamTrialGuard.IsLikelyTrialClip(sizeBytes, durationSeconds))
            {
                StartupLog.Write($"online.providers.trial-rejected: provider=qq, id={trackId}, bytes={sizeBytes}");
                continue;
            }

            string? url;
            if (IsDirectPlayableUrl(purl))
            {
                url = purl;
            }
            else
            {
                var trimmedPurl = purl.TrimStart('/');
                var baseUrl = SelectQqSipBase(data);
                url = string.IsNullOrWhiteSpace(baseUrl)
                    ? $"http://ws.stream.qqmusic.qq.com/{trimmedPurl}"
                    : $"{baseUrl.TrimEnd('/')}/{trimmedPurl}";
            }

            if (!IsDirectPlayableUrl(url))
            {
                continue;
            }

            var actualFilename = ReadString(entry, "filename")
                ?? (index < requestedFilenames.Count ? requestedFilenames[index] : null)
                ?? purl;
            var actualQuality = actualFilename.StartsWith("F000", StringComparison.OrdinalIgnoreCase)
                ? OnlineQualityPreference.Lossless
                : actualFilename.StartsWith("M800", StringComparison.OrdinalIgnoreCase)
                    ? OnlineQualityPreference.High
                    : OnlineQualityPreference.Standard;
            return new OnlinePlaybackResolution(
                url!,
                "qq",
                trackId,
                PlaybackHeaders("qq"),
                coverUrl,
                durationSeconds,
                Quality: actualQuality);
        }

        return null;
    }

    private static string? SelectQqSipBase(JsonElement data)
    {
        if (!data.TryGetProperty("sip", out var sip) || sip.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? httpFallback = null;
        foreach (var item in sip.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() : null;
            if (!IsDirectPlayableUrl(value))
            {
                continue;
            }

            if (value!.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }

            httpFallback ??= value;
        }

        return httpFallback;
    }

    private async Task<OnlinePlaybackResolution?> ResolveKugouAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            $"https://m.kugou.com/app/i/getSongInfo.php?cmd=playInfo&hash={Uri.EscapeDataString(trackId)}");
        using var document = await GetJsonAsync(uri, KugouHeaders, cancellationToken);
        var url = document is null ? null : NormalizeUrl(ReadString(document.RootElement, "url"));
        if (IsDirectPlayableUrl(url))
        {
            return new OnlinePlaybackResolution(
                url!,
                "kugou",
                trackId,
                PlaybackHeaders("kugou"),
                coverUrl,
                durationSeconds);
        }

        return await ResolveGdStudioAsync(
            "kugou",
            "kugou",
            trackId,
            coverUrl,
            durationSeconds,
            cancellationToken);
    }

    private async Task<OnlinePlaybackResolution?> ResolveTaiheAsync(
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        var uri = CreateTaiheUri("/song/tracklink", new Dictionary<string, string>
        {
            ["TSID"] = trackId
        });
        using var document = await GetJsonAsync(uri, TaiheHeaders, cancellationToken);
        if (document is not null
            && TryGetTaiheTrackLink(document.RootElement, out var data))
        {
            var url = NormalizeUrl(ReadString(data, "path"));
            if (IsDirectPlayableUrl(url))
            {
                return new OnlinePlaybackResolution(
                    url!,
                    "taihe",
                    trackId,
                    PlaybackHeaders("taihe"),
                    coverUrl ?? UpgradeCoverUrl(ReadString(data, "pic")),
                    durationSeconds);
            }
        }

        return await ResolveGdStudioAsync(
            "taihe",
            "taihe",
            trackId,
            coverUrl,
            durationSeconds,
            cancellationToken);
    }

    private async Task<OnlinePlaybackResolution?> ResolveGdStudioAsync(
        string source,
        string provider,
        string trackId,
        string? coverUrl,
        double durationSeconds,
        CancellationToken cancellationToken)
    {
        foreach (var bitrate in new[] { "999", "320" })
        {
            var uri = new Uri(
                $"https://music-api.gdstudio.xyz/api.php?types=url&source={Uri.EscapeDataString(source)}&id={Uri.EscapeDataString(trackId)}&br={bitrate}");
            using var document = await GetJsonAsync(uri, PyncmdHeaders, cancellationToken);
            if (document is null)
            {
                continue;
            }

            var root = document.RootElement;
            var url = NormalizeUrl(WebUtility.HtmlDecode(
                ReadString(root, "url") ?? string.Empty));
            if (!IsDirectPlayableUrl(url))
            {
                continue;
            }

            var reportedBr = ReadDouble(root, "br");
            var reportedSize = ReadDouble(root, "size");
            if (AudioStreamTrialGuard.IsLikelyGdStudioTrial(reportedBr, reportedSize, durationSeconds))
            {
                StartupLog.Write(
                    $"online.providers.trial-rejected: provider={provider}, source=gdstudio, id={trackId}, br={reportedBr}, size={reportedSize}");
                continue;
            }

            StartupLog.Write(
                $"online.providers.resolve.compatibility: provider={provider}, source=gdstudio, id={trackId}");
            return new OnlinePlaybackResolution(
                url!,
                provider,
                trackId,
                PlaybackHeaders(provider),
                coverUrl,
                durationSeconds);
        }

        return null;
    }

    private async Task<string?> GetKuwoTokenAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_kuwoToken)
            && _timeProvider.GetUtcNow() - _kuwoTokenFetchedAt < TimeSpan.FromMinutes(12))
        {
            return _kuwoToken;
        }

        await _kuwoTokenGate.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(_kuwoToken)
                && _timeProvider.GetUtcNow() - _kuwoTokenFetchedAt < TimeSpan.FromMinutes(12))
            {
                return _kuwoToken;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.kuwo.cn/");
            ApplyHeaders(request, KuwoHeaders);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return _kuwoToken;
            }

            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
            {
                foreach (var cookie in cookies)
                {
                    var token = cookie.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .FirstOrDefault(part => part.StartsWith("kw_token=", StringComparison.OrdinalIgnoreCase));
                    if (token is not null)
                    {
                        _kuwoToken = token["kw_token=".Length..];
                        _kuwoTokenFetchedAt = _timeProvider.GetUtcNow();
                        break;
                    }
                }
            }

            return _kuwoToken;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return _kuwoToken;
        }
        finally
        {
            _kuwoTokenGate.Release();
        }
    }

    private async Task<JsonDocument?> GetJsonAsync(
        Uri uri,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var compatibility = GdStudioCircuitGuard.IsGdStudioHost(uri);
        // A native endpoint can be down even when the adapter succeeds via GD.
        // Keep the circuit local to the endpoint, without the song/query parameters.
        var endpoint = "http:" + uri.Host + uri.AbsolutePath;
        if (!compatibility && !double.IsFinite(_priority.Rank(endpoint))) return null;
        IDisposable? compatibilitySlot = null;
        if (compatibility)
        {
            if (GdDeferred(uri)) return null;
            compatibilitySlot = await _gdStudioGuard.AcquireSlotAsync(cancellationToken);
        }
        try
        {
            // All compatibility providers use the same host. Recheck after waiting
            // so an outage does not turn one song into a burst of identical failures.
            if (compatibility && GdDeferred(uri)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(compatibility ? TimeSpan.FromMilliseconds(2500) : RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            ApplyHeaders(request, headers);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                if (!compatibility && (int)response.StatusCode is 408 or 429 or >= 500)
                    _priority.Failed(endpoint);
                if (compatibility && response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    _gdStudioGuard.RecordRateLimit(uri, response.Headers.RetryAfter);
                }
                else if (compatibility && (int)response.StatusCode >= 500)
                {
                    _gdStudioGuard.RecordTransientFailure(uri);
                }
                else if (compatibility && response.StatusCode == HttpStatusCode.BadRequest
                    && await UnsupportedGdSourceAsync(response.Content, timeout.Token))
                {
                    lock (_cacheGate) _unsupportedGdSources[GdKey(uri)] = _timeProvider.GetUtcNow().AddMinutes(10);
                }
                StartupLog.Write(
                    $"online.providers.http.status: host={uri.Host}, path={uri.AbsolutePath}, status={(int)response.StatusCode}");
                return null;
            }

            if (!compatibility) _priority.Reset(endpoint);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var encoding = response.Content.Headers.ContentEncoding.LastOrDefault()?.ToLowerInvariant();
            if (encoding == "gzip")
            {
                await using var decoded = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false);
                return await JsonDocument.ParseAsync(decoded, cancellationToken: timeout.Token);
            }

            if (encoding == "deflate")
            {
                await using var decoded = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: false);
                return await JsonDocument.ParseAsync(decoded, cancellationToken: timeout.Token);
            }

            if (encoding == "br")
            {
                await using var decoded = new BrotliStream(stream, CompressionMode.Decompress, leaveOpen: false);
                return await JsonDocument.ParseAsync(decoded, cancellationToken: timeout.Token);
            }

            return await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            StartupLog.Write(
                $"online.providers.http.json: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            if (compatibility) _gdStudioGuard.RecordTransientFailure(uri);
            else _priority.Failed(endpoint);
            StartupLog.Write(
                $"online.providers.http.error: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
        finally
        {
            compatibilitySlot?.Dispose();
        }
    }

    private async Task<JsonDocument?> GetQqJsonAsync(
        Uri uri,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var endpoint = "http:" + uri.Host + uri.AbsolutePath;
        if (!double.IsFinite(_priority.Rank(endpoint)))
        {
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            ApplyHeaders(request, headers);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode is 408 or 429 or >= 500)
                {
                    _priority.Failed(endpoint);
                }

                StartupLog.Write(
                    $"online.providers.http.status: host={uri.Host}, path={uri.AbsolutePath}, status={(int)response.StatusCode}");
                return null;
            }

            _priority.Reset(endpoint);
            var payloadBytes = await ReadDecodedResponseBytesAsync(response, timeout.Token);
            var charset = response.Content.Headers.ContentType?.CharSet;
            return ParseQqJsonPayload(payloadBytes, charset);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            StartupLog.Write(
                $"online.providers.http.json: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            _priority.Failed(endpoint);
            StartupLog.Write(
                $"online.providers.http.error: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return null;
        }
    }

    private Task<PostJsonOutcome> PostFormJsonAsync(
        Uri uri,
        IReadOnlyDictionary<string, string> formFields,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken) =>
        SendPostJsonAsync(uri, () => new FormUrlEncodedContent(formFields), headers, cancellationToken);

    private Task<PostJsonOutcome> PostStringJsonAsync(
        Uri uri,
        string body,
        string mediaType,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken) =>
        SendPostJsonAsync(uri, () => new StringContent(body, Encoding.UTF8, mediaType), headers, cancellationToken);

    private async Task<PostJsonOutcome> SendPostJsonAsync(
        Uri uri,
        Func<HttpContent> createContent,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var endpoint = "http:" + uri.Host + uri.AbsolutePath;
        if (!double.IsFinite(_priority.Rank(endpoint)))
        {
            return new PostJsonOutcome(null, TransportOrServerError: false, CircuitOpen: true);
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(RequestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = createContent() };
            ApplyHeaders(request, headers);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var isServerOrThrottle = (int)response.StatusCode is 408 or 429 or >= 500;
                if (isServerOrThrottle)
                {
                    _priority.Failed(endpoint);
                }

                StartupLog.Write(
                    $"online.providers.http.status: host={uri.Host}, path={uri.AbsolutePath}, status={(int)response.StatusCode}");
                return new PostJsonOutcome(null, TransportOrServerError: isServerOrThrottle, CircuitOpen: false);
            }

            _priority.Reset(endpoint);
            var payloadBytes = await ReadDecodedResponseBytesAsync(response, timeout.Token);
            var charset = response.Content.Headers.ContentType?.CharSet;
            return new PostJsonOutcome(
                ParseQqJsonPayload(payloadBytes, charset),
                TransportOrServerError: false,
                CircuitOpen: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            StartupLog.Write(
                $"online.providers.http.json: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return new PostJsonOutcome(null, TransportOrServerError: false, CircuitOpen: false);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            _priority.Failed(endpoint);
            StartupLog.Write(
                $"online.providers.http.error: host={uri.Host}, path={uri.AbsolutePath}, {OnlineProviderLogSanitizer.Describe(exception)}");
            return new PostJsonOutcome(null, TransportOrServerError: true, CircuitOpen: false);
        }
    }

    private static async Task<byte[]> ReadDecodedResponseBytesAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var encoding = response.Content.Headers.ContentEncoding.LastOrDefault()?.ToLowerInvariant();
        Stream source = encoding switch
        {
            "gzip" => new GZipStream(stream, CompressionMode.Decompress, leaveOpen: false),
            "deflate" => new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: false),
            "br" => new BrotliStream(stream, CompressionMode.Decompress, leaveOpen: false),
            _ => stream
        };
        try
        {
            using var buffer = new MemoryStream();
            var chunk = System.Buffers.ArrayPool<byte>.Shared.Rent(16 * 1024);
            try
            {
                long total = 0;
                while (true)
                {
                    var read = await source.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
                    if (read == 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > MaximumJsonResponseBytes)
                    {
                        throw new InvalidDataException($"Provider JSON payload exceeded {MaximumJsonResponseBytes} bytes.");
                    }

                    buffer.Write(chunk, 0, read);
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(chunk);
            }

            return buffer.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(source, stream))
            {
                await source.DisposeAsync();
            }
        }
    }

    internal static JsonDocument? ParseQqJsonPayload(byte[] payloadBytes, string? charset = null)
    {
        if (payloadBytes.Length == 0)
        {
            return null;
        }

        var text = DecodeTextWithGb18030Fallback(payloadBytes, charset);
        var jsonText = StripOptionalJsonpWrapper(text);
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            return null;
        }

        return JsonDocument.Parse(jsonText);
    }

    internal static string DecodeTextWithGb18030Fallback(byte[] bytes, string? charset = null)
    {
        if (!string.IsNullOrWhiteSpace(charset)
            && (charset.Contains("gb18030", StringComparison.OrdinalIgnoreCase)
                || charset.Contains("gbk", StringComparison.OrdinalIgnoreCase)
                || charset.Contains("gb2312", StringComparison.OrdinalIgnoreCase)))
        {
            return Gb18030Encoding.Value.GetString(bytes);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Gb18030Encoding.Value.GetString(bytes);
        }
    }

    internal static string StripOptionalJsonpWrapper(string raw)
    {
        var trimmed = raw.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0 || trimmed[0] is '{' or '[')
        {
            return trimmed;
        }

        var openParen = trimmed.IndexOf('(');
        var closeParen = trimmed.LastIndexOf(')');
        if (openParen > 0 && closeParen > openParen)
        {
            var prefix = trimmed[..openParen].Trim();
            if (prefix.Length > 0 && prefix.All(static ch => char.IsLetterOrDigit(ch) || ch is '_' or '$' or '.'))
            {
                var inner = trimmed[(openParen + 1)..closeParen].Trim();
                if (inner.Length > 0 && inner[0] is '{' or '[')
                {
                    return inner;
                }
            }
        }

        return trimmed;
    }

    private void RecordQqMediaMid(string songMid, string? mediaMid)
    {
        if (string.IsNullOrWhiteSpace(songMid) || string.IsNullOrWhiteSpace(mediaMid))
        {
            return;
        }

        lock (_cacheGate)
        {
            if (_qqMediaMidBySongMid.Count >= MaximumQqMediaMidEntries
                && !_qqMediaMidBySongMid.ContainsKey(songMid))
            {
                _qqMediaMidBySongMid.Clear();
            }

            _qqMediaMidBySongMid[songMid.Trim()] = mediaMid.Trim();
        }
    }

    private string? TryGetQqMediaMid(string songMid)
    {
        lock (_cacheGate)
        {
            return _qqMediaMidBySongMid.GetValueOrDefault(songMid);
        }
    }

    private static async Task<bool> UnsupportedGdSourceAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength is > 4096) return false;
        await using var stream = await content.ReadAsStreamAsync(token);
        var buffer = new byte[4096];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, count)
            .Contains("`source` is not supported", StringComparison.OrdinalIgnoreCase);
    }

    private static string GdKey(Uri uri) => string.Join('&', uri.Query.TrimStart('?').Split('&')
        .Where(item => item.StartsWith("types=") || item.StartsWith("source=")));

    private bool GdDeferred(Uri uri)
    {
        if (_gdStudioGuard.IsDeferred(uri)) return true;
        var now = _timeProvider.GetUtcNow();
        lock (_cacheGate) return _unsupportedGdSources.GetValueOrDefault(GdKey(uri)) > now;
    }

    private Uri CreateTaiheUri(string path, IReadOnlyDictionary<string, string> parameters)
    {
        var signed = new Dictionary<string, string>(parameters, StringComparer.Ordinal)
        {
            ["timestamp"] = _timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(),
            ["appid"] = TaiheAppId
        };
        var canonical = BuildQuery(signed);
        var signSource = Uri.UnescapeDataString(canonical) + TaiheSignSalt;
        signed["sign"] = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(signSource))).ToLowerInvariant();
        return new Uri($"https://music.taihe.com/v1{path}?{BuildQuery(signed)}");
    }

    private static string BuildQuery(IReadOnlyDictionary<string, string> values)
    {
        return string.Join(
            '&',
            values.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => $"{Uri.EscapeDataString(entry.Key)}={Uri.EscapeDataString(entry.Value)}"));
    }

    private static OnlineProviderTrackModel? ParseNeteaseTrack(JsonElement item)
    {
        var id = ReadString(item, "id");
        var title = ReadString(item, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artist = ReadArtistNames(item, "ar");
        if (artist.Length == 0)
        {
            artist = ReadArtistNames(item, "artists");
        }

        var album = string.Empty;
        string? cover = null;
        IReadOnlyList<string>? albumAliases = null;
        if ((item.TryGetProperty("al", out var albumElement)
                || item.TryGetProperty("album", out albumElement))
            && albumElement.ValueKind == JsonValueKind.Object)
        {
            album = ReadString(albumElement, "name") ?? string.Empty;
            cover = NormalizeUrl(ReadString(albumElement, "picUrl"));
            albumAliases = ReadAliases(albumElement, "tns", "alias");
        }

        var titleAliases = ReadAliases(item, "tns", "alia");
        var artistAliases = ReadArtistAliases(item);

        var durationMs = ReadDouble(item, "dt");
        if (durationMs <= 0)
        {
            durationMs = ReadDouble(item, "duration");
        }

        return new OnlineProviderTrackModel(
            "netease",
            id,
            CleanText(title),
            CleanText(artist),
            CleanText(album),
            durationMs / 1000d,
            UpgradeCoverUrl(cover),
            Genre: ReadString(item, "genre"),
            TitleAliases: titleAliases,
            ArtistAliases: artistAliases,
            AlbumAliases: albumAliases);
    }

    private static OnlineProviderTrackModel? ParseKuwoTrack(JsonElement item)
    {
        var id = ReadString(item, "rid");
        var title = ReadString(item, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var cover = NormalizeUrl(ReadString(item, "pic")
            ?? ReadString(item, "pic120")
            ?? ReadString(item, "albumpic")
            ?? ReadString(item, "albumPic"));
        if (cover is not null)
        {
            cover = UpgradeCoverUrl(cover.Replace("{size}", "500", StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            var albumId = ReadString(item, "albumid") ?? ReadString(item, "albumId");
            if (!string.IsNullOrWhiteSpace(albumId))
            {
                cover = $"https://img4.kuwo.cn/star/albumcover/500/{Uri.EscapeDataString(albumId)}.jpg";
            }
        }

        return new OnlineProviderTrackModel(
            "kuwo",
            id,
            CleanText(title),
            CleanText(ReadString(item, "artist") ?? string.Empty),
            CleanText(ReadString(item, "album") ?? string.Empty),
            ReadDouble(item, "duration"),
            cover);
    }

    private static OnlineProviderTrackModel? ParseMiguTrack(JsonElement item)
    {
        var id = ReadString(item, "copyrightId") ?? ReadString(item, "id");
        var title = ReadString(item, "songName") ?? ReadString(item, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artist = ReadString(item, "singerName") ?? ReadString(item, "artist") ?? string.Empty;
        if (artist.Length == 0)
        {
            artist = ReadArtistNames(item, "singerList");
        }

        return new OnlineProviderTrackModel(
            "migu",
            id,
            CleanText(title),
            CleanText(artist),
            CleanText(ReadString(item, "albumName") ?? ReadString(item, "album") ?? string.Empty),
            ParseDuration(ReadString(item, "duration")),
            ReadMiguCover(item));
    }

    private static string? ReadMiguCover(JsonElement item)
    {
        // The PC API serves img3/2/1 at decreasing sizes on a separate image host.
        // Retain the large source for the player. Search rows downsample it on decode.
        foreach (var field in new[] { "cover", "picUrl", "img3", "img2", "img1" })
        {
            var url = NormalizeUrl(ReadString(item, field));
            if (url is null) continue;
            if (url.StartsWith("/data/", StringComparison.Ordinal) || url.StartsWith("data/", StringComparison.Ordinal))
                url = "https://d.musicapp.migu.cn/" + url.TrimStart('/');
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                return ArtworkUrlNormalizer.UpgradeToHd(uri.AbsoluteUri);
        }

        return null;
    }

    private static OnlineProviderTrackModel? ParseQqSmartboxTrack(JsonElement item)
    {
        var id = ReadString(item, "mid");
        var title = ReadString(item, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var albumMid = ReadString(item, "album_mid")
            ?? ReadString(item, "albummid")
            ?? ReadString(item, "albumMid");
        var cover = BuildQqCover(albumMid);
        return new OnlineProviderTrackModel(
            "qq",
            id,
            CleanText(title),
            CleanText(ReadString(item, "singer") ?? string.Empty),
            CleanText(ReadString(item, "albumname") ?? ReadString(item, "album") ?? string.Empty),
            ReadDouble(item, "interval"),
            cover);
    }

    private OnlineProviderTrackModel? ParseQqTrack(JsonElement item)
    {
        var id = ReadString(item, "mid") ?? ReadString(item, "songmid");
        var title = ReadString(item, "title") ?? ReadString(item, "name") ?? ReadString(item, "songname");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artist = ReadArtistNames(item, "singer");
        var album = string.Empty;
        string? cover = null;
        if (item.TryGetProperty("album", out var rawAlbum) && rawAlbum.ValueKind == JsonValueKind.Object)
        {
            album = ReadString(rawAlbum, "name") ?? string.Empty;
            cover = UpgradeCoverUrl(ReadString(rawAlbum, "picUrl"));
            if (cover is null)
            {
                var albumMid = ReadString(rawAlbum, "mid");
                if (!string.IsNullOrWhiteSpace(albumMid))
                {
                    cover = BuildQqCover(albumMid);
                }
            }
        }
        else
        {
            album = ReadString(item, "albumname") ?? string.Empty;
            var legacyAlbumMid = ReadString(item, "albummid") ?? ReadString(item, "album_mid");
            if (!string.IsNullOrWhiteSpace(legacyAlbumMid))
            {
                cover = BuildQqCover(legacyAlbumMid);
            }
        }

        string? mediaMid = null;
        if (item.TryGetProperty("file", out var fileElement) && fileElement.ValueKind == JsonValueKind.Object)
        {
            mediaMid = ReadString(fileElement, "media_mid");
        }

        mediaMid ??= ReadString(item, "media_mid") ?? ReadString(item, "strMediaMid");
        RecordQqMediaMid(id, mediaMid);

        return new OnlineProviderTrackModel(
            "qq",
            id,
            CleanText(title),
            CleanText(artist),
            CleanText(album),
            ReadDouble(item, "interval"),
            cover);
    }

    private static string? BuildQqCover(string? albumMid)
    {
        return string.IsNullOrWhiteSpace(albumMid)
            ? null
            : ArtworkUrlNormalizer.UpgradeToHd(
                $"https://y.gtimg.cn/music/photo_new/T002R500x500M000{Uri.EscapeDataString(albumMid)}.jpg");
    }

    private static OnlineProviderTrackModel? ParseKugouTrack(JsonElement item)
    {
        var id = ReadString(item, "hash");
        var title = ReadString(item, "songname") ?? ReadString(item, "filename");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        return new OnlineProviderTrackModel(
            "kugou",
            id,
            CleanText(title),
            CleanText(ReadString(item, "singername") ?? string.Empty),
            CleanText(ReadString(item, "album_name") ?? ReadString(item, "albumName") ?? string.Empty),
            ReadDouble(item, "duration"),
            UpgradeCoverUrl(ReadString(item, "imgUrl")));
    }

    private static OnlineProviderTrackModel? ParseKugouCurrentTrack(JsonElement item)
    {
        var id = ReadString(item, "FileHash") ?? ReadString(item, "HQFileHash");
        var title = ReadString(item, "SongName") ?? ReadString(item, "FileName");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var cover = UpgradeCoverUrl(ReadString(item, "Image"));
        if (cover is not null)
        {
            cover = cover.Replace("{size}", "480", StringComparison.OrdinalIgnoreCase);
        }

        return new OnlineProviderTrackModel(
            "kugou",
            id,
            CleanText(title),
            CleanText(ReadString(item, "SingerName") ?? string.Empty),
            CleanText(ReadString(item, "AlbumName") ?? string.Empty),
            ReadDouble(item, "Duration"),
            cover);
    }

    private static OnlineProviderTrackModel? ParseTaiheTrack(JsonElement item)
    {
        var id = ReadString(item, "TSID")
            ?? ReadString(item, "id")
            ?? ReadString(item, "assetId");
        var title = ReadString(item, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        return new OnlineProviderTrackModel(
            "taihe",
            id,
            CleanText(title),
            CleanText(ReadArtistNames(item, "artist")),
            CleanText(ReadString(item, "albumTitle")
                ?? ReadString(item, "album")
                ?? ReadString(item, "albumName")
                ?? string.Empty),
            ReadDouble(item, "duration"),
            UpgradeCoverUrl(ReadString(item, "pic")));
    }

    private static IEnumerable<JsonElement> EnumerateTaiheTracks(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var track in EnumerateTaiheTracks(item))
                {
                    yield return track;
                }
            }

            yield break;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        if (element.TryGetProperty("data", out var data))
        {
            foreach (var track in EnumerateTaiheTracks(data))
            {
                yield return track;
            }

            yield break;
        }

        if (element.TryGetProperty("typeTrack", out var list))
        {
            foreach (var track in EnumerateTaiheTracks(list))
            {
                yield return track;
            }

            yield break;
        }

        yield return element;
    }

    private static bool TryGetTaiheTrackLink(JsonElement element, out JsonElement data)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (!string.IsNullOrWhiteSpace(ReadString(element, "path")))
            {
                data = element;
                return true;
            }

            if (element.TryGetProperty("data", out var nested)
                && TryGetTaiheTrackLink(nested, out data))
            {
                return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (TryGetTaiheTrackLink(item, out data))
                {
                    return true;
                }
            }
        }

        data = default;
        return false;
    }

    private static int ScoreCandidate(TrackModel requested, OnlineProviderTrackModel candidate)
    {
        var requestedTitle = CanonicalTitleKey(requested.Title);
        var requestedArtist = PrimaryArtistKey(requested.Artist);
        var candidateTitle = CanonicalTitleKey(candidate.Title);
        var candidateArtist = PrimaryArtistKey(candidate.Artist);
        if (requestedTitle.Length == 0
            || requestedArtist.Length == 0
            || requestedTitle != candidateTitle
            || requestedArtist != candidateArtist)
        {
            return int.MinValue / 2;
        }

        var requestedVariants = VariantKinds(requested.Title);
        var candidateVariants = VariantKinds(candidate.Title);
        if (!candidateVariants.SetEquals(requestedVariants)
            || !MatchesMix(requested.Title, requested.Album, candidate.Title, candidate.Album))
        {
            return int.MinValue / 2;
        }

        var score = MatchScore(requestedTitle, candidateTitle, 56, 26)
            + MatchScore(requestedArtist, candidateArtist, 32, 14);
        if (requested.DurationSeconds > 0 && candidate.DurationSeconds > 0)
        {
            var difference = Math.Abs(requested.DurationSeconds - candidate.DurationSeconds);
            if (difference > 8)
            {
                return int.MinValue / 2;
            }

            score += difference switch
            {
                <= 3 => 14,
                _ => 8
            };
        }

        return score;
    }

    internal static bool MatchesMix(string title, string album, string otherTitle, string otherAlbum)
    {
        // Two remixes by different DJs are not interchangeable either.
        if (AlternateMixPattern.IsMatch(title) || AlternateMixPattern.IsMatch(otherTitle))
            return SameLabel(title, otherTitle);
        return (!AlternateMixPattern.IsMatch(album) && !AlternateMixPattern.IsMatch(otherAlbum))
            || SameLabel(album, otherAlbum);

        static bool SameLabel(string a, string b) => string.Equals(
            NonAlphaNumericPattern.Replace(a, string.Empty), NonAlphaNumericPattern.Replace(b, string.Empty),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string PrimaryArtistKey(string artist)
    {
        var primary = Regex.Split(
                artist,
                @"\s*(?:,|&|/|\+|\bx\b|\bwith\b|\bfeat\.?\b|\bft\.?\b)\s*",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .FirstOrDefault() ?? artist;
        return NormalizeText(primary);
    }

    private static string CanonicalTitleKey(string title)
    {
        var value = CollaborationSuffixPattern.Replace(title, string.Empty);
        value = VariantPattern.Replace(value, " ");
        value = BracketPattern.Replace(value, " ");
        return NormalizeText(value);
    }

    private static HashSet<string> VariantKinds(string title)
    {
        return VariantPattern.Matches(title)
            .Select(match => NormalizeVariantKind(match.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string NormalizeVariantKind(string value)
    {
        return value.Contains("remaster", StringComparison.OrdinalIgnoreCase)
            ? "remaster"
            : NormalizeText(value);
    }

    private static int MatchScore(string expected, string actual, int exact, int partial)
    {
        if (expected.Length == 0 || actual.Length == 0)
        {
            return 0;
        }

        if (expected.Equals(actual, StringComparison.Ordinal))
        {
            return exact;
        }

        return expected.Contains(actual, StringComparison.Ordinal)
            || actual.Contains(expected, StringComparison.Ordinal)
            ? partial
            : 0;
    }

    private static string NormalizeText(string input)
    {
        var value = BracketPattern.Replace(input.ToLowerInvariant(), string.Empty);
        value = FeaturePattern.Replace(value, string.Empty);
        return NonAlphaNumericPattern.Replace(value, string.Empty);
    }

    private static string NormalizeSearchQuery(string query)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        return trimmed
            .Replace('\u2019', '\'')
            .Replace('\u2018', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"');
    }

    private static string CleanText(string value)
    {
        return WebUtility.HtmlDecode(value).Trim();
    }

    private static IReadOnlyList<string>? ReadAliases(JsonElement element, params string[] properties)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        List<string>? aliases = null;
        HashSet<string>? seen = null;
        foreach (var property in properties)
        {
            AppendStringArrayAliases(element, property, ref aliases, ref seen);
        }

        return aliases is { Count: > 0 } ? aliases : null;
    }

    private static IReadOnlyList<string>? ReadArtistAliases(JsonElement item)
    {
        List<string>? aliases = null;
        HashSet<string>? seen = null;
        foreach (var arrayProperty in new[] { "ar", "artists" })
        {
            if (!item.TryGetProperty(arrayProperty, out var artists) || artists.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var artist in artists.EnumerateArray())
            {
                if (artist.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                AppendStringArrayAliases(artist, "tns", ref aliases, ref seen);
                AppendStringArrayAliases(artist, "alias", ref aliases, ref seen);
            }

            if (aliases is { Count: > 0 })
            {
                break;
            }
        }

        return aliases is { Count: > 0 } ? aliases : null;
    }

    private static void AppendStringArrayAliases(
        JsonElement obj,
        string property,
        ref List<string>? aliases,
        ref HashSet<string>? seen)
    {
        if (!obj.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = CleanText(entry.GetString() ?? string.Empty);
            if (text.Length == 0)
            {
                continue;
            }

            seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (seen.Add(text))
            {
                aliases ??= new List<string>();
                aliases.Add(text);
            }
        }
    }

    private static string ReadArtistNames(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var artists)
            || artists.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join(", ", artists.EnumerateArray()
            .Select(artist => ReadString(artist, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name)));
    }

    private static string ReadStringArray(JsonElement item, string property)
    {
        if (!item.TryGetProperty(property, out var values)
            || values.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join(", ", values.EnumerateArray()
            .Where(value => value.ValueKind == JsonValueKind.String)
            .Select(value => value.GetString()?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static double ReadDouble(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), out var number) => number,
            _ => 0
        };
    }

    private static bool? ReadBool(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    private static double ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var parts = value.Split(':');
        if (parts.Length == 2
            && double.TryParse(parts[0], out var minutes)
            && double.TryParse(parts[1], out var seconds))
        {
            return (minutes * 60) + seconds;
        }

        return double.TryParse(value, out var parsed) ? parsed : 0;
    }

    private static string AudiusStreamUrl(string trackId)
    {
        return $"https://api.audius.co/v1/tracks/{Uri.EscapeDataString(trackId)}/stream";
    }

    private static string? NormalizeUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return $"https:{trimmed}";
        }

        return trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            ? $"https://{trimmed[7..]}"
            : trimmed;
    }

    private static string? UpgradeCoverUrl(string? value)
    {
        var url = NormalizeUrl(value);
        return url is null ? null : ArtworkUrlNormalizer.UpgradeToHd(url);
    }

    private static bool IsDirectPlayableUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp
                || uri.Scheme == Uri.UriSchemeHttps
                || uri.Scheme == Uri.UriSchemeFile);
    }

    private static IReadOnlyDictionary<string, string> PlaybackHeaders(string provider)
    {
        var referer = NormalizeProvider(provider) switch
        {
            "netease" => "https://music.163.com/",
            "kuwo" => "https://www.kuwo.cn/",
            "migu" => "https://m.music.migu.cn/",
            "qq" => "https://y.qq.com/",
            "kugou" => "https://m.kugou.com/",
            "taihe" => "https://music.taihe.com/",
            _ => string.Empty
        };
        return referer.Length == 0
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["Referer"] = referer };
    }

    private static IReadOnlyDictionary<string, string> Headers(string referer)
    {
        return new Dictionary<string, string>
        {
            ["User-Agent"] = "Mozilla/5.0 PrismWave/1.0.0",
            ["Referer"] = referer,
            ["Accept"] = "application/json"
        };
    }

    private static IReadOnlyDictionary<string, string> AddHeaders(
        IReadOnlyDictionary<string, string> source,
        params (string Key, string Value)[] values)
    {
        var result = new Dictionary<string, string>(source, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            result[key] = value;
        }

        return result;
    }

    private static void ApplyHeaders(
        HttpRequestMessage request,
        IReadOnlyDictionary<string, string> headers)
    {
        foreach (var (key, value) in headers)
        {
            if (key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.UserAgent.ParseAdd(value);
            }
            else if (key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Referrer = new Uri(value);
            }
            else if (key.Equals("Accept", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Accept.ParseAdd(value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(key, value);
            }
        }
    }

    private bool TryGetCachedResolution(string key, out OnlinePlaybackResolution? resolution)
    {
        lock (_cacheGate)
        {
            if (_resolutionCache.TryGetValue(key, out var cached))
            {
                if (cached.ExpiresAt > _timeProvider.GetUtcNow())
                {
                    resolution = cached.Resolution;
                    return true;
                }

                _resolutionCache.Remove(key);
            }
        }

        resolution = null;
        return false;
    }

    private void StoreResolution(string key, OnlinePlaybackResolution? resolution)
    {
        if (resolution is null)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var expiresAt = MinExpiration(now + ResolutionLifetime, resolution.ExpiresAt - ExpirationSafetyMargin);
        if (expiresAt <= now)
        {
            return;
        }

        lock (_cacheGate)
        {
            _resolutionCache[key] = new CachedResolution(
                resolution,
                expiresAt);
            TrimCaches(now);
        }
    }

    private static DateTimeOffset MinExpiration(DateTimeOffset maximum, DateTimeOffset? providerExpiration)
    {
        return providerExpiration is { } expiration && expiration < maximum ? expiration : maximum;
    }

    private bool TryGetCachedSearch(string key, out IReadOnlyList<OnlineProviderTrackModel> results)
    {
        lock (_cacheGate)
        {
            if (_searchCache.TryGetValue(key, out var cached))
            {
                if (cached.ExpiresAt > _timeProvider.GetUtcNow())
                {
                    results = cached.Results;
                    return true;
                }

                _searchCache.Remove(key);
            }
        }

        results = Array.Empty<OnlineProviderTrackModel>();
        return false;
    }

    private void StoreSearch(string key, IReadOnlyList<OnlineProviderTrackModel> results)
    {
        lock (_cacheGate)
        {
            var now = _timeProvider.GetUtcNow();
            _searchCache[key] = new CachedSearch(results.ToArray(), now + (results.Count == 0 ? TimeSpan.FromSeconds(5) : SearchLifetime));
            TrimCaches(now);
        }
    }

    // Called under _cacheGate. Previously, expired keys were removed only when queried
    // again, so a long session with unique searches retained every result indefinitely.
    private void TrimCaches(DateTimeOffset now)
    {
        foreach (var key in _searchCache.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
            _searchCache.Remove(key);
        foreach (var key in _resolutionCache.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
            _resolutionCache.Remove(key);
        while (_searchCache.Count > MaximumSearchEntries)
            _searchCache.Remove(_searchCache.MinBy(pair => pair.Value.ExpiresAt).Key);
        while (_resolutionCache.Count > MaximumResolutionEntries)
            _resolutionCache.Remove(_resolutionCache.MinBy(pair => pair.Value.ExpiresAt).Key);
    }

    private void InvalidateSearchCacheForQuery(string query)
    {
        var suffix = $":{NormalizeSearchQuery(query)}";
        lock (_cacheGate)
        {
            foreach (var key in _searchCache.Keys
                         .Where(key => key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                _searchCache.Remove(key);
            }
        }
    }

    private async Task<AccountResolutionResult> ResolveNeteaseAccountAsync(
        OnlineProviderResolveContext context,
        CancellationToken cancellationToken)
    {
        if (context.Session is null)
        {
            return new AccountResolutionResult(null, AuthenticationFailed: false);
        }

        foreach (var (quality, bitrate) in QualityLevels(context.QualityPreference)
                     .Select(level => (level, level switch
                     {
                         OnlineQualityPreference.Lossless => 999000,
                         OnlineQualityPreference.High => 320000,
                         _ => 128000
                     })))
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://interface.music.163.com/api/song/enhance/player/url")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["ids"] = $"[{context.ProviderTrackId}]",
                    ["br"] = bitrate.ToString(System.Globalization.CultureInfo.InvariantCulture)
                })
            };
            ApplyHeaders(
                request,
                AddHeaders(
                    NeteaseHeaders,
                    ("Cookie", $"{context.Session.CookieHeader}; {NeteasePcCookie}")));
            var response = await SendAccountJsonAsync(request, cancellationToken);
            using var document = response.Document;
            if (response.AuthenticationFailed || document is null)
            {
                return new AccountResolutionResult(null, response.AuthenticationFailed);
            }

            var rootCode = (int)ReadDouble(document.RootElement, "code");
            if (IsAuthenticationCode(rootCode))
            {
                return new AccountResolutionResult(null, AuthenticationFailed: true);
            }

            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var item = data.EnumerateArray().FirstOrDefault();
            var itemCode = (int)ReadDouble(item, "code");
            if (IsAuthenticationCode(itemCode))
            {
                return new AccountResolutionResult(null, AuthenticationFailed: true);
            }

            if (IsNeteaseTrialClip(item, context.DurationSeconds))
            {
                StartupLog.Write($"online.providers.trial-rejected: provider=netease, account=true, id={context.ProviderTrackId}");
                continue;
            }

            var url = NormalizeUrl(ReadString(item, "url"));
            if (!IsDirectPlayableUrl(url))
            {
                continue;
            }

            var actualBitrate = (int)ReadDouble(item, "br");
            var actualQuality = actualBitrate >= 900000
                || string.Equals(ReadString(item, "type"), "flac", StringComparison.OrdinalIgnoreCase)
                    ? OnlineQualityPreference.Lossless
                    : actualBitrate >= 256000
                        ? OnlineQualityPreference.High
                        : OnlineQualityPreference.Standard;
            var expiresIn = ReadDouble(item, "expi");
            var expiresAt = expiresIn > 0
                ? _timeProvider.GetUtcNow() + TimeSpan.FromSeconds(expiresIn)
                : _timeProvider.GetUtcNow() + ResolutionLifetime;
            return new AccountResolutionResult(
                new OnlinePlaybackResolution(
                    url!,
                    "netease",
                    context.ProviderTrackId,
                    AuthenticatedPlaybackHeaders("netease", context.Session),
                    context.CoverUrl,
                    context.DurationSeconds,
                    Quality: actualQuality,
                    ExpiresAt: expiresAt,
                    IsAuthenticatedSource: true,
                    AccountSessionRevision: context.Session.SessionRevision),
                AuthenticationFailed: false);
        }

        return new AccountResolutionResult(null, AuthenticationFailed: false);
    }

    private async Task<AccountResolutionResult> ResolveQqAccountAsync(
        OnlineProviderResolveContext context,
        CancellationToken cancellationToken)
    {
        if (context.Session is null
            || !context.Session.Cookies.TryGetValue("uin", out var uin)
            || string.IsNullOrWhiteSpace(uin))
        {
            return new AccountResolutionResult(null, AuthenticationFailed: false);
        }

        foreach (var quality in QualityLevels(context.QualityPreference))
        {
            var filename = quality switch
            {
                OnlineQualityPreference.Lossless => $"F000{context.ProviderTrackId}{context.ProviderTrackId}.flac",
                OnlineQualityPreference.High => $"M800{context.ProviderTrackId}{context.ProviderTrackId}.mp3",
                _ => $"M500{context.ProviderTrackId}{context.ProviderTrackId}.mp3"
            };
            var keyst = context.Session.Cookies.GetValueOrDefault("qm_keyst")
                ?? context.Session.Cookies.GetValueOrDefault("qqmusic_key")
                ?? string.Empty;
            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["comm"] = new Dictionary<string, object>
                {
                    ["ct"] = 24,
                    ["cv"] = 0,
                    ["platform"] = "yqq",
                    ["uin"] = uin,
                    ["authst"] = keyst
                },
                ["req_0"] = new Dictionary<string, object>
                {
                    ["module"] = "vkey.GetVkeyServer",
                    ["method"] = "CgiGetVkey",
                    ["param"] = new Dictionary<string, object>
                    {
                        ["guid"] = "0",
                        ["songmid"] = new[] { context.ProviderTrackId },
                        ["songtype"] = new[] { 0 },
                        ["filename"] = new[] { filename },
                        ["uin"] = uin,
                        ["loginflag"] = 1,
                        ["platform"] = "20"
                    }
                }
            });
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://u.y.qq.com/cgi-bin/musicu.fcg")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            ApplyHeaders(request, AddHeaders(QqHeaders, ("Cookie", context.Session.CookieHeader)));
            var response = await SendAccountJsonAsync(request, cancellationToken);
            using var document = response.Document;
            if (response.AuthenticationFailed || document is null)
            {
                return new AccountResolutionResult(null, response.AuthenticationFailed);
            }

            var rootCode = (int)ReadDouble(document.RootElement, "code");
            if (!document.RootElement.TryGetProperty("req_0", out var requestResult))
            {
                if (IsAuthenticationCode(rootCode))
                {
                    return new AccountResolutionResult(null, AuthenticationFailed: true);
                }

                continue;
            }

            var requestCode = (int)ReadDouble(requestResult, "code");
            if (IsAuthenticationCode(rootCode) || IsAuthenticationCode(requestCode))
            {
                return new AccountResolutionResult(null, AuthenticationFailed: true);
            }

            if (!requestResult.TryGetProperty("data", out var data)
                || !data.TryGetProperty("midurlinfo", out var entries)
                || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var entry = entries.EnumerateArray().FirstOrDefault();
            var purl = ReadString(entry, "purl");
            if (string.IsNullOrWhiteSpace(purl))
            {
                continue;
            }

            var baseUrl = data.TryGetProperty("sip", out var sip)
                && sip.ValueKind == JsonValueKind.Array
                ? sip.EnumerateArray().Select(static item => item.GetString()).FirstOrDefault(IsDirectPlayableUrl)
                : null;
            var url = IsDirectPlayableUrl(purl)
                ? purl
                : string.IsNullOrWhiteSpace(baseUrl)
                    ? null
                    : $"{baseUrl.TrimEnd('/')}/{purl.TrimStart('/')}";
            if (!IsDirectPlayableUrl(url))
            {
                continue;
            }

            var actualFilename = ReadString(entry, "filename") ?? filename;
            var actualQuality = actualFilename.StartsWith("F000", StringComparison.OrdinalIgnoreCase)
                ? OnlineQualityPreference.Lossless
                : actualFilename.StartsWith("M800", StringComparison.OrdinalIgnoreCase)
                    ? OnlineQualityPreference.High
                    : OnlineQualityPreference.Standard;

            return new AccountResolutionResult(
                new OnlinePlaybackResolution(
                    url!,
                    "qq",
                    context.ProviderTrackId,
                    AuthenticatedPlaybackHeaders("qq", context.Session),
                    context.CoverUrl,
                    context.DurationSeconds,
                    Quality: actualQuality,
                    ExpiresAt: _timeProvider.GetUtcNow() + ResolutionLifetime,
                    IsAuthenticatedSource: true,
                    AccountSessionRevision: context.Session.SessionRevision),
                AuthenticationFailed: false);
        }

        return new AccountResolutionResult(null, AuthenticationFailed: false);
    }

    private async Task<AccountJsonResponse> SendAccountJsonAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new AccountJsonResponse(null, AuthenticationFailed: true);
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return new AccountJsonResponse(
            await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token),
            AuthenticationFailed: false);
    }

    private static IReadOnlyList<OnlineQualityPreference> QualityLevels(OnlineQualityPreference preference) =>
        preference switch
        {
            OnlineQualityPreference.Lossless =>
                [OnlineQualityPreference.Lossless, OnlineQualityPreference.High, OnlineQualityPreference.Standard],
            OnlineQualityPreference.High =>
                [OnlineQualityPreference.High, OnlineQualityPreference.Standard],
            _ => [OnlineQualityPreference.Standard]
        };

    private static bool IsAuthenticationCode(int code) =>
        code is 301 or 302 or 1000 or 1001 or 2000 or 2001 or 4000 or -460;

    private static IReadOnlyDictionary<string, string> AuthenticatedPlaybackHeaders(
        string provider,
        OnlineProviderSession session) =>
        AddHeaders(PlaybackHeaders(provider), ("Cookie", session.CookieHeader));

    private sealed record CachedResolution(
        OnlinePlaybackResolution? Resolution,
        DateTimeOffset ExpiresAt);

    private sealed record CachedSearch(
        IReadOnlyList<OnlineProviderTrackModel> Results,
        DateTimeOffset ExpiresAt);

    private sealed record AccountResolutionResult(
        OnlinePlaybackResolution? Resolution,
        bool AuthenticationFailed);

    private sealed record AccountJsonResponse(
        JsonDocument? Document,
        bool AuthenticationFailed);

    private sealed record PostJsonOutcome(
        JsonDocument? Document,
        bool TransportOrServerError,
        bool CircuitOpen);

    private sealed class CandidateAttemptBudget
    {
        private readonly object _gate = new();
        private readonly HashSet<string> _attempted;
        public CandidateAttemptBudget(HashSet<string> attempted)
        {
            _attempted = attempted;
        }

        public bool TryAcquire(
            OnlineProviderTrackModel candidate,
            CancellationToken cancellationToken)
        {
            var key = CandidateKey(candidate);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                // Each provider already has at most two candidates and a
                // four-second timeout, inside the shared twelve-second race budget.
                // A global three-candidate cap let fast unavailable providers consume
                // every slot before a slower, healthy provider finished its search.
                return _attempted.Add(key);
            }
        }
    }

}
