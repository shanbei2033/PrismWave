using System.ComponentModel;

namespace PrismWave_WinUI.Models;

/// <summary>A libmpv audio output device ID paired with its readable device name.</summary>
public sealed record AudioOutputDeviceOption(string Id, string DisplayName) : INotifyPropertyChanged
{
    public string DisplayName { get; private set; } = DisplayName;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void UpdateDisplayName(string displayName)
    {
        if (string.Equals(DisplayName, displayName, StringComparison.Ordinal)) return;
        DisplayName = displayName;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    }
}
