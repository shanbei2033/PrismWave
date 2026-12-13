using System.Text.Json;

namespace PrismWave_WinUI.Infrastructure.Persistence;

internal static class RecommendationFile
{
    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismWave", "recommendations");

    public static async Task<T?> ReadAsync<T>(string file) where T : class
    {
        try
        {
            await using var input = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<T>(input).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static async Task WriteAsync<T>(string file, T value, CancellationToken token = default)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using (var output = File.Create(temp))
                await JsonSerializer.SerializeAsync(output, value, cancellationToken: token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StartupLog.Write($"recommendations.write.failed: {error.GetType().Name}");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
