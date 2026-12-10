using System.Collections.ObjectModel;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsViewModel
{
    private readonly IAudioOutputDeviceEnumerator _audioOutputDeviceEnumerator;
    private IReadOnlyList<AudioOutputDeviceOption> _availableAudioOutputDevices = Array.Empty<AudioOutputDeviceOption>();
    private AudioOutputDeviceOption? _selectedAudioOutputDevice;
    private long _audioDeviceRefreshVersion;
    private bool _isReconcilingAudioOutputDevices;

    public ObservableCollection<AudioOutputDeviceOption> AudioOutputDevices { get; } = [];

    public AudioOutputDeviceOption? SelectedAudioOutputDevice
    {
        get => _selectedAudioOutputDevice;
        set
        {
            if (_isReconcilingAudioOutputDevices) return;
            if (value is null) return;
            var option = AudioOutputDevices.FirstOrDefault(device =>
                string.Equals(device.Id, value.Id, StringComparison.Ordinal));
            if (option is null) return;
            SelectDeviceById(option.Id);
            if (!string.Equals(AudioOutputDevice, option.Id, StringComparison.Ordinal))
                AudioOutputDevice = option.Id;
        }
    }

    public string AudioOutputDevice
    {
        get => _audioOutputDevice;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value)
                ? AudioOutputDeviceCatalog.SystemDefaultId
                : value;
            if (!SetProperty(ref _audioOutputDevice, normalized)) return;
            SelectDeviceById(normalized);
            Save();
        }
    }

    public async Task RefreshAudioDevicesAsync(CancellationToken cancellationToken = default)
    {
        var refreshVersion = Interlocked.Increment(ref _audioDeviceRefreshVersion);
        var devices = await _audioOutputDeviceEnumerator.EnumerateAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (refreshVersion != Volatile.Read(ref _audioDeviceRefreshVersion)) return;
        _availableAudioOutputDevices = devices.ToArray();
        RebuildAudioOutputDevices();
    }

    private void InitializeAudioOutputDevices()
    {
        if (string.IsNullOrWhiteSpace(_audioOutputDevice))
            _audioOutputDevice = AudioOutputDeviceCatalog.SystemDefaultId;
        RebuildAudioOutputDevices();
    }

    private void RefreshAudioOutputDeviceLabels() => RebuildAudioOutputDevices();

    private void RebuildAudioOutputDevices()
    {
        var options = AudioOutputDeviceCatalog.CreateOptions(_availableAudioOutputDevices, AudioOutputDevice, Text);
        _isReconcilingAudioOutputDevices = true;
        try
        {
            for (var index = 0; index < options.Count; index++)
            {
                var desired = options[index];
                if (index < AudioOutputDevices.Count &&
                    string.Equals(AudioOutputDevices[index].Id, desired.Id, StringComparison.Ordinal))
                {
                    AudioOutputDevices[index].UpdateDisplayName(desired.DisplayName);
                    continue;
                }

                var existingIndex = -1;
                for (var candidate = index + 1; candidate < AudioOutputDevices.Count; candidate++)
                {
                    if (!string.Equals(AudioOutputDevices[candidate].Id, desired.Id, StringComparison.Ordinal)) continue;
                    existingIndex = candidate;
                    break;
                }

                if (existingIndex >= 0)
                {
                    AudioOutputDevices.Move(existingIndex, index);
                    AudioOutputDevices[index].UpdateDisplayName(desired.DisplayName);
                }
                else
                {
                    AudioOutputDevices.Insert(index, desired);
                }
            }

            while (AudioOutputDevices.Count > options.Count)
                AudioOutputDevices.RemoveAt(AudioOutputDevices.Count - 1);
        }
        finally
        {
            _isReconcilingAudioOutputDevices = false;
        }

        SelectDeviceById(AudioOutputDevice, forceNotification: true);
    }

    private void SelectDeviceById(string id, bool forceNotification = false)
    {
        var selected = AudioOutputDevices.FirstOrDefault(device =>
            string.Equals(device.Id, id, StringComparison.Ordinal));
        if (ReferenceEquals(_selectedAudioOutputDevice, selected))
        {
            if (forceNotification) OnPropertyChanged(nameof(SelectedAudioOutputDevice));
            return;
        }

        _selectedAudioOutputDevice = selected;
        OnPropertyChanged(nameof(SelectedAudioOutputDevice));
    }

    private string LocalizeAudioOutputRoute(string routeLabel)
    {
        var normalized = routeLabel.Trim();
        if (MatchesRoute(normalized, "WASAPI 独占", "WASAPI 獨佔", "WASAPI exclusive", AudioOutputPolicy.WasapiExclusiveId))
            return Text.WasapiExclusiveName;
        if (MatchesRoute(normalized, "WASAPI 共享", "WASAPI 共用", "WASAPI shared", AudioOutputPolicy.WasapiSharedId))
            return Text.WasapiSharedName;
        if (MatchesRoute(normalized, "MPV（自动）", "MPV（自動）", "MPV (automatic)", "MPV (auto)", AudioOutputPolicy.CompatibilityId))
            return Text.MpvName;
        return routeLabel;
    }

    private static bool MatchesRoute(string value, params string[] knownLabels) =>
        knownLabels.Any(label => string.Equals(value, label, StringComparison.OrdinalIgnoreCase));
}
