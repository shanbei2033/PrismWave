using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using SkiaSharp;

namespace PrismWave.Avalonia.Controls.Media;

public sealed class ArtistPortrait : Panel
{
    public static readonly StyledProperty<ArtistModel?> ArtistProperty = AvaloniaProperty.Register<ArtistPortrait, ArtistModel?>(nameof(Artist));
    public ArtistModel? Artist { get => GetValue(ArtistProperty); set => SetValue(ArtistProperty, value); }
    private readonly StableCoverImage _image = new() { CornerRadius = 1000, DecodeMaxEdge = 360 };
    private readonly TextBlock _letter = new() { FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center };
    private readonly Border _fallback = new() { CornerRadius = new CornerRadius(1000) };
    private ArtistPhotoService? _service;
    private CancellationTokenSource? _pending;

    public ArtistPortrait()
    {
        _fallback.Child = _letter;
        Children.Add(_fallback);
        Children.Add(_image);
        AttachedToVisualTree += (_, _) =>
        {
            _service = App.Services.ArtistPhotos;
            _service.Changed += OnChanged;
            App.Services.SettingsService.SettingsChanged += OnSettingsChanged;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_service != null) _service.Changed -= OnChanged;
            App.Services.SettingsService.SettingsChanged -= OnSettingsChanged;
            _service = null;
            StopLoading();
        };
    }

    private bool _online;
    private void OnSettingsChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_service != null && _online != _service.Online) Refresh();
    });
    private void OnChanged(string name) => Dispatcher.UIThread.Post(() => { if (Artist?.Name == name) Refresh(); });
    private void StopLoading() { _pending?.Cancel(); _pending?.Dispose(); _pending = null; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtistProperty) Refresh();
    }

    private async void Refresh()
    {
        StopLoading();
        _image.SourcePath = null;
        var service = _service;
        if (Artist is not { } artist || service == null) return;
        _online = service.Online;
        _letter.Text = artist.Initial;
        _letter.FontSize = Math.Clamp(Width * .34, 14, 54);
        var hue = artist.Name.Aggregate(0, (seed, c) => (seed * 31 + c) % 360);
        _fallback.Background = new SolidColorBrush(new HslColor(1, hue, .32, .31).ToRgb());
        _pending = new CancellationTokenSource();
        var token = _pending.Token;
        try
        {
            var path = await Task.Run(() => service.ResolveAsync(artist.Name, DownloadAsync, token), token);
            if (!token.IsCancellationRequested) _image.SourcePath = path;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { PrismWave_WinUI.Infrastructure.StartupLog.Write("artist.photo.unavailable", error); }
    }

    internal static async Task<byte[]> DownloadAsync(string url, CancellationToken token)
    {
        var bytes = await RemoteCoverStore.Shared.GetAsync(new Uri(url)).WaitAsync(token).ConfigureAwait(false);
        return PreparePhoto(bytes);
    }

    internal static byte[] PreparePhoto(byte[] bytes)
    {
        using var buffer = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(buffer) ?? throw new InvalidDataException("图片格式不受支持，请换一张图片。");
        if ((long)codec.Info.Width * codec.Info.Height > 64_000_000) throw new InvalidDataException("图片分辨率过高，请选择较小的图片。");
        var scale = Math.Min(1f, 960f / Math.Max(codec.Info.Width, codec.Info.Height));
        var dimensions = codec.GetScaledDimensions(scale);
        using var image = SKBitmap.Decode(codec, new SKImageInfo(dimensions.Width, dimensions.Height)) ?? throw new InvalidDataException("无法读取图片。");
        var side = Math.Min(image.Width, image.Height);
        var size = Math.Min(720, side);
        using var result = new SKBitmap(size, size);
        using var canvas = new SKCanvas(result);
        canvas.Clear(new SKColor(42, 42, 48));
        var x = (image.Width - side) / 2f;
        var y = (image.Height - side) / 2f;
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.DrawBitmap(image, SKRect.Create(x, y, side, side), SKRect.Create(size, size), paint);
        using var data = result.Encode(SKEncodedImageFormat.Jpeg, 91);
        return data.ToArray();
    }
}
