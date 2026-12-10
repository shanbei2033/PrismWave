using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAvalonia.Styling;
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.ViewModels.Player;
using Avalonia.Data;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PrismWave.Avalonia.Infrastructure;
using PrismWave.Avalonia.Infrastructure.Platform;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Settings;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class LocalizationBindingTests
{
    [AvaloniaFact]
    public async Task NullServicesAreSafeAndBoundTextRefreshesImmediatelyForAllThreeLanguages()
    {
        ISettingsService? current = null;
        var source = new UiText(() => current);
        Assert.Equal("设置", source.Text.SettingsTitle);
        var settings = new MemorySettings();
        current = settings;
        var title = new TextBlock();
        using var binding = title.Bind(TextBlock.TextProperty, new Binding("Text.SettingsTitle") { Source = source });
        var window = new Window { Content = title, Width = 360, Height = 160 };
        window.Show();
        try
        {
            foreach (var language in new[] { "en-US", "zh-TW", "zh-CN" })
            {
                await settings.SaveAsync(settings.Current with { Language = language });
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(SettingsText.For(language).SettingsTitle, title.Text);
            }
            await Task.Run(() => settings.SaveAsync(settings.Current with { Language = "en-US" }));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Settings", title.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task EmptyTrackTitleRefreshesInBothPlayersWhenLanguageChanges()
    {
        var settings = new MemorySettings();
        await settings.SaveAsync(settings.Current with { Language = "en-US" });
        var viewModel = new PlaybackViewModel(
            SettingsPageUiTests.Stub<IPlaybackService>.Create(),
            SettingsPageUiTests.Stub<ILyricsService>.Create(),
            settingsService: settings,
            dispatcher: AvaloniaUiDispatcher.Instance);
        var fullPlayer = new FullPlayPage(viewModel);
        var bottomPlayer = new BottomPlayerBar { DataContext = viewModel };
        var host = new Grid { RowDefinitions = new RowDefinitions("*,140") };
        host.Children.Add(fullPlayer);
        Grid.SetRow(bottomPlayer, 1);
        host.Children.Add(bottomPlayer);
        var root = new Uri("avares://PrismWave.Avalonia/");
        if (!Application.Current!.Resources.ContainsKey("PrismTextPrimaryBrush"))
            Application.Current.Resources.MergedDictionaries.Add(new ResourceInclude(root)
                { Source = new Uri(root, "Themes/PrismTokens.axaml") });
        var window = new Window { Content = host, Width = 1200, Height = 900,
            Background = Brushes.Black, RequestedThemeVariant = ThemeVariant.Dark };
        window.Styles.Add(new FluentAvaloniaTheme { PreferSystemTheme = false, CustomAccentColor = Color.Parse("#F4617E") });
        window.Styles.Add(new StyleInclude(root) { Source = new Uri(root, "Themes/MacControls.axaml") });
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var bottomTitle = Assert.IsType<TextBlock>(bottomPlayer.FindControl<StackPanel>("TrackTextStack")!.Children[0]);
            var fullTitle = fullPlayer.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == "No track selected" && text.FontSize == 28);
            Assert.Equal("No track selected", bottomTitle.Text);
            foreach (var (language, expected) in new[]
            {
                ("zh-TW", "未選擇歌曲"), ("zh-CN", "未选择歌曲"), ("en-US", "No track selected")
            })
            {
                await settings.SaveAsync(settings.Current with { Language = language });
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expected, bottomTitle.Text);
                Assert.Equal(expected, fullTitle.Text);
            }
        }
        finally { window.Close(); }
    }

    private sealed class MemorySettings : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = new("zh-CN", false, true, AudioOutputPolicy.WasapiSharedId,
            "auto", true, 220, [], [], [], [], [], [], new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.UtcNow, new Dictionary<string, object?>()));
        public event EventHandler? SettingsChanged;
        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }
}
