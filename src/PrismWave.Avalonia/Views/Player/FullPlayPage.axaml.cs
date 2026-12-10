using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PrismWave.Avalonia.Controls.Lyrics;
using PrismWave.Avalonia.Controls.Media;
using PrismWave.Avalonia.Views.Dialogs;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Player;

namespace PrismWave.Avalonia.Views.Player;

public sealed partial class FullPlayPage : UserControl
{
    private const double LyricsReturnSeconds = 4;

    /// <summary>进入转场（MotionNormal=240ms）的收尾余量：歌词布局延迟到转场后，避免转场首帧被文本 shaping 阻塞。</summary>
    private const int TransitionSettleMilliseconds = 280;

    /// <summary>封面播放/暂停缩放参数（对齐 WinUI HITS 页 AnimateCoverState）。</summary>
    private const double CoverPausedScale = 0.93;
    private static readonly TimeSpan CoverScaleDuration = TimeSpan.FromMilliseconds(270);

    private static readonly Regex PartialLyricsOffsetPattern = new(
        @"^[+-]?\d+(?:\.\d?)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ObservableCollection<LyricsSearchResultModel> _lyricsSearchResults = new();
    private readonly ScaleTransform _coverScale = new() { ScaleX = 1, ScaleY = 1 };
    private Border? _coverBorder;
    private DispatcherTimer? _lyricsReturnTimer;
    private int _deferredLyricsLoadRevision;
    private bool _lyricsRefreshScheduled;
    private bool _areLyricsToolsExpanded;
    private bool _isCoverSearchDialogOpen;
    private bool _isPointerNearLyricsTools;
    private bool _lyricsToolsKeyboardActive;
    private readonly DispatcherTimer _lyricsToolsHideTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _isFullPlayQueueOpen;
    private Flyout? LyricsSearchFlyout => LyricsSearchToolButton.Flyout as Flyout;
    private Flyout? LyricsOffsetFlyout => LyricsOffsetToolButton.Flyout as Flyout;
    private readonly PlaybackViewModel _viewModel;
    private PlaybackViewModel ViewModel => _viewModel;

    public FullPlayPage() : this(App.Services.Playback) { }

    internal FullPlayPage(PlaybackViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = ViewModel;
        Loaded += FullPlayPage_Loaded;
        Unloaded += FullPlayPage_Unloaded;
        _lyricsToolsHideTimer.Tick += LyricsToolsHideTimer_Tick;
        AddHandler(KeyDownEvent, FullPlayQueue_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        foreach (var flyout in new[] { LyricsSearchFlyout, LyricsOffsetFlyout })
        {
            if (flyout is null) continue;
            flyout.Opened += LyricsToolFlyout_Opened;
            flyout.Closed += LyricsToolFlyout_Closed;
        }
    }

    /// <summary>封面缩放过渡：暂停 0.93 ↔ 播放 1.0，270ms SplineEasing（对齐 WinUI HITS 页 CubicBezier(0.2,0.7)-(0.2,1)）。
    /// 封面 Border 引用三重兜底解析（XamlIl named field / NameScope / 视觉树按 Name），
    /// 构造期 XAML 对象树可能未完成名字注入，统一延迟到 Loaded 执行。</summary>
    private void AttachCoverScaleTransition()
    {
        _coverBorder ??= FullPlayCover
            ?? this.FindControl<Border>("FullPlayCover")
            ?? this.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "FullPlayCover");
        if (_coverBorder is null)
        {
            return;
        }

        _coverScale.Transitions ??= new Transitions();
        if (!MotionPreferences.AnimationsEnabled)
        {
            _coverScale.Transitions.Clear();
            _coverBorder.RenderTransform = _coverScale;
            return;
        }
        foreach (var property in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            if (_coverScale.Transitions.Any(transition => transition is DoubleTransition value && value.Property == property))
                continue;
            _coverScale.Transitions.Add(new DoubleTransition
            {
                Property = property,
                Duration = CoverScaleDuration,
                Easing = new SplineEasing(0.2, 0.7, 0.2, 1)
            });
        }

        _coverBorder.RenderTransform = _coverScale;
    }

    private void FullPlayPage_Loaded(object? sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.Lyrics.CollectionChanged += Lyrics_CollectionChanged;
        MotionPreferences.Changed += CoverMotionPreferences_Changed;
        AttachCoverScaleTransition();
        UpdateCoverScale(ViewModel.IsPlaying);

        _lyricsReturnTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(LyricsReturnSeconds)
        };
        _lyricsReturnTimer.Tick += (_, _) =>
        {
            _lyricsReturnTimer.Stop();
            LyricsStageHost.EndManualBrowse();
        };

        // 歌词全量文本布局成本高（每行 2 个 FormattedText），延迟到进入转场结束后执行。
        var deferredRevision = ++_deferredLyricsLoadRevision;
        var settleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(TransitionSettleMilliseconds)
        };
        settleTimer.Tick += (_, _) =>
        {
            settleTimer.Stop();
            if (deferredRevision == _deferredLyricsLoadRevision && IsLoaded)
            {
                RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            }
        };
        settleTimer.Start();
    }

    private void FullPlayPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        _lyricsToolsHideTimer.Stop();
        _isPointerNearLyricsTools = false;
        _lyricsToolsKeyboardActive = false;
        SetLyricsToolsExpanded(false);
        LyricsToolsReveal.IsExpanded = false;
        SetFullPlayQueueOpen(false);
        ++_deferredLyricsLoadRevision;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.Lyrics.CollectionChanged -= Lyrics_CollectionChanged;
        MotionPreferences.Changed -= CoverMotionPreferences_Changed;
        if (_lyricsReturnTimer is not null)
        {
            _lyricsReturnTimer.Stop();
            _lyricsReturnTimer = null;
        }
    }

    private void CoverMotionPreferences_Changed(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => CoverMotionPreferences_Changed(sender, e));
            return;
        }
        AttachCoverScaleTransition();
        UpdateCoverScale(ViewModel.IsPlaying);
    }

    private double EffectiveLyricsPosition => Math.Max(
        0,
        ViewModel.PositionSeconds - ViewModel.LyricsOffsetSeconds);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
        {
            Dispatcher.UIThread.Post(() =>
            {
                SeekSlider.Value = 0;
                RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            });
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.IsPlaying))
        {
            LyricsStageHost.UpdatePlaybackSample(
                EffectiveLyricsPosition,
                ViewModel.IsPlaying,
                LyricsPositionUpdateKind.PauseResume);
            UpdateCoverScale(ViewModel.IsPlaying);
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.PositionSeconds))
        {
            LyricsStageHost.UpdatePlaybackSample(
                EffectiveLyricsPosition,
                ViewModel.IsPlaying,
                LyricsPositionUpdateKind.Sample);
        }
        else if (e.PropertyName == nameof(PlaybackViewModel.LyricsOffsetSeconds))
        {
            LyricsStageHost.UpdatePlaybackSample(
                EffectiveLyricsPosition,
                ViewModel.IsPlaying,
                LyricsPositionUpdateKind.OffsetChanged);
        }
    }

    private void Lyrics_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_lyricsRefreshScheduled)
        {
            return;
        }

        _lyricsRefreshScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _lyricsRefreshScheduled = false;
            if (IsLoaded)
            {
                RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
            }
        });
    }

    private void RefreshLyricsStage(LyricsPositionUpdateKind updateKind)
    {
        LyricsStageHost.SetLyrics(
            ViewModel.Lyrics.Select(line => line.Line).ToArray(),
            ViewModel.Lyrics.Count + ViewModel.LyricsOffsetSeconds.GetHashCode());
        LyricsStageHost.UpdatePlaybackSample(EffectiveLyricsPosition, ViewModel.IsPlaying, updateKind);
    }

    private void UpdateCoverScale(bool isPlaying)
    {
        if (_coverBorder is null)
        {
            return;
        }

        var target = isPlaying ? 1.0 : CoverPausedScale;
        _coverScale.ScaleX = target;
        _coverScale.ScaleY = target;
    }

    private void FullPlayCover_DoubleTapped(object? sender, TappedEventArgs e)
    {
        _ = ShowCoverSearchDialogAsync();
    }

    /// <summary>双击封面弹出封面搜索替换对话框（对齐 WinUI 版 CoverSearchDialog 行为）。</summary>
    private async Task ShowCoverSearchDialogAsync()
    {
        if (_isCoverSearchDialogOpen || ViewModel.CurrentTrack is not { } track)
        {
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            return;
        }

        _isCoverSearchDialogOpen = true;
        try
        {
            var searchViewModel = new CoverSearchViewModel(App.Services.CoverService, track);
            var dialog = new global::FluentAvalonia.UI.Controls.ContentDialog
            {
                Title = "替换封面",
                CloseButtonText = "关闭",
                Content = new CoverSearchDialog { DataContext = searchViewModel }
            };
            searchViewModel.CoverApplied += (_, _) => dialog.Hide();
            await dialog.ShowAsync(topLevel);
        }
        finally
        {
            _isCoverSearchDialogOpen = false;
        }
    }

    private void LyricsStage_LyricInvoked(object? sender, LyricsLineInvokedEventArgs e)
    {
        _lyricsReturnTimer?.Stop();
        ViewModel.SeekToLyric(e.LineIndex);
        // 跳转即结束手动浏览：否则 _isManualBrowsing 恒为 true，
        // 场景停在浏览位置（blur=0、不再自动回中），舞台冻结。
        LyricsStageHost.EndManualBrowse();
        LyricsStageHost.UpdatePlaybackSample(
            EffectiveLyricsPosition,
            ViewModel.IsPlaying,
            LyricsPositionUpdateKind.Seek);
    }

    private void LyricsStage_ManualBrowseChanged(object? sender, LyricsManualBrowseChangedEventArgs e)
    {
        if (!e.IsManualBrowsing || _lyricsReturnTimer is null)
        {
            return;
        }

        _lyricsReturnTimer.Stop();
        _lyricsReturnTimer.Start();
    }

    private void BackButton_Click(object? sender, RoutedEventArgs e)
    {
        App.Services.Shell.GoBackCommand.Execute(null);
    }

    private void VolumeSlider_ValueChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.SetVolume(slider.Value);
        }
    }

    private void SeekSlider_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        CommitSeek();
    }

    private void SeekSlider_KeyUp(object? sender, KeyEventArgs e)
    {
        CommitSeek();
    }

    private void CommitSeek()
    {
        ViewModel.Seek(SeekSlider.Value);
        LyricsStageHost.UpdatePlaybackSample(
            Math.Max(0, SeekSlider.Value - ViewModel.LyricsOffsetSeconds),
            ViewModel.IsPlaying,
            LyricsPositionUpdateKind.Seek);
    }

    private void FullPlayQueueButton_Click(object? sender, RoutedEventArgs e) => SetFullPlayQueueOpen(!_isFullPlayQueueOpen);

    private void FullPlayQueuePane_CloseRequested(object? sender, EventArgs e) => SetFullPlayQueueOpen(false);

    private void FullPlayQueueBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        SetFullPlayQueueOpen(false);
        e.Handled = true;
    }

    private void FullPlayQueue_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_isFullPlayQueueOpen) return;
        SetFullPlayQueueOpen(false);
        e.Handled = true;
    }

    private void SetFullPlayQueueOpen(bool isOpen)
    {
        if (_isFullPlayQueueOpen == isOpen) return;
        _isFullPlayQueueOpen = isOpen;
        if (!isOpen) FullPlayQueuePane.CancelPendingInteraction();
        FullPlayQueueOverlay.IsExpanded = isOpen;
        FullPlayQueueReveal.IsExpanded = isOpen;
        if (isOpen)
            FullPlayQueuePane.FindControl<Button>("QueueCloseButton")?.Focus();
        else if (IsLoaded)
            QueueButton.Focus(NavigationMethod.Pointer);
    }
    private void FullPlayPage_PointerMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        var height = _areLyricsToolsExpanded ? Math.Max(124, LyricsToolsReveal.Bounds.Height + 60) : 124;
        _isPointerNearLyricsTools = point.X >= Math.Max(0, Bounds.Width - 160) &&
                                   point.Y >= Math.Max(0, Bounds.Height - height) &&
                                   point.X <= Bounds.Width && point.Y <= Bounds.Height;
        if (_isPointerNearLyricsTools) ShowLyricsTools();
        else ScheduleLyricsToolsHide();
    }

    private void FullPlayPage_PointerExited(object? sender, PointerEventArgs e)
    {
        _isPointerNearLyricsTools = false;
        ScheduleLyricsToolsHide();
    }

    private void LyricsToolsReveal_GotFocus(object? sender, GotFocusEventArgs e)
    {
        if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
        {
            _lyricsToolsKeyboardActive = true;
            ShowLyricsTools();
        }
    }

    private void LyricsToolsReveal_LostFocus(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (LyricsToolsReveal.IsKeyboardFocusWithin) return;
        _lyricsToolsKeyboardActive = false;
        ScheduleLyricsToolsHide();
    });

    private void LyricsToolFlyout_Opened(object? sender, EventArgs e) => ShowLyricsTools();
    private void LyricsToolFlyout_Closed(object? sender, EventArgs e) => ScheduleLyricsToolsHide();

    private bool KeepLyricsToolsVisible => _isPointerNearLyricsTools ||
        (_lyricsToolsKeyboardActive && LyricsToolsReveal.IsKeyboardFocusWithin) ||
        LyricsSearchFlyout?.IsOpen == true || LyricsOffsetFlyout?.IsOpen == true;

    private void ShowLyricsTools()
    {
        _lyricsToolsHideTimer.Stop();
        LyricsToolsReveal.IsExpanded = true;
    }

    private void ScheduleLyricsToolsHide()
    {
        if (!IsLoaded || KeepLyricsToolsVisible || !LyricsToolsReveal.IsExpanded || _lyricsToolsHideTimer.IsEnabled) return;
        _lyricsToolsHideTimer.Start();
    }

    private void LyricsToolsHideTimer_Tick(object? sender, EventArgs e)
    {
        _lyricsToolsHideTimer.Stop();
        if (KeepLyricsToolsVisible) return;
        SetLyricsToolsExpanded(false);
        LyricsToolsReveal.IsExpanded = false;
    }

    private void SetLyricsToolsExpanded(bool expanding)
    {
        _areLyricsToolsExpanded = expanding;
        LyricsToolActions.IsExpanded = expanding;
        if (!expanding)
        {
            LyricsSearchFlyout?.Hide();
            LyricsOffsetFlyout?.Hide();
        }
        LyricsToolsToggleIcon.Text = expanding ? "\uE711" : "\uE713";
    }

    private void LyricsToolsToggleButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowLyricsTools();
        var expanding = !_areLyricsToolsExpanded;
        SetLyricsToolsExpanded(expanding);
        if (!expanding) LyricsToolsToggleButton.Focus(NavigationMethod.Pointer);
        ScheduleLyricsToolsHide();
    }

    private async void SearchLyricsButton_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentTrack is null)
        {
            return;
        }

        ShowLyricsTools();
        SetLyricsToolsExpanded(true);

        LyricsSearchFlyout?.ShowAt(LyricsSearchToolButton);
        await RunLyricsSearchAsync();
    }

    private async void LyricsSearchRunButton_Click(object? sender, RoutedEventArgs e)
    {
        await RunLyricsSearchAsync();
    }

    private async void LyricsSearchInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await RunLyricsSearchAsync();
        }
    }

    private async Task RunLyricsSearchAsync()
    {
        var query = string.IsNullOrWhiteSpace(LyricsSearchInput.Text)
            ? ViewModel.CurrentTitle
            : LyricsSearchInput.Text.Trim();
        LyricsSearchStatusText.IsVisible = true;
        LyricsSearchStatusText.Text = "正在搜索…";
        try
        {
            var results = await ViewModel.SearchOnlineLyricsAsync(query);
            _lyricsSearchResults.Clear();
            foreach (var result in results)
            {
                _lyricsSearchResults.Add(result);
            }

            LyricsSearchResults.ItemsSource = _lyricsSearchResults;
            LyricsSearchStatusText.IsVisible = _lyricsSearchResults.Count == 0;
            LyricsSearchStatusText.Text = _lyricsSearchResults.Count == 0 ? "未找到匹配的歌词" : string.Empty;
        }
        catch (Exception error)
        {
            LyricsSearchStatusText.IsVisible = true;
            LyricsSearchStatusText.Text = $"搜索失败：{error.Message}";
        }
    }

    private async void LyricsSearchResults_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list
            || list.SelectedItem is not LyricsSearchResultModel result)
        {
            return;
        }

        list.SelectedIndex = -1;
        LyricsSearchStatusText.IsVisible = true;
        LyricsSearchStatusText.Text = $"正在应用 {result.Provider} 歌词…";
        var applied = await ViewModel.ApplyLyricsSearchResultAsync(result);
        if (applied)
        {
            LyricsSearchFlyout?.Hide();
            return;
        }

        LyricsSearchStatusText.Text = "应用失败，请重试";
    }

    private void LyricsOffsetFlyout_Opened(object? sender, EventArgs e)
    {
        LyricsOffsetValidationText.IsVisible = false;
        LyricsOffsetInput.Text = ViewModel.LyricsOffsetSeconds.ToString(
            "+0.0;-0.0;0.0",
            CultureInfo.InvariantCulture);
        LyricsOffsetInput.Focus();
        LyricsOffsetInput.SelectAll();
    }

    private async void LyricsOffsetInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        await ApplyLyricsOffsetInputAsync();
    }

    private async void ApplyLyricsOffsetButton_Click(object? sender, RoutedEventArgs e)
    {
        await ApplyLyricsOffsetInputAsync();
    }

    private async Task ApplyLyricsOffsetInputAsync()
    {
        if (await ViewModel.ApplyLyricsOffsetAsync(LyricsOffsetInput.Text ?? string.Empty))
        {
            LyricsOffsetValidationText.IsVisible = false;
            LyricsOffsetFlyout?.Hide();
            return;
        }

        LyricsOffsetValidationText.IsVisible = true;
        LyricsOffsetInput.Focus();
        LyricsOffsetInput.SelectAll();
    }
}
