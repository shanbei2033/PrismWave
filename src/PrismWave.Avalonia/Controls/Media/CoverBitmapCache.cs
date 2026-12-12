using Avalonia.Media.Imaging;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>
/// Shared decoded-cover LRU: bounded bytes and entry count, with four background workers.
/// Eviction releases only the cache reference; controls/render operations may still use a bitmap.
/// Unobserved bitmaps are finalized by Avalonia, never disposed while another image uses them.
/// </summary>
public static class CoverBitmapCache
{
    private const long MaxBytes = 32L * 1024 * 1024;
    private const int MaxEntries = 512;
    private static readonly SemaphoreSlim LoadSlots = new(4, 4);

    private sealed class Entry(string key, Bitmap bitmap, long bytes)
    {
        public readonly string Key = key;
        public readonly Bitmap Bitmap = bitmap;
        public readonly long Bytes = bytes;
    }

    private sealed class LoadRequest
    {
        internal readonly TaskCompletionSource<Bitmap?> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource QueuedCancellation = new();
        internal int Waiters;
        internal bool Persistent;
        internal bool Started;
        internal bool Finished;
    }

    private static readonly Dictionary<string, LinkedListNode<Entry>> Map = new(StringComparer.Ordinal);
    private static readonly LinkedList<Entry> Lru = new();
    private static long _bytes;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, LoadRequest> InFlight = new(StringComparer.Ordinal);

    public static bool TryGet(string source, int maxEdge, out Bitmap? bitmap)
    {
        lock (Gate)
        {
            var key = BuildKey(source, maxEdge);
            if (!Map.TryGetValue(key, out var node))
            {
                bitmap = null;
                return false;
            }
            Lru.Remove(node);
            Lru.AddFirst(node);
            bitmap = node.Value.Bitmap;
            return true;
        }
    }

    public static void Put(string source, int maxEdge, Bitmap bitmap)
    {
        lock (Gate)
        {
            var key = BuildKey(source, maxEdge);
            if (Map.Remove(key, out var existing))
            {
                Lru.Remove(existing);
                _bytes -= existing.Value.Bytes;
            }
            var bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
            var node = new LinkedListNode<Entry>(new Entry(key, bitmap, bytes));
            Lru.AddFirst(node);
            Map[key] = node;
            _bytes += bytes;
            while ((_bytes > MaxBytes || Map.Count > MaxEntries) && Lru.Last is { } oldest)
            {
                Lru.RemoveLast();
                Map.Remove(oldest.Value.Key);
                _bytes -= oldest.Value.Bytes;
            }
        }
    }

    internal static Task<Bitmap?> GetOrLoadAsync(string source, int maxEdge, Func<Task<Bitmap?>> loader,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = BuildKey(source, maxEdge);
        LoadRequest request;
        lock (Gate)
        {
            if (TryGet(source, maxEdge, out var cached)) return Task.FromResult(cached);
            if (!InFlight.TryGetValue(key, out request!))
            {
                request = new LoadRequest();
                InFlight.Add(key, request);
                var captured = request;
                _ = Task.Run(() => LoadAsync(key, source, maxEdge, loader, captured));
            }
            if (cancellationToken.CanBeCanceled) request.Waiters++;
            else request.Persistent = true;
        }
        // Non-cancellable callers retain the original task-sharing contract.
        return cancellationToken.CanBeCanceled ? AwaitRequestAsync(key, request, cancellationToken) : request.Completion.Task;
    }

    private static async Task<Bitmap?> AwaitRequestAsync(string key, LoadRequest request, CancellationToken token)
    {
        try { return await request.Completion.Task.WaitAsync(token).ConfigureAwait(false); }
        finally
        {
            lock (Gate)
            {
                request.Waiters--;
                if (request.Waiters == 0 && !request.Persistent && !request.Started && !request.Finished)
                {
                    // A recycled row must not keep an obsolete decode queued or retain its page
                    // for the duration of other network requests. Another consumer stays safe.
                    RemoveRequest(key, request);
                    request.QueuedCancellation.Cancel();
                }
            }
        }
    }

    private static async Task LoadAsync(string key, string source, int maxEdge, Func<Task<Bitmap?>> loader, LoadRequest request)
    {
        Bitmap? bitmap = null;
        try
        {
            await LoadSlots.WaitAsync(request.QueuedCancellation.Token).ConfigureAwait(false);
            try
            {
                lock (Gate)
                {
                    request.QueuedCancellation.Token.ThrowIfCancellationRequested();
                    request.Started = true;
                }
                bitmap = await loader().ConfigureAwait(false);
            }
            finally { LoadSlots.Release(); }
        }
        catch (OperationCanceledException) when (request.QueuedCancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            PrismWave_WinUI.Infrastructure.StartupLog.Write($"cover.load.failed: source={source}", error);
        }
        finally
        {
            lock (Gate)
            {
                if (bitmap is not null) Put(source, maxEdge, bitmap);
                request.Finished = true;
                RemoveRequest(key, request);
                request.QueuedCancellation.Dispose();
            }
            request.Completion.TrySetResult(bitmap);
        }
    }

    private static void RemoveRequest(string key, LoadRequest request)
    {
        if (InFlight.TryGetValue(key, out var current) && ReferenceEquals(current, request)) InFlight.Remove(key);
    }

    private static string BuildKey(string source, int maxEdge) => $"{maxEdge}|{source}";
}
