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
using PrismWave.Avalonia.Controls.Playback;
using PrismWave.Avalonia.Views.Dialogs;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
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

    private readonly ScaleTransform _coverScale = new() { ScaleX = 1, ScaleY = 1 };
    private Border? _coverBorder;
    private DispatcherTimer? _lyricsReturnTimer;
    private DispatcherTimer? _deferredLyricsTimer;
    private bool _entranceTransitionActive;
    private int _deferredLyricsLoadRevision;
    private bool _lyricsRefreshScheduled;
    private bool _isCoverSearchDialogOpen;
    private global::FluentAvalonia.UI.Controls.ContentDialog? _lyricsSearchDialog;
    private bool _isFullPlayQueueOpen;
    private bool _isVolumePopoverOpen;
    private Flyout? LyricsOffsetFlyout => LyricsOffsetToolButton.Flyout as Flyout;
    private readonly PlaybackViewModel _viewModel;
    private PlaybackViewModel ViewModel => _viewModel;

    internal Border CoverSurface => FullPlayCover;
    internal StableCoverImage Artwork => PageArtwork;
    private readonly ISettingsService? _lyricsSettings;

    public FullPlayPage() : this(App.Services.Playback, App.Services.SettingsService) { }

    internal FullPlayPage(PlaybackViewModel viewModel, ISettingsService? lyricsSettings = null)
    {
        _viewModel = viewModel;
        _lyricsSettings = lyricsSettings;
        InitializeComponent();
        DataContext = ViewModel;
        LyricsToolsZone.PointerEntered += (_, _) => UpdateToolsVisibility();
        LyricsToolsZone.PointerExited += (_, _) => HideIdleTools();
        if (LyricsOffsetFlyout is { } flyout) flyout.Closed += (_, _) =>
        {
            if (_keyboardMenu && LyricsToolActions.IsExpanded) LyricsOffsetToolButton.Focus(NavigationMethod.Tab);
            else HideIdleTools();
        };
        LyricsToolsZone.GotFocus += (_, e) =>
        {
            _keyboardTools = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            UpdateToolsVisibility();
        };
        LyricsToolsZone.LostFocus += (_, _) => { _keyboardTools = false; UpdateToolsVisibility(); };
        LyricsToolActions.PropertyChanged += (_, e) =>
        {
            if (e.Property == AnimatedReveal.IsExpandedProperty) UpdateToolsVisibility();
        };
        Loaded += FullPlayPage_Loaded;
        Unloaded += FullPlayPage_Unloaded;
        SizeChanged += (_, _) =>
        {
            if (_isVolumePopoverOpen) UpdateVolumePopoverPosition();
        };
        FullPlayVolumePopover.SizeChanged += (_, _) =>
        {
            if (_isVolumePopoverOpen) UpdateVolumePopoverPosition();
        };
        AddHandler(KeyDownEvent, FullPlay_KeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is not Visual target) return;
            if (LyricsToolActions.IsExpanded &&
                target != LyricsTools && !LyricsTools.IsVisualAncestorOf(target))
                CloseLyricsTools();
            if (_isVolumePopoverOpen &&
                target != FullPlayVolumePopover && !FullPlayVolumePopover.IsVisualAncestorOf(target) &&
                target != FullPlayVolumeButton && !FullPlayVolumeButton.IsVisualAncestorOf(target))
                SetVolumePopoverOpen(false);
            if (AudioQualityBadge.IsExpanded &&
                target != AudioQualityBadge && !AudioQualityBadge.IsVisualAncestorOf(target))
                AudioQualityBadge.IsExpanded = false;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>封面缩放过渡：暂停 0.93 ↔ 播放 1.0，270ms SplineEasing（对齐 WinUI HITS 页 CubicBezier(0.2,0.7)-(0.2,1)）。
    /// 封面 Border 引用三重兜底解析（XamlIl named field / NameScope / 视觉树按 Name），
    /// 构造期 XAML 对象树可能未完成名字注入，统一延迟到 Loaded 执行。</summary>
    private void AttachCoverScaleTransition()
    {
        LyricsTools.Transitions = MotionPreferences.AnimationsEnabled
            ? new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() } }
            : null;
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
        ApplyLyricsDisplaySettings();
        if (_lyricsSettings is not null) _lyricsSettings.SettingsChanged += LyricsSettings_Changed;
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
        if (!_entranceTransitionActive)
        {
            var deferredRevision = ++_deferredLyricsLoadRevision;
            _deferredLyricsTimer?.Stop();
            _deferredLyricsTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(TransitionSettleMilliseconds)
            };
            _deferredLyricsTimer.Tick += (_, _) =>
            {
                _deferredLyricsTimer?.Stop();
                _deferredLyricsTimer = null;
                if (deferredRevision == _deferredLyricsLoadRevision && IsLoaded && !_entranceTransitionActive)
                {
                    RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
                }
            };
            _deferredLyricsTimer.Start();
        }
    }

    internal void BeginEntranceTransition(Task entranceTransition)
    {
        if (entranceTransition.IsCompleted)
        {
            _entranceTransitionActive = false;
            FullPlayBackdrop.MotionActive = true;
            return;
        }

        _entranceTransitionActive = true;
        _deferredLyricsTimer?.Stop();
        _deferredLyricsTimer = null;
        // Keep the initial cover-derived frame visible while pausing continuous 60-120 Hz
        // water redraws and lyric shaping until the cover flip finishes.
        FullPlayBackdrop.MotionActive = false;
        var revision = ++_deferredLyricsLoadRevision;
        _ = CompleteEntranceTransitionAsync(entranceTransition, revision);
    }

    internal void PauseBackdropMotion()
    {
        FullPlayBackdrop.MotionActive = false;
    }

    private async Task CompleteEntranceTransitionAsync(Task entranceTransition, int revision)
    {
        try
        {
            await entranceTransition;
        }
        catch (OperationCanceledException) { }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (revision != _deferredLyricsLoadRevision || !IsLoaded)
            {
                return;
            }

            _entranceTransitionActive = false;
            FullPlayBackdrop.MotionActive = true;
            RefreshLyricsStage(LyricsPositionUpdateKind.TrackChanged);
        });
    }

    private void FullPlayPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        _lyricsSearchDialog?.Hide();
        CloseLyricsTools();
        SetVolumePopoverOpen(false);
        AudioQualityBadge.IsExpanded = false;
        SetFullPlayQueueOpen(false);
        _deferredLyricsTimer?.Stop();
        _deferredLyricsTimer = null;
        _entranceTransitionActive = false;
        ++_deferredLyricsLoadRevision;
        if (_lyricsSettings is not null) _lyricsSettings.SettingsChanged -= LyricsSettings_Changed;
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

    private void ApplyLyricsDisplaySettings() => LyricsStageHost.LyricFontSize =
        LyricsDisplayDefaults.NormalizeFontSize(_lyricsSettings?.Current.LyricsFontSize ?? LyricsDisplayDefaults.FontSize);

    private void LyricsSettings_Changed(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) ApplyLyricsDisplaySettings();
        else Dispatcher.UIThread.Post(() => { if (IsLoaded) ApplyLyricsDisplaySettings(); });
    }

    private double EffectiveLyricsPosition => Math.Max(
        0,
        ViewModel.PositionSeconds - ViewModel.LyricsOffsetSeconds);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackViewModel.CurrentTrack))
        {
            // A search result belongs to the song that opened the dialog.
            _lyricsSearchDialog?.Hide();
            Dispatcher.UIThread.Post(() =>
            {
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
        if (_lyricsRefreshScheduled || _entranceTransitionActive)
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
        if (ViewModel.IsHitsSessionActive)
        {
            return;
        }

        _lyricsReturnTimer?.Stop();
        ViewModel.SeekToLyric(e.LineIndex);
        // 跳转即结束手动浏览：否则 _isManualBrowsing 恒为 true，
        // 场景停在浏览位置（不再自动回中），舞台冻结。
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

    private void FullPlayVolumeButton_Click(object? sender, RoutedEventArgs e)
    {
        SetVolumePopoverOpen(!_isVolumePopoverOpen);
    }

    private void FullPlayVolume_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (Math.Abs(e.Delta.Y) < 0.001) return;
        var next = Math.Clamp(ViewModel.Volume + Math.Sign(e.Delta.Y) * 0.05, 0, 1);
        ViewModel.SetVolume(next);
        e.Handled = true;
    }

    private void SetVolumePopoverOpen(bool isOpen)
    {
        if (_isVolumePopoverOpen == isOpen) return;
        _isVolumePopoverOpen = isOpen;
        FullPlayVolumeReveal.IsExpanded = isOpen;
        if (isOpen)
        {
            UpdateVolumePopoverPosition();
            Dispatcher.UIThread.Post(UpdateVolumePopoverPosition, DispatcherPriority.Render);
        }
    }

    private void UpdateVolumePopoverPosition()
    {
        if (FullPlayVolumeButton.TranslatePoint(default, this) is not { } origin || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var popoverWidth = FullPlayVolumePopover.Bounds.Width;
        var popoverHeight = FullPlayVolumePopover.Bounds.Height;
        if (popoverWidth <= 0 || popoverHeight <= 0)
        {
            FullPlayVolumePopover.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            popoverWidth = FullPlayVolumePopover.DesiredSize.Width;
            popoverHeight = FullPlayVolumePopover.DesiredSize.Height;
        }

        var buttonCenterX = origin.X + FullPlayVolumeButton.Bounds.Width / 2;
        var left = Math.Clamp(buttonCenterX - popoverWidth / 2, 16, Math.Max(16, Bounds.Width - popoverWidth - 16));
        var top = Math.Max(16, origin.Y - popoverHeight - 10);
        Canvas.SetLeft(FullPlayVolumeReveal, left);
        Canvas.SetTop(FullPlayVolumeReveal, top);
    }

    private void VolumeSlider_ValueChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is Slider slider)
        {
            ViewModel.SetVolume(slider.Value);
        }
    }

    private void SeekSlider_SeekRequested(object? sender, SeekRequestedEventArgs e)
    {
        if (!ViewModel.CanSeek)
        {
            return;
        }

        ViewModel.Seek(e.PositionSeconds);
        LyricsStageHost.UpdatePlaybackSample(
            Math.Max(0, e.PositionSeconds - ViewModel.LyricsOffsetSeconds),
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

    private void FullPlay_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_isFullPlayQueueOpen) SetFullPlayQueueOpen(false);
        else if (_isVolumePopoverOpen)
        {
            SetVolumePopoverOpen(false);
            FullPlayVolumeButton.Focus(NavigationMethod.Tab);
        }
        else if (AudioQualityBadge.IsExpanded)
        {
            AudioQualityBadge.IsExpanded = false;
        }
        else if (LyricsToolActions.IsExpanded && LyricsOffsetFlyout?.IsOpen != true)
        {
            CloseLyricsTools();
            LyricsToolsToggleButton.Focus(NavigationMethod.Tab);
        }
        else return;
        e.Handled = true;
    }

    private void SetFullPlayQueueOpen(bool isOpen)
    {
        if (_isFullPlayQueueOpen == isOpen) return;
        _isFullPlayQueueOpen = isOpen;
        if (isOpen) SetVolumePopoverOpen(false);
        if (!isOpen) FullPlayQueuePane.CancelPendingInteraction();
        FullPlayQueueOverlay.IsExpanded = isOpen;
        FullPlayQueueReveal.IsExpanded = isOpen;
        if (isOpen)
            FullPlayQueuePane.FindControl<Button>("QueueCloseButton")?.Focus();
        else if (IsLoaded)
            QueueButton.Focus(NavigationMethod.Pointer);
    }

    private bool _keyboardTools, _keyboardMenu;
    private void HideIdleTools()
    {
        if (!_keyboardTools && !LyricsToolsZone.IsPointerOver && LyricsOffsetFlyout?.IsOpen != true)
            LyricsToolActions.IsExpanded = false;
        UpdateToolsVisibility();
    }

    private void UpdateToolsVisibility()
    {
        LyricsTools.Opacity = LyricsToolsZone.IsPointerOver || _keyboardTools || LyricsToolActions.IsExpanded ? 1 : 0;
    }

    private void CloseLyricsTools()
    {
        LyricsOffsetFlyout?.Hide();
        LyricsToolActions.IsExpanded = false;
    }

    private void LyricsToolsToggleButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!LyricsToolActions.IsExpanded)
        {
            _keyboardMenu = _keyboardTools;
            LyricsToolActions.IsExpanded = true;
        }
        else
        {
            CloseLyricsTools();
            LyricsToolsToggleButton.Focus(NavigationMethod.Pointer);
        }
    }

    private async void EqualizerButton_Click(object? sender, RoutedEventArgs e) => await EqualizerDialog.ShowAsync(this);

    private async void SearchLyricsButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_lyricsSearchDialog is not null || ViewModel.CurrentTrack is null || TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return;
        }

        using var content = new LyricsSearchDialog(ViewModel);
        var dialog = new global::FluentAvalonia.UI.Controls.ContentDialog
        {
            Title = "搜索歌词",
            CloseButtonText = "关闭",
            Content = content
        };
        _lyricsSearchDialog = dialog;
        content.LyricsApplied += (_, _) => dialog.Hide();
        try
        {
            await dialog.ShowAsync(topLevel);
        }
        finally
        {
            _lyricsSearchDialog = null;
        }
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
