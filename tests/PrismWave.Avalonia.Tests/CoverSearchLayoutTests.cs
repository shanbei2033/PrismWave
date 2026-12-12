using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Views.Dialogs;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class CoverSearchLayoutTests
{
    [AvaloniaTheory]
    [InlineData(1280, 216)]
    [InlineData(1280, 64)]
    [InlineData(1440, 216)]
    [InlineData(1440, 64)]
    [InlineData(1600, 216)]
    [InlineData(1600, 64)]
    [InlineData(1920, 216)]
    [InlineData(1920, 64)]
    public void LongCoverMetadataStaysSingleLineAndDoesNotDisplaceOtherResults(int width, int sidebarWidth)
    {
        var viewModel = new CoverSearchViewModel(new CoverServiceStub(),
            new TrackModel("track", "track.flac", "大哥", "卫兰", "", "03:00", null));
        var dialog = new CoverSearchDialog { DataContext = viewModel };
        var window = CreateWindow(dialog, width - sidebarWidth);
        window.Show();
        try
        {
            Render(window);
            var cards = dialog.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("coverResult")).ToArray();
            Assert.Equal(6, cards.Length);
            foreach (var card in cards)
            {
                Assert.Equal(210, card.Bounds.Height);
                var artwork = card.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Child is global::PrismWave.Avalonia.Controls.Media.StableCoverImage);
                Assert.Equal(142, artwork.Bounds.Height);
                Assert.InRange(artwork.TranslatePoint(default, card)!.Value.Y, 5, 7);
                foreach (var className in new[] { "coverResultTitle", "coverResultArtist", "coverResultSource" })
                {
                    var text = card.GetVisualDescendants().OfType<TextBlock>()
                        .Single(block => block.Classes.Contains(className));
                    var line = Assert.Single(text.TextLayout.TextLines);
                    Assert.Equal(TextWrapping.NoWrap, text.TextWrapping);
                    if (className != "coverResultSource") Assert.True(line.HasCollapsed);
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5);
                    var position = text.TranslatePoint(default, card)!.Value;
                    Assert.InRange(position.X, 0, card.Bounds.Width);
                    Assert.True(position.X + text.Bounds.Width <= card.Bounds.Width + 0.5);
                    Assert.True(position.Y + text.Bounds.Height <= card.Bounds.Height + 0.5);
                }
            }
            // A long artist list must not grow its row or vertically center the adjacent artwork.
            var positions = cards.Select(card => card.TranslatePoint(default, dialog)!.Value).ToArray();
            var rows = positions.Select(point => point.Y).Distinct().Order().ToArray();
            Assert.True(rows.Length >= 2);
            Assert.True(positions.Count(point => Math.Abs(point.Y - rows[0]) < 0.5) >= 2);
            for (var index = 1; index < rows.Length; index++)
                Assert.Equal(218, rows[index] - rows[index - 1], 1);

            if (width == 1280 && sidebarWidth == 216 &&
                Environment.GetEnvironmentVariable("PRISMWAVE_UI_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(evidence, "cover-search-long-metadata.png"));
            }
        }
        finally { window.Close(); }
    }

    private static Window CreateWindow(Control content, double width)
    {
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window
        {
            Width = width, Height = 700, Content = content,
            Background = new SolidColorBrush(Color.Parse("#292929")), RequestedThemeVariant = ThemeVariant.Dark
        };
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

    private sealed class CoverServiceStub : ICoverService
    {
        public event EventHandler<CoverChangedEventArgs>? CoverChanged { add { } remove { } }
        public string? ResolveCoverPath(TrackModel track) => null;
        public Task<string> ApplyOnlineCoverAsync(TrackModel track, CoverSearchResultModel result,
            CancellationToken cancellationToken = default) => Task.FromResult("cover.png");
        public Task<IReadOnlyList<CoverSearchResultModel>> SearchOnlineCoversAsync(TrackModel track,
            string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CoverSearchResultModel>>(Enumerable.Range(0, 6).Select(index =>
                new CoverSearchResultModel(index.ToString(),
                    "大哥 Live / French Suite No. 4 in E flat major / Extremely long song title " + index,
                    "Alan Tam, Jacky Cheung, Andy Lau, Kenny Bee, Priscilla Chan, Grasshopper, Hacken Lee, Joey Yung, Miriam Yeung, Patrick Lui, David Lui, Jason Zhang, Jane Zhang",
                    "Album", "", "", "apple")).ToArray());
    }
}
