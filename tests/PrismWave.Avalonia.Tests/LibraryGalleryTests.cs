using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Views.Library;
using PrismWave.Avalonia.Views.Shell;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;
using SkiaSharp;
using Xunit;
using Button = Avalonia.Controls.Button;

namespace PrismWave.Avalonia.Tests;

public sealed partial class TrackContextRoutingTests
{
    private sealed class PortraitHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.Host == "music.163.com"
                ? """{"result":{"artists":[{"name":"Another artist","picUrl":"https://example.org/other.jpg"},{"name":"Daniel Caesar","img1v1Url":"https://example.org/5639395138885805.jpg"}]}}"""
                : """{"data":[{"name":"Daniel Caesar","picture_big":"https://example.org/match.jpg"}]}""";
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    [AvaloniaFact]
    public async Task ArtistLookupSkipsDefaultPhotosAndNonMatchingArtists()
    {
        using var data = new ServicesFixture();
        using var client = new HttpClient(new PortraitHandler());
        var service = new ArtistPhotoService(() => true, Path.GetDirectoryName(data.PlaylistFile), client);
        var matches = await service.SearchAsync("daniel caesar", default);
        Assert.Equal("https://example.org/match.jpg", Assert.Single(matches).Url);
        string? requested = null;
        var photo = await service.ResolveAsync("Daniel Caesar", (uri, _) =>
        {
            requested = uri;
            return Task.FromResult(new byte[] { 1, 2, 3 });
        }, default);
        Assert.Equal(matches[0].Url, requested);
        Assert.True(File.Exists(photo));
        Assert.Null(await service.ResolveAsync("Unknown", (_, _) => throw new Exception(), default));
    }

    [AvaloniaFact]
    public async Task LiveArtistLookupWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("PRISMWAVE_LIVE_ARTISTS") is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        var service = new ArtistPhotoService(() => true, Path.Combine(output, "cache"));
        var matches = await service.SearchAsync("Daniel Caesar", default);
        Assert.Contains(matches, p => p.Name == "Daniel Caesar");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(85));
        string[] artists = ["Daniel Caesar", "Bon Iver", "陈奕迅", "周杰伦", "林俊杰", "Adele", "Coldplay", "蔡健雅", "The Weeknd", "王菲", "宇多田ヒカル", "AC/DC"];
        await Task.WhenAll(artists.Select(async artist =>
        {
            var file = await service.ResolveAsync(artist, ArtistPortrait.DownloadAsync, timeout.Token);
            if (file != null) File.Copy(file, Path.Combine(output, artist.Replace('/', '-') + ".jpg"), true);
        }));
        Assert.True(File.Exists(Path.Combine(output, "Daniel Caesar.jpg")));
        Assert.True(File.Exists(Path.Combine(output, "Bon Iver.jpg")));
    }

    [AvaloniaTheory]
    [InlineData(1280, false)] [InlineData(1280, true)]
    [InlineData(1440, false)] [InlineData(1440, true)]
    [InlineData(1600, false)] [InlineData(1600, true)]
    [InlineData(1920, false)] [InlineData(1920, true)]
    [InlineData(860, true)]
    public async Task LibraryGalleryLayouts(int width, bool expanded)
    {
        using var data = new ServicesFixture(14);
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        string[] names = ["Daniel Caesar", "Bon Iver", "陈奕迅", "周杰伦", "林俊杰", "Adele", "Coldplay", "蔡健雅", "The Weeknd", "王菲", "宇多田ヒカル", "AC/DC"];
        string[] lists = ["周末漫游", "一场迟到的雨", "沿海公路", "深夜爵士", "春日限定", "落日之后", "Blue Hour", "夏夜晚风", "给明天的歌", "长途旅行时最喜欢的那些歌", "慢慢醒来", "电台里的旧歌"];
        var root = Path.GetDirectoryName(data.PlaylistFile)!;
        var photos = new ArtistPhotoService(() => false, Path.Combine(root, "photos"));
        typeof(AppServices).GetField("_artistPhotos", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(data.Services, photos);
        var artwork = Environment.GetEnvironmentVariable("PRISMWAVE_PORTRAIT_FIXTURES");
        for (var i = 0; i < lists.Length; i++)
        {
            var file = artwork == null ? null : Path.Combine(artwork, names[i].Replace('/', '-') + ".jpg");
            if (File.Exists(file)) photos.Store(names[i], ArtistPortrait.PreparePhoto(File.ReadAllBytes(file)), true);
            var list = await data.Services.Playlists.CreateAsync(lists[i], data.Songs[i] with { CoverPath = file });
            if (i % 2 == 0) await data.Services.Playlists.AddAsync(list.Id, data.Songs[i + 1]);
        }
        data.Library.Artists = names.Select((n, i) => new ArtistModel(n, n[..1], i + 2)).ToArray();
        await data.Library.ToggleFavoriteAsync(data.Songs[0]);
        data.Services.Shell.Navigate("Library");
        var shell = new ShellPage();
        var window = WindowFor(shell, width);
        try
        {
            shell.FindControl<SplitView>("Nav")!.IsPaneOpen = expanded;
            Render(window);
            var host = shell.FindControl<PageTransitionHost>("ContentHost")!;
            var library = Assert.IsType<LibraryPage>(host.Content);
            var tools = library.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("libraryTool")).ToArray();
            Assert.Equal(4, tools.Length);
            Assert.All(tools, b => { Assert.IsType<global::Avalonia.Controls.Shapes.Path>(b.Content); Assert.NotNull(ToolTip.GetTip(b)); });
            var search = library.FindControl<TextBox>("LibrarySearch")!;
            Assert.InRange(search.Bounds.Width, 140, 340);
            Assert.True(search.TranslatePoint(new Point(search.Bounds.Width, 0), library)!.Value.X <= tools[0].TranslatePoint(default, library)!.Value.X);
            Save(window, $"Library-{width}-{expanded}.png");
            search.Text = "歌曲 12";
            Render(window);
            Click(tools[3]);
            Assert.Equal(data.Songs[12].Path, data.Playback.CurrentTrack?.Path);
            data.Services.Shell.Navigate("Playlists"); Render(window);
            var gallery = Assert.IsType<PlaylistsPage>(host.Content);
            Button[] Cards() => gallery.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is UserPlaylist && b.IsEffectivelyVisible).ToArray();
            Assert.True(Cards().Length >= 3);
            await Until(window, () => Cards().All(b => b.GetVisualDescendants().OfType<PlaylistArtwork>().Single().Background is ImageBrush));
            Assert.Contains(Cards()[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "2");
            Save(window, $"Playlists-{width}-{expanded}.png");
            Click(Cards()[0]);
            Assert.True(gallery.FindControl<Grid>("Detail")!.IsVisible);
            Assert.Equal(2, gallery.FindControl<ListBox>("Tracks")!.ItemCount);
            Click(gallery.FindControl<Button>("PlayAll")!);
            Assert.Equal(data.Songs[0].Path, data.Playback.CurrentTrack?.Path);
            Save(window, $"Playlist-detail-{width}-{expanded}.png");
            Click(gallery.FindControl<Button>("BackButton")!);
            gallery.FindControl<TextBox>("Filter")!.Text = "沿海"; Render(window);
            Assert.Equal(lists[2], Assert.IsType<UserPlaylist>(Assert.Single(Cards()).Tag).Name);
            data.Services.Shell.Navigate("Artists"); Render(window);
            var artists = Assert.IsType<ArtistsPage>(host.Content);
            var portraits = artists.GetVisualDescendants().OfType<ArtistPortrait>().ToList();
            Assert.True(portraits.Count >= 3);
            Assert.All(portraits, p => Assert.Equal(158, p.Bounds.Width));
            if (artwork != null) { await Task.Delay(400); Render(window); }
            Save(window, $"Artists-{width}-{expanded}.png");
            var card = portraits[1].GetVisualAncestors().OfType<Button>().First();
            Assert.IsType<FAMenuFlyout>(card.ContextFlyout);
            Click(card);
            Assert.Equal(names[1], data.Services.Artists.SelectedArtist?.Name);
            Assert.IsType<ArtistDetailPage>(host.Content);
            Save(window, $"Artist-detail-{width}-{expanded}.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ArtistDetailReusesTheCardPhotoWithoutRevealingTheInitialDuringNavigation()
    {
        using var data = new ServicesFixture();
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = true;

        var photos = IsolateArtistPhotos(data);
        photos.Store("测试歌手", SolidArtistPhoto(), manual: false);

        data.Services.Shell.Navigate("Artists");
        var shell = new ShellPage();
        var window = WindowFor(shell);
        try
        {
            var host = shell.FindControl<PageTransitionHost>("ContentHost")!;
            var artists = Assert.IsType<ArtistsPage>(host.Content);
            var card = artists.GetVisualDescendants().OfType<ArtistPortrait>().Single();
            await Until(window, () => card.Background is ImageBrush);
            var photo = Assert.IsType<ImageBrush>(card.Background).Source;
            Assert.NotNull(photo);
            Click(card.GetVisualAncestors().OfType<Button>().First());

            Assert.False(host.TransitionTask.IsCompleted);
            var detail = Assert.IsType<ArtistDetailPage>(host.Content);
            var portrait = detail.GetVisualDescendants().OfType<ArtistPortrait>().Single();
            foreach (var view in new[] { card, portrait })
            {
                Assert.Same(photo, Assert.IsType<ImageBrush>(view.Background).Source);
                Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible);
            }
            await host.TransitionTask;
            Assert.Same(photo, Assert.IsType<ImageBrush>(portrait.Background).Source);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ArtistPortraitStaysUniformWhenTheParentIsHalfTransparent()
    {
        using var data = new ServicesFixture();
        var photos = IsolateArtistPhotos(data);
        var portrait = new ArtistPortrait { Artist = new ArtistModel("Drake", "D", 1), Width = 158, Height = 158 };
        var window = WindowFor(new Decorator { Child = portrait, Opacity = .5 }, 240);
        try
        {
            await Until(window, () => portrait.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible));
            photos.Store("Drake", SolidArtistPhoto(), manual: true);
            await Until(window, () => portrait.Background is ImageBrush);

            using var frame = window.CaptureRenderedFrame()!;
            using var stream = new MemoryStream();
            frame.Save(stream);
            using var pixels = SKBitmap.Decode(stream.ToArray());
            var origin = portrait.TranslatePoint(default, window)!.Value;
            SKColor Pixel(int x, int y) => pixels.GetPixel((int)origin.X + x, (int)origin.Y + y);
            var sample = Pixel(79, 20);
            Assert.InRange(sample.Red, (byte)100, (byte)110);
            Assert.Equal(SKColors.Black, Pixel(2, 2));
            // A letter behind the photo changes pixels in the center during a page fade.
            for (var y = 45; y < 113; y++)
                for (var x = 45; x < 113; x++)
                    Assert.Equal(sample, Pixel(x, y));
        }
        finally { window.Close(); }
    }

    private static byte[] SolidArtistPhoto()
    {
        using var bitmap = new SKBitmap(80, 80);
        bitmap.Erase(new SKColor(210, 80, 60));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    [AvaloniaFact]
    public async Task ArtistDetailFallsBackToTheCorrectInitialWhenThePhotoIsMissingOrInvalid()
    {
        using var data = new ServicesFixture();
        var photos = IsolateArtistPhotos(data);
        photos.Store("坏图", [1, 2, 3], manual: false);
        var detail = new ArtistDetailPage();
        var window = WindowFor(detail);
        try
        {
            var portrait = detail.GetVisualDescendants().OfType<ArtistPortrait>().Single();
            bool HasInitial(string initial) => portrait.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.IsEffectivelyVisible && t.Text == initial);
            await Until(window, () => HasInitial("测"));
            data.Services.Artists.SelectArtistCommand.Execute(new ArtistModel("坏图", "坏", 1));
            await Until(window, () => HasInitial("坏"));
            Assert.IsNotType<ImageBrush>(portrait.Background);
        }
        finally { window.Close(); }
    }

    private static ArtistPhotoService IsolateArtistPhotos(ServicesFixture data)
    {
        var photos = new ArtistPhotoService(() => false, Path.Combine(Path.GetDirectoryName(data.PlaylistFile)!, "photos"));
        typeof(AppServices).GetField("_artistPhotos", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(data.Services, photos);
        return photos;
    }

    [AvaloniaFact]
    public async Task LibraryGalleryMenusTargetTheRightCard()
    {
        using var data = new ServicesFixture();
        using var motion = new SettingsMotionTests.IsolatedMotionPreference();
        MotionPreferences.AnimationsEnabled = false;
        data.Services.Shell.Navigate("Albums");
        var shell = new ShellPage();
        var window = WindowFor(shell);
        try
        {
            var album = shell.GetVisualDescendants().OfType<Button>().First(b => b.Tag is AlbumModel);
            RightClick(window, album);
            var flyout = Assert.IsType<FAMenuFlyout>(album.ContextFlyout);
            Assert.True(flyout.IsOpen);
            var rename = flyout.Items.OfType<MenuFlyoutItem>().Last();
            Assert.Equal("重命名专辑", rename.Text);
            Assert.Equal(album.Tag, rename.Tag);
            Click(rename);
            await Until(window, () => window.GetVisualDescendants().OfType<ContentDialog>().Any());
            var dialog = window.GetVisualDescendants().OfType<ContentDialog>().Single();
            var input = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.Equal("测试专辑", input.Text);
            input.Text = "重命名测试"; Render(window);
            Save(window, "Rename-dialog.png");
            Click(dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "保存"));
            await Until(window, () => data.Library.RenamedTitle == "重命名测试");
            data.Services.Shell.Navigate("Artists"); Render(window);
            var onlineRoot = Environment.GetEnvironmentVariable("PRISMWAVE_LIVE_ARTISTS");
            if (onlineRoot != null)
            {
                var service = new ArtistPhotoService(() => true, Path.Combine(onlineRoot, "choice", Guid.NewGuid().ToString("N")));
                typeof(AppServices).GetField("_artistPhotos", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(data.Services, service);
                data.Library.Artists = [new("Daniel Caesar", "D", 3)];
                await data.Library.ToggleFavoriteAsync(data.Songs[0]);
                Render(window);
            }
            var artist = shell.GetVisualDescendants().OfType<Button>().First(b => b.Tag is ArtistModel);
            RightClick(window, artist);
            var edit = Assert.IsType<FAMenuFlyout>(artist.ContextFlyout).Items.OfType<MenuFlyoutItem>().Last();
            Assert.Same(artist.Tag, edit.Tag);
            Click(edit);
            await Until(window, () => window.GetVisualDescendants().OfType<Views.Library.Dialogs.ArtistPhotoDialog>().Any());
            if (onlineRoot != null)
            {
                Button? Photo() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Tag is ArtistPhoto);
                for (var i = 0; i < 100 && Photo() == null; i++) { await Task.Delay(100); Render(window); }
                Assert.NotNull(Photo());
                await Task.Delay(1800); Render(window);
                Assert.All(window.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is ArtistPhoto), b =>
                {
                    Assert.Equal("Daniel Caesar", ((ArtistPhoto)b.Tag!).Name);
                    Assert.Contains(b.GetVisualDescendants().OfType<Image>(), image => image.Source != null);
                });
                Save(window, "Artist-photo-online.png");
                Click(Photo()!);
                await Until(window, () => data.Services.ArtistPhotos.Find("Daniel Caesar")?.Contains("manual-") == true);
                return;
            }
            Save(window, "Artist-photo-dialog.png");
            window.GetVisualDescendants().OfType<ContentDialog>().Single().Hide();
            Render(window);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RemovingTheFirstSongRefreshesTheCoverAndKeepsTheDetailOpen()
    {
        using var data = new ServicesFixture();
        var directory = Path.GetDirectoryName(data.PlaylistFile)!;
        Directory.CreateDirectory(directory);
        TrackModel MakeSong(TrackModel song, SKColor color)
        {
            var file = Path.Combine(directory, song.Title + ".png");
            using var bitmap = new SKBitmap(80, 80);
            bitmap.Erase(color);
            using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, image.ToArray());
            return song with { CoverPath = file };
        }
        var red = MakeSong(data.Songs[0], SKColors.Red);
        var blue = MakeSong(data.Songs[1], SKColors.Blue);
        var store = data.Services.Playlists;
        var list = await store.CreateAsync("夜间", red);
        await store.AddAsync(list.Id, blue);
        var page = new PlaylistsPage();
        var window = WindowFor(page);
        try
        {
            Click(page.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is UserPlaylist));
            var art = page.FindControl<PlaylistArtwork>("DetailArtwork")!;
            await Until(window, () => art.Background is ImageBrush);
            var first = ((ImageBrush)art.Background!).Source;
            Assert.Equal(red.CoverPath, art.Playlist!.Tracks[0].CoverPath);
            await store.RemoveAsync(list.Id, red);
            await Until(window, () => art.Background is ImageBrush next && next.Source != first);
            Assert.Equal(blue.CoverPath, art.Playlist!.Tracks[0].CoverPath);
            await store.RemoveAsync(list.Id, blue);
            Render(window);
            Assert.True(page.FindControl<TextBlock>("EmptyDetail")!.IsEffectivelyVisible);
            Assert.False(page.FindControl<Button>("PlayAll")!.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CollageArtworkUsesTheFourChosenCoversInOrder()
    {
        using var data = new ServicesFixture();
        var root = Path.GetDirectoryName(data.PlaylistFile)!;
        Directory.CreateDirectory(root);
        string Solid(string name, SKColor color)
        {
            using var bitmap = new SKBitmap(80, 80);
            bitmap.Erase(color);
            using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var file = Path.Combine(root, name + ".png");
            File.WriteAllBytes(file, image.ToArray());
            return file;
        }
        var sources = new[]
        {
            Solid("collage-red", new SKColor(255, 0, 0)),
            Solid("collage-green", new SKColor(0, 255, 0)),
            Solid("collage-blue", new SKColor(0, 0, 255)),
            Solid("collage-yellow", new SKColor(255, 255, 0))
        };
        static byte[] Bytes(global::Avalonia.Media.Imaging.Bitmap bitmap)
        {
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            return stream.ToArray();
        }
        using var first = await PlaylistArtwork.CreateCollageAsync("collage-id", sources);
        using var second = await PlaylistArtwork.CreateCollageAsync("collage-id", sources);
        Assert.Equal(Bytes(first), Bytes(second));
        using var decoded = SKBitmap.Decode(Bytes(first));
        Assert.Equal(336, decoded.Width);
        Assert.Equal(336, decoded.Height);
        Assert.True(decoded.GetPixel(83, 83).Red > 245 && decoded.GetPixel(83, 83).Green < 20);
        Assert.True(decoded.GetPixel(253, 83).Green > 245 && decoded.GetPixel(253, 83).Red < 20);
        Assert.True(decoded.GetPixel(83, 253).Blue > 245 && decoded.GetPixel(83, 253).Green < 20);
        Assert.True(decoded.GetPixel(253, 253).Red > 245 && decoded.GetPixel(253, 253).Green > 245 && decoded.GetPixel(253, 253).Blue < 20);

        using var fallback = await PlaylistArtwork.CreateCollageAsync("collage-id",
            new string?[] { sources[0], null, null, null });
        using var fallbackDecoded = SKBitmap.Decode(Bytes(fallback));
        Assert.True(fallbackDecoded.GetPixel(83, 83).Red > 245);
        var placeholder = fallbackDecoded.GetPixel(253, 83);
        Assert.Equal(255, placeholder.Alpha);
        Assert.NotEqual(0, placeholder.Red + placeholder.Green + placeholder.Blue);
    }

    [AvaloniaFact]
    public async Task ArtworkUsesSourceColorsAndManualPortraitWinsAcrossRestarts()
    {
        using var data = new ServicesFixture();
        var root = Path.GetDirectoryName(data.PlaylistFile)!;
        Directory.CreateDirectory(root);
        byte[] Solid(SKColor color)
        {
            using var b = new SKBitmap(100, 70); b.Erase(color);
            using var image = b.Encode(SKEncodedImageFormat.Png, 100);
            return image.ToArray();
        }
        var red = Solid(SKColors.Red); var blue = Solid(SKColors.Blue);
        var source = Path.Combine(root, "cover.png");
        File.WriteAllBytes(source, red);
        using var a = await PlaylistArtwork.CreateAsync("id", source);
        using var b = await PlaylistArtwork.CreateAsync("id", source);
        File.WriteAllBytes(source, blue);
        using var c = await PlaylistArtwork.CreateAsync("id", source);
        static byte[] ImageBytes(global::Avalonia.Media.Imaging.Bitmap bitmap)
        { using var s = new MemoryStream(); bitmap.Save(s); return s.ToArray(); }
        Assert.Equal(ImageBytes(a), ImageBytes(b)); Assert.NotEqual(ImageBytes(a), ImageBytes(c));
        var service = new ArtistPhotoService(() => false, root);
        var saved = service.Store("Daniel Caesar", ArtistPortrait.PreparePhoto(red), manual: true);
        Assert.Equal(saved, service.Store("daniel caesar", ArtistPortrait.PreparePhoto(blue), manual: false));
        using var stored = SKBitmap.Decode(saved);
        Assert.Equal(stored.Width, stored.Height);
        Assert.True(stored.GetPixel(2, 2).Red > 245);
        var restarted = new ArtistPhotoService(() => false, root);
        Assert.Equal(saved, await restarted.ResolveAsync("  DANIEL  CAESAR ", (_, _) => throw new Exception(), default));
        Assert.Throws<InvalidDataException>(() => ArtistPortrait.PreparePhoto([1, 2, 3]));
    }
}
