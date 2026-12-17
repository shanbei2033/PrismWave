using PrismWave_WinUI.Models;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Views.Settings;

public partial class SettingsPage
{
    private readonly HashSet<CancellationTokenSource> _sourceChecks = [];

    private void CancelSourceChecks()
    {
        foreach (var check in _sourceChecks.ToArray()) check.Cancel();
    }

    private sealed record TestChoice(TrackModel? Track, string Label)
    {
        public override string ToString() => Label;
    }

    private Control TestPicker(SourceGroup group, MusicSources sources, SettingsText text, TextBlock result)
    {
        var query = new TextBox { Watermark = text.LyricsSearchPlaceholder };
        var search = new Button { Content = text.ActionSearch };
        var choices = new ComboBox { HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            PlaceholderText = text.PickTestTrack };
        var run = new Button { Content = text.TestSource, IsEnabled = false };
        var providers = group.Sources.Select(s => s.Provider).Distinct().ToArray();
        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 8, RowSpacing = 6, Margin = new global::Avalonia.Thickness(0, 4, 0, 6) };
        Grid.SetColumn(search, 1);
        Grid.SetRow(choices, 1);
        Grid.SetRow(run, 1);
        Grid.SetColumn(run, 1);
        panel.Children.AddRange([query, search, choices, run]);
        choices.SelectionChanged += (_, _) =>
        {
            run.IsEnabled = choices.SelectedItem is TestChoice;
            result.IsVisible = false;
        };
        var current = new TestChoice(null, text.TestCurrentTrack);
        choices.ItemsSource = new[] { current };
        choices.SelectedIndex = 0;
        async Task Search()
        {
            if (!panel.IsEnabled || string.IsNullOrWhiteSpace(query.Text) || App.Services is not { } app) return;
            using var stop = new CancellationTokenSource();
            _sourceChecks.Add(stop);
            panel.IsEnabled = false;
            result.IsVisible = true;
            result.Text = text.SearchInProgress;
            try
            {
                var songs = await app.OnlineProviderService.SearchAsync(query.Text.Trim(), providers, stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                var options = new List<TestChoice> { current };
                foreach (var song in songs)
                {
                    var interval = TimeSpan.FromSeconds(Math.Clamp(song.DurationSeconds, 0, 86400));
                    var duration = $"{(int)interval.TotalMinutes:00}:{interval.Seconds:00}";
                    var track = new TrackModel(song.Descriptor, song.Descriptor, song.Title, song.Artist, song.Album,
                        duration, song.CoverUrl, true, song.Provider, DurationSeconds: song.DurationSeconds);
                    options.Add(new(track, $"{song.ProviderLabel} · {song.Title} — {song.Artist} · {duration} · {song.Album}"));
                }
                choices.ItemsSource = options;
                choices.SelectedIndex = -1;
                result.Text = text.NoSearchResults;
                result.IsVisible = options.Count == 1;
                if (options.Count > 1 && panel.IsVisible) choices.IsDropDownOpen = true;
            }
            catch (OperationCanceledException) { result.IsVisible = false; }
            catch (Exception) { result.Text = text.SourceResult("ConnectionError"); }
            finally { _sourceChecks.Remove(stop); panel.IsEnabled = true; }
        }
        search.Click += async (_, _) => await Search();
        query.KeyDown += async (_, e) =>
        {
            if (e.Key != global::Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            await Search();
        };
        run.Click += async (_, _) =>
        {
            if (choices.SelectedItem is not TestChoice choice) return;
            panel.IsEnabled = false;
            try { await CheckSource(sources, group, choice.Track ?? App.Services?.PlaybackService.CurrentTrack, result); }
            finally { panel.IsEnabled = true; }
        };
        return panel;
    }

    private void UpdatePlayingSource(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => UpdatePlayingSource(null, EventArgs.Empty));
            return;
        }
        if (App.Services?.PlaybackService is not { } player || DataContext is not SettingsViewModel vm) return;
        var track = player.CurrentTrack;
        PlayingSource.IsVisible = track is { IsRemote: true } && player.Status is PlaybackStatus.Playing or PlaybackStatus.Paused;
        if (!PlayingSource.IsVisible || track == null) return;
        var name = track.OnlineCandidateKey?.StartsWith("cache:") == true ? vm.Text.CachedSource
            : track.BackupSourceName is { } group ? $"{group} · {track.Provider}" : track.Provider;
        PlayingSource.Text = $"{vm.Text.PlayingSource}：{name} · {track.Title}";
    }

    private async Task CheckSource(MusicSources sources, SourceGroup group, TrackModel? track, TextBlock result)
    {
        if (DataContext is not SettingsViewModel vm) return;
        using var stop = new CancellationTokenSource();
        _sourceChecks.Add(stop);
        result.IsVisible = true;
        result.Text = vm.Text.TestingSource;
        try
        {
            var check = await sources.CheckAsync(group, track, stop.Token);
            var reason = vm.Text.SourceResult(check.Outcome);
            result.Text = check.Outcome == "need-track" ? $"{reason} · {check.Provider}"
                : $"{reason} · {check.Provider} · {check.Title} · {check.Milliseconds} ms"
                    + (check.HttpStatus is int code ? $" · HTTP {code}" : "");
        }
        catch (OperationCanceledException) { result.IsVisible = false; }
        catch (Exception) { result.Text = vm.Text.SourceResult("failed"); }
        finally
        {
            _sourceChecks.Remove(stop);
        }
    }

    private void RenderSources()
    {
        if (App.Services?.MusicSources is not { } sources || DataContext is not SettingsViewModel vm) return;
        CancelSourceChecks();
        SourceList.Children.Clear();
        foreach (var group in sources.Groups)
        {
            var row = new DockPanel();
            var actions = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            var result = new TextBlock { IsVisible = false, TextWrapping = global::Avalonia.Media.TextWrapping.Wrap };
            result.Classes.Add("caption");
            var test = new Button { Content = vm.Text.SelectAndTest, IsEnabled = group.Enabled };
            var picker = TestPicker(group, sources, vm.Text, result);
            picker.IsVisible = false;
            test.Click += (_, _) => picker.IsVisible = !picker.IsVisible;
            actions.Children.Add(test);
            if (group.Subscription is { } url)
            {
                var refresh = new Button { Content = vm.Text.RefreshSource };
                ToolTip.SetTip(refresh, new Uri(url).Host);
                refresh.Click += async (_, _) => await ChangeSources(s => s.SubscribeAsync(url));
                actions.Children.Add(refresh);
            }
            if (!group.BuiltIn)
            {
                var remove = new Button { Content = vm.Text.RemoveSource };
                remove.Click += async (_, _) => await ChangeSources(s => { s.Remove(group); return Task.CompletedTask; });
                actions.Children.Add(remove);
            }
            var toggle = new ToggleSwitch { IsChecked = group.Enabled, OnContent = vm.Text.On, OffContent = vm.Text.Off };
            toggle.Click += async (_, _) => await ChangeSources(s => { s.Toggle(group); return Task.CompletedTask; });
            actions.Children.Add(toggle);
            var label = new TextBlock { Text = group.Name, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(label, group.Script == null
                ? string.Join("\n", group.Sources.Select(s => $"{s.Provider} · {new Uri(s.Url).Host}"))
                : "LX · " + string.Join(" / ", group.Sources.Select(s => s.Provider)));
            row.Children.Add(label);
            SourceList.Children.Add(new StackPanel { Spacing = 2, Children = { row, picker, result } });
        }
    }

    private async Task ChangeSources(Func<MusicSources, Task> action)
    {
        if (App.Services?.MusicSources is not { } sources || DataContext is not SettingsViewModel vm) return;
        SourcePanel.IsEnabled = false;
        try
        {
            await action(sources);
            SourceStatus.Text = vm.Text.SourceSaved;
        }
        catch (Exception) { SourceStatus.Text = vm.Text.SourceError; }
        finally
        {
            SourcePanel.IsEnabled = true;
            SourceStatus.IsVisible = true;
            RenderSources();
        }
    }

    private async void SubscribeSource_Click(object? sender, RoutedEventArgs e) => await ChangeSources(async s =>
    {
        await s.SubscribeAsync(SourceUrl.Text?.Trim() ?? "");
        SourceUrl.Text = null;
    });

    private async void ImportSource_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            FileTypeFilter = [new FilePickerFileType("LX / JSON") { Patterns = ["*.js", "*.json"] }]
        });
        if (files.Count == 0) return;
        await ChangeSources(async s =>
        {
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            await s.ImportAsync(stream);
        });
    }
}
