using System.Text;
using System.Text.Json;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class UserPlaylistStoreTests
{
    [Fact]
    public async Task AlbumRenameUpdatesEveryPlaylistButOnlyMatchingSourcePaths()
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var a = Track("id1", "online://test/1", "First");
        var b = Track("id2", "online://test/2", "Second");
        var list = await store.CreateAsync("favorites", a);
        await store.AddAsync(list.Id, b);
        await store.CreateAsync("new music", a);
        await store.UpdateAlbumAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { a.Path }, "新专辑");
        var saved = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.All(saved.Playlists, p => Assert.Equal("新专辑", p.Tracks[0].Album));
        Assert.Equal(b.Album, saved.Playlists[0].Tracks[1].Album);
    }

    [Fact]
    public void MissingFileStartsEmptyWithoutCreatingUserData()
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);

        Assert.Null(store.LoadError);
        Assert.Empty(store.Playlists);
        Assert.False(File.Exists(directory.PlaylistsPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(directory.PlaylistsPath)));
    }

    [Fact]
    public async Task PlaylistDoesNotPersistOrReuseAccountPlaybackSessions()
    {
        using var directory = new TemporaryDirectory();
        var track = Track("test:1", "online://test/1") with
        {
            IsRemote = true,
            PlaybackHeaders = new Dictionary<string, string> { ["cOoKie"] = "session=private-value" },
            PlaybackUrl = "https://example.test/song?signature=temporary-value"
        };
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var item = await store.CreateAsync("favorites", track);
        await store.AddAsync(item.Id, track with { Id = "test:2", Path = "online://test/2",
            PlaybackHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer private-value" } });
        var saved = await File.ReadAllTextAsync(directory.PlaylistsPath);
        Assert.DoesNotContain("private-value", saved);
        Assert.DoesNotContain("temporary-value", saved);
        Assert.NotNull(track.PlaybackHeaders);
        Assert.All(store.Playlists[0].Tracks, song => Assert.Equal(song.Path, song.PlaybackSource));

        var legacy = new UserPlaylist("old", "original", [track]);
        await directory.WriteAsync(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { legacy }));
        var reopened = new UserPlaylistStore(directory.PlaylistsPath);
        var restored = Assert.Single(Assert.Single(reopened.Playlists).Tracks);
        Assert.Null(restored.PlaybackHeaders);
        Assert.Equal(track.Path, restored.PlaybackSource);
        await reopened.RenameAsync("old", "renamed");
        Assert.DoesNotContain("private-value", await File.ReadAllTextAsync(directory.PlaylistsPath));
    }

    [Fact]
    public async Task CreateAddRemoveAndReloadPreservePlaylistsAndTrackMetadata()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = Path.Combine(directory.Root, "source.flac");
        await File.WriteAllTextAsync(sourcePath, "source audio must be retained");
        var local = Track("local-1", sourcePath, "本地歌曲");
        var online = Track("online-1", "online://provider/1", "在线歌曲") with
        {
            IsRemote = true,
            Provider = "Provider",
            PlaybackUrl = "https://music.example/1.flac",
            PlaybackHeaders = new Dictionary<string, string> { ["Referer"] = "https://music.example/" },
            DurationSeconds = 183,
            IsFavorite = true,
            OnlineProviderTrackId = "1"
        };
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var playlist = await store.CreateAsync("  晚间歌单 🎵  ", local);
        var other = await store.CreateAsync("另一歌单", online);
        await store.AddAsync(playlist.Id, online);

        var reloaded = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Null(reloaded.LoadError);
        Assert.Equal(new[] { playlist.Id, other.Id }, reloaded.Playlists.Select(p => p.Id));
        var saved = reloaded.Playlists[0];
        Assert.Equal("晚间歌单 🎵", saved.Name);
        Assert.Equal(new[] { local.Id, online.Id }, saved.Tracks.Select(t => t.Id));
        var savedOnline = saved.Tracks[1];
        Assert.True(savedOnline.IsRemote);
        Assert.True(savedOnline.IsFavorite);
        Assert.Equal(online.Provider, savedOnline.Provider);
        Assert.Equal(online.PlaybackUrl, savedOnline.PlaybackUrl);
        Assert.Equal(online.DurationSeconds, savedOnline.DurationSeconds);
        Assert.Equal(online.OnlineProviderTrackId, savedOnline.OnlineProviderTrackId);
        Assert.Equal("https://music.example/", savedOnline.PlaybackHeaders!["Referer"]);
        Assert.Equal(online.Id, Assert.Single(reloaded.Playlists[1].Tracks).Id);

        await reloaded.RemoveAsync(playlist.Id, saved.Tracks[0]);
        var afterRemove = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Equal(online.Id, Assert.Single(afterRemove.Playlists[0].Tracks).Id);
        Assert.Equal(online.Id, Assert.Single(afterRemove.Playlists[1].Tracks).Id);
        Assert.Equal("source audio must be retained", await File.ReadAllTextAsync(sourcePath));
        Assert.Empty(Directory.EnumerateFiles(directory.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("", "", "", "", false)]
    [InlineData(" ", "\t", "\t", " ", false)]
    [InlineData(null, null, null, null, false)]
    [InlineData("", "one.flac", "", "two.flac", false)]
    [InlineData("one", "", "two", "", false)]
    [InlineData("one", " ", "two", "\t", false)]
    [InlineData("one", "One.FLAC", "two", "one.flac", true)]
    [InlineData("same", "one.flac", "same", "two.flac", true)]
    [InlineData("same", "", "same", "", true)]
    [InlineData("CaseSensitive", "one.flac", "casesensitive", "two.flac", false)]
    public void SameTrackRequiresANonblankMatchingIdentifier(
        string? firstId, string? firstPath, string? secondId, string? secondPath, bool expected)
    {
        var first = Track(firstId!, firstPath!, "相同元数据");
        var second = Track(secondId!, secondPath!, "相同元数据");

        Assert.NotSame(first, second);
        Assert.Equal(expected, UserPlaylistStore.SameTrack(first, second));
        Assert.Equal(expected, UserPlaylistStore.SameTrack(second, first));
    }

    [Fact]
    public async Task AnonymousTracksStaySeparateAndOnlyTheChosenInstanceIsRemoved()
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var first = Track("", "", "没有标识的歌曲");
        var second = first with { };
        var playlist = await store.CreateAsync("无标识歌曲", first);
        await store.AddAsync(playlist.Id, second);
        // Re-adding the very same instance is still idempotent.
        await store.AddAsync(playlist.Id, first);
        Assert.Equal(2, store.Playlists[0].Tracks.Count);

        var reloaded = new UserPlaylistStore(directory.PlaylistsPath);
        var tracks = reloaded.Playlists[0].Tracks;
        Assert.Equal(2, tracks.Count);
        Assert.False(UserPlaylistStore.SameTrack(tracks[0], tracks[1]));
        await reloaded.RemoveAsync(playlist.Id, tracks[0]);
        Assert.Same(tracks[1], Assert.Single(reloaded.Playlists[0].Tracks));

        var afterRemove = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Single(afterRemove.Playlists[0].Tracks);
    }

    [Fact]
    public async Task MatchingPathOrIdDoesNotAddADuplicateOrReplaceTheOriginalTrack()
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var first = Track("original", "One.FLAC", "原始元数据");
        var playlist = await store.CreateAsync("去重", first);
        var originalBytes = await File.ReadAllBytesAsync(directory.PlaylistsPath);

        await store.AddAsync(playlist.Id, first with { Id = "another", Path = "one.flac" });
        await store.AddAsync(playlist.Id, first with { Path = "another.flac", Title = "重复条目" });

        Assert.Same(playlist, Assert.Single(store.Playlists));
        Assert.Same(first, Assert.Single(store.Playlists[0].Tracks));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(directory.PlaylistsPath));
        Assert.Single(new UserPlaylistStore(directory.PlaylistsPath).Playlists[0].Tracks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\"歌单\",\"Tracks\":null}]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\"歌单\"}]")]
    [InlineData("[{\"Name\":\"歌单\",\"Tracks\":[]}]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\" \",\"Tracks\":[]}]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\"歌单\",\"Tracks\":[null]}]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\"歌单\",\"Tracks\":[]},null]")]
    [InlineData("[{\"Id\":\"one\",\"Name\":\"第一份\",\"Tracks\":[]},{\"Id\":\"one\",\"Name\":\"重复标识\",\"Tracks\":[]}]")]
    public async Task CorruptFileDoesNotThrowOnLoadAndEveryMutationPreservesItsOriginalBytes(string contents)
    {
        using var directory = new TemporaryDirectory();
        var originalBytes = Encoding.UTF8.GetBytes(contents);
        await directory.WriteAsync(originalBytes);

        var store = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.IsAssignableFrom<JsonException>(store.LoadError);
        Assert.Empty(store.Playlists);
        var track = Track("track-1", "track.flac");
        Func<Task>[] mutations =
        [
            () => store.CreateAsync("禁止覆盖", track),
            () => store.AddAsync("nonexistent", track),
            () => store.RemoveAsync("nonexistent", track),
            () => store.RenameAsync("nonexistent", "禁止覆盖"),
            () => store.DeleteAsync("nonexistent"),
            () => store.SetCoverAsync("nonexistent", null)
        ];
        foreach (var mutate in mutations)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(mutate);
            Assert.Same(store.LoadError, error.InnerException);
            Assert.Contains(directory.PlaylistsPath, error.Message);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(directory.PlaylistsPath));
            Assert.Empty(store.Playlists);
        }
        Assert.Single(Directory.EnumerateFiles(directory.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CorruptBinaryFileIsRetainedByteForByte()
    {
        using var directory = new TemporaryDirectory();
        byte[] originalBytes = [0x7b, 0xff, 0x00, 0x0a];
        await directory.WriteAsync(originalBytes);
        var store = new UserPlaylistStore(directory.PlaylistsPath);

        Assert.NotNull(store.LoadError);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync("新歌单"));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(directory.PlaylistsPath));
    }

    [Fact]
    public async Task ReadFailureIsReportedAndDoesNotTurnIntoAnEmptyWritableStore()
    {
        using var directory = new TemporaryDirectory();
        Directory.CreateDirectory(directory.PlaylistsPath);
        var store = new UserPlaylistStore(directory.PlaylistsPath);

        Assert.NotNull(store.LoadError);
        Assert.Empty(store.Playlists);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAsync("新歌单"));
        Assert.Same(store.LoadError, error.InnerException);
        Assert.True(Directory.Exists(directory.PlaylistsPath));
        Assert.Empty(Directory.EnumerateFiles(directory.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RepairingTheFileRequiresReopeningTheFailedStoreBeforeWriting()
    {
        using var directory = new TemporaryDirectory();
        await directory.WriteAsync(Encoding.UTF8.GetBytes("{broken"));
        var failed = new UserPlaylistStore(directory.PlaylistsPath);
        await directory.WriteAsync(Encoding.UTF8.GetBytes("[]"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.CreateAsync("仍被阻止"));
        Assert.Equal("[]", await File.ReadAllTextAsync(directory.PlaylistsPath));
        var recovered = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Null(recovered.LoadError);
        await recovered.CreateAsync("已恢复");
        Assert.Equal("已恢复", Assert.Single(new UserPlaylistStore(directory.PlaylistsPath).Playlists).Name);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("add")]
    [InlineData("remove")]
    public async Task FailedSaveKeepsMemoryAndOriginalDataAndAllowsRetry(string operation)
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var first = Track("first", "first.flac");
        var second = Track("second", "second.flac");
        var playlist = await store.CreateAsync("原始歌单", first);
        var originalBytes = await File.ReadAllBytesAsync(directory.PlaylistsPath);
        var retainedPath = Path.Combine(directory.Root, "original-playlists.json");
        File.Move(directory.PlaylistsPath, retainedPath);
        // A directory occupying the destination causes a deterministic save error, including when running as admin.
        Directory.CreateDirectory(directory.PlaylistsPath);
        Func<Task> mutate = operation switch
        {
            "create" => () => store.CreateAsync("新的歌单"),
            "add" => () => store.AddAsync(playlist.Id, second),
            "remove" => () => store.RemoveAsync(playlist.Id, first),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        var error = await Record.ExceptionAsync(mutate);
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "保存应当失败。");
        Assert.Same(playlist, Assert.Single(store.Playlists));
        Assert.Same(first, Assert.Single(store.Playlists[0].Tracks));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(retainedPath));
        Assert.Empty(Directory.EnumerateFiles(directory.Root, "*.tmp", SearchOption.AllDirectories));

        Directory.Delete(directory.PlaylistsPath);
        File.Move(retainedPath, directory.PlaylistsPath);
        await mutate();
        var reloaded = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Null(reloaded.LoadError);
        if (operation == "create") Assert.Equal(2, reloaded.Playlists.Count);
        else if (operation == "add") Assert.Equal(new[] { first.Id, second.Id }, reloaded.Playlists[0].Tracks.Select(t => t.Id));
        else Assert.Empty(reloaded.Playlists[0].Tracks);
    }

    [Fact]
    public async Task MissingPlaylistReportsAnActionableErrorWithoutChangingTheFile()
    {
        using var directory = new TemporaryDirectory();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        await store.CreateAsync("保留歌单");
        var originalBytes = await File.ReadAllBytesAsync(directory.PlaylistsPath);
        var track = Track("track-1", "track.flac");

        var addError = await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync("removed", track));
        var removeError = await Assert.ThrowsAsync<InvalidOperationException>(() => store.RemoveAsync("removed", track));
        Assert.Contains("此歌单已不存在", addError.Message);
        Assert.Contains("此歌单已不存在", removeError.Message);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(directory.PlaylistsPath));
        Assert.Single(store.Playlists);
    }

    [Fact]
    public async Task RenameAndDeletePersistWithoutTouchingSourceAudio()
    {
        using var directory = new TemporaryDirectory();
        var sourcePath = Path.Combine(directory.Root, "source.flac");
        await File.WriteAllTextAsync(sourcePath, "source audio");
        var track = Track("local-1", sourcePath, "本地歌曲");
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var first = await store.CreateAsync("旧名称", track);
        var second = await store.CreateAsync("保留的歌单", track);

        var renamed = await store.RenameAsync(first.Id, "  新名称  ");
        Assert.Equal("新名称", renamed.Name);
        Assert.Same(renamed, store.Playlists[0]);
        Assert.Equal(new[] { "新名称", "保留的歌单" },
            new UserPlaylistStore(directory.PlaylistsPath).Playlists.Select(p => p.Name));

        await store.DeleteAsync(first.Id);
        Assert.Equal(second.Id, Assert.Single(store.Playlists).Id);
        Assert.Equal(second.Id, Assert.Single(new UserPlaylistStore(directory.PlaylistsPath).Playlists).Id);
        Assert.Equal("source audio", await File.ReadAllTextAsync(sourcePath));

        var savedBytes = await File.ReadAllBytesAsync(directory.PlaylistsPath);
        await Assert.ThrowsAsync<ArgumentException>(() => store.RenameAsync(second.Id, " \t "));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(first.Id));
        Assert.Equal(savedBytes, await File.ReadAllBytesAsync(directory.PlaylistsPath));
        Assert.Equal(second.Id, Assert.Single(store.Playlists).Id);
    }

    [Fact]
    public async Task CollageCoverRequiresFourDistinctSongsFromThePlaylistAndPersists()
    {
        using var directory = new TemporaryDirectory();
        var tracks = Enumerable.Range(0, 5).Select(i => Track($"id{i}", $"song{i}.flac", $"歌曲{i}")).ToArray();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var playlist = await store.CreateAsync("拼接封面", tracks[0]);
        foreach (var track in tracks.Skip(1)) await store.AddAsync(playlist.Id, track);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SetCoverAsync(playlist.Id, tracks.Take(3).ToArray()));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SetCoverAsync(playlist.Id, new[] { tracks[0], tracks[0], tracks[1], tracks[2] }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SetCoverAsync(playlist.Id, new[] { tracks[0], tracks[1], tracks[2], Track("other", "other.flac") }));
        Assert.Null(store.Playlists[0].Cover);

        var chosen = new[] { tracks[4], tracks[1], tracks[3], tracks[0] };
        var updated = await store.SetCoverAsync(playlist.Id, chosen);
        Assert.Equal(chosen.Select(t => t.Id), updated.CollageTracks.Select(t => t.Id));
        var reloaded = new UserPlaylistStore(directory.PlaylistsPath);
        Assert.Equal(chosen.Select(t => t.Id), reloaded.Playlists[0].CollageTracks.Select(t => t.Id));

        await reloaded.ResetCoverAsync(playlist.Id);
        Assert.Null(new UserPlaylistStore(directory.PlaylistsPath).Playlists[0].Cover);

        var small = await reloaded.CreateAsync("只有三首", tracks[0]);
        await reloaded.AddAsync(small.Id, tracks[1]);
        await reloaded.AddAsync(small.Id, tracks[2]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reloaded.SetCoverAsync(small.Id, tracks.Take(4).ToArray()));
        Assert.Null(reloaded.Playlists.First(p => p.Id == small.Id).Cover);
    }

    [Fact]
    public async Task RemovingAChosenSongClearsOnlyTheCollageCover()
    {
        using var directory = new TemporaryDirectory();
        var tracks = Enumerable.Range(0, 5).Select(i => Track($"id{i}", $"song{i}.flac", $"歌曲{i}")).ToArray();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var playlist = await store.CreateAsync("拼接", tracks[0]);
        foreach (var track in tracks.Skip(1)) await store.AddAsync(playlist.Id, track);
        await store.SetCoverAsync(playlist.Id, tracks.Take(4).ToArray());

        await store.RemoveAsync(playlist.Id, tracks[4]);
        Assert.NotNull(store.Playlists[0].Cover);
        Assert.Equal(tracks.Take(4).Select(t => t.Id), store.Playlists[0].CollageTracks.Select(t => t.Id));

        await store.RemoveAsync(playlist.Id, tracks[2]);
        Assert.Null(store.Playlists[0].Cover);
        Assert.Empty(store.Playlists[0].CollageTracks);
        Assert.Null(new UserPlaylistStore(directory.PlaylistsPath).Playlists[0].Cover);
        Assert.Equal(3, store.Playlists[0].Tracks.Count);
    }

    [Fact]
    public async Task FailedCoverSaveKeepsMemoryAndOriginalFileAndAllowsRetry()
    {
        using var directory = new TemporaryDirectory();
        var tracks = Enumerable.Range(0, 4).Select(i => Track($"id{i}", $"song{i}.flac", $"歌曲{i}")).ToArray();
        var store = new UserPlaylistStore(directory.PlaylistsPath);
        var playlist = await store.CreateAsync("原始封面", tracks[0]);
        foreach (var track in tracks.Skip(1)) await store.AddAsync(playlist.Id, track);
        var originalBytes = await File.ReadAllBytesAsync(directory.PlaylistsPath);
        var retainedPath = Path.Combine(directory.Root, "original-playlists.json");
        File.Move(directory.PlaylistsPath, retainedPath);
        Directory.CreateDirectory(directory.PlaylistsPath);

        var error = await Record.ExceptionAsync(() => store.SetCoverAsync(playlist.Id, tracks));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "保存应当失败。");
        Assert.Null(store.Playlists[0].Cover);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(retainedPath));
        Assert.Empty(Directory.EnumerateFiles(directory.Root, "*.tmp", SearchOption.AllDirectories));

        Directory.Delete(directory.PlaylistsPath);
        File.Move(retainedPath, directory.PlaylistsPath);
        await store.SetCoverAsync(playlist.Id, tracks);
        Assert.Equal(tracks.Select(t => t.Id), store.Playlists[0].CollageTracks.Select(t => t.Id));
    }

    private static TrackModel Track(string id, string path, string title = "歌曲") =>
        new(id, path, title, "艺术家", "专辑", "03:03", null);

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly string _parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PrismWave.UserPlaylistStoreTests"));
        public string Root { get; }
        public string PlaylistsPath => Path.Combine(Root, "data", "playlists.json");

        public TemporaryDirectory()
        {
            Root = Path.Combine(_parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public async Task WriteAsync(byte[] contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlaylistsPath)!);
            await File.WriteAllBytesAsync(PlaylistsPath, contents);
        }

        public void Dispose()
        {
            var fullRoot = Path.GetFullPath(Root);
            if (!string.Equals(Path.GetDirectoryName(fullRoot), _parent, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("测试目录超出临时目录范围。");
            if (Directory.Exists(fullRoot)) Directory.Delete(fullRoot, recursive: true);
        }
    }
}
