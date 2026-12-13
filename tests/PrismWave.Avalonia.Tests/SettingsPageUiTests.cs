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
    private static Window CreateWindow(Control content)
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
