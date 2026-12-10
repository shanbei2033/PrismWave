using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

[assembly: AvaloniaTestApplication(typeof(PrismWave.Avalonia.Tests.TestApp))]

namespace PrismWave.Avalonia.Tests;

public sealed class TestApp : Application
{
    public TestApp() => Styles.Add(new global::Avalonia.Themes.Fluent.FluentTheme());
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
