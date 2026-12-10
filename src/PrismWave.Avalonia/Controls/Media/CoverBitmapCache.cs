using Avalonia.Media.Imaging;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>
/// 进程级解码封面位图 LRU 缓存。
/// key = source|maxEdge，按位图字节数预算淘汰（w*h*4 估算）。
/// 同一请求共享下载/解码任务；锁保护缓存，耗时加载始终在线程池执行。
/// 缓存持有位图所有权：淘汰项交由 GC 终结器释放原生内存，StableCoverImage 不再自行 Dispose。
/// </summary>
public static class CoverBitmapCache
{
    private const long MaxBytes = 128L * 1024 * 1024;

    private sealed class Entry(string key, Bitmap bitmap, long bytes)
    {
        public readonly string Key = key;
        public readonly Bitmap Bitmap = bitmap;
        public readonly long Bytes = bytes;
    }

    private static readonly Dictionary<string, LinkedListNode<Entry>> Map = new(StringComparer.Ordinal);
    private static readonly LinkedList<Entry> Lru = new();
    private static long _bytes;
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Task<Bitmap?>> InFlight = new(StringComparer.Ordinal);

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
        if (Map.TryGetValue(key, out var existing))
        {
            Lru.Remove(existing);
            _bytes -= existing.Value.Bytes;
            Map.Remove(key);
        }

        var bytes = EstimateBytes(bitmap);
        var node = new LinkedListNode<Entry>(new Entry(key, bitmap, bytes));
        Lru.AddFirst(node);
        Map[key] = node;
        _bytes += bytes;
        EvictOverBudget();
        }
    }

    internal static Task<Bitmap?> GetOrLoadAsync(string source, int maxEdge, Func<Task<Bitmap?>> loader)
    {
        var key = BuildKey(source, maxEdge);
        TaskCompletionSource<Bitmap?> completion;
        lock (Gate)
        {
            if (TryGet(source, maxEdge, out var cached))
                return Task.FromResult(cached);
            if (InFlight.TryGetValue(key, out var pending))
                return pending;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            InFlight.Add(key, completion.Task);
        }

        // Task.Run includes local files: no synchronous decode on the UI thread.
        _ = Task.Run(async () =>
        {
            Bitmap? bitmap = null;
            try
            {
                bitmap = await loader().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                PrismWave_WinUI.Infrastructure.StartupLog.Write($"cover.load.failed: source={source}", error);
            }
            lock (Gate)
            {
                if (bitmap is not null)
                    Put(source, maxEdge, bitmap);
                InFlight.Remove(key);
            }
            // Failed loads are not cached, so a later request can retry.
            completion.TrySetResult(bitmap);
        });
        return completion.Task;
    }

    private static void EvictOverBudget()
    {
        while (_bytes > MaxBytes && Lru.Last is { } oldest)
        {
            Lru.RemoveLast();
            Map.Remove(oldest.Value.Key);
            _bytes -= oldest.Value.Bytes;
            // 不主动 Dispose：若仍有 Image 控件引用该位图，立即释放会导致渲染异常；交由 GC 终结器回收。
        }
    }

    private static long EstimateBytes(Bitmap bitmap) =>
        (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;

    private static string BuildKey(string source, int maxEdge) => $"{maxEdge}|{source}";
}
