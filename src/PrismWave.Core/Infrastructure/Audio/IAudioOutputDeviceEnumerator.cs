using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Infrastructure.Audio;

public interface IAudioOutputDeviceEnumerator
{
    Task<IReadOnlyList<AudioOutputDeviceOption>> EnumerateAsync(CancellationToken cancellationToken = default);
}