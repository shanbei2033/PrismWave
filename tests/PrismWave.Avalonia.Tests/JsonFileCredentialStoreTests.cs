using System.Text.Json;
using PrismWave.Avalonia.Infrastructure.Platform;
using PrismWave_WinUI.Models;
using Xunit;

namespace PrismWave.Avalonia.Tests;

public sealed class JsonFileCredentialStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "prismwave-credentials-" + Guid.NewGuid());
    private string StorePath => Path.Combine(_folder, "credentials.json");

    [Fact]
    public async Task ConcurrentStoreInstancesPreserveAllAccountsAndLeaveNoTemporaryFiles()
    {
        await Task.WhenAll(Enumerable.Range(0, 32).Select(i =>
            new JsonFileCredentialStore(StorePath).SaveAsync(new ProviderCredential("provider-" + i, "test-value-" + i))));
        var reopened = new JsonFileCredentialStore(StorePath);
        for (var i = 0; i < 32; i++)
            Assert.Equal("test-value-" + i, (await reopened.LoadAsync("provider-" + i))!.Secret);
        await reopened.DeleteAsync("provider-0");
        Assert.Null(await reopened.LoadAsync("provider-0"));
        Assert.NotNull(await reopened.LoadAsync("provider-1"));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Theory]
    [InlineData("broken json")]
    [InlineData("null")]
    public async Task CorruptFileIsReportedAndNeverOverwritten(string original)
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(StorePath, original);
        var store = new JsonFileCredentialStore(StorePath);
        var expected = original == "null" ? typeof(InvalidDataException) : typeof(JsonException);
        await Assert.ThrowsAsync(expected, () => store.SaveAsync(new ProviderCredential("new", "test-value")));
        await Assert.ThrowsAsync(expected, () => store.DeleteAsync("old"));
        Assert.Equal(original, await File.ReadAllTextAsync(StorePath));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task CancelledOperationsLeaveExistingFileUntouched()
    {
        var store = new JsonFileCredentialStore(StorePath);
        await store.SaveAsync(new ProviderCredential("old", "test-value"));
        var original = await File.ReadAllTextAsync(StorePath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync("old", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new ProviderCredential("new", "test-value"), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.DeleteAsync("old", cancellation.Token));
        Assert.Equal(original, await File.ReadAllTextAsync(StorePath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }
}
