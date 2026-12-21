using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave.Avalonia;

public partial class App : Application
{
    public static AppServices Services { get; private set; } = null!;

    /// <summary>启动参数（供测试用 --goto 路由等场景）。</summary>
    public static string[] LaunchArgs { get; private set; } = Array.Empty<string>();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            LaunchArgs = desktop.Args ?? Array.Empty<string>();
            StartupLog.Write("PrismWave.Avalonia starting");
            Services = AppServices.Create(() => desktop.MainWindow);
            desktop.MainWindow = new MainWindow(desktop.Args ?? Array.Empty<string>());
            desktop.Exit += (_, _) =>
            {
                Services.Home.LeaveHome();
                try { Services.ListeningHistory.FlushAsync().Wait(TimeSpan.FromSeconds(2)); }
                catch (AggregateException error) { StartupLog.Write("Listening history flush failed", error); }
            };
            _ = InitializeLibraryAsync();
            if (Services.SettingsService.Current.OnlineModeEnabled)
            {
                _ = PrewarmCommunityTtmlIndexesAsync();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>后台预热社区 TTML 歌词索引（仅在开启在线模式时触发）。</summary>
    private static async Task PrewarmCommunityTtmlIndexesAsync()
    {
        try
        {
            await Services.CommunityTtmlLyricsClient.PrewarmIndexesAsync();
        }
        catch (Exception exception)
        {
            StartupLog.Write("Avalonia community TTML prewarm failed", exception);
        }
    }

    /// <summary>对齐 WinUI OnLaunched：启动时初始化本地曲库（扫描已配置文件夹）。</summary>
    private static async Task InitializeLibraryAsync()
    {
        try
        {
            await Services.LibraryService.InitializeAsync();
            Services.Home.LibraryInitialized();
            StartupLog.Write("Local library initialized");
        }
        catch (Exception exception)
        {
            StartupLog.Write("Avalonia library init failed", exception);
        }
    }
}
