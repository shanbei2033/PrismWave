using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.ViewModels.Hits;

public sealed partial class HitsStatusViewModel
{
    private void CancelFallback()
    {
        var source = _fallback;
        _fallback = null;
        source?.Cancel();
        source?.Dispose();
    }

    private async Task TryFallbackAsync(HitsScheduleItemModel item, CancellationToken token)
    {
        try
        {
            if (!HasSessionError)
                await Task.Delay(900, token);

            // Keep the original stream opening while the domestic providers look
            // for the exact recording. A search miss must never stop that stream.
            var pending = new List<Task<OnlinePlaybackResolution?>>
            {
                MatchAsync("netease", item.Track, token),
                MatchAsync("migu", item.Track, token)
            };
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending);
                pending.Remove(completed);
                var result = await completed;
                if (token.IsCancellationRequested || !IsSessionActive || IsPaused ||
                    CurrentTrack != item || !item.Contains(DateTimeOffset.UtcNow) ||
                    (!_playbackSession.IsLoading && !HasSessionError))
                    return;
                if (result is null) continue;

                var offset = (DateTimeOffset.UtcNow - item.StartAt).TotalSeconds;
                CancelFallback();
                SetPendingSeek(item.Track.Id, offset);
                _playbackSession.PlayLive(OnlinePlaybackTrack.ApplyResolution(item.Track, result), offset);
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.fallback.failed: {ex.GetType().Name}");
        }
        finally
        {
            if (_fallback?.Token == token) CancelFallback();
        }
    }

    private async Task<OnlinePlaybackResolution?> MatchAsync(string provider, TrackModel track, CancellationToken token)
    {
        try
        {
            var matches = await _providers!.SearchProviderAsync($"{track.Title} {track.Artist}", provider, token);
            var match = matches.FirstOrDefault(candidate =>
                candidate.Title.Trim().Equals(track.Title.Trim(), StringComparison.OrdinalIgnoreCase) &&
                candidate.Artist.Trim().Equals(track.Artist.Trim(), StringComparison.OrdinalIgnoreCase) &&
                track.DurationSeconds > 0 && candidate.DurationSeconds > 0 &&
                Math.Abs(candidate.DurationSeconds - track.DurationSeconds) <= 2);
            if (match is null) return null;
            var resolved = await _providers.ResolveAsync(provider, match.ProviderTrackId,
                match.CoverUrl, match.DurationSeconds, token);
            return resolved is not null && (resolved.DurationSeconds == 0 ||
                Math.Abs(resolved.DurationSeconds - track.DurationSeconds) <= 2) ? resolved : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            StartupLog.Write($"hits.match.failed: {provider}, {ex.GetType().Name}");
            return null;
        }
    }
}
