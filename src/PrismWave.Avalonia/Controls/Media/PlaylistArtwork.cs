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

/// <summary>Render only realized cards. The first track supplies the palette, the playlist ID fixes the composition.</summary>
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
        var source = playlist.Tracks.FirstOrDefault()?.CoverPath;
        var id = playlist.Id;
        var key = $"playlist-art:{id}|{source}";
        try
        {
            var image = await CoverBitmapCache.GetOrLoadAsync(key, Edge, async () => await CreateAsync(id, source), token);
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
