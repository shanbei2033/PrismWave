using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class PlaybackQueueServiceStructureTests
{
    [Fact]
    public void Service_ExposesOneStructuralQueueRevisionPath()
    {
        var source = ReadPlaybackService();

        Assert.Contains("public long QueueRevision { get; private set; }", source, StringComparison.Ordinal);
        Assert.Contains("private void AdvanceQueueRevision()", source, StringComparison.Ordinal);
        Assert.Contains("QueueRevision++;", ExtractMethod(source, "AdvanceQueueRevision"), StringComparison.Ordinal);
        Assert.Contains("AdvanceQueueRevision();", ExtractMethod(source, "ReorderQueue"), StringComparison.Ordinal);
        Assert.Contains("AdvanceQueueRevision();", ExtractMethod(source, "ClearQueue"), StringComparison.Ordinal);
        Assert.Contains("AdvanceQueueRevision();", ExtractMethod(source, "ReplaceQueuedTrack"), StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveFromQueue_RemovesOneEntryInsteadOfEveryMatchingId()
    {
        var method = ExtractMethod(ReadPlaybackService(), "RemoveFromQueue");

        Assert.DoesNotContain("RemoveAll", method, StringComparison.Ordinal);
        Assert.Contains("RemoveQueueItemAt(index)", method, StringComparison.Ordinal);
        var byIndex = ExtractMethod(ReadPlaybackService(), "RemoveQueueItemAt");
        Assert.Contains("_queue.RemoveAt(index)", byIndex, StringComparison.Ordinal);
        Assert.Contains("AdvanceQueueRevision();", byIndex, StringComparison.Ordinal);
        Assert.Contains("currentIndex == index", byIndex, StringComparison.Ordinal);
    }

    [Fact]
    public void PlayQueueItemAt_UsesChosenPositionInsteadOfMatchingSongId()
    {
        var source = ReadPlaybackService();
        var byTrack = ExtractMethod(source, "PlayFromQueue");
        Assert.Contains("ReferenceEquals(item, track)", byTrack, StringComparison.Ordinal);
        Assert.Contains("PlayQueueItemAt(index)", byTrack, StringComparison.Ordinal);
        var byIndex = ExtractMethod(source, "PlayQueueItemAt");
        Assert.Contains("var queuedTrack = _queue[index]", byIndex, StringComparison.Ordinal);
        Assert.Contains("CurrentTrack = queuedTrack", byIndex, StringComparison.Ordinal);
        Assert.Contains("LoadCurrentTrack(autoplay: true)", byIndex, StringComparison.Ordinal);
    }

    [Fact]
    public void ReorderQueue_DoesNotReloadCurrentTrack()
    {
        var method = ExtractMethod(ReadPlaybackService(), "ReorderQueue");

        Assert.DoesNotContain("LoadCurrentTrack", method, StringComparison.Ordinal);
        Assert.Contains("_queue.AddRange(tracks);", method, StringComparison.Ordinal);
    }

    [Fact]
    public void NewMpvLoad_DoesNotRepublishPreviousTrackPosition()
    {
        var source = ReadPlaybackService();
        var load = ExtractMethod(source, "LoadMpvTrack");
        var started = ExtractMethod(source, "HandlePlaybackStarted");
        var refresh = ExtractMethod(source, "RefreshPosition");

        Assert.Contains("PositionSeconds = 0;", load, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshPosition();", load, StringComparison.Ordinal);
        Assert.DoesNotContain("RefreshPosition();", started, StringComparison.Ordinal);
        Assert.Contains(
            "Status is PlaybackStatus.Resolving or PlaybackStatus.Buffering",
            refresh,
            StringComparison.Ordinal);
    }

    private static string ReadPlaybackService() => File.ReadAllText(FindRepositoryFile(
        "src", "PrismWave.Core", "Services", "Implementations", "PlaybackService.cs"));

    private static string ExtractMethod(string source, string methodName)
    {
        var signatureIndex = source.IndexOf($"public void {methodName}(", StringComparison.Ordinal);
        if (signatureIndex < 0)
        {
            signatureIndex = source.IndexOf($"private void {methodName}(", StringComparison.Ordinal);
        }

        Assert.True(signatureIndex >= 0, $"Could not find method {methodName}.");
        var openingBrace = source.IndexOf('{', signatureIndex);
        Assert.True(openingBrace >= 0, $"Could not find opening brace for {methodName}.");
        var depth = 0;
        for (var index = openingBrace; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}' && --depth == 0)
            {
                return source[openingBrace..(index + 1)];
            }
        }

        throw new InvalidDataException($"Could not find closing brace for {methodName}.");
    }

    private static string FindRepositoryFile(params string[] relativeSegments) => TestSourceFiles.Resolve(relativeSegments);
}
