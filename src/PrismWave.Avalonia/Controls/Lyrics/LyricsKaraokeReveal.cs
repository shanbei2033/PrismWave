using System.Globalization;
using Avalonia;
using Avalonia.Media;

namespace PrismWave.Avalonia.Controls.Lyrics;

/// <summary>Maps timing progress to shaped glyph bounds, including wrapped lines.</summary>
internal sealed class LyricsKaraokeReveal(string text, FormattedText formatted)
{
    private readonly List<(int Start, int Length, int Weight, int End)> _elements = BuildElements(text);
    private readonly int _total = text.Count(character => !char.IsWhiteSpace(character));
    private int _cachedIndex = -1;
    private Geometry? _completed;
    private Rect _currentBounds;

    internal (Geometry? Completed, Rect Partial) Resolve(double progress)
    {
        if (_total == 0 || _elements.Count == 0 || !double.IsFinite(progress) || progress <= 0)
            return (null, default);
        var remaining = Math.Clamp(progress, 0, 1) * _total;
        var index = 0;
        while (index < _elements.Count - 1 && remaining >= _elements[index].Weight)
            remaining -= _elements[index++].Weight;
        var element = _elements[index];
        if (index != _cachedIndex)
        {
            _cachedIndex = index;
            _completed = element.Start == 0 ? null : formatted.BuildHighlightGeometry(default, 0, element.Start);
            _currentBounds = formatted.BuildHighlightGeometry(default, element.Start, element.Length)?.Bounds ?? default;
        }
        return (_completed, new Rect(_currentBounds.X, _currentBounds.Y,
            _currentBounds.Width * Math.Clamp(remaining / element.Weight, 0, 1), _currentBounds.Height));
    }

    private static List<(int, int, int, int)> BuildElements(string value)
    {
        var result = new List<(int, int, int, int)>();
        var end = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(value);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var weight = element.Count(character => !char.IsWhiteSpace(character));
            if (weight > 0)
                result.Add((enumerator.ElementIndex, element.Length, weight, end += weight));
        }
        return result;
    }
}
