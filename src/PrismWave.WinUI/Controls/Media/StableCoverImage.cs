using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Infrastructure.Animation;
using Windows.UI.ViewManagement;

namespace PrismWave_WinUI.Controls.Media;

public sealed class StableCoverImage : Grid
{
    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath),
        typeof(string),
        typeof(StableCoverImage),
        new PropertyMetadata(null, OnSourcePathChanged));

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch),
        typeof(Stretch),
        typeof(StableCoverImage),
        new PropertyMetadata(Stretch.UniformToFill, OnStretchChanged));

    private const int AntiThumbnailThresholdPixels = 600;
    private const int MaxConfirmedBestEntries = 512;
    private static readonly ConcurrentDictionary<string, byte> ConfirmedBestAvailable = new(StringComparer.Ordinal);

    private readonly Image _currentImage;
    private Image? _pendingImage;
    private Image? _upgradeImage;
    private string? _requestedSource;
    private int _loadRevision;

    public StableCoverImage()
    {
        _currentImage = CreateImage();
        Children.Add(_currentImage);
    }

    public string? SourcePath
    {
        get => (string?)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    private static void OnSourcePathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        ((StableCoverImage)sender).LoadSource(args.NewValue as string);
    }

    private static void OnStretchChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (StableCoverImage)sender;
        var stretch = (Stretch)args.NewValue;
        control._currentImage.Stretch = stretch;
        if (control._pendingImage is not null)
        {
            control._pendingImage.Stretch = stretch;
        }
        if (control._upgradeImage is not null)
        {
            control._upgradeImage.Stretch = stretch;
        }
    }

    private void LoadSource(string? source)
    {
        if (string.Equals(_requestedSource, source, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _requestedSource = source;
        var revision = ++_loadRevision;
        RemovePendingImage();
        RemoveUpgradeImage();
        if (string.IsNullOrWhiteSpace(source))
        {
            _currentImage.Source = null;
            return;
        }

        var uri = CreateSourceUri(source);
        if (uri is null)
        {
            return;
        }

        var bitmap = new BitmapImage(uri);
        var pending = CreateImage();
        pending.Opacity = 0;
        pending.Source = bitmap;
        pending.ImageOpened += (_, _) =>
        {
            if (revision != _loadRevision || !ReferenceEquals(_pendingImage, pending))
            {
                return;
            }

            if (!ResolveAnimationsEnabled())
            {
                _currentImage.SetValue(Image.SourceProperty, bitmap);
                RemovePendingImage();
                MaybeTriggerAntiThumbnailRefresh(uri, bitmap, revision);
                return;
            }

            var fade = new DoubleAnimation
            {
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(180)),
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(fade, pending);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Completed += (_, _) =>
            {
                if (revision != _loadRevision || !ReferenceEquals(_pendingImage, pending))
                {
                    return;
                }

                _currentImage.Source = bitmap;
                RemovePendingImage();
                MaybeTriggerAntiThumbnailRefresh(uri, bitmap, revision);
            };
            storyboard.Begin();
        };
        pending.ImageFailed += (_, _) =>
        {
            if (revision == _loadRevision && ReferenceEquals(_pendingImage, pending))
            {
                RemovePendingImage();
            }
        };
        _pendingImage = pending;
        Children.Add(pending);
    }

    private Image CreateImage()
    {
        return new Image
        {
            Stretch = Stretch,
            IsHitTestVisible = false
        };
    }

    private void RemovePendingImage()
    {
        if (_pendingImage is null)
        {
            return;
        }

        Children.Remove(_pendingImage);
        _pendingImage = null;
    }

    private void RemoveUpgradeImage()
    {
        if (_upgradeImage is null)
        {
            return;
        }

        Children.Remove(_upgradeImage);
        _upgradeImage = null;
    }

    private void MaybeTriggerAntiThumbnailRefresh(Uri uri, BitmapImage loadedBitmap, int revision)
    {
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var requestedPixels = Math.Max(ActualWidth, ActualHeight) * scale;
        if (requestedPixels < AntiThumbnailThresholdPixels)
        {
            return;
        }

        var oldMaxDim = Math.Max(loadedBitmap.PixelWidth, loadedBitmap.PixelHeight);
        var minAcceptable = Math.Min((int)Math.Ceiling(requestedPixels), AntiThumbnailThresholdPixels);
        if (oldMaxDim <= 0 || oldMaxDim >= minAcceptable)
        {
            return;
        }

        var key = uri.AbsoluteUri;
        if (ConfirmedBestAvailable.ContainsKey(key))
        {
            return;
        }

        RemoveUpgradeImage();
        var hdBitmap = new BitmapImage
        {
            CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            UriSource = uri
        };
        var upgrade = CreateImage();
        upgrade.Opacity = 0;
        upgrade.Source = hdBitmap;
        upgrade.ImageOpened += (_, _) =>
        {
            if (revision != _loadRevision || !ReferenceEquals(_upgradeImage, upgrade))
            {
                return;
            }

            var newMaxDim = Math.Max(hdBitmap.PixelWidth, hdBitmap.PixelHeight);
            if (newMaxDim > oldMaxDim)
            {
                _currentImage.Source = hdBitmap;
            }
            else if (newMaxDim > 0)
            {
                if (ConfirmedBestAvailable.Count >= MaxConfirmedBestEntries)
                {
                    ConfirmedBestAvailable.Clear();
                }

                ConfirmedBestAvailable[key] = 1;
            }

            RemoveUpgradeImage();
        };
        upgrade.ImageFailed += (_, _) =>
        {
            // Transient failure: clean up without suppressing future HD upgrade retries.
            if (ReferenceEquals(_upgradeImage, upgrade))
            {
                RemoveUpgradeImage();
            }
        };
        _upgradeImage = upgrade;
        Children.Add(upgrade);
    }

    private static Uri? CreateSourceUri(string source)
    {
        try
        {
            var normalized = ArtworkUrlNormalizer.UpgradeToHd(source);
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            {
                return uri;
            }

            return File.Exists(source) ? new Uri(Path.GetFullPath(source)) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool ResolveAnimationsEnabled()
    {
        var systemAnimationsEnabled = true;
        try
        {
            systemAnimationsEnabled = new UISettings().AnimationsEnabled;
        }
        catch
        {
        }

        return MotionPolicy.ShouldAnimate(systemAnimationsEnabled);
    }
}
