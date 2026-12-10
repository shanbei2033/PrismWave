using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace PrismWave.Avalonia.Controls.Media;

/// <summary>
/// 稳定封面图：加载完成后再切换源并做 180ms 淡入，避免刷新时闪烁（对齐 WinUI StableCoverImage）。
/// 支持可选圆角裁剪（Avalonia Border.CornerRadius 不裁剪子内容，需在控件内自行 Clip）。
/// 位图统一由 CoverBitmapCache 持有（命中免下载/解码/淡入，容器回收与页面重建不再重复加载）；
/// 解码按 DecodeMaxEdge 降采样，控制内存与 GPU 纹理占用。
/// </summary>
public sealed class StableCoverImage : Panel
{
    public static readonly StyledProperty<string?> SourcePathProperty = AvaloniaProperty.Register<
        StableCoverImage, string?>(nameof(SourcePath));

    public static readonly StyledProperty<Stretch> StretchProperty = AvaloniaProperty.Register<
        StableCoverImage, Stretch>(nameof(Stretch), Stretch.UniformToFill);

    public static readonly StyledProperty<double> CornerRadiusProperty = AvaloniaProperty.Register<
        StableCoverImage, double>(nameof(CornerRadius));

    public static readonly StyledProperty<int> DecodeMaxEdgeProperty = AvaloniaProperty.Register<
        StableCoverImage, int>(nameof(DecodeMaxEdge), 1600);

    private readonly Image _currentImage;
    private Image? _pendingImage;
    private string? _requestedSource;
    private int _requestedMaxEdge;
    private int _loadRevision;
    private Size _lastArrangedSize;

    public StableCoverImage()
    {
        _currentImage = CreateImage();
        Children.Add(_currentImage);
        AttachedToVisualTree += (_, _) =>
        {
            MotionPreferences.Changed += MotionPreferences_Changed;
            LoadSource(SourcePath);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            MotionPreferences.Changed -= MotionPreferences_Changed;
            ++_loadRevision;
            _requestedSource = null;
            PromotePendingImage();
        };
    }

    public string? SourcePath
    {
        get => GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public Stretch Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    /// <summary>圆角半径（逻辑像素）。设置后封面内容按圆角矩形裁剪。</summary>
    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>解码时最长边上限，超过则等比降采样。0 表示不限制。</summary>
    public int DecodeMaxEdge
    {
        get => GetValue(DecodeMaxEdgeProperty);
        set => SetValue(DecodeMaxEdgeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourcePathProperty)
        {
            LoadSource(change.GetNewValue<string?>());
        }
        else if (change.Property == DecodeMaxEdgeProperty)
        {
            LoadSource(SourcePath);
        }
        else if (change.Property == StretchProperty)
        {
            var stretch = change.GetNewValue<Stretch>();
            _currentImage.Stretch = stretch;
            if (_pendingImage is not null)
            {
                _pendingImage.Stretch = stretch;
            }
        }
        else if (change.Property == CornerRadiusProperty)
        {
            UpdateClip(_lastArrangedSize);
        }
    }

    private void MotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => MotionPreferences_Changed(sender, e)); return; }
        if (!MotionPreferences.AnimationsEnabled) PromotePendingImage();
    }

    private void LoadSource(string? source)
    {
        var maxEdge = DecodeMaxEdge;
        if (_requestedMaxEdge == maxEdge && string.Equals(_requestedSource, source, StringComparison.Ordinal))
        {
            return;
        }

        _requestedSource = source;
        _requestedMaxEdge = maxEdge;
        var revision = ++_loadRevision;
        PromotePendingImage();

        if (string.IsNullOrWhiteSpace(source))
        {
            RemoveCurrentImage();
            return;
        }

        // StyledProperty 只能在 UI 线程读取，先捕获解码上限再进后台。
        if (CoverBitmapCache.TryGet(source, maxEdge, out var cached) && cached is not null)
        {
            // 缓存命中：免下载/解码/淡入，直接切源。
            RemoveCurrentImage();
            _currentImage.Source = cached;
            return;
        }

        _ = LoadBitmapAsync(source, revision, maxEdge);
    }

    private async Task LoadBitmapAsync(string source, int revision, int maxEdge)
    {
        var bitmap = await CoverBitmapCache.GetOrLoadAsync(source, maxEdge,
            () => ReadBitmapAsync(source, maxEdge)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (revision != _loadRevision)
                return;
            if (bitmap is null)
            {
                _requestedSource = null;
                return;
            }

            PromotePendingImage();
            var pending = CreateImage();
            pending.Opacity = 0;
            pending.Source = bitmap;
            _pendingImage = pending;
            Children.Add(pending);

            // 淡入 180ms 后叠在新图上方（下一帧再置 1，保证过渡生效）
            pending.Transitions = MotionPreferences.AnimationsEnabled ? new Transitions
            {
                new DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(180)
                }
            } : null;
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (revision != _loadRevision || !ReferenceEquals(_pendingImage, pending))
                    {
                        return;
                    }

                    pending.Opacity = 1;
                },
                DispatcherPriority.Render);
        });
    }

    private static async Task<Bitmap?> ReadBitmapAsync(string source, int maxEdge)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            return await ReadRemoteBitmapAsync(RemoteCoverStore.Shared, uri, maxEdge).ConfigureAwait(false);
        }
        var filePath = uri?.IsFile == true ? uri.LocalPath : source;
        if (!File.Exists(filePath))
            return null;
        using var file = File.OpenRead(filePath);
        return DecodeBitmap(file, maxEdge);
    }

    internal static async Task<Bitmap> ReadRemoteBitmapAsync(RemoteCoverStore store, Uri uri, int maxEdge)
    {
        for (var attempt = 0; ; attempt++)
        {
            var bytes = await store.GetAsync(uri).ConfigureAwait(false);
            try
            {
                using var buffered = new MemoryStream(bytes, writable: false);
                return DecodeBitmap(buffered, maxEdge);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                store.Invalidate(uri);
                if (attempt > 0) throw;
            }
        }
    }

    internal static Bitmap DecodeBitmap(Stream stream, int maxEdge)
    {
        if (maxEdge <= 0)
            return new Bitmap(stream);
        var position = stream.Position;
        int width, height;
        using (var managed = new SkiaSharp.SKManagedStream(stream, false))
        using (var codec = SkiaSharp.SKCodec.Create(managed))
        {
            if (codec is null)
                throw new InvalidDataException("Unsupported cover image.");
            width = codec.Info.Width;
            height = codec.Info.Height;
        }
        stream.Position = position;
        if (Math.Max(width, height) <= maxEdge)
            return new Bitmap(stream);
        return width >= height
            ? Bitmap.DecodeToWidth(stream, maxEdge, BitmapInterpolationMode.HighQuality)
            : Bitmap.DecodeToHeight(stream, maxEdge, BitmapInterpolationMode.HighQuality);
    }

    private Image CreateImage()
    {
        return new Image
        {
            Stretch = Stretch,
            IsHitTestVisible = false
        };
    }

    /// <summary>把已淡入完成的 pending 提升为 current 并释放旧位图，保证旧图生命周期正确结束。</summary>
    private void PromotePendingImage()
    {
        if (_pendingImage is null)
        {
            return;
        }

        var promoted = _pendingImage;
        _pendingImage = null;
        promoted.Transitions = null;

        RemoveCurrentImage();
        _currentImage.Source = promoted.Source;
        promoted.Source = null;
        Children.Remove(promoted);
    }

    private void RemoveCurrentImage()
    {
        // 位图所有权归 CoverBitmapCache，不在此 Dispose（可能仍被其他控件引用）。
        _currentImage.Source = null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = default(Size);
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            size = new Size(
                Math.Max(size.Width, child.DesiredSize.Width),
                Math.Max(size.Height, child.DesiredSize.Height));
        }

        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            child.Arrange(new Rect(finalSize));
        }

        UpdateClip(finalSize);
        return finalSize;
    }

    private void UpdateClip(Size size)
    {
        _lastArrangedSize = size;
        var radius = CornerRadius;
        if (radius <= 0.5 || size.Width <= 0 || size.Height <= 0)
        {
            Clip = null;
            return;
        }

        Clip = BuildRoundedRectGeometry(size, radius);
    }

    private static Geometry BuildRoundedRectGeometry(Size size, double radius)
    {
        var width = size.Width;
        var height = size.Height;
        radius = Math.Min(radius, Math.Min(width / 2, height / 2));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(radius, 0), true);
            context.LineTo(new Point(width - radius, 0));
            context.ArcTo(new Point(width, radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            context.LineTo(new Point(width, height - radius));
            context.ArcTo(new Point(width - radius, height), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            context.LineTo(new Point(radius, height));
            context.ArcTo(new Point(0, height - radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            context.LineTo(new Point(0, radius));
            context.ArcTo(new Point(radius, 0), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            context.EndFigure(true);
        }

        return geometry;
    }
}
