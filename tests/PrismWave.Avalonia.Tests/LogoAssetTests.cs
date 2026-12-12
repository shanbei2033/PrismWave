using Avalonia.Platform;
using Avalonia.Headless.XUnit;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class LogoAssetTests
{
    [AvaloniaFact]
    public void LogoAndWindowIconAreEmbeddedAvaloniaResources()
    {
        using var logo = AssetLoader.Open(new Uri("avares://PrismWave.Avalonia/Assets/logo.png"));
        using var icon = AssetLoader.Open(new Uri("avares://PrismWave.Avalonia/Assets/logo.ico"));
        var pngHeader = new byte[8];
        var icoHeader = new byte[4];

        logo.ReadExactly(pngHeader);
        icon.ReadExactly(icoHeader);

        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, pngHeader);
        Assert.Equal(new byte[] { 0, 0, 1, 0 }, icoHeader);
    }
}
