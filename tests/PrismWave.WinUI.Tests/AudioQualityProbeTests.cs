using System.Buffers.Binary;
using System.Text;
using PrismWave_WinUI.Infrastructure.Audio;
using PrismWave_WinUI.Infrastructure.Persistence;
using PrismWave_WinUI.Models;
using PrismWave_WinUI.Services.Contracts;
using PrismWave_WinUI.Services.Implementations;
using PrismWave_WinUI.ViewModels.Player;
using Xunit;

namespace PrismWave_WinUI.Tests;

public sealed class AudioQualityProbeTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        $"PrismWave.AudioQualityTests.{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void Classifier_AccuratelyCategorizesAllTiersAndLocalization()
    {
        // 1. Dolby Atmos (zh-CN / zh-TW / en-US)
        var atmosStream = new AudioStreamQualityInfo(
            CodecName: "eac3",
            CodecDescription: "ATSC A/52B (AC-3, E-AC-3) (Dolby Digital Plus + Dolby Atmos)",
            BitrateKbps: 768,
            SampleRateHz: 48000,
            BitDepth: 0,
            Channels: 6,
            ChannelLayout: "5.1(side)",
            IsDolbyAtmos: true,
            IsLossless: false,
            IsDsd: false);
        var atmosZh = AudioQualityClassifier.Classify(atmosStream, null, "zh-CN");
        var atmosEn = AudioQualityClassifier.Classify(atmosStream, null, "en-US");
        var atmosTw = AudioQualityClassifier.Classify(atmosStream, null, "zh-TW");
        Assert.Equal(AudioQualityTier.DolbyAtmos, atmosZh.Tier);
        Assert.Equal("杜比全景声", atmosZh.BadgeLabel);
        Assert.Equal("Dolby Atmos", atmosEn.BadgeLabel);
        Assert.Equal("杜比全景聲", atmosTw.BadgeLabel);
        Assert.Equal("dolby", atmosZh.IconKind);
        Assert.Equal("Dolby Atmos · 768 kbps", atmosZh.DetailText);

        var atmosNoBitrate = atmosStream with { BitrateKbps = 0 };
        Assert.Equal("Dolby Atmos · 5.1", AudioQualityClassifier.Classify(atmosNoBitrate, null, "zh-CN").DetailText);

        // 2. DSD (FFmpeg dsddec 352.8 kHz => DSD64 / 2.8 MHz)
        var dsdStream = new AudioStreamQualityInfo(
            CodecName: "dsd_lsbf_planar",
            CodecDescription: "DSD (Direct Stream Digital)",
            BitrateKbps: 5645,
            SampleRateHz: 352800,
            BitDepth: 0,
            Channels: 2,
            ChannelLayout: "stereo",
            IsDolbyAtmos: false,
            IsLossless: false,
            IsDsd: true);
        var dsd = AudioQualityClassifier.Classify(dsdStream, null, "zh-CN");
        Assert.Equal(AudioQualityTier.Dsd, dsd.Tier);
        Assert.Equal("DSD", dsd.BadgeLabel);
        Assert.Equal("lossless", dsd.IconKind);
        Assert.Equal("DSD64 / 2.8 MHz · 5645 kbps", dsd.DetailText);

        // 3. Hi-Res Lossless (24-bit / 96 kHz FLAC; never shows format name or WASAPI output mode)
        var hiResStream = new AudioStreamQualityInfo(
            CodecName: "flac",
            CodecDescription: "FLAC (Free Lossless Audio Codec)",
            BitrateKbps: 2845,
            SampleRateHz: 96000,
            BitDepth: 0, // compressed lossless s32 left 0 so TrackModel.BitsPerSample takes precedence
            Channels: 2,
            ChannelLayout: "stereo",
            IsDolbyAtmos: false,
            IsLossless: true,
            IsDsd: false);
        var hiResTrack = CreateTrack("flac-hires.flac", codec: "FLAC", bitrate: 2845, sampleRate: 96000, channels: 2, bitsPerSample: 24);
        var hiRes = AudioQualityClassifier.Classify(hiResStream, hiResTrack, "zh-CN");
        Assert.Equal(AudioQualityTier.HiResLossless, hiRes.Tier);
        Assert.Equal("Hi-Res 无损", hiRes.BadgeLabel);
        Assert.Equal("Hi-Res Lossless", AudioQualityClassifier.Classify(hiResStream, hiResTrack, "en-US").BadgeLabel);
        Assert.Equal("lossless", hiRes.IconKind);
        Assert.Equal("24-bit / 96 kHz · 2845 kbps", hiRes.DetailText);
        Assert.DoesNotContain("FLAC", hiRes.DetailText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("WASAPI", hiRes.DetailText, StringComparison.OrdinalIgnoreCase);

        // 4. CD Lossless (16-bit / 44.1 kHz)
        var cdStream = new AudioStreamQualityInfo(
            CodecName: "flac",
            CodecDescription: "FLAC",
            BitrateKbps: 938,
            SampleRateHz: 44100,
            BitDepth: 16,
            Channels: 2,
            ChannelLayout: "stereo",
            IsDolbyAtmos: false,
            IsLossless: true,
            IsDsd: false);
        var cd = AudioQualityClassifier.Classify(cdStream, null, "zh-CN");
        Assert.Equal(AudioQualityTier.Lossless, cd.Tier);
        Assert.Equal("无损", cd.BadgeLabel);
        Assert.Equal("lossless", cd.IconKind);
        Assert.Equal("16-bit / 44.1 kHz · 938 kbps", cd.DetailText);

        // 5. Non-Atmos Surround (5.1)
        var surroundStream = new AudioStreamQualityInfo(
            CodecName: "ac3",
            CodecDescription: "ATSC A/52A (AC-3)",
            BitrateKbps: 640,
            SampleRateHz: 48000,
            BitDepth: 0,
            Channels: 6,
            ChannelLayout: "5.1(side)",
            IsDolbyAtmos: false,
            IsLossless: false,
            IsDsd: false);
        var surround = AudioQualityClassifier.Classify(surroundStream, null, "zh-CN");
        Assert.Equal(AudioQualityTier.Surround, surround.Tier);
        Assert.Equal("环绕声", surround.BadgeLabel);
        Assert.Equal("5.1 · 48 kHz · 640 kbps", surround.DetailText);

        // 6. High Quality Lossy (MP3 320 / AAC 256 / Opus 192 — never shows fake float32 bit depth!)
        var hqMp3 = AudioQualityClassifier.Classify(
            new AudioStreamQualityInfo("mp3", "MP3", 320, 44100, 32, 2, "stereo", false, false, false),
            null,
            "zh-CN");
        Assert.Equal(AudioQualityTier.HighQuality, hqMp3.Tier);
        Assert.Equal("高品质", hqMp3.BadgeLabel);
        Assert.Equal("standard", hqMp3.IconKind);
        Assert.Equal("44.1 kHz · 320 kbps", hqMp3.DetailText);
        Assert.DoesNotContain("bit", hqMp3.DetailText, StringComparison.OrdinalIgnoreCase);

        var hqAac = AudioQualityClassifier.Classify(
            new AudioStreamQualityInfo("aac", "AAC", 256, 48000, 0, 2, "stereo", false, false, false),
            null,
            "zh-CN");
        Assert.Equal(AudioQualityTier.HighQuality, hqAac.Tier);
        Assert.Equal("48 kHz · 256 kbps", hqAac.DetailText);

        var hqOpus = AudioQualityClassifier.Classify(
            new AudioStreamQualityInfo("opus", "Opus", 192, 48000, 0, 2, "stereo", false, false, false),
            null,
            "zh-CN");
        Assert.Equal(AudioQualityTier.HighQuality, hqOpus.Tier);

        // 7. Standard Lossy (64 kbps MP3, 128 kbps AAC)
        var stdMp3 = AudioQualityClassifier.Classify(
            new AudioStreamQualityInfo("mp3", "MP3", 64, 44100, 0, 2, "stereo", false, false, false),
            null,
            "zh-CN");
        Assert.Equal(AudioQualityTier.Standard, stdMp3.Tier);
        Assert.Equal("标准", stdMp3.BadgeLabel);
        Assert.Equal("44.1 kHz · 64 kbps", stdMp3.DetailText);

        // 8. Transcoded stream guard: Navidrome FLAC track transcoded to 128 kbps MP3 must NOT show Lossless/24-bit!
        var transcodedMp3Stream = new AudioStreamQualityInfo("mp3", "MP3", 128, 44100, 0, 2, "stereo", false, false, false);
        var transcoded = AudioQualityClassifier.Classify(transcodedMp3Stream, hiResTrack, "zh-CN");
        Assert.Equal(AudioQualityTier.Standard, transcoded.Tier);
        Assert.Equal("44.1 kHz · 128 kbps", transcoded.DetailText);

        // 9. Empty / no usable info -> None (UI hides badge)
        var none = AudioQualityClassifier.Classify(null, CreateTrack("unknown-track", codec: null, bitrate: 0, sampleRate: 0, channels: 0, bitsPerSample: 0), "zh-CN");
        Assert.Equal(AudioQualityTier.None, none.Tier);
        Assert.False(none.HasBadge);
    }

    [Fact]
    public async Task PlaybackViewModel_ExposesAudioQualityAndDynamicVolumeGlyph()
    {
        var settings = new InMemorySettingsService(CreateDefaultSettings("zh-CN"));
        var playback = new StubPlaybackService();
        var vm = new PlaybackViewModel(
            playback,
            new EmptyLyricsService(),
            coverService: null,
            libraryService: null,
            settingsService: settings,
            dispatcher: new ImmediateDispatcher());

        Assert.False(vm.HasAudioQualityBadge);
        Assert.Equal(string.Empty, vm.AudioQualityBadgeLabel);
        Assert.Equal(string.Empty, vm.AudioQualityDetailText);

        // Volume glyphs across all 4 ranges
        playback.SetVolumeDirect(0.0);
        Assert.Equal("\uE74F", vm.VolumeGlyph);
        playback.SetVolumeDirect(0.25);
        Assert.Equal("\uE993", vm.VolumeGlyph);
        playback.SetVolumeDirect(0.55);
        Assert.Equal("\uE994", vm.VolumeGlyph);
        playback.SetVolumeDirect(0.85);
        Assert.Equal("\uE995", vm.VolumeGlyph);

        // Playing a Hi-Res track updates all 4 quality properties
        var track = CreateTrack("song.flac", codec: "FLAC", bitrate: 2800, sampleRate: 96000, channels: 2, bitsPerSample: 24);
        playback.SetTrackAndQuality(track, new AudioStreamQualityInfo(
            "flac", "FLAC", 2845, 96000, 0, 2, "stereo", false, true, false));

        Assert.True(vm.HasAudioQualityBadge);
        Assert.Equal("Hi-Res 无损", vm.AudioQualityBadgeLabel);
        Assert.Equal("24-bit / 96 kHz · 2845 kbps", vm.AudioQualityDetailText);
        Assert.Equal("lossless", vm.AudioQualityIconKind);

        // Switching display language updates badge label dynamically
        await settings.SaveAsync(settings.Current with { Language = "en-US" });
        Assert.Equal("Hi-Res Lossless", vm.AudioQualityBadgeLabel);

        // Stopping clears the badge cleanly
        playback.SetTrackAndQuality(null, null);
        Assert.False(vm.HasAudioQualityBadge);
        Assert.Equal(string.Empty, vm.AudioQualityBadgeLabel);
        Assert.Equal(string.Empty, vm.AudioQualityDetailText);
        Assert.Equal(string.Empty, vm.AudioQualityIconKind);
    }

    [Fact]
    public async Task RealLibmpv_ReadAudioQuality_AccuratelyProbesHiResWavCdWavAndLossyMp3()
    {
        var libmpvPath = FindRepoLibmpv();
        Assert.True(File.Exists(libmpvPath), $"Expected repo libmpv-2.dll at {libmpvPath}");
        Directory.CreateDirectory(_tempRoot);

        // 1. Create real 24-bit / 96 kHz stereo PCM WAV + 16-bit / 44.1 kHz stereo PCM WAV
        var hiResWavPath = Path.Combine(_tempRoot, "hires-24-96.wav");
        var cdWavPath = Path.Combine(_tempRoot, "cd-16-441.wav");
        await File.WriteAllBytesAsync(hiResWavPath, GeneratePcmWav(durationSeconds: 3.0, sampleRate: 96000, channels: 2, bitsPerSample: 24));
        await File.WriteAllBytesAsync(cdWavPath, GeneratePcmWav(durationSeconds: 3.0, sampleRate: 44100, channels: 2, bitsPerSample: 16));

        // Verify LocalMusicScanner captures BitsPerSample = 24 from the real 24-bit WAV
        var scanner = new LocalMusicScanner();
        var scanResult = await scanner.ScanAsync([_tempRoot], new Dictionary<string, string>(), progress: null, CancellationToken.None);
        var scannedHiRes = scanResult.Tracks.Single(t => t.Path.Equals(hiResWavPath, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(24, scannedHiRes.BitsPerSample);
        Assert.Equal(96000, scannedHiRes.SampleRateHz);

        using var engine = new MpvPlaybackEngine(
            AudioOutputPolicy.BuildFallbackChain(AudioOutputPolicy.WasapiSharedId)[0],
            "auto");

        // Probe 1: 24-bit / 96 kHz Hi-Res Lossless WAV (muted volume 0)
        var hiResInfo = await LoadAndProbeAsync(engine, scannedHiRes);
        Assert.NotNull(hiResInfo);
        Assert.True(hiResInfo!.IsLossless);
        Assert.False(hiResInfo.IsDsd);
        Assert.Equal(96000, hiResInfo.SampleRateHz);
        Assert.Equal(24, hiResInfo.BitDepth);
        Assert.Equal(2, hiResInfo.Channels);
        Assert.InRange(hiResInfo.BitrateKbps, 4500, 4700); // 96000 * 2 * 24 / 1000 = 4608 kbps

        var hiResDisplay = AudioQualityClassifier.Classify(hiResInfo, scannedHiRes, "zh-CN");
        Assert.Equal(AudioQualityTier.HiResLossless, hiResDisplay.Tier);
        Assert.Equal("Hi-Res 无损", hiResDisplay.BadgeLabel);
        Assert.Contains("24-bit / 96 kHz", hiResDisplay.DetailText, StringComparison.Ordinal);
        Assert.Contains("kbps", hiResDisplay.DetailText, StringComparison.Ordinal);

        // Probe 2: 16-bit / 44.1 kHz Lossless WAV (muted volume 0)
        var scannedCd = scanResult.Tracks.Single(t => t.Path.Equals(cdWavPath, StringComparison.OrdinalIgnoreCase));
        var cdInfo = await LoadAndProbeAsync(engine, scannedCd);
        Assert.NotNull(cdInfo);
        Assert.True(cdInfo!.IsLossless);
        Assert.Equal(44100, cdInfo.SampleRateHz);
        Assert.Equal(16, cdInfo.BitDepth);
        Assert.InRange(cdInfo.BitrateKbps, 1380, 1440); // 1411 kbps

        var cdDisplay = AudioQualityClassifier.Classify(cdInfo, scannedCd, "zh-CN");
        Assert.Equal(AudioQualityTier.Lossless, cdDisplay.Tier);
        Assert.Equal("无损", cdDisplay.BadgeLabel);
        Assert.Contains("16-bit / 44.1 kHz", cdDisplay.DetailText, StringComparison.Ordinal);

        // Probe 3: Real 64 kbps lossy MP3 (from local-navidrome lab if present) -> Standard, BitDepth == 0, never Lossless/32-bit
        var repoRoot = FindRepoRoot();
        var mp3Path = repoRoot is null
            ? null
            : Path.Combine(repoRoot, ".tmp", "local-navidrome", "music", "周杰伦 - 晴天.mp3");
        if (mp3Path is not null && File.Exists(mp3Path))
        {
            var mp3Track = CreateTrack(mp3Path, codec: null, bitrate: 0, sampleRate: 0, channels: 0, bitsPerSample: 0);
            var mp3Info = await LoadAndProbeAsync(engine, mp3Track);
            Assert.NotNull(mp3Info);
            Assert.False(mp3Info!.IsLossless);
            Assert.Equal(0, mp3Info.BitDepth);
            Assert.Equal(44100, mp3Info.SampleRateHz);
            Assert.InRange(mp3Info.BitrateKbps, 48, 80);

            var mp3Display = AudioQualityClassifier.Classify(mp3Info, null, "zh-CN");
            Assert.Equal(AudioQualityTier.Standard, mp3Display.Tier);
            Assert.Equal("标准", mp3Display.BadgeLabel);
            Assert.Contains("44.1 kHz", mp3Display.DetailText, StringComparison.Ordinal);
            Assert.Contains("kbps", mp3Display.DetailText, StringComparison.Ordinal);
            Assert.DoesNotContain("bit", mp3Display.DetailText, StringComparison.OrdinalIgnoreCase);
        }

        // Stopping resets ReadAudioQuality back to null
        engine.Stop();
        Assert.Null(engine.ReadAudioQuality());
    }

    private static async Task<AudioStreamQualityInfo?> LoadAndProbeAsync(MpvPlaybackEngine engine, TrackModel track)
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStarted(object? _, PlaybackLoadEventArgs __) => started.TrySetResult(true);
        void OnFailed(object? _, PlaybackFailedEventArgs e) => started.TrySetException(new InvalidOperationException(e.Message));

        engine.PlaybackStarted += OnStarted;
        engine.PlaybackFailed += OnFailed;
        try
        {
            Assert.True(engine.Load(track, volume: 0.0, autoplay: true, out var error), error ?? "mpv load failed");
            var winner = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(8)));
            Assert.Same(started.Task, winner);
            await started.Task;

            AudioStreamQualityInfo? info = null;
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < deadline)
            {
                info = engine.ReadAudioQuality();
                if (info is { SampleRateHz: > 0, BitrateKbps: > 0 })
                {
                    return info;
                }

                await Task.Delay(50);
            }

            return info;
        }
        finally
        {
            engine.PlaybackStarted -= OnStarted;
            engine.PlaybackFailed -= OnFailed;
        }
    }

    private static byte[] GeneratePcmWav(double durationSeconds, int sampleRate, int channels, int bitsPerSample)
    {
        var bytesPerSample = bitsPerSample / 8;
        var frameCount = (int)(sampleRate * durationSeconds);
        var dataBytes = frameCount * channels * bytesPerSample;
        var buffer = new byte[44 + dataBytes];

        Encoding.ASCII.GetBytes("RIFF").CopyTo(buffer, 0);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(buffer, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(buffer, 12);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22, 2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28, 4), sampleRate * channels * bytesPerSample);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32, 2), (short)(channels * bytesPerSample));
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34, 2), (short)bitsPerSample);
        Encoding.ASCII.GetBytes("data").CopyTo(buffer, 36);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40, 4), dataBytes);

        // Low-amplitude 440 Hz sine wave
        var offset = 44;
        for (var i = 0; i < frameCount; i++)
        {
            var sample = Math.Sin(2.0 * Math.PI * 440.0 * i / sampleRate) * 0.15;
            for (var ch = 0; ch < channels; ch++)
            {
                if (bitsPerSample == 16)
                {
                    var val = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
                    BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(offset, 2), val);
                    offset += 2;
                }
                else if (bitsPerSample == 24)
                {
                    var val = (int)Math.Clamp(sample * 8_388_607d, -8_388_608d, 8_388_607d);
                    buffer[offset] = (byte)(val & 0xFF);
                    buffer[offset + 1] = (byte)((val >> 8) & 0xFF);
                    buffer[offset + 2] = (byte)((val >> 16) & 0xFF);
                    offset += 3;
                }
            }
        }

        return buffer;
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "PrismWave.Core", "PrismWave.Core.csproj")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static string FindRepoLibmpv()
    {
        var root = FindRepoRoot();
        return root is null
            ? "libmpv-2.dll"
            : Path.Combine(root, "native", "libmpv-winui", "libmpv-2.dll");
    }

    private static TrackModel CreateTrack(
        string path,
        string? codec,
        int bitrate,
        int sampleRate,
        int channels,
        int bitsPerSample) => new(
            Id: $"track:{Path.GetFileName(path)}",
            Path: path,
            Title: Path.GetFileNameWithoutExtension(path),
            Artist: "Test Artist",
            Album: "Test Album",
            Duration: "03:00",
            CoverPath: null,
            DurationSeconds: 180,
            BitrateKbps: bitrate,
            SampleRateHz: sampleRate,
            Channels: channels,
            Codec: codec,
            BitsPerSample: bitsPerSample);

    private static SettingsSnapshot CreateDefaultSettings(string language) => new(
        language,
        false,
        true,
        AudioOutputPolicy.WasapiSharedId,
        "auto",
        true,
        220,
        [],
        [],
        [],
        [],
        [],
        [],
        new FlutterPreferencesMigrationResult("", false, 0, DateTimeOffset.MinValue, new Dictionary<string, object?>()));

    private sealed class InMemorySettingsService(SettingsSnapshot initial) : ISettingsService
    {
        public SettingsSnapshot Current { get; private set; } = initial;
        public event EventHandler? SettingsChanged;

        public Task SaveAsync(SettingsSnapshot snapshot)
        {
            Current = snapshot;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }
    }

    private sealed class StubPlaybackService : IPlaybackService
    {
        public TrackModel? CurrentTrack { get; private set; }
        public AudioStreamQualityInfo? CurrentAudioQuality { get; private set; }
        public IReadOnlyList<TrackModel> Queue => CurrentTrack is null ? [] : [CurrentTrack];
        public PlaybackMode Mode => PlaybackMode.Loop;
        public PlaybackStatus Status => CurrentTrack is null ? PlaybackStatus.Idle : PlaybackStatus.Playing;
        public double Volume { get; private set; } = 0.8;
        public double PositionSeconds => 0;
        public double DurationSeconds => CurrentTrack?.DurationSeconds ?? 0;
        public bool IsLoading => false;
        public bool IsPlaying => CurrentTrack is not null;
        public string? Error => null;
        public event EventHandler? StateChanged;

        public void SetTrackAndQuality(TrackModel? track, AudioStreamQualityInfo? quality)
        {
            CurrentTrack = track;
            CurrentAudioQuality = quality;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetVolumeDirect(double volume)
        {
            Volume = volume;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Play(TrackModel track, IReadOnlyList<TrackModel>? queue = null) => SetTrackAndQuality(track, CurrentAudioQuality);
        public void Stop() => SetTrackAndQuality(null, null);
        public void TogglePlayPause() { }
        public void Next() { }
        public void Previous() { }
        public void CycleMode() { }
        public void SetVolume(double volume) => SetVolumeDirect(volume);
        public void Seek(double seconds) { }
        public void PlayFromQueue(TrackModel track) { }
        public void ReorderQueue(IReadOnlyList<TrackModel> tracks) { }
        public void RemoveFromQueue(TrackModel track) { }
        public void ClearQueue() => Stop();
    }

    private sealed class EmptyLyricsService : ILyricsService
    {
        public Task<IReadOnlyList<LyricLineModel>> LoadLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricLineModel>>([]);
        public Task<LyricsDocumentModel> LoadLyricsDocumentAsync(TrackModel track, string? sourceOverride = null, bool forceOnline = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public Task<IReadOnlyList<LyricsSearchResultModel>> SearchOnlineLyricsAsync(TrackModel track, string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LyricsSearchResultModel>>([]);
        public Task<LyricsDocumentModel> LoadSearchResultAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public Task<LyricsDocumentModel> ApplyOnlineLyricsAsync(TrackModel track, LyricsSearchResultModel result, CancellationToken cancellationToken = default) =>
            Task.FromResult(LyricsDocumentModel.Empty());
        public Task ResetManualLyricsAsync(TrackModel track, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public string GetPreferredSource(TrackModel track) => "local";
        public double GetOffsetSeconds(TrackModel track) => 0;
        public Task SetPreferredSourceAsync(TrackModel track, string source) => Task.CompletedTask;
        public Task SetOffsetSecondsAsync(TrackModel track, double offsetSeconds) => Task.CompletedTask;
    }

    private sealed class ImmediateDispatcher : IUiDispatcher, IUiDispatcherTimer
    {
        public bool HasThreadAccess => true;
        public void Enqueue(Action action) => action();
        public IUiDispatcherTimer CreateTimer(TimeSpan interval) => this;
        public event EventHandler? Tick { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }
}
