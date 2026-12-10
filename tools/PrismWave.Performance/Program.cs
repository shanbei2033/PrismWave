using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure.Lyrics;
using PrismWave_WinUI.Models;

// Run the same workload before and after a change, in Release, on the same machine.
// This measures CPU work in the scene controller, not GPU frames or network latency.
var output = args.Length > 0 ? args[0] : "performance.json";
var results = new List<Measurement>();
foreach (var count in new[] { 200, 2_000, 20_000 })
{
    var scene = new LyricsSceneController();
    scene.SetLyrics(Enumerable.Range(0, count).Select(i => new LyricLineModel(i * 3, "", "Sample lyric line")).ToArray(), 1);
    scene.SetLineMetrics(Enumerable.Range(0, count).Select(i => i % 7 == 0 ? 110d : 52d).ToArray(), 2);
    scene.UpdatePlaybackSample(count * 3 * 0.75 + 1, false, LyricsPositionUpdateKind.TrackChanged, 0, 900);
    var method = typeof(LyricsSceneController).GetMethod("GetVisibleRange");
    var select = method is null
        ? (Func<double, double, (int Start, int End)> )((_, _) => (0, scene.LineCount))
        : method.CreateDelegate<Func<double, double, (int Start, int End)>>(scene);
    results.Add(Measure($"visible-frame/{count}", () =>
    {
        var range = select(900, 32);
        var sum = 0d;
        for (var i = range.Start; i < range.End; i++)
        {
            var bounds = scene.GetLineBounds(i);
            var center = 450 + bounds.Center - scene.ScrollOffset;
            var state = scene.GetLineVisualState(i);
            var halfHeight = bounds.Height * state.Scale / 2 + 32;
            if (center + halfHeight >= 0 && center - halfHeight <= 900)
                sum += center + state.Opacity + state.KaraokeProgress;
        }
        return sum;
    }));
    results.Add(Measure($"hit-test/{count}", () => scene.HitTest(450, 900)));
}
foreach (var count in new[] { 16, 128, 4_096 })
{
    var scene = new LyricsSceneController();
    var segments = Enumerable.Range(0, count).Select(i => new LyricSegmentModel(i, i + 0.9, " timed lyric segment ")).ToArray();
    scene.SetLyrics([new LyricLineModel(0, "", "Timed lyrics", segments)], 1);
    scene.UpdatePlaybackSample(count * 0.75 + 0.5, false, LyricsPositionUpdateKind.TrackChanged, 0, 900);
    results.Add(Measure($"karaoke-progress/{count}", () => scene.GetLineVisualState(0).KaraokeProgress));
}
var report = new
{
    Framework = RuntimeInformation.FrameworkDescription,
    OS = RuntimeInformation.OSDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    ProcessorCount = Environment.ProcessorCount,
    Timestamp = DateTimeOffset.Now,
    Configuration = "Release; tiered compilation disabled; 100ms warmup + 7 samples of >=50ms; median; no rendering/network",
    IndexedRange = typeof(LyricsSceneController).GetMethod("GetVisibleRange") is not null,
    Results = results
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
File.WriteAllText(output, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Saved {output}");

static Measurement Measure(string name, Func<double> operation)
{
    var checksum = operation();
    var warmup = Stopwatch.StartNew();
    while (warmup.ElapsedMilliseconds < 100) GC.KeepAlive(operation());
    var timings = new List<double>();
    var allocations = new List<double>();
    for (var sample = 0; sample < 7; sample++)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        var iterations = 0;
        double sum = 0;
        do
        {
            for (var i = 0; i < 64; i++) sum += operation();
            iterations += 64;
        } while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 50);
        var elapsed = Stopwatch.GetElapsedTime(start);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(sum);
        timings.Add(elapsed.TotalNanoseconds / iterations);
        allocations.Add(allocated / (double)iterations);
    }
    timings.Sort();
    allocations.Sort();
    var result = new Measurement(name, timings[3], allocations[3], checksum);
    Console.WriteLine($"{name,-26} {result.Nanoseconds,12:F1} ns/op  {result.AllocatedBytes,10:F1} B/op  checksum={checksum:F6}");
    return result;
}

internal sealed record Measurement(string Name, double Nanoseconds, double AllocatedBytes, double Checksum);
