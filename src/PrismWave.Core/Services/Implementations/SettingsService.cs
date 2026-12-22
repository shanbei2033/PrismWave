using System.Text.Json;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave_WinUI.Services.Implementations;

public sealed class SettingsService : ISettingsService
{
    private readonly string _settingsPath;
    private readonly object _stateSync = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private long _saveRevision;

    public SettingsService(FlutterPreferencesMigrationService migrationService)
        : this(
            migrationService,
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PrismWave",
                "WinUI",
                "settings.json"))
    {
    }

    internal SettingsService(FlutterPreferencesMigrationService migrationService, string settingsPath)
    {
        _settingsPath = Path.GetFullPath(settingsPath);

        var loaded = LoadExisting() ?? CreateFromMigration(migrationService.Load());
        Current = loaded with
        {
            AudioOutputMode = AudioOutputPolicy.NormalizeModeId(loaded.AudioOutputMode),
            AppearanceStyle = AppearanceStyleIds.Normalize(loaded.AppearanceStyle),
            LyricsFontSize = LyricsDisplayDefaults.NormalizeFontSize(loaded.LyricsFontSize),
            OnlineCacheMaximumBytes = loaded.OnlineCacheMaximumBytes > 0
                ? loaded.OnlineCacheMaximumBytes
                : OnlineAudioCacheDefault.MaximumBytes,
            OnlineCacheDirectory = loaded.OnlineCacheDirectory?.Trim() ?? string.Empty,
            RadioChannelId = NormalizeRadioChannelId(loaded.RadioChannelId)
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        WriteSnapshotAtomically(Current);
    }

    public SettingsSnapshot Current { get; private set; }
    public event EventHandler? SettingsChanged;

    public Task SaveAsync(SettingsSnapshot snapshot)
    {
        var sanitizedServers = SanitizeNavidromeServers(snapshot.NavidromeServers);
        if (!ReferenceEquals(sanitizedServers, snapshot.NavidromeServers))
        {
            snapshot = snapshot with { NavidromeServers = sanitizedServers };
        }

        var normalizedRadioChannelId = NormalizeRadioChannelId(snapshot.RadioChannelId);
        if (!string.Equals(normalizedRadioChannelId, snapshot.RadioChannelId, StringComparison.Ordinal))
        {
            snapshot = snapshot with { RadioChannelId = normalizedRadioChannelId };
        }

        long revision;
        lock (_stateSync)
        {
            Current = snapshot;
            revision = ++_saveRevision;
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
        return SaveSnapshotAsync(snapshot, revision);
    }

    private async Task SaveSnapshotAsync(SettingsSnapshot snapshot, long revision)
    {
        await _saveGate.WaitAsync().ConfigureAwait(false);
        string? temporaryPath = null;
        try
        {
            lock (_stateSync)
            {
                if (revision != _saveRevision)
                {
                    return;
                }
            }

            var directory = Path.GetDirectoryName(_settingsPath)!;
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
            await File.WriteAllTextAsync(
                temporaryPath,
                JsonSerializer.Serialize(snapshot, JsonOptions)).ConfigureAwait(false);

            lock (_stateSync)
            {
                if (revision != _saveRevision)
                {
                    return;
                }
            }

            File.Move(temporaryPath, _settingsPath, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDelete(temporaryPath);
            }

            _saveGate.Release();
        }
    }

    private void WriteSnapshotAtomically(SettingsSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(_settingsPath)!;
        var temporaryPath = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(temporaryPath, _settingsPath, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private SettingsSnapshot? LoadExisting()
    {
        if (!File.Exists(_settingsPath))
        {
            return null;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<SettingsSnapshot>(File.ReadAllText(_settingsPath), JsonOptions)
                ?? throw new JsonException("The settings file contains no settings snapshot.");
            var repaired = RepairIncompleteSettings(loaded);
            if (repaired != loaded) BackupOriginal();
            return repaired;
        }
        catch (JsonException)
        {
            // Keep the original bytes recoverable before startup replaces corrupt settings with defaults.
            BackupOriginal();
            return null;
        }
    }

    private void BackupOriginal() =>
        File.Copy(_settingsPath, _settingsPath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}");

    private static SettingsSnapshot RepairIncompleteSettings(SettingsSnapshot loaded)
    {
        // A syntactically valid file can still contain null constructor arguments.
        // Preserve the rest of the user's data instead of migrating from scratch.
        static IReadOnlyList<string> Clean(IReadOnlyList<string>? values) =>
            values is null ? [] : values.Any(string.IsNullOrWhiteSpace)
                ? values.Where(v => !string.IsNullOrWhiteSpace(v)).ToArray() : values;

        var cache = loaded.OnlineCacheDirectory ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(cache))
        {
            try { _ = Path.GetFullPath(cache.Trim()); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                cache = string.Empty;
            }
        }
        var online = loaded.OnlineLibraryTracks;
        if (online?.Any(t => t is null) == true) online = online.Where(t => t is not null).ToArray();
        var navidromeServers = SanitizeNavidromeServers(loaded.NavidromeServers);
        return loaded with
        {
            Language = string.IsNullOrWhiteSpace(loaded.Language) ? "zh-CN" : loaded.Language,
            AudioOutputDevice = string.IsNullOrWhiteSpace(loaded.AudioOutputDevice) ? "auto" : loaded.AudioOutputDevice,
            LibraryFolders = Clean(loaded.LibraryFolders),
            FavoritePaths = Clean(loaded.FavoritePaths),
            FavoriteOrderPaths = Clean(loaded.FavoriteOrderPaths),
            TrackOrderPaths = Clean(loaded.TrackOrderPaths),
            HiddenTrackPaths = Clean(loaded.HiddenTrackPaths),
            SearchHistory = Clean(loaded.SearchHistory),
            OnlineCacheDirectory = cache,
            OnlineLibraryTracks = online,
            NavidromeServers = navidromeServers,
            Migration = loaded.Migration?.Values is null
                ? new("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>())
                : loaded.Migration
        };
    }

    private static string NormalizeRadioChannelId(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed)
            ? PrismRadioCatalogEngine.DefaultChannelId
            : trimmed;
    }

    private static IReadOnlyList<NavidromeServerConfig>? SanitizeNavidromeServers(
        IReadOnlyList<NavidromeServerConfig>? servers)
    {
        if (servers is null)
        {
            return null;
        }

        var changed = false;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<NavidromeServerConfig>(servers.Count);
        foreach (var entry in servers)
        {
            if (entry is null)
            {
                changed = true;
                continue;
            }

            var id = entry.Id?.Trim() ?? string.Empty;
            var username = entry.Username?.Trim() ?? string.Empty;
            if (id.Length == 0
                || username.Length == 0
                || !NavidromeTrackIdentity.TryNormalizeBaseUrl(entry.BaseUrl, out var normalizedUrl, out _)
                || !seenIds.Add(id))
            {
                changed = true;
                continue;
            }

            var name = string.IsNullOrWhiteSpace(entry.Name)
                ? new Uri(normalizedUrl).Authority
                : entry.Name.Trim();

            var normalizedEntry =
                string.Equals(id, entry.Id, StringComparison.Ordinal)
                && string.Equals(name, entry.Name, StringComparison.Ordinal)
                && string.Equals(normalizedUrl, entry.BaseUrl, StringComparison.Ordinal)
                && string.Equals(username, entry.Username, StringComparison.Ordinal)
                    ? entry
                    : entry with
                    {
                        Id = id,
                        Name = name,
                        BaseUrl = normalizedUrl,
                        Username = username
                    };

            if (!ReferenceEquals(normalizedEntry, entry))
            {
                changed = true;
            }

            cleaned.Add(normalizedEntry);
        }

        return changed ? cleaned.ToArray() : servers;
    }

    internal static SettingsSnapshot CreateFromMigration(FlutterPreferencesMigrationResult migration)
    {
        var values = migration.Values;
        var folders = GetStringList(values, "library.folders").ToList();
        var legacyRoot = GetString(values, "library.rootPath", string.Empty);
        if (folders.Count == 0 && !string.IsNullOrWhiteSpace(legacyRoot))
        {
            folders.Add(legacyRoot);
        }

        return new SettingsSnapshot(
            GetString(values, "ui.language", "zh-CN"),
            GetBool(values, "ui.experimentalFeaturesEnabled", false),
            GetBool(values, "online.modeEnabled", true),
            GetString(values, "audio.outputMode", AudioOutputPolicy.WasapiSharedId),
            GetString(values, "audio.outputDevice", "auto"),
            GetBool(values, "audio.fadeEnabled", true),
            GetInt(values, "audio.fadeDurationMs", 220),
            folders,
            GetStringList(values, "library.favorites"),
            GetStringList(values, "library.favoriteOrder"),
            GetStringList(values, "library.trackOrder"),
            GetStringList(values, "library.hiddenTracks"),
            GetStringList(values, "online.searchHistory"),
            migration,
            GetStringMap(values, "lyrics.preferredSources"),
            GetDoubleMap(values, "lyrics.offsets"),
            GetStringMap(values, "library.customCoverPaths"),
            GetOnlineQuality(values));
    }

    private static OnlineQualityPreference GetOnlineQuality(IReadOnlyDictionary<string, object?> values)
    {
        if (!values.TryGetValue("online.quality", out var value) || value is null)
        {
            return OnlineQualityPreference.Lossless;
        }

        var text = value is JsonElement { ValueKind: JsonValueKind.String } element
            ? element.GetString()
            : value.ToString();
        return Enum.TryParse<OnlineQualityPreference>(text, ignoreCase: true, out var quality)
            ? quality
            : OnlineQualityPreference.Lossless;
    }

    private static string GetString(IReadOnlyDictionary<string, object?> values, string key, string fallback)
    {
        return values.TryGetValue(key, out var value) && value is string text && !string.IsNullOrWhiteSpace(text)
            ? text
            : fallback;
    }

    private static bool GetBool(IReadOnlyDictionary<string, object?> values, string key, bool fallback)
    {
        return values.TryGetValue(key, out var value) && value is bool result ? result : fallback;
    }

    private static int GetInt(IReadOnlyDictionary<string, object?> values, string key, int fallback)
    {
        return values.TryGetValue(key, out var value) && value is int result ? result : fallback;
    }

    private static IReadOnlyList<string> GetStringList(IReadOnlyDictionary<string, object?> values, string key)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return Array.Empty<string>();
        }

        return value switch
        {
            IReadOnlyList<string> list => list,
            IEnumerable<string> sequence => sequence.ToList(),
            _ => Array.Empty<string>()
        };
    }

    private static IReadOnlyDictionary<string, string> GetStringMap(
        IReadOnlyDictionary<string, object?> values,
        string key)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue(key, out var value) || value is null)
        {
            return result;
        }

        if (value is IReadOnlyDictionary<string, string> typed)
        {
            foreach (var entry in typed)
            {
                AddStringEntry(result, entry.Key, entry.Value);
            }

            return result;
        }

        if (value is JsonElement element)
        {
            AddStringEntries(result, element);
            return result;
        }

        if (value is string raw && !string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var document = JsonDocument.Parse(raw);
                AddStringEntries(result, document.RootElement);
            }
            catch (JsonException)
            {
            }
        }

        return result;
    }

    private static IReadOnlyDictionary<string, double> GetDoubleMap(
        IReadOnlyDictionary<string, object?> values,
        string key)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue(key, out var value) || value is null)
        {
            return result;
        }

        if (value is IReadOnlyDictionary<string, double> typed)
        {
            foreach (var entry in typed.Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && entry.Value != 0))
            {
                result[entry.Key] = entry.Value;
            }

            return result;
        }

        if (value is JsonElement element)
        {
            AddDoubleEntries(result, element);
            return result;
        }

        if (value is string raw && !string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var document = JsonDocument.Parse(raw);
                AddDoubleEntries(result, document.RootElement);
            }
            catch (JsonException)
            {
            }
        }

        return result;
    }

    private static void AddStringEntries(IDictionary<string, string> target, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var value = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()
                : property.Value.ToString();
            AddStringEntry(target, property.Name, value);
        }
    }

    private static void AddStringEntry(IDictionary<string, string> target, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
        {
            target[key] = value;
        }
    }

    private static void AddDoubleEntries(IDictionary<string, double> target, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var parsed = property.Value.ValueKind switch
            {
                JsonValueKind.Number when property.Value.TryGetDouble(out var number) => number,
                JsonValueKind.String when double.TryParse(property.Value.GetString(), out var number) => number,
                _ => 0
            };
            if (!string.IsNullOrWhiteSpace(property.Name) && parsed != 0)
            {
                target[property.Name] = parsed;
            }
        }
    }

    private static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
}
