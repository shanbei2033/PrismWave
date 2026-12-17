using System.Collections.Immutable;
using System.Text.Json;

namespace PrismWave_WinUI.Infrastructure.Audio;

public sealed record EqualizerPreset(string Name, ImmutableArray<int> Gains)
{
    private const string Prefix = "PW-EQ1:";
    public const int MaxNameLength = 24;
    public const int Limit = 12;
    public static readonly ImmutableArray<int> Frequencies = [31, 63, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public static readonly ImmutableArray<EqualizerPreset> BuiltIns =
    [
        new("平直", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        new("低音增强", [6, 5, 3, 1, 0, 0, 0, 0, 0, 0]),
        new("清晰人声", [-3, -2, -1, 0, 2, 3, 4, 2, 0, -1]),
        new("流行", [-1, 1, 2, 2, 1, 0, 2, 3, 2, 1]),
        new("摇滚", [4, 3, 2, 0, -2, -1, 1, 3, 4, 3]),
        new("古典", [3, 2, 1, 0, -1, -1, 0, 1, 2, 3])
    ];

    internal static bool Valid(ImmutableArray<int> gains) =>
        !gains.IsDefault && gains.Length == Frequencies.Length && gains.All(g => g is >= -Limit and <= Limit);

    internal bool IsValid() => Name is { Length: > 0 and <= MaxNameLength } &&
        Name.Trim() == Name && !Name.Any(char.IsControl) && Valid(Gains);

    public string Share() => Prefix + JsonSerializer.Serialize(this);

    public static EqualizerPreset? Parse(string? code)
    {
        if (code is null or { Length: > 512 }) return null;
        code = code.Trim();
        if (!code.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try
        {
            var result = JsonSerializer.Deserialize<EqualizerPreset>(code.AsSpan(Prefix.Length));
            return result?.IsValid() == true ? result : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Shared across the normal and HITS sessions. Only validated numeric values enter mpv.</summary>
public sealed class Equalizer
{
    private sealed record State(bool Enabled, ImmutableArray<int> Gains, ImmutableArray<EqualizerPreset> Saved);
    private readonly string? _path;
    private readonly bool _readFailed;
    private State _state = new(false, EqualizerPreset.BuiltIns[0].Gains, []);
    public bool Enabled => _state.Enabled;
    public ImmutableArray<int> Gains => _state.Gains;
    public ImmutableArray<EqualizerPreset> Saved => _state.Saved;
    public event Action? Changed;
    internal event Action<string>? FilterChanged;

    public Equalizer(string? path = null)
    {
        _path = path;
        if (path is null) return;
        try
        {
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(path));
            if (state is null || !EqualizerPreset.Valid(state.Gains) || state.Saved.IsDefault ||
                state.Saved.Any(p => p?.IsValid() != true) ||
                state.Saved.Concat(EqualizerPreset.BuiltIns).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new JsonException();
            _state = state;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _readFailed = true;
            StartupLog.Write("Cannot read equalizer settings", e);
        }
    }

    public void Apply(bool enabled, ImmutableArray<int> gains)
    {
        if (!EqualizerPreset.Valid(gains)) throw new ArgumentOutOfRangeException(nameof(gains));
        if (enabled == Enabled && Gains.SequenceEqual(gains)) return;
        Commit(_state with { Enabled = enabled, Gains = gains });
    }

    public void Save(EqualizerPreset preset)
    {
        if (!preset.IsValid()) throw new ArgumentException("请填写有效的预设名称。");
        if (EqualizerPreset.BuiltIns.Concat(Saved).Any(p => p.Name.Equals(preset.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("名称已存在，请换一个名称。");
        Commit(_state with { Saved = Saved.Add(preset), Gains = preset.Gains });
    }

    public void Delete(EqualizerPreset preset) => Commit(_state with { Saved = Saved.Remove(preset) });

    private void Commit(State next)
    {
        if (_readFailed) throw new IOException("Cannot replace an unreadable equalizer file.");
        var previous = Filter;
        if (_path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(next));
                File.Move(temp, _path, true);
            }
            finally { File.Delete(temp); }
        }
        _state = next;
        var current = Filter;
        if (current != previous) FilterChanged?.Invoke(current);
        Changed?.Invoke();
    }

    internal string Filter
    {
        get
        {
            if (!Enabled || Gains.All(g => g == 0)) return "";
            // Leave headroom for boosted bands. One octave per band, float processing.
            var filters = new List<string>();
            if (Gains.Max() > 0) filters.Add($"volume=-{Gains.Max()}dB:precision=float");
            for (var i = 0; i < Gains.Length; i++)
                if (Gains[i] != 0)
                    filters.Add(FormattableString.Invariant($"equalizer=f={EqualizerPreset.Frequencies[i]}:t=o:w=1:g={Gains[i]}"));
            return $"lavfi=[{string.Join(',', filters)}]";
        }
    }
}
