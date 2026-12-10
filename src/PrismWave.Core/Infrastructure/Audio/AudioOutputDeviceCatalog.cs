using PrismWave_WinUI.Models;
using PrismWave_WinUI.ViewModels.Settings;

namespace PrismWave_WinUI.Infrastructure.Audio;

internal static class AudioOutputDeviceCatalog
{
    public const string SystemDefaultId = "auto";

    public static IReadOnlyList<AudioOutputDeviceOption> CreateOptions(
        IEnumerable<AudioOutputDeviceOption> availableDevices,
        string? selectedDeviceId,
        SettingsText text)
    {
        var options = new List<AudioOutputDeviceOption>
        {
            new(SystemDefaultId, text.SystemDefaultDevice)
        };
        var ids = new HashSet<string>(StringComparer.Ordinal) { SystemDefaultId };

        foreach (var device in availableDevices)
        {
            if (string.IsNullOrWhiteSpace(device.Id) || !ids.Add(device.Id)) continue;
            options.Add(new AudioOutputDeviceOption(
                device.Id,
                string.IsNullOrWhiteSpace(device.DisplayName) ? device.Id : device.DisplayName));
        }

        var selectedId = string.IsNullOrWhiteSpace(selectedDeviceId) ? SystemDefaultId : selectedDeviceId;
        if (!ids.Contains(selectedId))
            options.Add(new AudioOutputDeviceOption(selectedId, text.UnavailableOutputDevice(selectedId)));

        return options;
    }
}
