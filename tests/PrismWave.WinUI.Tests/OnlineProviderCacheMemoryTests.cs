using System.Collections;
using System.Reflection;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class OnlineProviderCacheMemoryTests
{
    private static object? Invoke(OnlineProviderService service, string name, params object?[] args) =>
        typeof(OnlineProviderService).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, args);
    private static IDictionary Cache(OnlineProviderService service, string name) =>
        (IDictionary)typeof(OnlineProviderService).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service)!;

    [Fact]
    public void UniqueSearchesAndResolutionsAreBoundedAndLatestResultsRemainAvailable()
    {
        using var http = new HttpClient();
        var clock = new ManualClock();
        var service = new OnlineProviderService(httpClient: http, timeProvider: clock);
        for (var i = 0; i < 1000; i++)
        {
            var track = new OnlineProviderTrackModel("netease", i.ToString(), "Song", "Artist", "Album", 180, null);
            Invoke(service, "StoreSearch", i.ToString(), new[] { track });
            Invoke(service, "StoreResolution", i.ToString(), new OnlinePlaybackResolution($"https://audio.test/{i}.mp3", "netease"));
            clock.Now += TimeSpan.FromMilliseconds(1);
        }
        Assert.Equal(128, Cache(service, "_searchCache").Count);
        Assert.Equal(256, Cache(service, "_resolutionCache").Count);
        Assert.False(Cache(service, "_searchCache").Contains("0"));
        Assert.True(Cache(service, "_searchCache").Contains("999"));
        Assert.True(Cache(service, "_resolutionCache").Contains("999"));
    }

    [Fact]
    public void NewActivityPrunesExpiredKeysEvenWhenOldQueriesAreNeverRepeated()
    {
        using var http = new HttpClient();
        var clock = new ManualClock();
        var service = new OnlineProviderService(httpClient: http, timeProvider: clock);
        Invoke(service, "StoreSearch", "old", Array.Empty<OnlineProviderTrackModel>());
        Invoke(service, "StoreResolution", "old", new OnlinePlaybackResolution("https://audio.test/old.mp3", "netease"));
        clock.Now += TimeSpan.FromMinutes(6);
        Invoke(service, "StoreSearch", "new", Array.Empty<OnlineProviderTrackModel>());
        Assert.Single(Cache(service, "_searchCache"));
        Assert.Empty(Cache(service, "_resolutionCache"));
    }

    private sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now = new(2026, 12, 12, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
