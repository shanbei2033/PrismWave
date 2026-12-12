using System.Text.Json.Nodes;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class LyricsDisplaySettingsTests
{
    [Fact]
    public async Task OldSettingsDefaultTo48AndSelectedSizeSurvivesRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PrismWave-lyrics-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var service = new SettingsService(new FlutterPreferencesMigrationService(), path);
            var oldJson = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            oldJson.Remove("lyricsFontSize");
            await File.WriteAllTextAsync(path, oldJson.ToJsonString());
            var migrated = new SettingsService(new FlutterPreferencesMigrationService(), path);
            Assert.Equal(48, migrated.Current.LyricsFontSize);
            await migrated.SaveAsync(migrated.Current with { LyricsFontSize = 64 });
            Assert.Equal(64, new SettingsService(new FlutterPreferencesMigrationService(), path).Current.LyricsFontSize);
            var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            json["lyricsFontSize"] = 200;
            await File.WriteAllTextAsync(path, json.ToJsonString());
            Assert.Equal(72, new SettingsService(new FlutterPreferencesMigrationService(), path).Current.LyricsFontSize);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(0, 32)] [InlineData(200, 72)] [InlineData(55.6, 56)]
    [InlineData(double.NaN, 48)] [InlineData(double.PositiveInfinity, 48)]
    public void InvalidOrFractionalSizesAreNormalized(double input, double expected) =>
        Assert.Equal(expected, LyricsDisplayDefaults.NormalizeFontSize(input));
}
