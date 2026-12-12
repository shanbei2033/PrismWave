using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using PrismWave.Avalonia.Views.Dialogs;
using PrismWave.Avalonia.Views.Player;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class LyricsSearchDialogTests
{
    [AvaloniaFact]
    public async Task SearchUsesVisiblePrefilledSongTitleAndToolHasNoFlyout()
    {
        var lyrics = new LyricsStub();
        var vm = new PlaybackViewModel(new PlaybackStub(), lyrics);
        using var content = new LyricsSearchDialog(vm);
        Assert.Equal("测试歌曲", content.FindControl<TextBox>("QueryBox")!.Text);
        Assert.Null(new FullPlayPage(vm).FindControl<Button>("LyricsSearchToolButton")!.Flyout);
        var search = content.SearchAsync();
        Assert.Equal("测试歌曲", lyrics.Queries.Single());
        lyrics.Pending[0].SetResult([Result("first")]);
        await search;
        Assert.Equal("first", Assert.IsType<LyricsSearchResultModel>(content.FindControl<ListBox>("ResultsList")!.Items[0]).Id);
    }

    [AvaloniaFact]
    public async Task NewQueryCancelsOldSearchAndLateResponseCannotReplaceResults()
    {
        var lyrics = new LyricsStub();
        using var content = new LyricsSearchDialog(new PlaybackViewModel(new PlaybackStub(), lyrics));
        var first = content.SearchAsync();
        content.FindControl<TextBox>("QueryBox")!.Text = "新搜索";
        var second = content.SearchAsync();
        Assert.True(lyrics.Tokens[0].IsCancellationRequested);
        lyrics.Pending[1].SetResult([Result("new")]);
        await second;
        lyrics.Pending[0].SetResult([Result("old")]);
        await first;
        Assert.Equal("new", Assert.IsType<LyricsSearchResultModel>(content.FindControl<ListBox>("ResultsList")!.Items[0]).Id);
    }

    [AvaloniaFact]
    public async Task ClosingCancelsSearchAndLateCompletionDoesNotPopulateDetachedDialog()
    {
        var lyrics = new LyricsStub();
        var content = new LyricsSearchDialog(new PlaybackViewModel(new PlaybackStub(), lyrics));
        var search = content.SearchAsync();
        content.Dispose();
        Assert.True(lyrics.Tokens[0].IsCancellationRequested);
        lyrics.Pending[0].SetResult([Result("late")]);
        await search;
        Assert.Empty(content.FindControl<ListBox>("ResultsList")!.Items);
    }

    [AvaloniaFact]
    public async Task SelectingResultAppliesLyricsAndNotifiesModalHost()
    {
        var lyrics = new LyricsStub();
        var vm = new PlaybackViewModel(new PlaybackStub(), lyrics);
        using var content = new LyricsSearchDialog(vm);
        var applied = false;
        content.LyricsApplied += (_, _) => applied = true;
        var search = content.SearchAsync();
        lyrics.Pending[0].SetResult([Result("selected")]);
        await search;
        content.FindControl<ListBox>("ResultsList")!.SelectedIndex = 0;
        Assert.True(applied);
        Assert.Equal("selected", lyrics.AppliedId);
        Assert.Equal("歌词", Assert.Single(vm.Lyrics).Text);
    }

    private static LyricsSearchResultModel Result(string id) => new(id, "歌曲", "艺人", "专辑", 180, "[00:00]歌词", null, "网易云");

    private sealed class LyricsStub : ILyricsService
    {
        public List<string> Queries { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public List<TaskCompletionSource<IReadOnlyList<LyricsSearchResultModel>>> Pending { get; } = [];
        public string? AppliedId { get; private set; }
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            Tokens.Add(cancellationToken);
            var completion = new TaskCompletionSource<IReadOnlyList<LyricsSearchResultModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending.Add(completion);
            return completion.Task;
        }
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) => Task.FromResult(LyricsDocumentModel.Empty());
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default)
        {
            AppliedId = result.Id;
            return Task.FromResult(new LyricsDocumentModel([new LyricLineModel(0, "00:00", "歌词")], "online", result.Provider, true));
        }
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double seconds) => Task.CompletedTask;
    }

    private sealed class PlaybackStub : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; } = new("lyrics-test", "test.flac", "测试歌曲", "歌手", "专辑", "03:00", null, DurationSeconds: 180);
        public IReadOnlyList<TrackModel> Queue => [];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => PlaybackStatus.Paused;
        public double Volume => .5;
        public double PositionSeconds => 0;
        public double DurationSeconds => 180;
        public bool IsLoading => false;
        public bool IsPlaying => false;
        public string? Error => null;
        public event EventHandler? StateChanged { add { } remove { } }
        public void SetVolume(double volume) { }
        public void Seek(double seconds) { }
        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) { }
        public void Stop() { }
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() { }
    }
}
