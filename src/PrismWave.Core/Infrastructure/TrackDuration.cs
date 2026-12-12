using System.Globalization;

namespace PrismWave_WinUI.Infrastructure;

/// <summary>Music durations use minutes:seconds or hours:minutes:seconds, independent of UI culture.</summary>
public static class TrackDuration
{
    public static double ParseSeconds(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var parts = value.Trim().Split(':');
        if (parts.Length is not (2 or 3)) return 0;
        double total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ||
                (i > 0 && part >= 60)) return 0;
            total = total * 60 + part;
        }
        // Downstream album summaries convert to TimeSpan; reject unrepresentable metadata.
        return total < TimeSpan.MaxValue.TotalSeconds ? total : 0;
    }
}
