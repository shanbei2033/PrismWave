using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Settings;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class AboutSettingsUiTests
{
    [AvaloniaTheory]
    [InlineData("zh-CN", "让音乐，自在流淌。")]
    [InlineData("zh-TW", "讓音樂，自在流淌。")]
    [InlineData("en-US", "Let the music flow.")]
    public async Task AboutRendersLocalizedTaglineAndWorkingAutoToggle(string language, string expectedTagline)
    {
        var settings = new MemorySettings(language);
        var updates = new UpdateStub();
        var vm = new AboutSettingsViewModel(settings, updates, new UiDispatcher());
        var panel = new AboutSettingsPanel(vm);
        var window = CreateWindow(panel, 760, 560);
        window.Show();
        try
        {
            Render(window);
            Assert.Equal(vm.CurrentVersion, FindLabel(panel, vm.CurrentVersion).Text);
            Assert.Same(vm, panel.DataContext);
            Assert.Equal(expectedTagline, FindLabel(panel, expectedTagline).Text);
            Assert.Equal(vm.UpdateStatusText, FindLabel(panel, vm.UpdateStatusText).Text);

            var button = FindButton(panel, vm.UpdateButtonText);
            Assert.True(button.IsEffectivelyEnabled);
            var toggle = panel.GetVisualDescendants().OfType<ToggleSwitch>().Single();
            Assert.True(toggle.IsChecked);
            Save(window, "about-flat-" + language + ".png");

            var switchTarget = toggle.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "PART_SwitchKnob") ?? toggle;
            Click(window, switchTarget);
            Render(window);
            Assert.False(settings.Current.AutoCheckUpdate);
            Assert.False(toggle.IsChecked);

            await vm.CheckUpdateCommand.ExecuteAsync(null);
            Render(window);
            Assert.Equal(vm.UpdateStatusText, FindLabel(panel, vm.UpdateStatusText).Text);
            Assert.True(FindButton(panel, vm.Text.DownloadUpdate).IsVisible);
            AssertFitsWindow(button, BoundsIn(button, window), window);
            Save(window, "about-flat-result-" + language + ".png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task UpdateStatesFitAndStaySeparatedInNarrowWindow()
    {
        const double narrowWidth = 300;
        var settings = new MemorySettings("en-US");
        var updates = new UpdateStub();
        var vm = new AboutSettingsViewModel(settings, updates, new UiDispatcher());
        var panel = new AboutSettingsPanel(vm);
        var window = CreateWindow(panel, narrowWidth, 540);
        TaskCompletionSource<UpdateCheckResult>? pendingResult = null;
        window.Show();
        try
        {
            Render(window);
            AssertStateAndGeometry(window, panel, vm);
            Save(window, "about-flat-not-checked.png");

            pendingResult = updates.DeferNextCheck();
            var checkTask = vm.CheckUpdateCommand.ExecuteAsync(null);
            Render(window);
            Assert.True(vm.IsCheckingUpdate);
            AssertStateAndGeometry(window, panel, vm);
            Save(window, "about-flat-checking.png");

            pendingResult.SetResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate, updates.CurrentVersion, updates.CurrentVersion));
            await checkTask;
            pendingResult = null;
            Render(window);
            Assert.False(vm.IsCheckingUpdate);
            AssertStateAndGeometry(window, panel, vm);
            Save(window, "about-flat-up-to-date.png");

            updates.Result = new UpdateCheckResult(UpdateCheckStatus.Failed, updates.CurrentVersion, Error: "offline");
            await vm.CheckUpdateCommand.ExecuteAsync(null);
            Render(window);
            AssertStateAndGeometry(window, panel, vm);
            Save(window, "about-flat-failed.png");

            updates.Result = new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, updates.CurrentVersion, "2.1.0",
                ReleaseNotesUrl: "https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0");
            await vm.CheckUpdateCommand.ExecuteAsync(null);
            Render(window);
            AssertStateAndGeometry(window, panel, vm);
            Assert.True(FindButton(panel, vm.Text.DownloadUpdate).IsEffectivelyVisible);
            Save(window, "about-flat-update-available.png");
        }
        finally
        {
            pendingResult?.TrySetResult(updates.Result);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReminderStaysBelowWindowButtonsAndDismissClickPersistsVersion()
    {
        var settings = new MemorySettings("en-US");
        var vm = new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher());
        var notice = new UpdateNotification(vm) { HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new Thickness(16, 58, 16, 16) };
        var root = new Panel();
        root.Children.Add(new Border { Background = Brushes.Black });
        root.Children.Add(notice);
        var window = CreateWindow(root, 980, 620);
        window.Show();
        try
        {
            await vm.CheckAtStartupAsync();
            Render(window);
            var reveal = notice.FindControl<AnimatedReveal>("NotificationReveal")!;
            await reveal.TransitionTask;
            Render(window);
            Assert.True(reveal.IsVisible);
            Assert.True(notice.Bounds.Top >= 46);
            Assert.True(notice.Bounds.Right <= window.Bounds.Width - 15);
            Save(window, "about-flat-reminder.png");
            Click(window, notice.FindControl<Button>("DismissUpdateButton")!);
            if (vm.DismissUpdateCommand.ExecutionTask is { } task) await task;
            Render(window);
            Assert.False(vm.IsUpdateNotificationVisible);
            Assert.Equal("2.1.0", settings.Current.IgnoredUpdateVersion);
            Assert.False(reveal.IsHitTestVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1280)]
    [InlineData(1440)]
    [InlineData(1600)]
    [InlineData(1920)]
    public async Task PatchButtonsFitAboutAndNotificationWithBothSidebarWidths(int width)
    {
        foreach (var pane in new[] { 216, 64 })
        {
            var updates = new UpdateStub();
            updates.Result = updates.Result with { Patch = new UpdatePatch("patch", 134217728, "hash") };
            var vm = new AboutSettingsViewModel(new MemorySettings("en-US"), updates, new UiDispatcher(), shutdown: () => Assert.Fail());
            var panel = new AboutSettingsPanel(vm) { Margin = new Thickness(pane, 0, 0, 0) };
            var notice = new UpdateNotification(vm) { HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top, Margin = new Thickness(16, 58, 16, 16) };
            var window = CreateWindow(new Panel { Children = { panel, notice } }, width, 720);
            window.Show();
            try
            {
                await vm.CheckAtStartupAsync();
                Render(window);
                await notice.FindControl<AnimatedReveal>("NotificationReveal")!.TransitionTask;
                for (var step = 0; step < 2; step++)
                {
                    Render(window);
                    foreach (var host in new Control[] { panel, notice })
                    {
                        var main = FindButton(host, vm.DownloadButtonText);
                        var full = FindButton(host, vm.Text.FullUpdate);
                        AssertFitsWindow(main, BoundsIn(main, window), window);
                        AssertFitsWindow(full, BoundsIn(full, window), window);
                        Assert.False(BoundsIn(main, window).Intersects(BoundsIn(full, window)));
                    }
                    Save(window, $"patch-{width}-{pane}-{step}.png");
                    if (step == 0) await vm.DownloadUpdateCommand.ExecuteAsync(null);
                }
                Assert.Equal(vm.Text.RestartUpdate, vm.DownloadButtonText);
            }
            finally { window.Close(); }
        }
    }

    private static void AssertStateAndGeometry(Window window, AboutSettingsPanel panel, AboutSettingsViewModel vm)
    {
        var title = FindLabel(panel, vm.Text.CheckForUpdates);
        var status = FindLabel(panel, vm.UpdateStatusText);
        var button = FindButton(panel, vm.UpdateButtonText);
        var titleRect = BoundsIn(title, window);
        var statusRect = BoundsIn(status, window);
        var buttonRect = BoundsIn(button, window);

        AssertFitsWindow(title, titleRect, window);
        AssertFitsWindow(status, statusRect, window);
        AssertFitsWindow(button, buttonRect, window);
        Assert.True(titleRect.Left < buttonRect.Left && titleRect.Right <= buttonRect.Left + 1, "The update heading must remain fully left of the check button.");
        Assert.True(statusRect.Left < buttonRect.Left && statusRect.Right <= buttonRect.Left + 1, "The update status must remain fully left of the check button.");
        Assert.True(title.DesiredSize.Width <= title.Bounds.Width + 1,
            $"The update heading needs {title.DesiredSize.Width:0.##} px but has {title.Bounds.Width:0.##} px at width {window.Bounds.Width:0.##}.");
        Assert.True(status.DesiredSize.Width <= status.Bounds.Width + 1,
            $"The update status needs {status.DesiredSize.Width:0.##} px but has {status.Bounds.Width:0.##} px at width {window.Bounds.Width:0.##}.");
        foreach (var label in new[] { title, status })
        {
            Assert.True(label.TextLayout.WidthIncludingTrailingWhitespace <= label.Bounds.Width + 1,
                $"The rendered text '{label.Text}' extends beyond its available width.");
            Assert.True(label.TextLayout.Height <= label.Bounds.Height + 1,
                $"The rendered text '{label.Text}' extends beyond its available height.");
            Assert.All(label.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
        }
        Assert.Equal(vm.UpdateStatusText, status.Text);
    }

    private static TextBlock FindLabel(Control root, string text)
    {
        var matches = root.GetVisualDescendants().OfType<TextBlock>()
            .Where(label => label.Text == text && !label.GetVisualAncestors().OfType<Button>().Any());
        return Assert.Single(matches);
    }

    private static Button FindButton(Control root, string label)
    {
        var matches = root.GetVisualDescendants().OfType<Button>()
            .Where(button => button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == label));
        return Assert.Single(matches);
    }

    private static Rect BoundsIn(Control control, Visual root)
    {
        var origin = control.TranslatePoint(default, root);
        Assert.True(origin.HasValue, "The control must be attached to the rendered visual tree.");
        return new Rect(origin!.Value, control.Bounds.Size);
    }

    private static void AssertFitsWindow(Control control, Rect rect, Window window)
    {
        Assert.True(rect.Width > 0 && rect.Height > 0, "Visible controls must have rendered bounds.");
        Assert.True(rect.Left >= -1 && rect.Top >= -1, $"Control starts outside the window: {rect}.");
        Assert.True(rect.Right <= window.Bounds.Width + 1 && rect.Bottom <= window.Bounds.Height + 1,
            $"Control extends outside the window: {rect} in {window.Bounds}.");
    }

    private static Window CreateWindow(Control content, double width, double height)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = width, Height = height, Content = content,
            Background = SolidColorBrush.Parse("#17171B"), Foreground = Brushes.White, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false, CustomAccentColor = Color.Parse("#F4617E") });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        return window;
    }

    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(folder, name));
    }

    private sealed class UpdateStub : IUpdateService, IIncrementalUpdateService
    {
        public Task PrepareAsync(UpdateCheckResult release, IProgress<int> progress, CancellationToken token) => Task.CompletedTask;
        public Task StartInstallerAsync(UpdateCheckResult release, CancellationToken token) => throw new NotSupportedException();
        private TaskCompletionSource<UpdateCheckResult>? _nextCheck;
        public string CurrentVersion => "2.0.0";
        public UpdateCheckResult Result { get; set; } = new(UpdateCheckStatus.UpdateAvailable, "2.0.0", "2.1.0",
            ReleaseNotesUrl: "https://github.com/shanbei2033/PrismWave/releases/tag/v2.1.0");

        public TaskCompletionSource<UpdateCheckResult> DeferNextCheck()
        {
            var source = new TaskCompletionSource<UpdateCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref _nextCheck, source, null) is not null)
                throw new InvalidOperationException("A deferred update check is already queued.");
            return source;
        }

        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
            Interlocked.Exchange(ref _nextCheck, null)?.Task ?? Task.FromResult(Result);
    }

    private sealed class MemorySettings(string language) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(language, false, true, AudioOutputPolicy.WasapiSharedId,
            "auto", true, 220, [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }

    private sealed class UiDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => Dispatcher.UIThread.CheckAccess();
        public void Enqueue(Action action) { if (HasThreadAccess) action(); else Dispatcher.UIThread.Post(action); }
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }
}
