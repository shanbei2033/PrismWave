using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Views.Dialogs;

/// <summary>与封面搜索共用居中模态宿主；搜索仅属于打开时的歌曲。</summary>
public sealed partial class LyricsSearchDialog : UserControl, IDisposable
{
    private readonly PlaybackViewModel _playback;
    private readonly TrackModel? _track;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _searchCancellation;
    private int _searchRevision;
    private bool _started;
    private bool _disposed;

    public LyricsSearchDialog() : this(App.Services.Playback) { }

    internal LyricsSearchDialog(PlaybackViewModel playback)
    {
        _playback = playback;
        _track = playback.CurrentTrack;
        InitializeComponent();
        QueryBox.Text = _track?.Title ?? string.Empty;
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            QueryBox.Focus();
            QueryBox.SelectAll();
            await SearchAsync();
        };
    }

    public event EventHandler? LyricsApplied;

    private bool IsCurrentTrack => _track is not null &&
        _playback.CurrentTrack is { } current && current.Id == _track.Id && current.Path == _track.Path;

    private async void SearchButton_Click(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async void QueryBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }

    internal async Task SearchAsync()
    {
        if (_disposed || !IsCurrentTrack) return;
        var query = QueryBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            query = _track!.Title;
            QueryBox.Text = query;
        }
        var revision = ++_searchRevision;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _searchCancellation = cancellation;
        ResultsList.ItemsSource = null;
        if (_playback.LyricsOnlineDisabled)
        {
            StatusText.Text = "请先在设置中开启在线模式";
            return;
        }
        StatusText.Text = "正在搜索…";
        try
        {
            var results = await _playback.SearchOnlineLyricsAsync(query, cancellation.Token);
            if (_disposed || cancellation.IsCancellationRequested || revision != _searchRevision || !IsCurrentTrack) return;
            ResultsList.ItemsSource = results;
            StatusText.Text = results.Count == 0 ? "未找到匹配的歌词" : "选择歌词以应用";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_disposed && revision == _searchRevision)
                StatusText.Text = $"搜索失败：{error.Message}";
        }
    }

    private async void ResultsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_disposed || !IsCurrentTrack || ResultsList.SelectedItem is not LyricsSearchResultModel result) return;
        ResultsList.SelectedIndex = -1;
        ResultsList.IsEnabled = false;
        SearchButton.IsEnabled = false;
        StatusText.Text = $"正在应用 {result.Provider} 歌词…";
        try
        {
            var applied = await _playback.ApplyLyricsSearchResultAsync(result, _lifetime.Token);
            if (_disposed || !IsCurrentTrack) return;
            if (applied) LyricsApplied?.Invoke(this, EventArgs.Empty);
            else StatusText.Text = "应用失败，请重试";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_disposed) StatusText.Text = $"应用失败：{error.Message}";
        }
        finally
        {
            if (!_disposed)
            {
                ResultsList.IsEnabled = true;
                SearchButton.IsEnabled = true;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ++_searchRevision;
        _lifetime.Cancel();
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _lifetime.Dispose();
        ResultsList.ItemsSource = null;
    }
}
