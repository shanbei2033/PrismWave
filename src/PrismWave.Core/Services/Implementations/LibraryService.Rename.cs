using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Services.Implementations;

public sealed partial class LibraryService
{
    private bool _renamingAlbum;

    public async Task RenameAlbumAsync(AlbumModel album, string title)
    {
        title = title.Trim();
        if (title.Length is 0 or > 255 || title.Any(char.IsControl))
            throw new ArgumentException("请输入 1 到 255 个字符的专辑名称。");
        if (title == album.Title) return;
        if (IsScanning || _renamingAlbum) throw new InvalidOperationException("曲库正在更新，请稍后重试。");
        await _folderMutationGate.WaitAsync();
        try
        {
            if (IsScanning) throw new InvalidOperationException("请等待扫描完成后重试。");
            _renamingAlbum = true;
            var tracks = GetAlbumTracks(album.Id);
            if (tracks.Count == 0 || tracks.Count != album.TrackCount)
                throw new InvalidOperationException("专辑曲目已变动，请重新选择专辑。");
            if (tracks.Any(NavidromeTrackIdentity.IsNavidromeTrack))
                throw new InvalidOperationException("远程 Navidrome 服务器的歌曲暂不支持修改专辑标签。");
            var targetId = AlbumIdOf(tracks[0] with { Album = title });
            if (!targetId.Equals(album.Id, StringComparison.OrdinalIgnoreCase) && _albumTracks.Contains(targetId))
                throw new InvalidOperationException("这位艺术家已有同名专辑，请换一个名称。");
            var paths = tracks.Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var local = tracks.Where(t => !t.IsRemote).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            var online = tracks.Where(t => t.IsRemote).Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var batch = new AlbumTagBatch();
            try
            {
                await Task.Run(() => batch.Write(local, title));
                if (!paths.SetEquals(GetAlbumTracks(album.Id).Select(t => t.Path)))
                    throw new InvalidOperationException("专辑曲目已变动，请重新选择专辑。");
                if (online.Count > 0)
                {
                    var previous = _settingsService.Current;
                    var changed = (previous.OnlineLibraryTracks ?? []).Select(entry =>
                    {
                        var path = FromEntry(entry).Path;
                        return online.Remove(path) ? entry with { Album = title, Path = path } : entry;
                    }).ToArray();
                    if (online.Count != 0) throw new InvalidOperationException("在线曲库已变化，请刷新后重试。");
                    try { await SaveSettingsAsync(previous with { OnlineLibraryTracks = changed }); }
                    catch
                    {
                        if (ReferenceEquals(_settingsService.Current.OnlineLibraryTracks, changed))
                            await SaveSettingsAsync(_settingsService.Current with { OnlineLibraryTracks = previous.OnlineLibraryTracks });
                        throw;
                    }
                }
            }
            catch (Exception error)
            {
                var failures = await Task.Run(batch.Rollback);
                if (failures.Count > 0)
                    throw new IOException($"恢复部分文件失败，已保留原文件备份：{string.Join("、", failures)}", error);
                throw;
            }
            finally { await Task.Run(batch.Cleanup); }

            for (var i = 0; i < _tracks.Count; i++)
            {
                var track = _tracks[i];
                if (paths.Contains(track.Path)) _tracks[i] = track with { Album = title,
                    FileSizeBytes = batch.Sizes.GetValueOrDefault(track.Path, track.FileSizeBytes) };
            }
            for (var i = 0; i < _localTracks.Count; i++)
            {
                var track = _localTracks[i];
                if (paths.Contains(track.Path)) _localTracks[i] = track with { Album = title,
                    FileSizeBytes = batch.Sizes.GetValueOrDefault(track.Path, track.FileSizeBytes) };
            }
            RebuildDerivedCollections(_settingsService.Current.FavoriteOrderPaths);
            Notify();
        }
        finally { _renamingAlbum = false; _folderMutationGate.Release(); }
    }

    // Stage and reread every tag before touching any original. Backups stay beside the files
    // until both the last replacement and the online metadata save have succeeded.
    private sealed class AlbumTagBatch
    {
        private sealed record Entry(string Source, string Staged, string Backup, long Length, DateTime Modified);
        private readonly List<Entry> _staged = [];
        private readonly List<Entry> _replaced = [];
        public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Write(IEnumerable<TrackModel> tracks, string title)
        {
            foreach (var track in tracks)
            {
                var file = new FileInfo(track.Path);
                if (!file.Exists || file.IsReadOnly || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"无法写入 {file.Name}。请检查文件是否存在、可写且不是链接。");
                var stem = Path.Combine(file.DirectoryName!, $".prism-{Guid.NewGuid():N}");
                var entry = new Entry(file.FullName, stem + file.Extension, stem + ".bak", file.Length, file.LastWriteTimeUtc);
                _staged.Add(entry);
                File.Copy(entry.Source, entry.Staged);
                using (var audio = TagLib.File.Create(entry.Staged))
                {
                    if (!audio.Writeable || audio.PossiblyCorrupt) throw new IOException($"无法安全写入 {file.Name} 的标签。");
                    if (!string.IsNullOrWhiteSpace(audio.Tag.Album) && audio.Tag.Album.Trim() != track.Album.Trim())
                        throw new IOException($"{file.Name} 的标签已变化，请重新扫描后再试。");
                    audio.Tag.Album = title;
                    audio.Save();
                }
                using var check = TagLib.File.Create(entry.Staged);
                if (check.Tag.Album != title) throw new IOException($"{file.Name} 的专辑标签写入校验失败。");
                Sizes[track.Path] = new FileInfo(entry.Staged).Length;
            }
            foreach (var entry in _staged)
            {
                var file = new FileInfo(entry.Source);
                if (file.Length != entry.Length || file.LastWriteTimeUtc != entry.Modified)
                    throw new IOException($"{file.Name} 已被其他程序修改，请重新扫描。");
                File.Replace(entry.Staged, entry.Source, entry.Backup);
                _replaced.Add(entry);
            }
        }

        public List<string> Rollback()
        {
            var failures = new List<string>();
            foreach (var entry in _replaced.AsEnumerable().Reverse())
            {
                try { File.Move(entry.Backup, entry.Source, overwrite: true); }
                catch (Exception) { failures.Add(entry.Backup); }
            }
            _replaced.Clear(); // Never delete a backup that failed to restore.
            return failures;
        }

        public void Cleanup()
        {
            foreach (var path in _staged.Select(e => e.Staged).Concat(_replaced.Select(e => e.Backup)))
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
