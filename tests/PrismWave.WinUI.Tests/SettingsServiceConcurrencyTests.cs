using System.Text.Json;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class SettingsServiceConcurrencyTests
{
    [Theory]
    [InlineData("broken json")]
    [InlineData("null")]
    public async Task CorruptSettingsAreBackedUpBeforeRecovery(string original)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"PrismWave.SettingsTests.{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "settings.json");
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllTextAsync(path, original);
            var service = new SettingsService(new FlutterPreferencesMigrationService(), path);
            var backup = Assert.Single(Directory.GetFiles(directory, "settings.json.corrupt.*"));
            Assert.Equal(original, await File.ReadAllTextAsync(backup));
            Assert.NotNull(JsonSerializer.Deserialize<SettingsSnapshot>(await File.ReadAllTextAsync(path), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await service.SaveAsync(service.Current with { Language = "zh-CN" });
            Assert.Equal(original, await File.ReadAllTextAsync(backup));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task PartialSettingsRetainValidPreferencesAndRecoverMissingCollectionsOnce()
    {
        using var directory = new TestSupport.TemporaryMusicLibrary();
        var path = Path.Combine(directory.Root, "settings.json");
        const string original = """
            {"language":"en-US","libraryFolders":null,"favoritePaths":["song.wav",null],
             "onlineLibraryTracks":[null],"onlineCacheDirectory":"bad\u0000path","migration":{}}
            """;
        await File.WriteAllTextAsync(path, original);
        var service = new SettingsService(new FlutterPreferencesMigrationService(), path);
        Assert.Equal("en-US", service.Current.Language);
        Assert.Equal("song.wav", Assert.Single(service.Current.FavoritePaths));
        Assert.Empty(service.Current.LibraryFolders);
        Assert.Empty(service.Current.TrackOrderPaths);
        Assert.Empty(service.Current.FavoriteOrderPaths);
        Assert.Empty(service.Current.HiddenTrackPaths);
        Assert.Empty(service.Current.SearchHistory);
        Assert.Empty(service.Current.Migration.Values);
        Assert.Empty(service.Current.OnlineLibraryTracks!);
        Assert.Empty(service.Current.OnlineCacheDirectory);
        var reopened = new SettingsService(new FlutterPreferencesMigrationService(), path);
        Assert.Equal("song.wav", Assert.Single(reopened.Current.FavoritePaths));
        var backup = Assert.Single(Directory.GetFiles(directory.Root, "settings.json.corrupt.*"));
        Assert.Equal(original, await File.ReadAllTextAsync(backup));
    }

    [Fact]
    public async Task ConcurrentSaves_PersistNewestCompleteSnapshot()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"PrismWave.SettingsTests.{Guid.NewGuid():N}");
        var settingsPath = Path.Combine(directory, "settings.json");
        try
        {
            var service = new SettingsService(new FlutterPreferencesMigrationService(), settingsPath);
            var older = service.Current with { Language = "en-US", OnlineCacheMaximumBytes = 1_000 };
            var newest = older with { Language = "zh-CN", OnlineCacheMaximumBytes = 5_000, FloatingDockEnabled = true };

            await Task.WhenAll(service.SaveAsync(older), service.SaveAsync(newest));

            var persisted = JsonSerializer.Deserialize<SettingsSnapshot>(
                await File.ReadAllTextAsync(settingsPath),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(persisted);
            Assert.Equal("zh-CN", persisted.Language);
            Assert.Equal(5_000, persisted.OnlineCacheMaximumBytes);
            Assert.Equal(newest, service.Current);
            var reopened = new SettingsService(new FlutterPreferencesMigrationService(), settingsPath);
            Assert.True(reopened.Current.FloatingDockEnabled);
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch
            {
            }
        }
    }
}
