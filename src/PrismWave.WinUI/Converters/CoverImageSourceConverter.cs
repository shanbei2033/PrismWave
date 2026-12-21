using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media.Imaging;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave_WinUI.Converters;

public sealed class CoverImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        var source = value as string;
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        try
        {
            var normalized = ArtworkUrlNormalizer.UpgradeToHd(source);
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            {
                return new BitmapImage(uri);
            }

            if (File.Exists(source))
            {
                return new BitmapImage(new Uri(source));
            }
        }
        catch
        {
        }

        return null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
    {
        throw new NotSupportedException();
    }
}
