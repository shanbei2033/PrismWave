using System.Xml.Linq;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class FullPlayControlSurfaceOpacityTests
{
    [Fact]
    public void FullPlayControlsUseTranslucentSurfacesAndRetainStateFeedback()
    {
        var document = XDocument.Load(FindFullPlayPage());
        XNamespace xaml = "https://github.com/avaloniaui";
        var styles = document.Root!.Element(xaml + "UserControl.Styles")!;

        AssertSurfaceStyle(styles, "Button.flat /template/ media|RoundedSurface#ButtonSurface", "Transparent");
        AssertSurfaceStyle(styles, "Button.flat:pointerover /template/ media|RoundedSurface#ButtonSurface", "#18FFFFFF");
        AssertSurfaceStyle(styles, "Button.flat:pressed /template/ media|RoundedSurface#ButtonSurface", "#28FFFFFF");
        AssertFocusStyle(styles, "Button.flat:focus-visible /template/ media|RoundedSurface#ButtonSurface");

        AssertSurfaceStyle(styles, "Button.transportPlay /template/ media|RoundedSurface#TransportPlaySurface", "#E6FFFFFF");
        AssertSurfaceStyle(styles, "Button.transportPlay:pointerover /template/ media|RoundedSurface#TransportPlaySurface", "#F2FFFFFF");
        AssertSurfaceStyle(styles, "Button.transportPlay:pressed /template/ media|RoundedSurface#TransportPlaySurface", "#CCD8D8E1");
        AssertFocusStyle(styles, "Button.transportPlay:focus-visible /template/ media|RoundedSurface#TransportPlaySurface");
    }

    private static void AssertSurfaceStyle(XElement styles, string selector, string background)
    {
        var style = styles.Elements().Single(element => (string?)element.Attribute("Selector") == selector);
        Assert.Equal(background, style.Elements().Single(element =>
            (string?)element.Attribute("Property") == "Background").Attribute("Value")!.Value);
    }

    private static void AssertFocusStyle(XElement styles, string selector)
    {
        var style = styles.Elements().Single(element => (string?)element.Attribute("Selector") == selector);
        Assert.Equal("2", style.Elements().Single(element =>
            (string?)element.Attribute("Property") == "BorderThickness").Attribute("Value")!.Value);
        Assert.Equal("#8AB9FF", style.Elements().Single(element =>
            (string?)element.Attribute("Property") == "BorderBrush").Attribute("Value")!.Value);
    }

    private static string FindFullPlayPage()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "PrismWave.Avalonia", "Views", "Player", "FullPlayPage.axaml");
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate FullPlayPage.axaml from the test output directory.");
    }
}
