using PrismWave.Avalonia.Views.Dialogs;
using PrismWave.Avalonia.Views.Player;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Shell;
using PrismWave.Avalonia.Views.Settings;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class SettingsPageUiTests
{
    [Theory]
    [InlineData(29, 29, 34)]
    [InlineData(255, 255, 255)]
    [InlineData(255, 18, 185)]
    public void DockKeepsLightTextReadableOverArtwork(byte red, byte green, byte blue)
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(640, 92));
        using var glass = new DockGlass.Frost(new Rect(0, 0, 640, 92));
        surface.Canvas.Clear(new SkiaSharp.SKColor(red, green, blue));
        glass.Paint(surface, surface.Canvas, 1);
        using var tint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColor.Parse("3823232D") };
        surface.Canvas.DrawRect(0, 0, 640, 92, tint);
        using var frame = surface.Snapshot();
        using var bitmap = SkiaSharp.SKBitmap.FromImage(frame);
        static double Linear(byte v) => v <= 10 ? v / 3294.6 : Math.Pow((v / 255d + .055) / 1.055, 2.4);
        foreach (var y in new[] { 15, 46, 77 })
        {
            var bg = bitmap.GetPixel(320, y);
            var luminance = .2126 * Linear(bg.Red) + .7152 * Linear(bg.Green) + .0722 * Linear(bg.Blue);
            Assert.True((Linear(240) + .05) / (luminance + .05) >= 4.5);
        }
    }

    [Fact]
    public void DockTracksPartialAlbumRepaintWithoutWaitingForFullRedraw()
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(360, 150));
        var canvas = surface.Canvas;
        canvas.Scale(1.5f);
        using var glass = new DockGlass.Frost(new Rect(0, 0, 240, 100));
        canvas.Clear(SkiaSharp.SKColors.Yellow);
        glass.Paint(surface, canvas, 1);
        using var initial = surface.Snapshot();
        using var original = SkiaSharp.SKBitmap.FromImage(initial);
        foreach (var color in new[] { SkiaSharp.SKColors.Black, SkiaSharp.SKColors.Blue })
        {
            using var restore = new SkiaSharp.SKAutoCanvasRestore(canvas);
            canvas.ClipRect(new SkiaSharp.SKRect(50, 0, 190, 100));
            canvas.Clear(color);
            glass.Paint(surface, canvas, 1);
            using var frame = surface.Snapshot();
            using var pixels = SkiaSharp.SKBitmap.FromImage(frame);
            var center = pixels.GetPixel(180, 75);
            Assert.Equal(0, center.Red);
            Assert.Equal(0, center.Green);
            Assert.Equal(color.Blue > 0, center.Blue > 100);
            Assert.Equal(original.GetPixel(40, 75), pixels.GetPixel(40, 75));
        }
    }

    [Fact]
    public void PartialVolumeRepaintDoesNotBlurThePreviousFramesControls()
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(240, 100));
        var canvas = surface.Canvas;
        using var glass = new DockGlass.Frost(new Rect(0, 0, 240, 100));
        canvas.Clear(SkiaSharp.SKColors.Black);
        glass.Paint(surface, canvas, 1);
        using var ink = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White };
        canvas.DrawRect(60, 10, 46, 80, ink);
        canvas.ClipRect(new SkiaSharp.SKRect(106, 30, 144, 70));
        glass.Paint(surface, canvas, 1);
        using var output = surface.Snapshot();
        using var bitmap = SkiaSharp.SKBitmap.FromImage(output);
        Assert.Equal(SkiaSharp.SKColors.Black, bitmap.GetPixel(107, 50));
    }

    [AvaloniaFact]
    public async Task SettingsTabsAnimateInBothDirectionsAndRespectReducedMotion()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;
        var page = new SettingsPage();
        var window = CreateWindow(page);
        window.Show();
        try
        {
            Render(window);
            var tabs = page.FindControl<TabControl>("SettingsTabs")!;
            Control Selected() => (Control)((TabItem)tabs.SelectedItem!).Content!;
            foreach (var index in new[] { 1, 2, 3, 4, 5, 0 })
            {
                tabs.SelectedIndex = index;
                Render(window);
                await Task.Delay(55);
                Render(window);
                Assert.InRange(Selected().Opacity, .25, .9999);
                Assert.Equal(index == 0 ? -1 : 1, Math.Sign(Assert.IsType<TranslateTransform>(Selected().RenderTransform).X));
            }
            MotionPreferences.AnimationsEnabled = false;
            Render(window);
            Assert.Equal(1, Selected().Opacity);
            tabs.SelectedIndex = 3;
            Render(window);
            Assert.Equal(1, Selected().Opacity);
            Assert.Equal(0, Assert.IsType<TranslateTransform>(Selected().RenderTransform).X);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CompactNavigationSeparatesOnlineAndLibraryGroupsOnlyWhenOnline()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings("zh-CN");
        await settings.SaveAsync(settings.Current with { ExperimentalFeaturesEnabled = true, OnlineModeEnabled = true });
        var vm = new ShellViewModel(settings, Stub<ILibraryService>.Create(),
            new PlaybackViewModel(Stub<IPlaybackService>.Create(), Stub<ILyricsService>.Create()));
        var shell = new ShellPage(vm, _ => new Border());
        var window = CreateWindow(shell);
        window.Show();
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = false;
            Render(window);
            double Y(string name) => shell.FindControl<Button>(name)!.TranslatePoint(default, window)!.Value.Y;
            var top = Y("HomeNav");
            var step = Y("SearchNav") - top;
            Assert.Equal(step, Y("HitsNav") - Y("SearchNav"));
            Assert.Equal(step + 26, Y("LibraryNav") - Y("HitsNav"));
            Assert.Equal(step * 4, Y("PlaylistsNav") - Y("LibraryNav"));
            await settings.SaveAsync(settings.Current with { OnlineModeEnabled = false });
            Render(window);
            Assert.Equal(top, Y("LibraryNav"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EmbeddedEqualizerAndFullPlayShareLiveChangesWithoutStaleWrites()
    {
        var eq = new Equalizer();
        var embedded = new EqualizerDialog(eq);
        var popup = new EqualizerDialog(eq);
        var window = CreateWindow(new StackPanel { Children = { embedded, popup } });
        window.Show();
        try
        {
            Render(window);
            embedded.FindControl<ComboBox>("Presets")!.SelectedIndex = 1;
            Assert.Equal(1, popup.FindControl<ComboBox>("Presets")!.SelectedIndex);
            popup.FindControl<ComboBox>("Presets")!.SelectedIndex = 3;
            Assert.Equal(3, embedded.FindControl<ComboBox>("Presets")!.SelectedIndex);
            Assert.True(embedded.FindControl<ToggleSwitch>("EnabledToggle")!.IsChecked);
            Assert.Equal(3, embedded.GetVisualDescendants().OfType<Slider>().ElementAt(7).Value);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FloatingDockKeepsSearchCompactAndGenresBalanced()
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings("zh-CN");
        await settings.SaveAsync(settings.Current with { FloatingDockEnabled = true });
        var playback = new PlaybackViewModel(Stub<IPlaybackService>.Create(), Stub<ILyricsService>.Create());
        var vm = new ShellViewModel(settings, Stub<ILibraryService>.Create(), playback);
        var search = new TextBox { Watermark = "Search" };
        var genres = new PrismWave.Avalonia.Controls.Home.GenreExplorer
        {
            GenreSections = new[] { "pop", "rock", "electronic", "indie", "hiphop", "rnb", "jazz", "ambient" }
                .Select(id => new HomeSectionModel("style-" + id, id, "", [])).ToArray()
        };
        var window = CreateWindow(new ShellPage(vm, _ => new StackPanel { Children = { search, genres } }));
        window.Width = 980;
        window.Show();
        try
        {
            Render(window);
            Assert.False(vm.IsPlayerExpanded);
            Assert.InRange(search.Bounds.Height, 24, 48);
            var rows = genres.GetVisualDescendants().OfType<Button>().GroupBy(b => b.TranslatePoint(default, genres)!.Value.Y);
            Assert.Equal(new[] { 4, 4 }, rows.Select(row => row.Count()));
            Save(window, "dock-search-genres.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(980)] [InlineData(1280)] [InlineData(1440)] [InlineData(1600)] [InlineData(1920)]
    public async Task EqualizerFitsFromPlaybackSettingsAndFullPlay(int width)
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings("zh-CN");
        var folders = Stub<IMusicFolderPicker>.Create();
        var library = Stub<ILibraryService>.Create();
        var service = Stub<IPlaybackService>.Create();
        var vm = new SettingsViewModel(settings, new LibraryFolderManagerViewModel(library, folders, settings),
            service, Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            Stub<IOnlineAccountService>.Create(), folders, Stub<IOnlineAudioCache>.Create(), new DeviceStub());
        var page = new SettingsPage(vm);
        var playback = new PlaybackViewModel(service, Stub<ILyricsService>.Create());
        var shellVm = new ShellViewModel(settings, library, playback);
        shellVm.Navigate("Settings");
        var shell = new ShellPage(shellVm, route => route == "FullPlay" ? new FullPlayPage(playback) : page);
        var window = CreateWindow(shell);
        window.Width = width;
        window.Height = 900;
        window.Show();
        async Task InvokeAsync(Button button)
        {
            // Headless hit testing can still refer to the frame before the menu opened.
            Visual? hit = null;
            for (var frame = 0; frame < 20; frame++)
            {
                Render(window);
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                hit = window.InputHitTest(center) as Visual;
                if (hit == button || (hit != null && button.IsVisualAncestorOf(hit)))
                {
                    button.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                await Task.Delay(16);
            }
            Assert.Fail($"{button.Name} obscured by {hit}");
        }
        try
        {
            foreach (var expanded in new[] { true, false })
            {
                shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
                page.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 2;
                Render(window);
                var editor = page.FindControl<EqualizerDialog>("PlaybackEqualizer")!;
                var panel = page.FindControl<Border>("EqualizerPanel")!;
                Assert.Equal(width == 980 ? 1 : 0, Grid.GetRow(panel));
                Assert.True(editor.IsEffectivelyVisible);
                Assert.Equal(10, editor.GetVisualDescendants().OfType<Slider>().Count());
                Assert.True(editor.Bounds.Width <= panel.Bounds.Width);
                Save(window, $"eq-settings-{width}-{expanded}.png");
                shellVm.Navigate("FullPlay");
                Render(window);
                var full = shell.GetVisualDescendants().OfType<FullPlayPage>().Single();
                var toggle = full.FindControl<Button>("LyricsToolsToggleButton")!;
                Assert.True(toggle.Focus(NavigationMethod.Tab));
                Render(window);
                Assert.Equal(1, full.FindControl<StackPanel>("LyricsTools")!.Opacity);
                await InvokeAsync(toggle);
                Render(window);
                var eq = full.FindControl<Button>("EqualizerButton")!;
                Assert.True(eq.IsEffectivelyVisible && eq.Bounds.Width >= 40);
                var origin = eq.TranslatePoint(default, window)!.Value;
                Assert.InRange(window.ClientSize.Width - origin.X - eq.Bounds.Width, 0, 60);
                Assert.InRange(origin.Y, 450, 855);
                var controls = Assert.IsType<Grid>(full.FindControl<Button>("PlayPauseButton")!.Parent);
                Assert.True(controls.TranslatePoint(default, window)!.Value.X + controls.Bounds.Width <= origin.X);
                Save(window, $"eq-full-{width}-{expanded}.png");
                await InvokeAsync(eq);
                Render(window);
                await Task.Delay(250);
                Render(window);
                var dialog = window.GetVisualDescendants().OfType<FluentAvalonia.UI.Controls.ContentDialog>().Single();
                var popup = Assert.IsType<EqualizerDialog>(dialog.Content);
                var bands = popup.GetVisualDescendants().OfType<Slider>().ToArray();
                Assert.Equal(10, bands.Length);
                foreach (var band in bands)
                {
                    var pos = band.TranslatePoint(default, dialog)!.Value;
                    Assert.InRange(pos.X, 0, dialog.Bounds.Width - band.Bounds.Width);
                    Assert.InRange(pos.Y, 0, dialog.Bounds.Height - band.Bounds.Height);
                }
                Save(window, $"eq-editor-{width}-{expanded}.png");
                dialog.Hide();
                await Task.Delay(250);
                Render(window);
                shellVm.Navigate("Settings");
                Render(window);
            }
        }
        finally { window.Close(); vm.OnlineAccounts.Dispose(); }
    }

    [AvaloniaTheory]
    [InlineData(1280, true)] [InlineData(1280, false)]
    [InlineData(1440, true)] [InlineData(1440, false)]
    [InlineData(1600, true)] [InlineData(1600, false)]
    [InlineData(1920, true)] [InlineData(1920, false)]
    [InlineData(980, true)] [InlineData(980, false)]
    public void FloatingDockPreservesTransportAndSidebarPosition(int width, bool sidebar)
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        var settings = new MemorySettings("zh-CN");
        var folders = Stub<IMusicFolderPicker>.Create();
        var library = Stub<ILibraryService>.Create();
        var service = Stub<IPlaybackService>.Create();
        var vm = new SettingsViewModel(settings, new LibraryFolderManagerViewModel(library, folders, settings),
            service, Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            Stub<IOnlineAccountService>.Create(), folders, Stub<IOnlineAudioCache>.Create(), new DeviceStub());
        var page = new SettingsPage(vm);
        var playback = new PlaybackViewModel(service, Stub<ILyricsService>.Create());
        var shellVm = new ShellViewModel(settings, library, playback);
        shellVm.Navigate("Settings");
        var shell = new ShellPage(shellVm, _ => page);
        var window = CreateWindow(shell);
        window.Width = width;
        window.Height = 900;
        window.Show();
        try
        {
            var nav = shell.FindControl<SplitView>("Nav")!;
            nav.IsPaneOpen = sidebar;
            Render(window);
            var toggle = page.FindControl<ToggleSwitch>("FloatingDockToggle")!;
            Assert.Null(shell.FindControl<Button>("DockHandle"));
            var bar = shell.FindControl<BottomPlayerBar>("ShellBottomPlayerBar")!;
            var reveal = shell.FindControl<AnimatedReveal>("PlayerReveal")!;
            var hide = bar.FindControl<Button>("CollapseDock")!;
            var settingsButton = shell.FindControl<Button>("SettingsNav")!;
            var initial = settingsButton.TranslatePoint(default, window)!.Value;
            Assert.Equal(width, bar.Bounds.Width);
            toggle.IsChecked = true;
            Render(window);
            Assert.True(settings.Current.FloatingDockEnabled);
            var indicator = shell.FindControl<Border>("DockIndicator")!;
            Assert.True(indicator.IsEffectivelyVisible);
            shell.RevealDockAtEdge(150);
            shell.RevealDockAtEdge(8);
            Assert.False(shellVm.IsPlayerExpanded);
            typeof(PlaybackViewModel).GetProperty(nameof(PlaybackViewModel.CurrentTrack))!.SetValue(playback,
                new TrackModel("test", "", "Song", "Artist", "Album", "3:00", null));
            Render(window);
            Assert.False(indicator.IsEffectivelyVisible);
            Assert.True(hide.IsEffectivelyVisible);
            Assert.True(toggle.Bounds.Height > 0);
            var left = sidebar ? 216 : 64;
            Assert.Equal(Math.Min(1180, width - left - 32), bar.Bounds.Width);
            Assert.Equal(92, bar.Bounds.Height);
            Assert.Equal(new CornerRadius(26), bar.FindControl<Border>("PlayerSurface")!.CornerRadius);
            Assert.Equal((width + left - bar.Bounds.Width) / 2, bar.TranslatePoint(default, window)!.Value.X, 1);
            var dockPosition = settingsButton.TranslatePoint(default, window)!.Value;
            Assert.Equal(initial.Y + 100, dockPosition.Y);
            Assert.InRange(hide.TranslatePoint(default, bar)!.Value.X, 0, bar.Bounds.Width - hide.Bounds.Width);
            Assert.Equal(new Thickness(0), hide.BorderThickness);
            Assert.True(bar.FindControl<DockGlass>("Glass")!.IsEffectivelyVisible);
            var scroller = toggle.FindAncestorOfType<ScrollViewer>()!;
            Assert.True(((Control)scroller.Content!).Margin.Bottom >= 114);
            Assert.Same(playback, bar.DataContext);
            Assert.Same(shellVm.ToggleQueuePaneCommand, bar.FindControl<Button>("QueueButton")!.Command);
            Save(window, $"dock-{width}-{sidebar}.png");
            shellVm.ToggleQueuePaneCommand.Execute(null);
            Render(window);
            var queue = shell.FindControl<QueuePane>("PlaybackQueuePane")!;
            Assert.True(queue.IsEffectivelyVisible);
            Assert.True(queue.TranslatePoint(default, window)!.Value.Y + queue.Bounds.Height <= bar.TranslatePoint(default, window)!.Value.Y);
            shellVm.ToggleQueuePaneCommand.Execute(null);
            Render(window);
            var pageSize = page.Bounds;
            hide.Command!.Execute(null);
            Render(window);
            Assert.False(bar.IsEffectivelyVisible);
            Assert.True(indicator.IsEffectivelyVisible);
            shell.RevealDockAtEdge(40);
            shell.RevealDockAtEdge(8);
            Assert.False(shellVm.IsPlayerExpanded);
            Assert.Equal(dockPosition, settingsButton.TranslatePoint(default, window)!.Value);
            Assert.Equal(pageSize.Height, page.Bounds.Height);
            Save(window, $"dock-hidden-{width}-{sidebar}.png");

            var frames = new Queue<Action<TimeSpan>>();
            reveal.AnimationFrameSchedulerOverride = frames.Enqueue;
            MotionPreferences.AnimationsEnabled = true;
            shell.RevealDockAtEdge(80);
            Assert.False(shellVm.IsPlayerExpanded);
            shell.RevealDockAtEdge(72);
            Assert.True(shellVm.IsPlayerExpanded);
            shell.RevealDockAtEdge(8);
            Assert.True(shellVm.IsPlayerExpanded);
            for (var i = 0; i < 4; ++i) frames.Dequeue()(TimeSpan.FromMilliseconds(16 * i));
            var halfway = reveal.Opacity;
            Assert.InRange(halfway, .1, .9);
            var scale = Assert.IsType<ScaleTransform>(Assert.IsType<TransformGroup>(reveal.RenderTransform).Children[0]);
            Assert.InRange(scale.ScaleX, .961, .999);
            var halfwayScale = scale.ScaleX;
            hide.Command.Execute(null);
            Assert.Equal(halfway, reveal.Opacity);
            Assert.Equal(halfwayScale, scale.ScaleX);
            Assert.False(reveal.IsHitTestVisible);
            MotionPreferences.AnimationsEnabled = false;
            toggle.IsChecked = false;
            Render(window);
            Assert.Equal(initial, settingsButton.TranslatePoint(default, window)!.Value);
            Assert.True(bar.IsEffectivelyVisible);
            Assert.Equal(width, bar.Bounds.Width);
        }
        finally { window.Close(); vm.OnlineAccounts.Dispose(); }
    }

    [AvaloniaFact]
    public void ClearListeningHistoryUsesDedicatedCommandAndReportsResult()
    {
        var settings = new MemorySettings("zh-CN");
        var folders = Stub<IMusicFolderPicker>.Create();
        var cleared = 0;
        var vm = new SettingsViewModel(settings,
            new LibraryFolderManagerViewModel(Stub<ILibraryService>.Create(), folders, settings),
            Stub<IPlaybackService>.Create(), Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            new AccountStub(), folders, Stub<IOnlineAudioCache>.Create(), new DeviceStub(),
            () => ++cleared == 1 ? Task.CompletedTask : Task.FromException(new IOException()));
        var page = new SettingsPage(vm, new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher()));
        var window = CreateWindow(page);
        window.Show();
        try
        {
            page.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            Render(window);
            var clear = page.FindControl<Button>("ClearRecommendationsButton")!;
            clear.BringIntoView();
            Render(window);
            var savesBeforeClear = settings.Saves;
            Assert.Same(vm.ClearRecommendationsCommand, clear.Command);
            Assert.Equal("清除听歌记录与推荐缓存", clear.Content);
            Click(window, clear);
            Render(window);
            Assert.Equal(1, cleared);
            Assert.Equal(vm.Text.RecommendationsCleared, vm.ClearRecommendationsStatus);
            Click(window, clear);
            Render(window);
            Assert.Equal(2, cleared);
            Assert.Equal(vm.Text.RecommendationClearFailed, vm.ClearRecommendationsStatus);
            Assert.Equal(savesBeforeClear, settings.Saves);
        }
        finally { window.Close(); vm.OnlineAccounts.Dispose(); }
    }

    [AvaloniaFact]
    public void NeteaseAccountCardShowsProfileAndUpdatesAfterLogin()
    {
        using var avatarStream = AssetLoader.Open(new Uri("avares://PrismWave.Avalonia/Assets/logo.png"));
        var bitmap = new Bitmap(avatarStream);
        CoverBitmapCache.Put("https://example.test/avatar.png", 96, bitmap);
        CoverBitmapCache.Put("https://example.test/new.png", 96, bitmap);
        var settings = new MemorySettings("zh-CN");
        var accounts = new AccountStub();
        var folders = Stub<IMusicFolderPicker>.Create();
        var vm = new SettingsViewModel(settings,
            new LibraryFolderManagerViewModel(Stub<ILibraryService>.Create(), folders, settings),
            Stub<IPlaybackService>.Create(), Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            accounts, folders, Stub<IOnlineAudioCache>.Create(), new DeviceStub());
        var page = new SettingsPage(vm, new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher()));
        var window = CreateWindow(page);
        window.Show();
        try
        {
            page.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 1;
            Render(window);
            var avatar = page.FindControl<StableCoverImage>("NeteaseAccountAvatar")!;
            var name = page.FindControl<TextBlock>("NeteaseAccountName")!;
            Assert.Equal("云音乐用户", name.Text);
            Assert.Equal("https://example.test/avatar.png", avatar.SourcePath);
            Assert.Same(bitmap, avatar.GetVisualDescendants().OfType<Image>().First(image => image.Source is not null).Source);
            Assert.Equal(48, avatar.Bounds.Width);
            Assert.Equal(48, avatar.Bounds.Height);

            accounts.Set(new("netease", OnlineProviderAuthState.Authenticated, "新的昵称", "https://example.test/new.png"));
            Render(window);
            Assert.Equal("新的昵称", name.Text);
            Assert.Equal("https://example.test/new.png", avatar.SourcePath);
            Save(window, "settings-netease-profile.png");

            accounts.Set(new("netease", OnlineProviderAuthState.Disconnected));
            Render(window);
            Assert.Null(avatar.SourcePath);
            Assert.Equal("NetEase Cloud Music", name.Text);
        }
        finally { window.Close(); vm.OnlineAccounts.Dispose(); }
    }

    [AvaloniaTheory]
    [InlineData("zh-CN")]
    [InlineData("zh-TW")]
    [InlineData("en-US")]
    public async Task SettingsRendersDeviceDropdownMotionSwitchAndAboutWithoutRemovedControls(string language)
    {
        using var preference = new SettingsMotionTests.IsolatedMotionPreference();
        var settings = new MemorySettings(language);
        var devices = new DeviceStub();
        var library = Stub<ILibraryService>.Create();
        var folders = Stub<IMusicFolderPicker>.Create();
        var vm = new SettingsViewModel(settings, new LibraryFolderManagerViewModel(library, folders, settings),
            Stub<IPlaybackService>.Create(), Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            Stub<IOnlineAccountService>.Create(), folders, Stub<IOnlineAudioCache>.Create(), devices);
        var about = new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher());
        var page = new SettingsPage(vm, about);
        var window = CreateWindow(page);
        window.Show();
        try
        {
            await Task.Delay(30);
            Render(window);
            var tabs = page.FindControl<TabControl>("SettingsTabs")!;
            Assert.Equal(6, tabs.ItemCount);
            var toggle = page.FindControl<ToggleSwitch>("PageMotionToggle")!;
            var target = toggle.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == "PART_SwitchKnob") ?? toggle;
            Click(window, target);
            Render(window);
            Assert.Equal(toggle.IsChecked == true, MotionPreferences.AnimationsEnabled);
            Assert.Null(page.FindControl<ComboBox>("PageMotionSelector"));
            Save(window, "settings-basic-" + language + ".png");
            tabs.SelectedIndex = 2;
            Render(window);
            var selector = page.FindControl<ComboBox>("AudioDeviceSelector")!;
            Assert.Same(vm.AudioOutputDevices, selector.ItemsSource);
            Assert.Equal(3, selector.ItemCount);
            Assert.Equal("auto", Assert.IsType<AudioOutputDeviceOption>(selector.SelectedItem).Id);
            selector.IsDropDownOpen = true;
            Render(window);
            Assert.True(selector.IsDropDownOpen);
            Assert.True(devices.Calls >= 2);
            Save(window, "settings-devices-" + language + ".png");
            selector.SelectedIndex = 2;
            selector.IsDropDownOpen = false;
            Render(window);
            Assert.Equal("wasapi/headphones", settings.Current.AudioOutputDevice);
            Assert.Equal("Headphones", Assert.IsType<TextBlock>(selector.GetVisualDescendants().OfType<TextBlock>().First(control => control.Text == "Headphones")).Text);
            Save(window, "settings-device-selected-" + language + ".png");
            var savesBeforeRefresh = settings.Saves;
            await vm.RefreshAudioDevicesAsync();
            Render(window);
            Assert.Equal("wasapi/headphones", Assert.IsType<AudioOutputDeviceOption>(selector.SelectedItem).Id);
            Assert.Equal(savesBeforeRefresh, settings.Saves);
            var labels = page.GetVisualDescendants().OfType<TextBlock>().Select(control => control.Text ?? "").ToArray();
            Assert.DoesNotContain(vm.Text.FadeDuration, labels);
            Assert.DoesNotContain(vm.Text.AppearanceStyle, labels);
            tabs.SelectedItem = page.FindControl<TabItem>("AboutTab");
            Render(window);
            Assert.Same(about, page.FindControl<AboutSettingsPanel>("AboutPanel")!.DataContext);
            Save(window, "settings-about-" + language + ".png");
            Assert.Equal("2.0.0", about.CurrentVersion);
            var languageSelector = page.FindControl<ComboBox>("LanguageSelector")!;
            foreach (var nextLanguage in new[] { "en-US", "zh-TW", "zh-CN" })
            {
                languageSelector.SelectedValue = nextLanguage;
                Render(window);
                var expectedText = SettingsText.For(nextLanguage);
                Assert.Equal(nextLanguage, settings.Current.Language);
                Assert.Equal(expectedText.BasicTab, ((TabItem)tabs.Items[0]!).Header);
                Assert.Equal(expectedText.AboutTab, page.FindControl<TabItem>("AboutTab")!.Header);
                Assert.Equal(expectedText.CheckForUpdates, about.Text.CheckForUpdates);
                Assert.Equal(expectedText.SystemDefaultDevice, vm.AudioOutputDevices[0].DisplayName);
                tabs.SelectedIndex = 2;
                Render(window);
                Assert.Equal("wasapi/headphones", Assert.IsType<AudioOutputDeviceOption>(selector.SelectedItem).Id);
                tabs.SelectedItem = page.FindControl<TabItem>("AboutTab");
                Render(window);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LanguageSelectorShowsDisplayNamesPersistsCodeAndRestoresSelection()
    {
        var settings = new MemorySettings("en-US");
        var folders = Stub<IMusicFolderPicker>.Create();

        SettingsViewModel CreateViewModel() => new(
            settings,
            new LibraryFolderManagerViewModel(Stub<ILibraryService>.Create(), folders, settings),
            Stub<IPlaybackService>.Create(), Stub<IThemeService>.Create(), Stub<IDeveloperLogService>.Create(),
            Stub<IOnlineAccountService>.Create(), folders, Stub<IOnlineAudioCache>.Create(), new DeviceStub());

        var viewModel = CreateViewModel();
        var page = new SettingsPage(viewModel, new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher()));
        var window = CreateWindow(page);
        window.Show();
        try
        {
            await Task.Delay(30);
            Render(window);
            var tabs = page.FindControl<TabControl>("SettingsTabs")!;
            tabs.SelectedIndex = 0;
            Render(window);
            var selector = page.FindControl<ComboBox>("LanguageSelector")!;
            Assert.Equal("en-US", selector.SelectedValue);
            AssertLanguageDisplayNameVisible(selector, "English");
            Save(window, "language-names-collapsed-en-US.png");

            selector.IsDropDownOpen = true;
            Render(window);
            Assert.True(selector.IsDropDownOpen);
            var expandedNames = VisibleLanguageDropdownNames(selector);
            Assert.Contains("简体中文", expandedNames);
            Assert.Contains("繁体中文", expandedNames);
            Assert.Contains("English", expandedNames);
            Save(window, "language-names-expanded-en-US.png");
            selector.IsDropDownOpen = false;
            Render(window);

            var savesBeforeSelection = settings.Saves;
            foreach (var (code, displayName) in new[]
                     {
                         ("zh-CN", "简体中文"),
                         ("zh-TW", "繁体中文"),
                         ("en-US", "English")
                     })
            {
                selector.SelectedValue = code;
                Render(window);

                Assert.Equal(code, selector.SelectedValue);
                Assert.Equal(code, settings.Current.Language);
                Assert.True(settings.Saves > savesBeforeSelection);
                savesBeforeSelection = settings.Saves;
                AssertLanguageDisplayNameVisible(selector, displayName);

                var expectedText = SettingsText.For(code);
                Assert.Equal(expectedText.BasicTab, ((TabItem)tabs.Items[0]!).Header);
                var visibleText = page.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsVisible)
                    .Select(text => text.Text ?? "")
                    .ToArray();
                Assert.Contains(expectedText.SettingsTitle, visibleText);
                Save(window, $"language-names-collapsed-{code}.png");
            }
        }
        finally { window.Close(); }

        var restoredViewModel = CreateViewModel();
        var restoredPage = new SettingsPage(restoredViewModel,
            new AboutSettingsViewModel(settings, new UpdateStub(), new UiDispatcher()));
        var restoredWindow = CreateWindow(restoredPage);
        restoredWindow.Show();
        try
        {
            await Task.Delay(30);
            Render(restoredWindow);
            var restoredSelector = restoredPage.FindControl<ComboBox>("LanguageSelector")!;
            Assert.Equal("en-US", settings.Current.Language);
            Assert.Equal("en-US", restoredViewModel.Language);
            Assert.Equal("en-US", restoredSelector.SelectedValue);
            AssertLanguageDisplayNameVisible(restoredSelector, "English");
            var visibleText = restoredPage.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsVisible)
                .Select(text => text.Text ?? "")
                .ToArray();
            Assert.Contains(SettingsText.For("en-US").SettingsTitle, visibleText);
            Save(restoredWindow, "language-names-restored-en-US.png");
        }
        finally { restoredWindow.Close(); }
    }

    private static void AssertLanguageDisplayNameVisible(ComboBox selector, string displayName)
    {
        Assert.True(selector.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.IsVisible && text.Text == displayName),
            $"Expected the collapsed language selector to show '{displayName}'.");
    }

    private static string[] VisibleLanguageDropdownNames(ComboBox selector)
    {
        var popup = selector.GetVisualDescendants().OfType<global::Avalonia.Controls.Primitives.Popup>()
            .First(popup => popup.IsOpen);
        var popupChild = popup.Child!;
        var labels = popupChild.GetVisualDescendants().OfType<TextBlock>();
        if (popupChild is TextBlock rootLabel) labels = labels.Prepend(rootLabel);
        return labels
            .Where(text => text.IsVisible && text.Text is "简体中文" or "繁体中文" or "English")
            .Select(text => text.Text!)
            .ToArray();
    }
    internal static Window CreateWindow(Control content)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Width = 1050, Height = 760, Content = content, Background = SolidColorBrush.Parse("#17171B"),
            Foreground = Brushes.White, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false, CustomAccentColor = Color.Parse("#F4617E") });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        return window;
    }
    private static void Render(Window window)
    {
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
    }
    private static void Click(Window window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
    }
    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is not { Length: > 0 } folder) return;
        Directory.CreateDirectory(folder);
        using var frame = window.CaptureRenderedFrame(); frame?.Save(Path.Combine(folder, name));
    }
    private sealed class MemorySettings(string language) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(language, false, true, AudioOutputPolicy.WasapiSharedId,
            "auto", true, 220, [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public int Saves { get; private set; }
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot) { Saves++; Current = snapshot; SettingsChanged?.Invoke(this, EventArgs.Empty); return Task.CompletedTask; }
    }
    private sealed class AccountStub : IOnlineAccountService
    {
        private OnlineAccountSnapshot _snapshot = new("netease", OnlineProviderAuthState.Authenticated,
            "云音乐用户", "https://example.test/avatar.png");
        public event EventHandler<OnlineAccountSnapshot>? AccountChanged;
        public void Set(OnlineAccountSnapshot snapshot) { _snapshot = snapshot; AccountChanged?.Invoke(this, snapshot); }
        public OnlineAccountSnapshot GetSnapshot(string key) => key == "netease" ? _snapshot : new(key, OnlineProviderAuthState.Disconnected);
        public Task<OnlineProviderSession?> GetSessionAsync(string key, CancellationToken token) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineProviderSession?> HandleAuthenticationFailureAsync(string key, CancellationToken token) => Task.FromResult<OnlineProviderSession?>(null);
        public Task<OnlineLoginChallenge> CreateChallengeAsync(string key, CancellationToken token) => throw new NotSupportedException();
        public Task<OnlineAccountSnapshot> PollAsync(string key, CancellationToken token) => Task.FromResult(GetSnapshot(key));
        public Task SignOutAsync(string key, CancellationToken token) => Task.CompletedTask;
        public Task InvalidateSessionAsync(string key, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class DeviceStub : IAudioOutputDeviceEnumerator
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<AudioOutputDeviceOption>> EnumerateAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<AudioOutputDeviceOption>>([new("wasapi/speakers", "Speakers — USB DAC"), new("wasapi/headphones", "Headphones")]);
        }
    }
    private sealed class UpdateStub : IUpdateService
    {
        public string CurrentVersion => "2.0.0";
        public Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate, CurrentVersion, CurrentVersion));
    }
    private sealed class UiDispatcher : IUiDispatcher
    {
        public bool HasThreadAccess => Dispatcher.UIThread.CheckAccess();
        public void Enqueue(Action action) { if (HasThreadAccess) action(); else Dispatcher.UIThread.Post(action); }
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => throw new NotSupportedException();
    }
    public class Stub<T> : DispatchProxy where T : class
    {
        public static T Create() => DispatchProxy.Create<T, Stub<T>>();
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var type = method!.ReturnType;
            if (type == typeof(void)) return null;
            if (type == typeof(string)) return "";
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type.GenericTypeArguments[0]).Invoke(null, [Default(type.GenericTypeArguments[0])]);
            return Default(type);
        }
        private static object? Default(Type type)
        {
            if (type == typeof(OnlineAudioCacheStatus)) return new OnlineAudioCacheStatus("cache", 0, OnlineAudioCacheDefault.MaximumBytes, 0, false);
            if (type == typeof(OnlineAccountSnapshot)) return new OnlineAccountSnapshot("test", OnlineProviderAuthState.Disconnected);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)) return Array.CreateInstance(type.GenericTypeArguments[0], 0);
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
