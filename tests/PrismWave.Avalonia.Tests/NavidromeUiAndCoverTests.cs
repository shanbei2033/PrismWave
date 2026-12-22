using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Library;
using PrismWave.Avalonia.Views.Library.Dialogs;
using PrismWave.Avalonia.Views.Settings;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Library;
using PrismWave_WinUI.ViewModels.Player;
using PrismWave_WinUI.ViewModels.Settings;
using PrismWave_WinUI.ViewModels.Shell;
using SkiaSharp;
using Xunit;
using Button = Avalonia.Controls.Button;

namespace PrismWave.Avalonia.Tests;

public sealed class NavidromeUiAndCoverTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"PrismWave.Avalonia.NavidromeTests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [AvaloniaFact]
    public async Task RemoteCoverStore_SubsonicCoverDownloadsRealPngDecodesCachesAndSurvivesPasswordOrHostChange()
    {
        Directory.CreateDirectory(_tempRoot);
        var artworkCache = Path.Combine(_tempRoot, "artwork_cache");
        var navCache = Path.Combine(_tempRoot, "nav-cache.json");
        const string initialSecret = "CoverPass#Initial99";
        const string rotatedSecret = "CoverPass#Rotated77";

        using var server1 = new LocalNavidromeHttpServer("coveruser", initialSecret);
        var expectedColor = new SKColor(0xE8, 0x7A, 0x38, 0xFF);
        server1.SetCoverPng("cov-gold", EncodePng(64, 64, expectedColor));

        var settings = new InMemorySettingsService();
        var creds = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, creds, cacheFilePath: navCache);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-ui", "Home NAS", server1.BaseUrl, "coveruser"),
            initialSecret);

        using var http = new HttpClient();
        var store = new RemoteCoverStore(http, artworkCache);
        store.RegisterUriResolver(
            NavidromeTrackIdentity.CoverScheme,
            (logicalUri, _) =>
            {
                if (NavidromeTrackIdentity.TryParseCoverUri(logicalUri.OriginalString, out var sid, out var cid)
                    || NavidromeTrackIdentity.TryParseCoverUri(logicalUri.AbsoluteUri, out sid, out cid))
                {
                    return navidrome.BuildCoverArtUriAsync(sid, cid, maxEdge: null);
                }

                return Task.FromResult<Uri?>(null);
            });

        var logicalUri = new Uri(NavidromeTrackIdentity.CreateCoverUri("srv-ui", "cov-gold")!);

        // 1. Download real PNG over HTTP with dynamic MD5 token and decode via StableCoverImage
        using var decoded = await StableCoverImage.ReadRemoteBitmapAsync(store, logicalUri, 256);
        Assert.Equal(64, decoded.PixelSize.Width);
        Assert.Equal(64, decoded.PixelSize.Height);
        Assert.Equal(1, server1.CoverRequests);

        // Verify disk cache file contains exact PNG and filename is pure SHA-256 hex (no credentials/host)
        var cachedFile = Assert.Single(Directory.GetFiles(artworkCache, "*.img"));
        var fileName = Path.GetFileNameWithoutExtension(cachedFile);
        Assert.Equal(64, fileName.Length);
        Assert.All(fileName, ch => Assert.True(Uri.IsHexDigit(ch)));
        Assert.DoesNotContain(initialSecret, cachedFile, StringComparison.Ordinal);
        Assert.DoesNotContain("coveruser", cachedFile, StringComparison.OrdinalIgnoreCase);

        using (var skBitmap = SKBitmap.Decode(await File.ReadAllBytesAsync(cachedFile)))
        {
            Assert.NotNull(skBitmap);
            Assert.Equal(expectedColor, skBitmap!.GetPixel(32, 32));
        }

        // 2. Rotate BOTH server password AND server host/port -> cache key is logical subsonic-cover:// so cache STILL hits!
        using var server2 = new LocalNavidromeHttpServer("coveruser", rotatedSecret);
        server2.SetCoverPng("cov-gold", EncodePng(64, 64, SKColors.CornflowerBlue));
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-ui", "Home NAS Moved", server2.BaseUrl, "coveruser"),
            rotatedSecret);

        var reusedBytes = await store.GetAsync(logicalUri);
        Assert.NotEmpty(reusedBytes);
        Assert.Equal(1, server1.CoverRequests);
        Assert.Equal(0, server2.CoverRequests);

        // 3. Invalid Subsonic JSON error (HTTP 200) on uncached cover is rejected, never cached, and error never leaks tokens
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-ui", "Home NAS BadPw", server2.BaseUrl, "coveruser"),
            "WrongPassword_Secret_XYZ");
        var badUri = new Uri(NavidromeTrackIdentity.CreateCoverUri("srv-ui", "cov-denied")!);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.GetAsync(badUri));
        Assert.DoesNotContain("WrongPassword_Secret_XYZ", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?i)[?&](?:t|s|p)=", ex.Message);
        Assert.Single(Directory.GetFiles(artworkCache, "*.img")); // Only cov-gold cached!
    }

    [AvaloniaFact]
    public async Task RemoteCoverStore_RejectsNoStorePlaceholderForSubsonicCoverWithoutCachingToDisk()
    {
        Directory.CreateDirectory(_tempRoot);
        var artworkCache = Path.Combine(_tempRoot, "artwork_nostore_cache");
        var navCache = Path.Combine(_tempRoot, "nav-nostore-cache.json");

        using var server = new LocalNavidromeHttpServer("nostoreuser", "NoStorePass#2026");
        // Navidrome cold-scan placeholder cover: HTTP 200 valid image bytes + Cache-Control: no-store
        server.SetCoverPng("al-placeholder", EncodePng(64, 64, SKColors.Gray), cacheControl: "no-store");
        server.SetCoverPng("mf-real", EncodePng(64, 64, SKColors.MediumSeaGreen), cacheControl: "public, max-age=3600");

        var settings = new InMemorySettingsService();
        var creds = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, creds, cacheFilePath: navCache);
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-ns", "NoStore NAS", server.BaseUrl, "nostoreuser"),
            "NoStorePass#2026");

        using var http = new HttpClient();
        var store = new RemoteCoverStore(http, artworkCache);
        store.RegisterUriResolver(
            NavidromeTrackIdentity.CoverScheme,
            (logicalUri, _) =>
            {
                if (NavidromeTrackIdentity.TryParseCoverUri(logicalUri.OriginalString, out var sid, out var cid)
                    || NavidromeTrackIdentity.TryParseCoverUri(logicalUri.AbsoluteUri, out sid, out cid))
                {
                    return navidrome.BuildCoverArtUriAsync(sid, cid, maxEdge: null);
                }

                return Task.FromResult<Uri?>(null);
            });

        // 1. Placeholder cover with Cache-Control: no-store must be rejected immediately (no retries, no disk cache)
        var placeholderUri = new Uri(NavidromeTrackIdentity.CreateCoverUri("srv-ns", "al-placeholder")!);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => store.GetAsync(placeholderUri));
        Assert.Contains("no-store", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, server.CoverRequests);
        Assert.True(!Directory.Exists(artworkCache) || Directory.GetFiles(artworkCache, "*.img").Length == 0);

        // 2. Real cacheable cover still succeeds, decodes, and caches cleanly to disk
        var realUri = new Uri(NavidromeTrackIdentity.CreateCoverUri("srv-ns", "mf-real")!);
        using var bitmap = await StableCoverImage.ReadRemoteBitmapAsync(store, realUri, 256);
        Assert.Equal(64, bitmap.PixelSize.Width);
        Assert.Equal(64, bitmap.PixelSize.Height);
        Assert.Equal(2, server.CoverRequests);
        Assert.Single(Directory.GetFiles(artworkCache, "*.img"));
    }

    [AvaloniaFact]
    public async Task SettingsPageAndAddServerDialog_RealLocalServerTestConnectionAndSaveFlow()
    {
        Directory.CreateDirectory(_tempRoot);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        using var server = new LocalNavidromeHttpServer("uiadmin", "UiPass#2026");
        server.AddSong("ui-s1", "Avalonia Midnight", "Prism Artist", "Glass Album", "a1", "cov-1");
        server.AddSong("ui-s2", "Platinum Dawn", "Prism Artist", "Glass Album", "a1", "cov-1");

        var settings = new InMemorySettingsService();
        var creds = new InMemoryCredentialStore();
        using var navidrome = new NavidromeService(settings, creds, cacheFilePath: Path.Combine(_tempRoot, "dialog-cache.json"));
        var cover = SettingsPageUiTests.Stub<ICoverService>.Create();
        var library = new LibraryService(settings, cover, new EmptyScanner(), new AvaloniaTestDispatcher(), navidrome);
        var folders = SettingsPageUiTests.Stub<IMusicFolderPicker>.Create();
        var folderVm = new LibraryFolderManagerViewModel(library, folders, settings, navidrome);
        var vm = new SettingsViewModel(
            settings,
            folderVm,
            SettingsPageUiTests.Stub<IPlaybackService>.Create(),
            SettingsPageUiTests.Stub<IThemeService>.Create(),
            SettingsPageUiTests.Stub<IDeveloperLogService>.Create(),
            SettingsPageUiTests.Stub<IOnlineAccountService>.Create(),
            folders,
            SettingsPageUiTests.Stub<IOnlineAudioCache>.Create(),
            new DeviceStub(),
            navidromeService: navidrome,
            libraryService: library);

        var page = new SettingsPage(vm);
        var window = CreateWindow(page, 1440, 900, ThemeVariant.Dark);
        try
        {
            var navPanel = page.FindControl<Border>("NavidromePanel")!;
            var addButton = page.FindControl<Button>("NavidromeAddServerButton")!;
            var syncButton = page.FindControl<Button>("NavidromeSyncNowButton")!;
            var statusText = page.FindControl<TextBlock>("NavidromeStatusText")!;

            Assert.True(navPanel.IsEffectivelyVisible);
            Assert.True(addButton.IsEffectivelyVisible);
            Assert.True(syncButton.IsEffectivelyVisible);
            Assert.False(vm.Navidrome.SyncNowCommand.CanExecute(null));
            Assert.False(syncButton.IsEffectivelyEnabled); // No enabled servers yet
            Assert.Equal(vm.Text.NavidromeNoServers, statusText.Text);

            // Open Add Server dialog
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(window, () => window.GetVisualDescendants().OfType<ContentDialog>().Any());
            var dialog = window.GetVisualDescendants().OfType<ContentDialog>().Single();

            var nameInput = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NavidromeNameInput");
            var urlInput = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NavidromeUrlInput");
            var userInput = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NavidromeUsernameInput");
            var passInput = dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NavidromePasswordInput");
            var testBtn = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NavidromeTestConnectionButton");
            var dialogStatus = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "NavidromeDialogStatusText");

            nameInput.Text = "家里 NAS";
            urlInput.Text = server.BaseUrl;
            userInput.Text = "uiadmin";
            passInput.Text = "WrongPassword";
            Render(window);

            // 1. Test connection with wrong password -> error code 40 banner
            testBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(window, () => (dialogStatus.Text ?? string.Empty).Contains("40", StringComparison.Ordinal));
            Assert.Contains("40", dialogStatus.Text!);

            // 2. Test connection with right password -> green success banner with server version
            passInput.Text = "UiPass#2026";
            Render(window);
            testBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(window, () => (dialogStatus.Text ?? string.Empty).Contains("连接成功", StringComparison.Ordinal));
            Assert.Contains("0.53.3", dialogStatus.Text!);
            SaveScreenshot(window, "navidrome-dialog-1440-dark.png");

            // 3. Click Save primary button -> dialog closes, server added & synced into LibraryService!
            var saveButton = dialog.GetVisualDescendants().OfType<Button>()
                .First(b => string.Equals(b.Content?.ToString(), vm.Text.NavidromeSave, StringComparison.Ordinal));
            saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(window, () => !window.GetVisualDescendants().OfType<ContentDialog>().Any());
            await WaitUntilAsync(window, () => vm.Navidrome.Servers.Count == 1 && !vm.Navidrome.IsSyncing && library.Tracks.Count == 2);

            Assert.Single(vm.Navidrome.Servers);
            Assert.Equal("家里 NAS", vm.Navidrome.Servers[0].Name);
            Assert.Equal(2, vm.Navidrome.TotalTrackCount);
            Assert.Equal(2, library.Tracks.Count);
            Assert.True(vm.Navidrome.SyncNowCommand.CanExecute(null));
            Assert.True(syncButton.IsEffectivelyEnabled);
            SaveScreenshot(window, "navidrome-settings-1440-dark.png");
        }
        finally
        {
            window.Close();
            vm.OnlineAccounts.Dispose();
            vm.Navidrome.Dispose();
        }

        // Verify Light theme legibility (no hardcoded Brushes.White foregrounds in NavidromePanel)
        var lightVm = new SettingsViewModel(
            settings,
            folderVm,
            SettingsPageUiTests.Stub<IPlaybackService>.Create(),
            SettingsPageUiTests.Stub<IThemeService>.Create(),
            SettingsPageUiTests.Stub<IDeveloperLogService>.Create(),
            SettingsPageUiTests.Stub<IOnlineAccountService>.Create(),
            folders,
            SettingsPageUiTests.Stub<IOnlineAudioCache>.Create(),
            new DeviceStub(),
            navidromeService: navidrome,
            libraryService: library);
        var lightPage = new SettingsPage(lightVm);
        var lightWindow = CreateWindow(lightPage, 1280, 860, ThemeVariant.Light);
        try
        {
            var navPanel = lightPage.FindControl<Border>("NavidromePanel")!;
            var textBlocks = navPanel.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(textBlocks);
            foreach (var tb in textBlocks)
            {
                if (tb.Foreground is ISolidColorBrush solid)
                {
                    Assert.NotEqual(Colors.White, solid.Color);
                }
            }

            SaveScreenshot(lightWindow, "navidrome-settings-1280-light.png");
        }
        finally
        {
            lightWindow.Close();
            lightVm.OnlineAccounts.Dispose();
            lightVm.Navidrome.Dispose();
        }
    }

    [AvaloniaFact]
    public void TrackContextMenu_NavidromeTrackHidesOpenLocationDisablesAddToLibraryAndOffersHideFromLibrary()
    {
        Directory.CreateDirectory(_tempRoot);
        var navTrack = new TrackModel(
            "navidrome:srv1:song42",
            "subsonic://srv1/song/song42",
            "Remote Song",
            "Remote Artist",
            "Remote Album",
            "03:45",
            "subsonic-cover://srv1/cov42",
            IsRemote: true,
            Provider: "navidrome",
            DurationSeconds: 225);

        var playlistStore = new UserPlaylistStore(Path.Combine(_tempRoot, "playlists.json"));
        var host = new Border();
        var window = CreateWindow(host, 800, 600, ThemeVariant.Dark);
        try
        {
            var menu = TrackContextMenu.Build(
                host,
                navTrack,
                new TrackMenuActions(
                    Play: () => { },
                    AddToQueue: () => { },
                    PlayNext: () => { },
                    Favorite: () => Task.CompletedTask,
                    AddToLibrary: () => Task.CompletedTask,
                    ViewAlbum: () => { },
                    ViewArtist: () => { },
                    OpenLocation: () => { },
                    RemoveLibrary: () => Task.CompletedTask,
                    Properties: () => Task.CompletedTask,
                    Playlists: playlistStore,
                    NewPlaylistName: () => Task.FromResult<string?>(null),
                    IsFavorite: false,
                    InLibrary: true,
                    IsLocal: false,
                    IsNavidrome: true));

            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.DoesNotContain(items, i => i.Name == "OpenLocation");
            var addToLib = items.Single(i => i.Name == "AddToLibrary");
            Assert.Equal("已在音乐库中", addToLib.Header);
            Assert.False(addToLib.IsEnabled);
            var remove = items.Single(i => i.Name == "RemoveFromLibrary");
            Assert.Equal("从音乐库隐藏", remove.Header);
            Assert.Contains(items, i => i.Name == "PlayTrack" && i.IsEnabled);
            Assert.Contains(items, i => i.Name == "ViewAlbum" && i.IsEnabled);
            Assert.Contains(items, i => i.Name == "ViewArtist" && i.IsEnabled);
            Assert.Contains(items, i => i.Name == "TrackProperties" && i.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(1280, false)]
    [InlineData(1440, true)]
    [InlineData(1440, false)]
    [InlineData(1600, true)]
    [InlineData(1600, false)]
    [InlineData(1920, true)]
    [InlineData(1920, false)]
    public async Task NavidromeLayouts_EightWidthAndSidebarCombinations_RenderWithoutOverflowOrClipping(int width, bool sidebarExpanded)
    {
        Directory.CreateDirectory(_tempRoot);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;

        using var server = new LocalNavidromeHttpServer("layoutuser", "LayoutPass!9");
        server.AddSong("l-1", "Midnight Harbor", "City Pop Ensemble", "Neon Reflections", "la1", "lc1");
        server.AddSong("l-2", "Glass Pavilion", "Ambient Collective", "Quiet Rooms", "la2", "lc2");
        server.AddSong("l-3", "Long Distance Train (Remastered 2026)", "Northern Lights", "Overnight Express", "la3", "lc3");

        using var fixture = await CreateLayoutFixtureAsync(server);
        var settingsPage = new SettingsPage(fixture.SettingsVm);
        var libraryPage = new LibraryPage();
        var shell = new ShellPage(fixture.Services.Shell, route => route switch
        {
            "Settings" => settingsPage,
            "Library" => libraryPage,
            _ => new Border()
        });

        var window = CreateWindow(shell, width, 900, ThemeVariant.Dark);
        try
        {
            var nav = shell.FindControl<SplitView>("Nav")!;
            nav.IsPaneOpen = sidebarExpanded;

            // 1. Verify SettingsPage -> Basic tab -> NavidromePanel bounds & zero overflow/overlap
            fixture.Services.Shell.Navigate("Settings");
            Render(window);
            settingsPage.FindControl<TabControl>("SettingsTabs")!.SelectedIndex = 0;
            Render(window);

            var navPanel = settingsPage.FindControl<Border>("NavidromePanel")!;
            var addButton = settingsPage.FindControl<Button>("NavidromeAddServerButton")!;
            var syncButton = settingsPage.FindControl<Button>("NavidromeSyncNowButton")!;
            var serverList = settingsPage.FindControl<ItemsControl>("NavidromeServerList")!;

            AssertControlFitsInWindow(navPanel, window, $"Settings NavidromePanel ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(addButton, window, $"AddServerButton ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(syncButton, window, $"SyncNowButton ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(serverList, window, $"NavidromeServerList ({width}, expanded={sidebarExpanded})");

            var addPos = addButton.TranslatePoint(default, window)!.Value;
            var syncPos = syncButton.TranslatePoint(default, window)!.Value;
            Assert.True(addPos.X + addButton.Bounds.Width <= syncPos.X + 0.5,
                $"Add/Sync buttons overlap at width={width}, expanded={sidebarExpanded}.");

            var rowButtons = serverList.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Assert.True(rowButtons.Length >= 4, "Expected Edit & Delete buttons for configured servers.");
            foreach (var btn in rowButtons)
            {
                AssertControlFitsInWindow(btn, window, $"ServerRowButton ({width}, expanded={sidebarExpanded})");
            }

            if ((width == 1440 && sidebarExpanded) || (width == 1280 && !sidebarExpanded))
            {
                SaveScreenshot(window, $"navidrome-settings-{width}-{(sidebarExpanded ? "expanded" : "collapsed")}.png");
            }

            // 2. Verify LibraryPage -> Subtitle, SearchBox, ManageNavidromeButton & toolbar bounds
            fixture.Services.Shell.Navigate("Library");
            Render(window);

            var subtitle = libraryPage.FindControl<TextBlock>("LibrarySubtitle")!;
            var search = libraryPage.FindControl<TextBox>("LibrarySearch")!;
            var manageFolders = libraryPage.FindControl<Button>("ManageFoldersButton")!;
            var manageNavidrome = libraryPage.FindControl<Button>("ManageNavidromeButton")!;
            var playAll = libraryPage.FindControl<Button>("PlayAllButton")!;

            Assert.Contains("台服务器", subtitle.Text ?? string.Empty);
            AssertControlFitsInWindow(subtitle, window, $"LibrarySubtitle ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(search, window, $"LibrarySearch ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(manageFolders, window, $"ManageFoldersButton ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(manageNavidrome, window, $"ManageNavidromeButton ({width}, expanded={sidebarExpanded})");
            AssertControlFitsInWindow(playAll, window, $"PlayAllButton ({width}, expanded={sidebarExpanded})");

            var searchRight = search.TranslatePoint(new Point(search.Bounds.Width, 0), window)!.Value.X;
            var foldersLeft = manageFolders.TranslatePoint(default, window)!.Value.X;
            var navBtnPos = manageNavidrome.TranslatePoint(default, window)!.Value;
            Assert.True(searchRight <= foldersLeft + 0.5,
                $"LibrarySearch overlaps toolbar at width={width}, expanded={sidebarExpanded}.");
            Assert.True(foldersLeft + manageFolders.Bounds.Width <= navBtnPos.X + 0.5,
                $"ManageFoldersButton overlaps ManageNavidromeButton at width={width}, expanded={sidebarExpanded}.");

            if ((width == 1440 && sidebarExpanded) || (width == 1920 && sidebarExpanded))
            {
                SaveScreenshot(window, $"navidrome-library-{width}-expanded.png");
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertControlFitsInWindow(Control control, Window window, string label)
    {
        Assert.True(control.IsEffectivelyVisible, $"{label} should be visible.");
        Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0, $"{label} has zero bounds ({control.Bounds}).");
        var topLeft = control.TranslatePoint(default, window);
        Assert.NotNull(topLeft);
        Assert.True(topLeft!.Value.X >= -1, $"{label} overflows left edge: X={topLeft.Value.X}.");
        Assert.True(topLeft.Value.X + control.Bounds.Width <= window.ClientSize.Width + 1,
            $"{label} overflows right edge: Right={topLeft.Value.X + control.Bounds.Width} > ClientWidth={window.ClientSize.Width}.");
    }

    private async Task<LayoutFixture> CreateLayoutFixtureAsync(LocalNavidromeHttpServer server)
    {
        var previous = App.Services;
        var dir = Path.Combine(_tempRoot, "layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        var settings = new InMemorySettingsService();
        var creds = new InMemoryCredentialStore();
        var navidrome = new NavidromeService(settings, creds, cacheFilePath: Path.Combine(dir, "nav-cache.json"));
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-home", "家里 NAS（极空间）", server.BaseUrl, "layoutuser", Enabled: true),
            "LayoutPass!9");
        await navidrome.SaveServerAsync(
            new NavidromeServerConfig("srv-office", "工作室备份库", "https://music.studio.example/navidrome", "layoutuser", Enabled: false),
            "UnusedPass!1");

        var cover = SettingsPageUiTests.Stub<ICoverService>.Create();
        var library = new LibraryService(settings, cover, new EmptyScanner(), new AvaloniaTestDispatcher(), navidrome);
        await library.InitializeAsync();

        var playbackSvc = SettingsPageUiTests.Stub<IPlaybackService>.Create();
        var playbackVm = new PlaybackViewModel(playbackSvc, SettingsPageUiTests.Stub<ILyricsService>.Create(), cover, library, settings, new AvaloniaTestDispatcher(), navidromeService: navidrome);
        var folders = SettingsPageUiTests.Stub<IMusicFolderPicker>.Create();
        var folderVm = new LibraryFolderManagerViewModel(library, folders, settings, navidrome);
        var libraryVm = new LibraryViewModel(library, playbackSvc, folderVm, navidrome);
        var settingsVm = new SettingsViewModel(
            settings,
            folderVm,
            playbackSvc,
            SettingsPageUiTests.Stub<IThemeService>.Create(),
            SettingsPageUiTests.Stub<IDeveloperLogService>.Create(),
            SettingsPageUiTests.Stub<IOnlineAccountService>.Create(),
            folders,
            SettingsPageUiTests.Stub<IOnlineAudioCache>.Create(),
            new DeviceStub(),
            navidromeService: navidrome,
            libraryService: library);
        var shellVm = new ShellViewModel(settings, library, playbackVm);

        var services = (AppServices)Activator.CreateInstance(typeof(AppServices), nonPublic: true)!;
        void Set(string name, object value) => typeof(AppServices).GetProperty(name)!.SetValue(services, value);
        Set("SettingsService", settings);
        Set("NavidromeService", navidrome);
        Set("LibraryService", library);
        Set("PlaybackService", playbackSvc);
        Set("CoverService", cover);
        Set("Playback", playbackVm);
        Set("Shell", shellVm);
        Set("Library", libraryVm);
        Set("LibraryFolders", folderVm);
        Set("Settings", settingsVm);
        typeof(AppServices).GetField("<Playlists>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(services, new UserPlaylistStore(Path.Combine(dir, "playlists.json")));
        typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, services);

        return new LayoutFixture(previous, services, settingsVm, navidrome);
    }

    private static Window CreateWindow(Control content, int width, int height, ThemeVariant theme)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
        {
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
            {
                Source = new Uri(root, "Themes/PrismTokens.axaml")
            });
        }

        var window = new Window
        {
            Width = width,
            Height = height,
            Content = content,
            RequestedThemeVariant = theme,
            Background = theme == ThemeVariant.Light ? SolidColorBrush.Parse("#F5F5F7") : SolidColorBrush.Parse("#17171B")
        };

        if (theme == ThemeVariant.Light)
        {
            // Override tokens with Platinum Light palette to verify DynamicResource theme adaptability.
            window.Resources["PrismBackgroundBrush"] = SolidColorBrush.Parse("#F5F5F7");
            window.Resources["PrismSurfaceBrush"] = SolidColorBrush.Parse("#FFFFFF");
            window.Resources["PrismGlassBrush"] = SolidColorBrush.Parse("#ECECF0");
            window.Resources["PrismCardBorderBrush"] = SolidColorBrush.Parse("#D0D0D8");
            window.Resources["PrismTextPrimaryBrush"] = SolidColorBrush.Parse("#1C1C1E");
            window.Resources["PrismTextSecondaryBrush"] = SolidColorBrush.Parse("#5A5A64");
            window.Resources["PrismDangerBrush"] = SolidColorBrush.Parse("#C62828");
        }

        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false, CustomAccentColor = Color.Parse("#F4617E") });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        Render(window);
        return window;
    }

    private static void Render(TopLevel window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task WaitUntilAsync(Window window, Func<bool> condition)
    {
        for (var i = 0; i < 120 && !condition(); i++)
        {
            await Task.Delay(25);
            Render(window);
        }

        Assert.True(condition());
    }

    private static void SaveScreenshot(Window window, string fileName)
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_NAVIDROME_SCREENSHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        Directory.CreateDirectory(folder);
        Render(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(folder, fileName));
    }

    private static byte[] EncodePng(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private sealed class LayoutFixture(AppServices? previous, AppServices services, SettingsViewModel settingsVm, NavidromeService navidrome) : IDisposable
    {
        public AppServices Services { get; } = services;
        public SettingsViewModel SettingsVm { get; } = settingsVm;

        public void Dispose()
        {
            SettingsVm.OnlineAccounts.Dispose();
            SettingsVm.Navidrome.Dispose();
            navidrome.Dispose();
            typeof(App).GetProperty(nameof(App.Services))!.SetValue(null, previous);
        }
    }

    private sealed class InMemorySettingsService : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new(
            "zh-CN", false, true, AudioOutputPolicy.WasapiSharedId, "auto", true, 220,
            [], [], [], [], [], [],
            new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryCredentialStore : IProviderCredentialStore
    {
        private readonly ConcurrentDictionary<string, ProviderCredential> _items = new(StringComparer.OrdinalIgnoreCase);

        public Task<ProviderCredential?> LoadAsync(string providerKey, CancellationToken cancellationToken) =>
            Task.FromResult(_items.TryGetValue(providerKey, out var cred) ? cred : null);

        public Task SaveAsync(ProviderCredential credential, CancellationToken cancellationToken)
        {
            _items[credential.ProviderKey] = credential;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string providerKey, CancellationToken cancellationToken)
        {
            _items.TryRemove(providerKey, out _);
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyScanner : ILocalMusicScanner
    {
        public Task<LibraryScanResult> ScanAsync(
            IReadOnlyList<string> folders,
            IReadOnlyDictionary<string, string>? customCovers = null,
            IProgress<LibraryScanProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new LibraryScanResult([], [], [], null));
    }

    private sealed class DeviceStub : IAudioOutputDeviceEnumerator
    {
        public Task<IReadOnlyList<AudioOutputDeviceOption>> EnumerateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AudioOutputDeviceOption>>([new("wasapi/speakers", "Speakers")]);
    }

    private sealed class AvaloniaTestDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => Dispatcher.UIThread.CheckAccess();
        public void Enqueue(Action action)
        {
            if (HasThreadAccess) action();
            else Dispatcher.UIThread.Post(action);
        }
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class LocalNavidromeHttpServer : IDisposable
    {
        private sealed record SongItem(string Id, string Title, string Artist, string Album, string AlbumId, string? CoverArtId);

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly string _username;
        private readonly string _password;
        private readonly List<SongItem> _songs = new();
        private readonly ConcurrentDictionary<string, (byte[] Bytes, string? CacheControl)> _covers = new(StringComparer.Ordinal);
        private int _coverRequests;

        public LocalNavidromeHttpServer(string username, string password)
        {
            _username = username;
            _password = password;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}";
        public int CoverRequests => Volatile.Read(ref _coverRequests);

        public void AddSong(string id, string title, string artist, string album, string albumId, string? coverArtId)
        {
            lock (_songs) _songs.Add(new SongItem(id, title, artist, album, albumId, coverArtId));
        }

        public void SetCoverPng(string coverId, byte[] pngBytes, string? cacheControl = null) =>
            _covers[coverId] = (pngBytes, cacheControl);

        public void Dispose()
        {
            try { _cts.Cancel(); _listener.Stop(); } catch { }
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch { break; }
                _ = Task.Run(() => HandleAsync(client, ct), CancellationToken.None);
            }
        }

        private async Task HandleAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    var buf = new byte[4096];
                    using var ms = new MemoryStream();
                    string? headerText = null;
                    while (ms.Length < 32768)
                    {
                        var read = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
                        if (read == 0) return;
                        ms.Write(buf, 0, read);
                        var raw = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                        var end = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (end >= 0) { headerText = raw[..end]; break; }
                    }

                    if (headerText is null) return;
                    var firstLine = headerText.Split("\r\n", 2)[0];
                    var target = firstLine.Split(' ', 3)[1];
                    var qIdx = target.IndexOf('?');
                    var path = qIdx >= 0 ? target[..qIdx] : target;
                    var query = ParseQuery(qIdx >= 0 ? target[(qIdx + 1)..] : string.Empty);

                    if (!ValidateAuth(query))
                    {
                        var err = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
                        {
                            ["subsonic-response"] = new Dictionary<string, object?>
                            {
                                ["status"] = "failed",
                                ["version"] = "1.16.1",
                                ["type"] = "navidrome",
                                ["serverVersion"] = "0.53.3",
                                ["error"] = new Dictionary<string, object?> { ["code"] = 40, ["message"] = "Wrong username or password" }
                            }
                        });
                        await WriteAsync(stream, 200, "application/json; charset=utf-8", err, ct).ConfigureAwait(false);
                        return;
                    }

                    if (path == "/rest/ping.view")
                    {
                        var ok = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
                        {
                            ["subsonic-response"] = new Dictionary<string, object?>
                            {
                                ["status"] = "ok",
                                ["version"] = "1.16.1",
                                ["type"] = "navidrome",
                                ["serverVersion"] = "0.53.3",
                                ["openSubsonic"] = true
                            }
                        });
                        await WriteAsync(stream, 200, "application/json; charset=utf-8", ok, ct).ConfigureAwait(false);
                        return;
                    }

                    if (path == "/rest/search3.view")
                    {
                        var offset = query.TryGetValue("songOffset", out var o) && int.TryParse(o, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ov) ? ov : 0;
                        var count = query.TryGetValue("songCount", out var c) && int.TryParse(c, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cv) ? cv : 500;
                        List<SongItem> slice;
                        lock (_songs) slice = _songs.Skip(offset).Take(count).ToList();
                        var ok = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
                        {
                            ["subsonic-response"] = new Dictionary<string, object?>
                            {
                                ["status"] = "ok",
                                ["version"] = "1.16.1",
                                ["type"] = "navidrome",
                                ["serverVersion"] = "0.53.3",
                                ["searchResult3"] = new Dictionary<string, object?>
                                {
                                    ["song"] = slice.Select(s => new Dictionary<string, object?>
                                    {
                                        ["id"] = s.Id,
                                        ["title"] = s.Title,
                                        ["artist"] = s.Artist,
                                        ["album"] = s.Album,
                                        ["albumId"] = s.AlbumId,
                                        ["duration"] = 210,
                                        ["bitRate"] = 960,
                                        ["samplingRate"] = 44100,
                                        ["channelCount"] = 2,
                                        ["size"] = 22_000_000,
                                        ["suffix"] = "flac",
                                        ["contentType"] = "audio/flac",
                                        ["coverArt"] = s.CoverArtId
                                    }).ToArray()
                                }
                            }
                        });
                        await WriteAsync(stream, 200, "application/json; charset=utf-8", ok, ct).ConfigureAwait(false);
                        return;
                    }

                    if (path == "/rest/getCoverArt.view")
                    {
                        Interlocked.Increment(ref _coverRequests);
                        if (query.TryGetValue("id", out var cid) && _covers.TryGetValue(cid, out var cover))
                        {
                            await WriteAsync(stream, 200, "image/png", cover.Bytes, ct, cover.CacheControl).ConfigureAwait(false);
                            return;
                        }

                        await WriteAsync(stream, 404, "text/plain", "Not Found"u8.ToArray(), ct).ConfigureAwait(false);
                        return;
                    }

                    await WriteAsync(stream, 404, "text/plain", "Not Found"u8.ToArray(), ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }

        private bool ValidateAuth(Dictionary<string, string> query)
        {
            if (!query.TryGetValue("u", out var u) || !query.TryGetValue("s", out var s) || !query.TryGetValue("t", out var t))
                return false;
            if (!string.Equals(u, _username, StringComparison.Ordinal) || string.IsNullOrEmpty(s))
                return false;
            var expected = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(_password + s))).ToLowerInvariant();
            return string.Equals(t, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static Dictionary<string, string> ParseQuery(string qs)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq < 0) map[Uri.UnescapeDataString(part)] = string.Empty;
                else map[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
            }

            return map;
        }

        private static async Task WriteAsync(NetworkStream stream, int code, string contentType, byte[] body, CancellationToken ct, string? cacheControl = null)
        {
            var ccHeader = string.IsNullOrWhiteSpace(cacheControl) ? string.Empty : $"Cache-Control: {cacheControl}\r\n";
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {code} {(code == 200 ? "OK" : "Not Found")}\r\nContent-Type: {contentType}\r\n{ccHeader}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
    }
}
