using System.Collections.Concurrent;
using System.Text.Json;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;

namespace PrismWave.Avalonia.Infrastructure.Platform;

/// <summary>Cross-platform JSON credentials with serialized, atomic updates.</summary>
public sealed class JsonFileCredentialStore : IProviderCredentialStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string _path;
    private readonly SemaphoreSlim _gate;

    public JsonFileCredentialStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PrismWave", "Avalonia", "credentials.json")) { }

    internal JsonFileCredentialStore(string path)
    {
        _path = Path.GetFullPath(path);
        _gate = Gates.GetOrAdd(_path, _ => new SemaphoreSlim(1, 1));
    }

    public async Task<ProviderCredential?> LoadAsync(string providerKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var credentials = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
            return credentials.TryGetValue(providerKey, out var secret) ? new ProviderCredential(providerKey, secret) : null;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(ProviderCredential credential, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credential);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var credentials = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
            credentials[credential.ProviderKey] = credential.Secret;
            await WriteAllAsync(credentials, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAsync(string providerKey, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var credentials = await ReadAllAsync(cancellationToken).ConfigureAwait(false);
            if (credentials.Remove(providerKey)) await WriteAllAsync(credentials, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<Dictionary<string, string>> ReadAllAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? throw new InvalidDataException("The credentials file contains no account dictionary.");
        }
        catch (FileNotFoundException) { return new(StringComparer.Ordinal); }
        catch (DirectoryNotFoundException) { return new(StringComparer.Ordinal); }
        // Propagate unreadable/corrupt data; treating it as empty would erase other accounts on save.
    }

    private async Task WriteAllAsync(Dictionary<string, string> credentials, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(credentials), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
