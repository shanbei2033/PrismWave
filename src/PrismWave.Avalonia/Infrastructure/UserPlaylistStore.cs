using System.Collections.ObjectModel;
using System.Text.Json;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Infrastructure;

public sealed record UserPlaylist(string Id, string Name, IReadOnlyList<TrackModel> Tracks)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int TrackCount => Tracks.Count;
}

/// <summary>Local user playlists, independent of the playback queue and source files.</summary>
public sealed class UserPlaylistStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public ObservableCollection<UserPlaylist> Playlists { get; } = [];

    /// <summary>A failed load leaves the original file untouched and blocks all writes until the store is reopened.</summary>
    public Exception? LoadError { get; }

    public UserPlaylistStore(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PrismWave", "WinUI", "playlists.json"));
        try
        {
            var items = JsonSerializer.Deserialize<List<UserPlaylist>>(File.ReadAllText(_path))
                ?? throw new JsonException("歌单文件必须包含歌单数组，不能为 null。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            // Validate the complete snapshot before publishing any playlists to the UI.
            foreach (var item in items)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name) ||
                    item.Tracks is null || item.Tracks.Any(track => track is null) || !ids.Add(item.Id))
                    throw new JsonException("歌单文件包含缺失字段、空歌曲或重复的歌单 ID。");
            }
            foreach (var item in items) Playlists.Add(item);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            LoadError = error;
        }
    }

    public async Task<UserPlaylist> CreateAsync(string name, TrackModel? firstTrack = null)
    {
        ThrowIfLoadFailed();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入歌单名称。", nameof(name));
        await _gate.WaitAsync();
        try
        {
            var item = new UserPlaylist(Guid.NewGuid().ToString("N"), name.Trim(),
                firstTrack is null ? Array.Empty<TrackModel>() : new[] { firstTrack });
            var next = Playlists.Append(item).ToArray();
            await SaveAsync(next);
            Playlists.Add(item);
            return item;
        }
        finally { _gate.Release(); }
    }

    public async Task AddAsync(string playlistId, TrackModel track)
    {
        ThrowIfLoadFailed();
        ArgumentNullException.ThrowIfNull(track);
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            if (old.Tracks.Any(t => SameTrack(t, track))) return;
            var updated = old with { Tracks = old.Tracks.Append(track).ToArray() };
            await SaveAsync(Playlists.Select(p => p.Id == playlistId ? updated : p).ToArray());
            Playlists[Playlists.IndexOf(old)] = updated;
        }
        finally { _gate.Release(); }
    }

    public async Task RemoveAsync(string playlistId, TrackModel track)
    {
        ThrowIfLoadFailed();
        ArgumentNullException.ThrowIfNull(track);
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            if (!old.Tracks.Any(t => SameTrack(t, track))) return;
            var updated = old with { Tracks = old.Tracks.Where(t => !SameTrack(t, track)).ToArray() };
            await SaveAsync(Playlists.Select(p => p.Id == playlistId ? updated : p).ToArray());
            Playlists[Playlists.IndexOf(old)] = updated;
        }
        finally { _gate.Release(); }
    }

    public async Task UpdateAlbumAsync(IReadOnlySet<string> paths, string title)
    {
        ThrowIfLoadFailed();
        await _gate.WaitAsync();
        try
        {
            var updated = Playlists.Select(p => p.Tracks.Any(t => paths.Contains(t.Path))
                ? p with { Tracks = p.Tracks.Select(t => paths.Contains(t.Path) ? t with { Album = title } : t).ToArray() }
                : p).ToArray();
            if (updated.SequenceEqual(Playlists)) return;
            await SaveAsync(updated);
            for (var i = 0; i < updated.Length; i++)
                if (!ReferenceEquals(Playlists[i], updated[i])) Playlists[i] = updated[i];
        }
        finally { _gate.Release(); }
    }

    internal static bool SameTrack(TrackModel a, TrackModel b) =>
        ReferenceEquals(a, b) ||
        (!string.IsNullOrWhiteSpace(a.Path) && !string.IsNullOrWhiteSpace(b.Path) &&
            string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)) ||
        (!string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(b.Id) &&
            string.Equals(a.Id, b.Id, StringComparison.Ordinal));

    private UserPlaylist FindPlaylist(string playlistId) =>
        Playlists.FirstOrDefault(p => p.Id == playlistId)
        ?? throw new InvalidOperationException("此歌单已不存在，请重新选择歌单。");

    private void ThrowIfLoadFailed()
    {
        if (LoadError is not null)
            throw new InvalidOperationException(
                $"歌单文件读取失败，原文件已保留，修改未保存。请备份并修复文件后重新打开程序。\n文件：{_path}", LoadError);
    }

    private async Task SaveAsync(IReadOnlyList<UserPlaylist> items)
    {
        ThrowIfLoadFailed();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
