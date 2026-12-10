using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class AudioOutputDevicesTests
{
    [Theory]
    [InlineData("zh-CN", "系统默认", "当前不可用（saved-id）")]
    [InlineData("zh-TW", "系統預設", "目前無法使用（saved-id）")]
    [InlineData("en-US", "System default", "Unavailable (saved-id)")]
    public void Catalog_LocalizesDefaultAndUnavailableSelection(string language, string defaultName, string unavailableName)
    {
        var options = AudioOutputDeviceCatalog.CreateOptions([], "saved-id", SettingsText.For(language));

        Assert.Equal(new AudioOutputDeviceOption("auto", defaultName), options[0]);
        Assert.Equal(new AudioOutputDeviceOption("saved-id", unavailableName), options[1]);
    }

    [Fact]
    public void Catalog_PreservesMissingSavedIdAndRestoresReadableNameWhenDeviceReturns()
    {
        var text = SettingsText.For("en-US");
        var missing = AudioOutputDeviceCatalog.CreateOptions([], "device-guid", text);
        var restored = AudioOutputDeviceCatalog.CreateOptions(
            [new AudioOutputDeviceOption("device-guid", "USB DAC")], "device-guid", text);

        Assert.Equal("device-guid", missing[^1].Id);
        Assert.Equal("Unavailable (device-guid)", missing[^1].DisplayName);
        Assert.Contains(new AudioOutputDeviceOption("device-guid", "USB DAC"), restored);
        Assert.DoesNotContain(restored, option => option.DisplayName.StartsWith("Unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_AlwaysOffersDefaultAndDropsInvalidOrDuplicateNativeEntries()
    {
        var options = AudioOutputDeviceCatalog.CreateOptions(
        [
            new("auto", "native auto"),
            new("speaker-1", "Speakers"),
            new("speaker-1", "Duplicate"),
            new("", "Empty ID"),
            new("headphones", " ")
        ], "speaker-1", SettingsText.For("en-US"));

        Assert.Equal("auto", options[0].Id);
        Assert.Equal("System default", options[0].DisplayName);
        Assert.Equal(3, options.Count);
        Assert.Equal(new AudioOutputDeviceOption("speaker-1", "Speakers"), options[1]);
        Assert.Equal(new AudioOutputDeviceOption("headphones", "headphones"), options[2]);
    }
}