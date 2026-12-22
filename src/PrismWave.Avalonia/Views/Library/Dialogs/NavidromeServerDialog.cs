using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAvalonia.UI.Controls;
using PrismWave.Avalonia.Infrastructure;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Views.Library.Dialogs;

/// <summary>
/// Navidrome / OpenSubsonic server configuration and quick-management dialogs.
/// Uses dynamic theme resources throughout so both Mac Dark and Platinum Light remain legible.
/// </summary>
public static class NavidromeServerDialog
{
    public static async Task<bool> ShowAsync(
        Control host,
        NavidromeSettingsViewModel viewModel,
        NavidromeServerConfig? editing = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(viewModel);

        if (ResolveOwner(host) is not { } owner)
        {
            return false;
        }

        var text = UiText.Instance.Text;
        var isEdit = editing is not null;

        var nameInput = new TextBox
        {
            Name = "NavidromeNameInput",
            Text = editing?.Name ?? string.Empty,
            Watermark = text.NavidromeServerNamePlaceholder,
            MaxLength = 80
        };
        AutomationProperties.SetName(nameInput, text.NavidromeServerName);

        var urlInput = new TextBox
        {
            Name = "NavidromeUrlInput",
            Text = editing?.BaseUrl ?? string.Empty,
            Watermark = text.NavidromeServerUrlPlaceholder,
            MaxLength = 512
        };
        AutomationProperties.SetName(urlInput, text.NavidromeServerUrl);

        var usernameInput = new TextBox
        {
            Name = "NavidromeUsernameInput",
            Text = editing?.Username ?? string.Empty,
            Watermark = text.NavidromeUsername,
            MaxLength = 120
        };
        AutomationProperties.SetName(usernameInput, text.NavidromeUsername);

        var passwordInput = new TextBox
        {
            Name = "NavidromePasswordInput",
            Text = string.Empty,
            Watermark = isEdit ? text.NavidromePasswordEditHint : text.NavidromePassword,
            PasswordChar = '•',
            MaxLength = 256
        };
        AutomationProperties.SetName(passwordInput, text.NavidromePassword);

        var syncFavoritesToggle = new ToggleSwitch
        {
            Name = "NavidromeSyncFavoritesToggle",
            Content = text.NavidromeSyncFavorites,
            IsChecked = editing?.SyncFavorites ?? true,
            OnContent = text.On,
            OffContent = text.Off
        };
        AutomationProperties.SetName(syncFavoritesToggle, text.NavidromeSyncFavorites);

        var cacheAudioToggle = new ToggleSwitch
        {
            Name = "NavidromeCacheAudioToggle",
            Content = text.NavidromeCacheAudio,
            IsChecked = editing?.CacheAudio ?? false,
            OnContent = text.On,
            OffContent = text.Off
        };
        AutomationProperties.SetName(cacheAudioToggle, text.NavidromeCacheAudio);

        var statusText = CreateThemedTextBlock(string.Empty, "PrismTextSecondaryBrush", fontSize: 12.5);
        statusText.Name = "NavidromeDialogStatusText";
        statusText.TextWrapping = TextWrapping.Wrap;

        var statusBanner = new Border
        {
            Name = "NavidromeDialogStatusBanner",
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8),
            IsVisible = false,
            Child = statusText
        };

        var testRing = new ProgressRing
        {
            Width = 16,
            Height = 16,
            IsActive = false,
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center
        };

        var testButton = new Button
        {
            Name = "NavidromeTestConnectionButton",
            Content = text.NavidromeTestConnection,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(testButton, text.NavidromeTestConnection);

        var testRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { testButton, testRing }
        };

        var form = new StackPanel
        {
            MinWidth = 360,
            MaxWidth = 460,
            Spacing = 12,
            Children =
            {
                LabeledField(text.NavidromeServerName, nameInput),
                LabeledField(text.NavidromeServerUrl, urlInput),
                LabeledField(text.NavidromeUsername, usernameInput),
                LabeledField(text.NavidromePassword, passwordInput, isEdit ? text.NavidromePasswordEditHint : null),
                syncFavoritesToggle,
                cacheAudioToggle,
                testRow,
                statusBanner
            }
        };

        var scroll = new ScrollViewer
        {
            MaxHeight = 520,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = form
        };

        var dialog = new ContentDialog
        {
            Title = isEdit ? text.NavidromeEditServer : text.NavidromeAddServer,
            Content = scroll,
            PrimaryButtonText = text.NavidromeSave,
            CloseButtonText = text.NavidromeCancel,
            DefaultButton = ContentDialogButton.Primary
        };

        CancellationTokenSource? activeCts = null;
        var saved = false;

        void SetStatus(StatusKind kind, string message)
        {
            var isLight = IsLightTheme(owner);
            statusBanner.IsVisible = !string.IsNullOrWhiteSpace(message);
            statusText.Text = message;
            switch (kind)
            {
                case StatusKind.Success:
                    statusBanner.Background = new SolidColorBrush(isLight
                        ? Color.FromArgb(0x22, 0x15, 0x80, 0x3D)
                        : Color.FromArgb(0x28, 0x34, 0xD3, 0x99));
                    statusBanner.BorderBrush = new SolidColorBrush(isLight
                        ? Color.FromArgb(0x70, 0x15, 0x80, 0x3D)
                        : Color.FromArgb(0x70, 0x34, 0xD3, 0x99));
                    statusText.Foreground = new SolidColorBrush(isLight
                        ? Color.FromRgb(0x14, 0x6B, 0x32)
                        : Color.FromRgb(0x6E, 0xE7, 0xB7));
                    break;
                case StatusKind.Error:
                    statusBanner.Background = new SolidColorBrush(isLight
                        ? Color.FromArgb(0x1E, 0xC6, 0x28, 0x28)
                        : Color.FromArgb(0x28, 0xFF, 0x6B, 0x7A));
                    statusBanner.BorderBrush = new SolidColorBrush(isLight
                        ? Color.FromArgb(0x70, 0xC6, 0x28, 0x28)
                        : Color.FromArgb(0x70, 0xFF, 0x6B, 0x7A));
                    statusText.Foreground = new SolidColorBrush(isLight
                        ? Color.FromRgb(0xB7, 0x1C, 0x1C)
                        : Color.FromRgb(0xFF, 0x9A, 0xA6));
                    break;
                default:
                    BindDynamicResource(statusBanner, Border.BackgroundProperty, "PrismSurfaceBrush");
                    BindDynamicResource(statusBanner, Border.BorderBrushProperty, "PrismCardBorderBrush");
                    BindDynamicResource(statusText, TextBlock.ForegroundProperty, "PrismTextSecondaryBrush");
                    break;
            }
        }

        void SetBusy(bool busy)
        {
            nameInput.IsEnabled = !busy;
            urlInput.IsEnabled = !busy;
            usernameInput.IsEnabled = !busy;
            passwordInput.IsEnabled = !busy;
            syncFavoritesToggle.IsEnabled = !busy;
            cacheAudioToggle.IsEnabled = !busy;
            testButton.IsEnabled = !busy;
            dialog.IsPrimaryButtonEnabled = !busy;
            testRing.IsActive = busy;
            testRing.IsVisible = busy;
        }

        bool TryValidateInputs(out string normalizedUrl, out string username, out string? password, out string? error)
        {
            normalizedUrl = string.Empty;
            username = (usernameInput.Text ?? string.Empty).Trim();
            password = string.IsNullOrEmpty(passwordInput.Text) ? null : passwordInput.Text;

            if (!NavidromeTrackIdentity.TryNormalizeBaseUrl(urlInput.Text, out normalizedUrl, out var urlError))
            {
                error = urlError ?? "服务器地址格式无效。";
                return false;
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                error = "请输入用户名。";
                return false;
            }

            if (!isEdit && string.IsNullOrEmpty(password))
            {
                error = "请输入密码。";
                return false;
            }

            error = null;
            return true;
        }

        testButton.Click += async (_, _) =>
        {
            if (!TryValidateInputs(out var normalizedUrl, out var username, out var password, out var validationError))
            {
                SetStatus(StatusKind.Error, validationError!);
                return;
            }

            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = new CancellationTokenSource();
            var token = activeCts.Token;

            SetBusy(true);
            SetStatus(StatusKind.Neutral, text.NavidromeTestingConnection);
            try
            {
                var result = isEdit
                    ? await viewModel.TestConnectionAsync(editing!.Id, normalizedUrl, username, password, token)
                    : await viewModel.TestConnectionAsync(normalizedUrl, username, password!, token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (result.Success)
                {
                    var parts = new List<string> { text.NavidromeConnectionSuccess };
                    if (!string.IsNullOrWhiteSpace(result.ServerType))
                    {
                        var serverInfo = string.IsNullOrWhiteSpace(result.ServerVersion)
                            ? result.ServerType
                            : $"{result.ServerType} {result.ServerVersion}";
                        parts.Add(serverInfo);
                    }
                    else if (!string.IsNullOrWhiteSpace(result.ServerVersion))
                    {
                        parts.Add($"v{result.ServerVersion}");
                    }

                    if (!string.IsNullOrWhiteSpace(result.ApiVersion))
                    {
                        parts.Add($"API {result.ApiVersion}");
                    }

                    SetStatus(StatusKind.Success, string.Join(" · ", parts));
                }
                else
                {
                    SetStatus(
                        StatusKind.Error,
                        string.IsNullOrWhiteSpace(result.ErrorMessage)
                            ? text.NavidromeConnectionFailed
                            : NavidromeTrackIdentity.SanitizeUrlForLog(result.ErrorMessage));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                SetStatus(StatusKind.Error, NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message));
            }
            finally
            {
                SetBusy(false);
            }
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (!TryValidateInputs(out var normalizedUrl, out var username, out var password, out var validationError))
                {
                    args.Cancel = true;
                    SetStatus(StatusKind.Error, validationError!);
                    return;
                }

                activeCts?.Cancel();
                activeCts?.Dispose();
                activeCts = new CancellationTokenSource();
                var token = activeCts.Token;

                var serverName = (nameInput.Text ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(serverName))
                {
                    serverName = new Uri(normalizedUrl).Host;
                }

                var serverId = isEdit ? editing!.Id : Guid.NewGuid().ToString("N")[..12];
                var config = new NavidromeServerConfig(
                    serverId,
                    serverName,
                    normalizedUrl,
                    username,
                    Enabled: editing?.Enabled ?? true,
                    SyncFavorites: syncFavoritesToggle.IsChecked == true,
                    CacheAudio: cacheAudioToggle.IsChecked == true);

                SetBusy(true);
                SetStatus(StatusKind.Neutral, text.NavidromeSyncing);
                await viewModel.SaveServerAsync(config, password, token);
                saved = true;
            }
            catch (OperationCanceledException)
            {
                args.Cancel = true;
            }
            catch (Exception exception)
            {
                args.Cancel = true;
                SetStatus(StatusKind.Error, NavidromeTrackIdentity.SanitizeUrlForLog(exception.Message));
            }
            finally
            {
                SetBusy(false);
                deferral.Complete();
            }
        };

        dialog.Closed += (_, _) =>
        {
            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = null;
        };

        try
        {
            await dialog.ShowAsync(owner);
            return saved;
        }
        finally
        {
            passwordInput.Text = string.Empty;
        }
    }

    /// <summary>
    /// Opens a quick server manager dialog from LibraryPage. If no servers exist yet,
    /// jumps straight to the Add Server dialog for single-click onboarding.
    /// </summary>
    public static async Task ShowManagerAsync(Control host, NavidromeSettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(viewModel);

        if (ResolveOwner(host) is not { } owner)
        {
            return;
        }

        if (viewModel.Servers.Count == 0)
        {
            await ShowAsync(host, viewModel);
            return;
        }

        while (true)
        {
            var text = UiText.Instance.Text;
            var statusLabel = CreateThemedTextBlock(viewModel.StatusMessage, "PrismTextSecondaryBrush", fontSize: 12.5);
            statusLabel.TextWrapping = TextWrapping.Wrap;

            var listPanel = new StackPanel { Spacing = 8 };
            var pendingAdd = false;
            NavidromeServerConfig? pendingEdit = null;
            ContentDialog? dialog = null;
            Button? syncButton = null;

            void RebuildRows()
            {
                statusLabel.Text = viewModel.StatusMessage;
                if (syncButton is not null) syncButton.IsEnabled = viewModel.CanSyncNow;
                listPanel.Children.Clear();
                if (viewModel.Servers.Count == 0)
                {
                    var empty = CreateThemedTextBlock(text.NavidromeNoServers, "PrismTextSecondaryBrush", fontSize: 13);
                    empty.Margin = new Thickness(0, 8);
                    listPanel.Children.Add(empty);
                    return;
                }

                foreach (var item in viewModel.Servers)
                {
                    var rowBorder = new Border
                    {
                        CornerRadius = new CornerRadius(8),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(12, 10)
                    };
                    BindDynamicResource(rowBorder, Border.BackgroundProperty, "PrismSurfaceBrush");
                    BindDynamicResource(rowBorder, Border.BorderBrushProperty, "PrismCardBorderBrush");

                    var rowGrid = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        ColumnSpacing = 12
                    };

                    var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                    var title = CreateThemedTextBlock(item.Name, "PrismTextPrimaryBrush", fontSize: 14);
                    title.FontWeight = FontWeight.SemiBold;
                    title.TextTrimming = TextTrimming.CharacterEllipsis;
                    info.Children.Add(title);

                    var detail = CreateThemedTextBlock($"{item.DisplayBaseUrl} · {item.StatusText}", "PrismTextSecondaryBrush", fontSize: 12);
                    detail.TextTrimming = TextTrimming.CharacterEllipsis;
                    info.Children.Add(detail);

                    if (item.HasError)
                    {
                        var err = CreateThemedTextBlock(item.Error!, "PrismDangerBrush", fontSize: 12);
                        err.TextWrapping = TextWrapping.Wrap;
                        info.Children.Add(err);
                    }

                    Grid.SetColumn(info, 0);
                    rowGrid.Children.Add(info);

                    var actions = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    var toggle = new ToggleSwitch
                    {
                        IsChecked = item.Enabled,
                        OnContent = string.Empty,
                        OffContent = string.Empty,
                        MinWidth = 0
                    };
                    AutomationProperties.SetName(toggle, item.Name);
                    toggle.Click += async (_, _) =>
                    {
                        toggle.IsEnabled = false;
                        string? failure = null;
                        try
                        {
                            await viewModel.ToggleEnabledAsync(item.Id, toggle.IsChecked == true);
                        }
                        catch (Exception ex)
                        {
                            failure = NavidromeTrackIdentity.SanitizeUrlForLog(ex.Message);
                        }
                        finally
                        {
                            RebuildRows();
                            if (!string.IsNullOrWhiteSpace(failure)) statusLabel.Text = failure;
                        }
                    };
                    actions.Children.Add(toggle);

                    var editButton = new Button
                    {
                        Content = text.NavidromeEdit,
                        Padding = new Thickness(10, 5)
                    };
                    editButton.Click += (_, _) =>
                    {
                        pendingEdit = item.ToConfig();
                        dialog?.Hide();
                    };
                    actions.Children.Add(editButton);

                    var deleteButton = new Button
                    {
                        Content = IconText("\uE74D"),
                        Padding = new Thickness(8, 5)
                    };
                    ToolTip.SetTip(deleteButton, text.NavidromeDelete);
                    AutomationProperties.SetName(deleteButton, text.NavidromeDelete);
                    deleteButton.Click += async (_, _) =>
                    {
                        deleteButton.IsEnabled = false;
                        string? failure = null;
                        try
                        {
                            await viewModel.RemoveServerAsync(item.Id);
                        }
                        catch (Exception ex)
                        {
                            failure = NavidromeTrackIdentity.SanitizeUrlForLog(ex.Message);
                        }
                        finally
                        {
                            RebuildRows();
                            if (!string.IsNullOrWhiteSpace(failure)) statusLabel.Text = failure;
                        }
                    };
                    actions.Children.Add(deleteButton);

                    Grid.SetColumn(actions, 1);
                    rowGrid.Children.Add(actions);

                    rowBorder.Child = rowGrid;
                    listPanel.Children.Add(rowBorder);
                }
            }

            RebuildRows();

            var addButton = new Button { Content = text.NavidromeAddServer };
            addButton.Click += (_, _) =>
            {
                pendingAdd = true;
                dialog?.Hide();
            };

            syncButton = new Button
            {
                Content = text.NavidromeSyncNow,
                IsEnabled = viewModel.CanSyncNow
            };
            syncButton.Click += async (_, _) =>
            {
                syncButton.IsEnabled = false;
                statusLabel.Text = text.NavidromeSyncing;
                string? failure = null;
                try
                {
                    await viewModel.SyncNowAsync();
                }
                catch (Exception ex)
                {
                    failure = NavidromeTrackIdentity.SanitizeUrlForLog(ex.Message);
                }
                finally
                {
                    RebuildRows();
                    if (!string.IsNullOrWhiteSpace(failure)) statusLabel.Text = failure;
                }
            };

            var toolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { addButton, syncButton }
            };

            var body = new StackPanel
            {
                MinWidth = 400,
                MaxWidth = 520,
                Spacing = 12,
                Children =
                {
                    statusLabel,
                    new ScrollViewer
                    {
                        MaxHeight = 340,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Content = listPanel
                    },
                    toolbar
                }
            };

            dialog = new ContentDialog
            {
                Title = text.NavidromeSectionTitle,
                Content = body,
                CloseButtonText = text.NavidromeCancel
            };

            await dialog.ShowAsync(owner);

            if (pendingAdd)
            {
                await ShowAsync(host, viewModel);
                continue;
            }

            if (pendingEdit is not null)
            {
                await ShowAsync(host, viewModel, pendingEdit);
                continue;
            }

            break;
        }
    }

    private static StackPanel LabeledField(string label, Control input, string? hint = null)
    {
        var panel = new StackPanel { Spacing = 4 };
        var labelBlock = CreateThemedTextBlock(label, "PrismTextPrimaryBrush", fontSize: 13);
        labelBlock.FontWeight = FontWeight.Medium;
        panel.Children.Add(labelBlock);
        panel.Children.Add(input);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            var hintBlock = CreateThemedTextBlock(hint, "PrismTextSecondaryBrush", fontSize: 11.5);
            hintBlock.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(hintBlock);
        }

        return panel;
    }

    private static TextBlock CreateThemedTextBlock(string text, string brushResourceKey, double fontSize)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize
        };
        BindDynamicResource(block, TextBlock.ForegroundProperty, brushResourceKey);
        return block;
    }

    private static void BindDynamicResource(StyledElement control, AvaloniaProperty property, string resourceKey)
    {
        control.Bind(property, control.GetResourceObservable(resourceKey));
    }

    private static TextBlock IconText(string glyph)
    {
        var block = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons,Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        BindDynamicResource(block, TextBlock.ForegroundProperty, "PrismTextPrimaryBrush");
        return block;
    }

    private static Window? ResolveOwner(Control host) =>
        TopLevel.GetTopLevel(host) as Window ?? host.GetVisualRoot() as Window;

    private static bool IsLightTheme(TopLevel owner) =>
        owner.ActualThemeVariant == ThemeVariant.Light;

    private enum StatusKind
    {
        Neutral,
        Success,
        Error
    }
}
