using System.ComponentModel;
using Avalonia.Threading;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave.Avalonia.Infrastructure;

/// <summary>Settings-backed text source for XAML with immediate language refresh.</summary>
public sealed class UiText : INotifyPropertyChanged
{
    public static UiText Instance { get; } = new(() => App.Services?.SettingsService);

    private readonly Func<ISettingsService?> _settingsProvider;
    private readonly object _attachGate = new();
    private ISettingsService? _attachedSettings;

    internal UiText(Func<ISettingsService?> settingsProvider) => _settingsProvider = settingsProvider;

    public SettingsText Text
    {
        get
        {
            var settings = _settingsProvider();
            if (settings is null) return SettingsText.For("zh-CN");
            TryAttachSettings(settings);
            return SettingsText.For(settings.Current.Language);
        }
    }

    private void TryAttachSettings(ISettingsService settings)
    {
        lock (_attachGate)
        {
            if (ReferenceEquals(_attachedSettings, settings)) return;
            if (_attachedSettings is not null) _attachedSettings.SettingsChanged -= SettingsChanged;
            _attachedSettings = settings;
            settings.SettingsChanged += SettingsChanged;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SettingsChanged(object? sender, EventArgs e)
    {
        void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        if (Dispatcher.UIThread.CheckAccess()) Refresh();
        else Dispatcher.UIThread.Post(Refresh);
    }
}
