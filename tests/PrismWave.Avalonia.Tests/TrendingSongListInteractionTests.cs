using System.Windows.Input;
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
using PrismWave.Avalonia.Controls.Home;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class TrendingSongListInteractionTests
{
    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(1280, false)]
    [InlineData(1440, true)]
    [InlineData(1440, false)]
    [InlineData(1600, true)]
    [InlineData(1600, false)]
    [InlineData(1920, true)]
    [InlineData(1920, false)]
    public async Task RightClickOpensTrackActionsWithoutPlayingAndLeftClickStillPlays(int width, bool sidebarExpanded)
    {
        var played = new List<object?>();
        var calls = new List<string>();
        var control = new TrendingSongList { PlayCommand = new TestCommand(played.Add) };
        var song = new HomeTrackModel("热门歌曲", "歌手", "专辑", "03:30", "netease", null,
            AudioUrl: "https://example.test/audio", ProviderTrackId: "track-42");
        control.LeftTracks.Add(new TrendingSongList.RankedTrackItem(1, song));

        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Content = new Border { Padding = new Thickness(sidebarExpanded ? 216 : 64, 0, 0, 0), Child = control }, Width = width, Height = 260,
            RequestedThemeVariant = ThemeVariant.Dark, Background = Brushes.Black };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        Render(window);

        try
        {
            var list = control.FindControl<ListBox>("LeftList")!;
            var input = TrackListInteraction.Attach(list, played.Add, (host, item) =>
            {
                var track = TrackContextMenu.ToTrack(item)!;
                void Call(string action) => calls.Add(action);
                var actions = new TrackMenuActions(
                    () => Call("play"), () => Call("queue"), () => Call("next"),
                    () => { Call("favorite"); return Task.CompletedTask; },
                    () => Task.CompletedTask, () => { }, () => { }, () => { },
                    () => Task.CompletedTask, () => Task.CompletedTask,
                    new UserPlaylistStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".json")),
                    () => Task.FromResult<string?>(null), false, false, false);
                return TrackContextMenu.Build(host, track, actions);
            });
            var row = (Control)list.ContainerFromIndex(0)!;

            RightClick(window, row);
            Assert.Empty(played);
            var menu = Assert.IsType<ContextMenu>(input.OpenMenu);
            Assert.True(menu.IsOpen);
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "PlayTrack");
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "PlayNext");
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "AddToQueue");
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Name == "FavoriteTrack");
            Assert.Equal("netease:track-42", Assert.IsType<TrackModel>(
                menu.Items.OfType<MenuItem>().Single(item => item.Name == "AddToQueue").Tag).Id);

            Assert.Empty(row.GetVisualDescendants().OfType<Button>());
            var addToQueue = menu.Items.OfType<MenuItem>().Single(item => item.Name == "AddToQueue");
            var popup = TopLevel.GetTopLevel(addToQueue)!;
            var menuPoint = addToQueue.TranslatePoint(new Point(addToQueue.Bounds.Width / 2, addToQueue.Bounds.Height / 2), popup)!.Value;
            popup.MouseMove(menuPoint);
            popup.MouseDown(menuPoint, MouseButton.Left);
            popup.MouseUp(menuPoint, MouseButton.Left);
            Render(window);
            for (var attempt = 0; attempt < 20 && calls.Count == 0; attempt++)
            {
                await Task.Delay(10);
                Render(window);
            }
            Assert.Equal(new[] { "queue" }, calls);
            Assert.Empty(played);
            Assert.False(menu.IsOpen);
            LeftClick(window, row);
            Assert.Single(played);
            Assert.Same(song, played[0]);
        }
        finally
        {
            window.Close();
        }
    }

    private static void RightClick(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width * .5, target.Bounds.Height * .5), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        Render(window);
    }

    private static void LeftClick(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width * .5, target.Bounds.Height * .5), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Render(window);
    }

    private static void Render(TopLevel window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class TestCommand(Action<object?> execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute(parameter);
    }
}
