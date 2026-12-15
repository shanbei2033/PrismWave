using Vector3 = System.Numerics.Vector3;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PrismWave.Avalonia.Infrastructure;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>Render only realized cards. The generated cover uses the first track's palette; a collage uses the four chosen songs.</summary>
public sealed class PlaylistArtwork : Border
{
    public static readonly StyledProperty<UserPlaylist?> PlaylistProperty = AvaloniaProperty.Register<PlaylistArtwork, UserPlaylist?>(nameof(Playlist));
    public UserPlaylist? Playlist { get => GetValue(PlaylistProperty); set => SetValue(PlaylistProperty, value); }
    private CancellationTokenSource? _pending;
    private bool _attached;
    private const int Edge = 336;

    public PlaylistArtwork()
    {
        CornerRadius = new CornerRadius(9);
        AttachedToVisualTree += (_, _) => { _attached = true; Refresh(); };
        DetachedFromVisualTree += (_, _) => { _attached = false; Refresh(); };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlaylistProperty) Refresh();
    }

    private async void Refresh()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
        Background = null;
        if (!_attached || Playlist is not { } playlist) return;
        _pending = new CancellationTokenSource();
        var token = _pending.Token;
        var id = playlist.Id;
        var collage = playlist.CollageTracks;
        string key;
        Func<Task<Bitmap?>> load;
        if (collage.Count == 4)
        {
            var sources = collage.Select(track => track.CoverPath).ToArray();
            key = $"playlist-art:{id}|collage|{string.Join("|", sources)}";
            load = async () => await CreateCollageAsync(id, sources).ConfigureAwait(false);
        }
        else
        {
            var source = playlist.Tracks.FirstOrDefault()?.CoverPath;
            key = $"playlist-art:{id}|{source}";
            load = async () => await CreateAsync(id, source).ConfigureAwait(false);
        }
        try
        {
            var image = await CoverBitmapCache.GetOrLoadAsync(key, Edge, load, token);
            if (!token.IsCancellationRequested && image != null) Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        catch (OperationCanceledException) { }
    }

    internal static async Task<Bitmap> CreateAsync(string id, string? source)
    {
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes(id));
        Color[]? colors = null;
        if (!string.IsNullOrWhiteSpace(source))
        {
            try
            {
                using var cover = await StableCoverImage.ReadBitmapAsync(source, 80).ConfigureAwait(false);
                if (cover != null)
                {
                    var size = cover.PixelSize;
                    using var pixels = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    cover.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
                    colors = FullPlayArtworkProcessor.ExtractPalette(pixels);
                }
            }
            catch (Exception) { /* Missing or invalid first cover: keep a stable identity, never substitute track two. */ }
        }
        return RenderMesh(seed, colors);
    }

    /// <summary>Compose four song covers as a 2×2 collage. Missing art keeps a flat identity colour tile.</summary>
    internal static async Task<Bitmap> CreateCollageAsync(string id, IReadOnlyList<string?> sources)
    {
        if (sources.Count != 4)
            throw new ArgumentException("拼接封面必须包含 4 首歌曲。", nameof(sources));
        var loaded = await Task.WhenAll(sources.Select(LoadTileAsync)).ConfigureAwait(false);
        try
        {
            return RenderCollage(id, loaded);
        }
        finally
        {
            foreach (var bitmap in loaded) bitmap?.Dispose();
        }
    }

    private static async Task<SKBitmap?> LoadTileAsync(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        try
        {
            using var cover = await StableCoverImage.ReadBitmapAsync(source, 168).ConfigureAwait(false);
            if (cover is null) return null;
            var size = cover.PixelSize;
            var pixels = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            cover.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
            return pixels;
        }
        catch (Exception) { return null; }
    }

    private static Bitmap RenderCollage(string id, SKBitmap?[] covers)
    {
        using var surface = new SKBitmap(Edge, Edge, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(surface))
        {
            canvas.Clear(SKColors.Transparent);
            const float gap = 4f;
            const float tile = (Edge - gap) / 2f;
            for (var i = 0; i < 4; i++)
            {
                var left = (i % 2) * (tile + gap);
                var top = (i / 2) * (tile + gap);
                var target = new SKRect(left, top, left + tile, top + tile);
                using var clip = new SKPath();
                clip.AddRoundRect(target, 6f, 6f);
                canvas.Save();
                canvas.ClipPath(clip, antialias: true);
                if (covers[i] is { } cover)
                {
                    var source = CenterCrop(cover, tile);
                    canvas.DrawBitmap(cover, source, target,
                        new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High });
                }
                else
                {
                    canvas.DrawRect(target, new SKPaint { Color = IdentityColor(id, i), IsAntialias = true });
                }
                canvas.Restore();
            }
        }
        var pixels = new int[Edge * Edge];
        Marshal.Copy(surface.GetPixels(), pixels, 0, pixels.Length);
        var bitmap = new WriteableBitmap(new PixelSize(Edge, Edge), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var frame = bitmap.Lock();
        for (var y = 0; y < Edge; y++) Marshal.Copy(pixels, y * Edge, frame.Address + y * frame.RowBytes, Edge);
        return bitmap;
    }

    private static SKRect CenterCrop(SKBitmap bitmap, float target)
    {
        var scale = MathF.Max(target / bitmap.Width, target / bitmap.Height);
        var width = target / scale;
        var height = target / scale;
        var left = (bitmap.Width - width) / 2f;
        var top = (bitmap.Height - height) / 2f;
        return new SKRect(left, top, left + width, top + height);
    }

    private static SKColor IdentityColor(string id, int slot)
    {
        var seed = SHA256.HashData(Encoding.UTF8.GetBytes($"{id}:{slot}"));
        new SKColor(seed[0], seed[1], seed[2]).ToHsl(out var h, out var s, out var l);
        return SKColor.FromHsl(h, Math.Clamp(Math.Max(s, 38), 42, 72), 38 + seed[3] % 12);
    }

    private static Bitmap RenderMesh(byte[] seed, Color[]? colors)
    {
        var angle = seed[0] / 255f * MathF.Tau;
        var sin = MathF.Sin(angle);
        var cos = MathF.Cos(angle);
        var basis = seed[1] * 360f / 256;
        var palette = new Vector3[4];
        for (var i = 0; i < 4; i++)
        {
            float h = basis, s = 68, l = 50;
            if (colors is not null)
            {
                var c = colors[i % colors.Length];
                new SKColor(c.R, c.G, c.B).ToHsl(out h, out s, out l);
                if (s < 6) { h = basis; s = 32; }
            }
            var shift = i switch { 0 => -18, 1 => 12, 2 => 28, _ => -38 };
            var lightness = i switch { 0 => 24, 1 => 53, 2 => 68, _ => 85 };
            var color = SKColor.FromHsl((h + shift + 360) % 360, Math.Clamp(s * 1.2f, 35, 95), lightness * .8f + l * .2f);
            palette[i] = new Vector3(color.Blue, color.Green, color.Red);
        }
        var pixels = new int[Edge * Edge];
        var grain = new Random(BitConverter.ToInt32(seed));
        var twist = 1.4f + seed[2] / 110f;
        for (var y = 0; y < Edge; y++)
        for (var x = 0; x < Edge; x++)
        {
            var u = (x + .5f) / Edge - .5f;
            var v = (y + .5f) / Edge - .5f;
            var a = u * cos - v * sin;
            var b = u * sin + v * cos;
            var warp = b + .22f * MathF.Sin(a * 5 + b * twist) + .08f * MathF.Cos(b * 8 - a * 3);
            var wave = .5f + .5f * MathF.Sin(6 * warp + twist);
            var band = MathF.Exp(-18 * (warp + .16f) * (warp + .16f));
            var left = Vector3.Lerp(palette[0], palette[1], wave);
            var right = Vector3.Lerp(palette[2], palette[3], band);
            var color = Vector3.Lerp(left, right, Math.Clamp(.43f + a + .32f * MathF.Sin(warp * 5), 0, 1));
            color += new Vector3((grain.NextSingle() - .5f) * 7);
            color = Vector3.Clamp(color, Vector3.Zero, new Vector3(255));
            pixels[y * Edge + x] = unchecked((int)0xff000000) | (int)color.X | ((int)color.Y << 8) | ((int)color.Z << 16);
        }
        var bitmap = new WriteableBitmap(new PixelSize(Edge, Edge), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var frame = bitmap.Lock();
        for (var y = 0; y < Edge; y++) Marshal.Copy(pixels, y * Edge, frame.Address + y * frame.RowBytes, Edge);
        return bitmap;
    }
}
