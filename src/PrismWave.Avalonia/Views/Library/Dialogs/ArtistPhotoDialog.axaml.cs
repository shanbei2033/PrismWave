using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Controls.Media;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Implementations;

namespace PrismWave.Avalonia.Views.Library.Dialogs;

public sealed partial class ArtistPhotoDialog : UserControl
{
    private CancellationTokenSource? _search;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ContentDialog _dialog = new() { CloseButtonText = "取消" };
    private readonly ArtistPhotoService _photos = App.Services.ArtistPhotos;
    private string _artist = "";
    private bool _saving;

    public ArtistPhotoDialog() { InitializeComponent(); }

    public static async Task ShowAsync(Control host, ArtistModel artist)
    {
        if (TopLevel.GetTopLevel(host) is not Window owner) return;
        var view = new ArtistPhotoDialog { _artist = artist.Name };
        view._dialog.Title = $"更换照片 · {artist.Name}";
        view._dialog.Content = view;
        view.Query.Text = artist.Name;
        view.PhotoResults.IsVisible = view.Search.IsEnabled = view.Query.IsEnabled = view._photos.Online;
        view._dialog.Opened += (_, _) => view.RunSearch();
        try { await view._dialog.ShowAsync(owner); }
        finally
        {
            view._search?.Cancel();
            view._search?.Dispose();
            view._lifetime.Cancel();
            view._lifetime.Dispose();
        }
    }

    private void Query_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; RunSearch(); }
    }
    private void Search_Click(object? sender, RoutedEventArgs e) => RunSearch();

    private async void RunSearch()
    {
        _search?.Cancel();
        _search?.Dispose();
        _search = new CancellationTokenSource();
        var token = _search.Token;
        Results.ItemsSource = null;
        if (!_photos.Online) { Status.Text = "在线模式已关闭，仍可选择本地图片。"; return; }
        if (string.IsNullOrWhiteSpace(Query.Text)) { Status.Text = "请输入艺术家名称。"; return; }
        Status.Text = "正在搜索照片…";
        try
        {
            var items = await _photos.SearchAsync(Query.Text, token);
            if (token.IsCancellationRequested) return;
            var visible = new System.Collections.ObjectModel.ObservableCollection<ArtistPhoto>();
            Results.ItemsSource = visible;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await Task.WhenAll(items.Select(async photo =>
            {
                try
                {
                    var bitmap = await CoverBitmapCache.GetOrLoadAsync(photo.Url, 300,
                        () => StableCoverImage.ReadBitmapAsync(photo.Url, 300), timeout.Token);
                    if (bitmap == null || timeout.IsCancellationRequested) return;
                    visible.Add(photo);
                    Status.Text = "点击照片即可应用到这位艺术家。";
                }
                catch (OperationCanceledException) { }
            }));
            if (!token.IsCancellationRequested && visible.Count == 0)
                Status.Text = "没有找到照片，请换个关键词或选择本地图片。";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!token.IsCancellationRequested) Status.Text = "搜索失败，请稍后重试。"; }
    }

    private async void Choose_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ArtistPhoto photo })
            await ApplyAsync(token => Task.Run(() => ArtistPortrait.DownloadAsync(photo.Url, token), token));
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } owner) return;
        await ApplyAsync(async token =>
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择艺术家照片", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp"] }]
            });
            if (files.Count == 0) throw new OperationCanceledException();
            using var file = files[0];
            await using var stream = await file.OpenReadAsync();
            if (stream.Length > 24 * 1024 * 1024) throw new InvalidDataException("请选择 24 MB 以内的图片。");
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, token);
            return await Task.Run(() => ArtistPortrait.PreparePhoto(buffer.ToArray()), token);
        });
    }

    private async Task ApplyAsync(Func<CancellationToken, Task<byte[]>> read)
    {
        if (_saving) return;
        _saving = true;
        var previous = Status.Text;
        var token = _lifetime.Token;
        IsEnabled = false;
        Status.Text = "正在准备照片…";
        try
        {
            var bytes = await read(token);
            await Task.Run(() => _photos.Store(_artist, bytes, manual: true), token);
            if (!token.IsCancellationRequested) _dialog.Hide();
        }
        catch (OperationCanceledException) { Status.Text = previous; }
        catch (Exception error) { Status.Text = $"照片未保存。{error.Message}"; }
        finally { IsEnabled = true; _saving = false; }
    }
}
