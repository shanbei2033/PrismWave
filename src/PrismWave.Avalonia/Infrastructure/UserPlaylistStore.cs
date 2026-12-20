using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismWave_WinUI.Models;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>Stable identity of one song chosen for a collage cover.</summary>
public sealed record PlaylistCoverTrack(string? Id, string? Path)
{
    public bool Matches(TrackModel track) =>
        (!string.IsNullOrWhiteSpace(Path) && !string.IsNullOrWhiteSpace(track.Path) &&
            string.Equals(Path, track.Path, StringComparison.OrdinalIgnoreCase)) ||
        (!string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(track.Id) &&
            string.Equals(Id, track.Id, StringComparison.Ordinal));

    internal static bool SameSelector(PlaylistCoverTrack a, PlaylistCoverTrack b) =>
        (!string.IsNullOrWhiteSpace(a.Path) && !string.IsNullOrWhiteSpace(b.Path) &&
            string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)) ||
        (!string.IsNullOrWhiteSpace(a.Id) && !string.IsNullOrWhiteSpace(b.Id) &&
            string.Equals(a.Id, b.Id, StringComparison.Ordinal));
}

/// <summary>Four songs picked by hand, arranged as a 2×2 collage cover.</summary>
public sealed record PlaylistCover(IReadOnlyList<PlaylistCoverTrack> Tracks);

public sealed record UserPlaylist(string Id, string Name, IReadOnlyList<TrackModel> Tracks)
{
    /// <summary>Null keeps the generated colour design; a collage cover replaces it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlaylistCover? Cover { get; init; }

    [JsonIgnore]
    public int TrackCount => Tracks.Count;

    /// <summary>The four currently resolved songs, or empty when the saved selection no longer applies.</summary>
    [JsonIgnore]
    public IReadOnlyList<TrackModel> CollageTracks
    {
        get
        {
            if (Cover?.Tracks is not { Count: 4 } selectors) return Array.Empty<TrackModel>();
            var resolved = new List<TrackModel>(4);
            foreach (var selector in selectors)
            {
                if (selector is null) return Array.Empty<TrackModel>();
                var track = Tracks.FirstOrDefault(selector.Matches);
                if (track is null || resolved.Any(existing => UserPlaylistStore.SameTrack(existing, track)))
                    return Array.Empty<TrackModel>();
                resolved.Add(track);
            }
            return resolved;
        }
    }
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
                if (item.Cover is not null)
                {
                    if (item.Cover.Tracks is not { Count: 4 } cover ||
                        cover.Any(selector => selector is null ||
                            (string.IsNullOrWhiteSpace(selector.Id) && string.IsNullOrWhiteSpace(selector.Path))) ||
                        cover.Select((selector, index) => cover.Skip(index + 1).Any(other => PlaylistCoverTrack.SameSelector(selector, other))).Any(same => same))
                        throw new JsonException("歌单封面必须选择 4 首可识别的歌曲，且不能重复。");
                }
            }
            foreach (var item in items)
                Playlists.Add(item with { Tracks = item.Tracks.Select(OnlinePlaybackTrack.ForStorage).ToArray() });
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
                firstTrack is null ? Array.Empty<TrackModel>() : new[] { OnlinePlaybackTrack.ForStorage(firstTrack) });
            var next = Playlists.Append(item).ToArray();
            await SaveAsync(next);
            Playlists.Add(item);
            return item;
        }
        finally { _gate.Release(); }
    }

    public async Task<UserPlaylist> RenameAsync(string playlistId, string name)
    {
        ThrowIfLoadFailed();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请输入歌单名称。", nameof(name));
        var trimmed = name.Trim();
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            if (string.Equals(old.Name, trimmed, StringComparison.Ordinal)) return old;
            var updated = old with { Name = trimmed };
            await SaveAsync(Playlists.Select(p => p.Id == playlistId ? updated : p).ToArray());
            Playlists[Playlists.IndexOf(old)] = updated;
            return updated;
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(string playlistId)
    {
        ThrowIfLoadFailed();
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            await SaveAsync(Playlists.Where(p => p.Id != playlistId).ToArray());
            Playlists.Remove(old);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Pass null to restore the generated colour cover, or four distinct songs from this playlist for a collage.</summary>
    public async Task<UserPlaylist> SetCoverAsync(string playlistId, IReadOnlyList<TrackModel>? collageTracks)
    {
        ThrowIfLoadFailed();
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            PlaylistCover? cover = null;
            if (collageTracks is not null)
            {
                if (collageTracks.Count != 4)
                    throw new ArgumentException("拼接封面必须选择 4 首歌。", nameof(collageTracks));
                if (old.Tracks.Count < 4)
                    throw new InvalidOperationException("歌单至少需要 4 首歌才能使用拼接封面。");
                var matched = new List<TrackModel>(4);
                foreach (var chosen in collageTracks)
                {
                    if (chosen is null)
                        throw new ArgumentException("拼接封面必须选择 4 首歌。", nameof(collageTracks));
                    var match = old.Tracks.FirstOrDefault(track => SameTrack(track, chosen));
                    if (match is null)
                        throw new InvalidOperationException("拼接封面只能选择此歌单中的歌曲。");
                    if (string.IsNullOrWhiteSpace(match.Id) && string.IsNullOrWhiteSpace(match.Path))
                        throw new InvalidOperationException("无法用缺少曲目信息的歌曲生成拼接封面。");
                    if (matched.Any(existing => SameTrack(existing, match)))
                        throw new ArgumentException("拼接封面需要 4 首不重复的歌曲。", nameof(collageTracks));
                    matched.Add(match);
                }
                cover = new PlaylistCover(matched.Select(track => new PlaylistCoverTrack(track.Id, track.Path)).ToArray());
            }
            if (old.Cover is null && cover is null) return old;
            if (old.Cover is not null && cover is not null && old.Cover.Tracks.SequenceEqual(cover.Tracks)) return old;
            var updated = old with { Cover = cover };
            await SaveAsync(Playlists.Select(p => p.Id == playlistId ? updated : p).ToArray());
            Playlists[Playlists.IndexOf(old)] = updated;
            return updated;
        }
        finally { _gate.Release(); }
    }

    public Task<UserPlaylist> ResetCoverAsync(string playlistId) => SetCoverAsync(playlistId, null);

    public async Task AddAsync(string playlistId, TrackModel track)
    {
        ThrowIfLoadFailed();
        ArgumentNullException.ThrowIfNull(track);
        await _gate.WaitAsync();
        try
        {
            var old = FindPlaylist(playlistId);
            if (old.Tracks.Any(t => SameTrack(t, track))) return;
            var updated = old with { Tracks = old.Tracks.Append(OnlinePlaybackTrack.ForStorage(track)).ToArray() };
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
            // A collage cover stops applying as soon as one of its four songs is gone.
            if (updated.Cover is not null && updated.CollageTracks.Count != 4)
                updated = updated with { Cover = null };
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
