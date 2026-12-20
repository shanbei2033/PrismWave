using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PrismWave_WinUI.Infrastructure;

namespace PrismWave.Avalonia;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _windowLifetime = new();
    private readonly TaskCompletionSource _startupReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        var launchSize = WindowLaunchSize.ResolveLaunch(string.Join(" ", args));
        Width = launchSize.Width;
        Height = launchSize.Height;
        StartupLog.Write($"[Avalonia] window launch size: {launchSize.Width}x{launchSize.Height}");
        // Building and shaping the homepage while the wordmark moves can block the
        // UI thread. Prepare the real shell only after the launch sequence finishes.
        LaunchIntro.Completed += (_, _) =>
        {
            ShellHost.Content ??= new Views.Shell.ShellPage();
            _startupReady.TrySetResult();
        };
        Opened += MainWindow_Opened;
        Closed += (_, _) =>
        {
            LaunchIntro.Stop();
            _windowLifetime.Cancel();
            _windowLifetime.Dispose();
            App.Services.Settings.PropertyChanged -= Settings_PropertyChanged;
        };
    }

    private async void MainWindow_Opened(object? sender, EventArgs e)
    {
        ClampToWorkArea();
        UpdateWindowChrome();
        LaunchIntro.Start();
        App.Services.Settings.PropertyChanged += Settings_PropertyChanged;
        try
        {
            // Let the first interactive frame settle; the network request never blocks startup.
            await _startupReady.Task.WaitAsync(_windowLifetime.Token);
            _ = Task.Run(WarmUpTransitionPaths);
            await Task.Delay(900, _windowLifetime.Token);
            await App.Services.About.CheckAtStartupAsync(_windowLifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { StartupLog.Write("Startup update check failed", exception); }
    }

    private static void WarmUpTransitionPaths()
    {
        Controls.Media.SharedCoverLayer.WarmUp();
        Controls.Media.FullPlayColorField.WarmUp();
    }

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "Language" or "Text") UpdateWindowChrome();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty) UpdateWindowChrome();
    }

    private void UpdateWindowChrome()
    {
        // Maximized windows must meet the screen edge; restored windows retain their rounded silhouette.
        if (WindowSurface is not null)
            WindowSurface.CornerRadius = new CornerRadius(WindowState == WindowState.Normal ? 12 : 0);

        if (MinimizeButton is not null && CloseButton is not null)
        {
            var text = App.Services.Settings.Text;
            ToolTip.SetTip(MinimizeButton, text.WindowMinimize);
            AutomationProperties.SetName(MinimizeButton, text.WindowMinimize);
            ToolTip.SetTip(CloseButton, text.WindowClose);
            AutomationProperties.SetName(CloseButton, text.WindowClose);
        }

        if (MaximizeRestoreButton is not null && MaximizeRestoreGlyph is not null)
        {
            var maximized = WindowState == WindowState.Maximized;
            var text = App.Services.Settings.Text;
            var label = maximized ? text.WindowRestore : text.WindowMaximize;
            MaximizeRestoreGlyph.Text = maximized ? "\uE923" : "\uE922";
            ToolTip.SetTip(MaximizeRestoreButton, label);
            AutomationProperties.SetName(MaximizeRestoreButton, label);
        }
    }

    /// <summary>高 DPI 小屏（如 1368x912 逻辑）下钳制窗口不超出工作区并重新居中。</summary>
    private void ClampToWorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var maxWidth = area.Width / scale;
        var maxHeight = area.Height / scale;
        var resized = false;
        if (Width > maxWidth)
        {
            Width = maxWidth;
            resized = true;
        }

        if (Height > maxHeight)
        {
            Height = maxHeight;
            resized = true;
        }

        if (resized)
        {
            var left = area.X + (area.Width - (int)(Width * scale)) / 2;
            var top = area.Y + (area.Height - (int)(Height * scale)) / 2;
            Position = new PixelPoint(left, top);
            StartupLog.Write($"[Avalonia] window clamped to {Width:0}x{Height:0} (screen {area.Width}x{area.Height} @{scale:0.##})");
        }
    }

    private void TitleBarDragRegion_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
        }
        else if (e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }

        e.Handled = true;
    }

    private void MinimizeButton_Click(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeRestoreButton_Click(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        if (CanResize)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
    }
}
