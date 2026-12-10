using Avalonia;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave.Avalonia;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Preserve the terminating exception in the application's own diagnostics.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            StartupLog.Write($"fatal.unhandled: terminating={e.IsTerminating}", e.ExceptionObject as Exception);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
