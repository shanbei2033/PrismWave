using PrismWave.Avalonia.Controls.Media;
using Xunit;
using Xunit.Abstractions;

namespace PrismWave.Avalonia.Tests;

public sealed class ArtworkBufferMemoryTests(ITestOutputHelper output)
{
    [Fact]
    public async Task KnownLengthResponseAllocatesOneImageArrayRatherThanTwoFullCopies()
    {
        await RemoteCoverStore.ReadImageBytesAsync(new MemoryStream(new byte[] { 1 }), 1, default);
        var source = new byte[4 * 1024 * 1024];
        source[0] = 12; source[^1] = 34;
        using var input = new MemoryStream(source, writable: false);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var actual = await RemoteCoverStore.ReadImageBytesAsync(input, source.Length, default);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"known-length-image-bytes={source.Length}, allocated-bytes={bytes}");
        Assert.Equal(source, actual);
        Assert.InRange(bytes, source.Length, source.Length + 128 * 1024);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(3L)]
    public async Task KnownAndUnknownLengthsReturnCompletePayload(long? length)
    {
        using var input = new MemoryStream(new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, await RemoteCoverStore.ReadImageBytesAsync(input, length, default));
    }

    [Fact]
    public async Task OversizedTruncatedOverlongAndCancelledResponsesAreRejected()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteCoverStore.ReadImageBytesAsync(new MemoryStream(), 16L * 1024 * 1024 + 1, default));
        await Assert.ThrowsAsync<EndOfStreamException>(() => RemoteCoverStore.ReadImageBytesAsync(new MemoryStream(new byte[] { 1 }), 2, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteCoverStore.ReadImageBytesAsync(new MemoryStream(new byte[] { 1, 2 }), 1, default));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoteCoverStore.ReadImageBytesAsync(new MemoryStream(new byte[] { 1 }), 1, cancellation.Token));
    }
}
