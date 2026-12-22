using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PrismWave_WinUI.Infrastructure;
using PrismWave_WinUI.Models;

namespace PrismWave_WinUI.Infrastructure.Audio;

public sealed class MpvPlaybackEngine : IPlaybackEngine
{
    private const string LibraryName = "libmpv-2.dll";
    internal static string LibraryPath { get; } = Path.Combine(AppContext.BaseDirectory, "Native", LibraryName);

    // P/Invoke caches entry points across engine instances, so keep this handle for the process lifetime.
    private static readonly Lazy<IntPtr> PlaybackLibrary = new(() =>
    {
        var library = NativeLibrary.Load(LibraryPath);
        StartupLog.Write($"mpv library loaded: {LibraryPath}");
        return library;
    });

    static MpvPlaybackEngine()
    {
        // Older installations can have a different libmpv beside the executable.
        NativeLibrary.SetDllImportResolver(typeof(MpvPlaybackEngine).Assembly,
            static (name, _, _) => name == LibraryName ? PlaybackLibrary.Value : IntPtr.Zero);
    }

    private const int MpvFormatFlag = 3;
    private const int MpvFormatInt64 = 4;
    private const int MpvFormatDouble = 5;
    private const int MpvEventShutdown = 1;
    private const int MpvEventEndFileId = 7;
    private const int MpvEventFileLoadedId = 8;
    private const int MpvEventPlaybackRestartId = 21;
    private const int MpvEventPropertyChangeId = 22;
    private const ulong DevicesChanged = 1;
    private const ulong OutputChanged = 2;
    private const int MpvEndFileReasonEof = 0;
    private const int MpvEndFileReasonStop = 2;

    private readonly object _gate = new();
    private readonly object _eventReadGate = new();
    private readonly object _loadContextGate = new();
    private readonly Queue<EngineLoadContext> _pendingLoadContexts = new();
    private readonly Thread _eventThread;
    private IntPtr _handle;
    private volatile bool _disposed;
    private volatile bool _loaded;
    private volatile bool _silentOutput;
    private volatile bool _hasPhysicalOutput;
    private long _nextOutputRetry;
    public bool IsUsingSilentOutput => _silentOutput;
    public bool HasPhysicalOutput => _hasPhysicalOutput;
    private int _suppressedStopEvents;
    private long _nextInternalLoadSequence;
    private long _latestLoadSequence;
    private EngineLoadContext? _openedLoadContext;

    private readonly Equalizer? _equalizer;

    public MpvPlaybackEngine(AudioOutputRoute route, string outputDevice, Equalizer? equalizer = null)
    {
        _handle = mpv_create();
        if (_handle == IntPtr.Zero)
        {
            throw new InvalidOperationException("mpv_create failed.");
        }

        SetOption("terminal", "no");
        SetOption("sub-auto", "no");
        SetOption("cover-art-auto", "no");
        SetOption("audio-display", "no");
        SetOption("video", "no");
        SetOption("force-window", "no");
        // Audio-only playback: avoid video-sized default demuxer buffers (150+50 MiB) and verbose log formatting.
        SetOption("msg-level", "all=warn");
        SetOption("cache-secs", "12");
        SetOption("demuxer-max-bytes", "24MiB");
        SetOption("demuxer-max-back-bytes", "8MiB");
        SetOption("ad-lavc-threads", "2");
        SetOption("cache-on-disk", "no");
        SetOption("network-timeout", "20");
        SetOption("audio-client-name", "PrismWave");
        // mpv's timed null sink keeps the decoder, media clock and EOF active.
        // It is selected only if opening the requested real output failed.
        SetOption("audio-fallback-to-null", "yes");
        ApplyOutputOptions(route, outputDevice);

        var initializeResult = mpv_initialize(_handle);
        if (initializeResult < 0)
        {
            throw new InvalidOperationException($"mpv_initialize failed: {ErrorString(initializeResult)}");
        }

        mpv_observe_property(_handle, DevicesChanged, "audio-device-list", 0);
        mpv_observe_property(_handle, OutputChanged, "current-ao", 0);
        _eventThread = new Thread(EventLoop)
        {
            IsBackground = true,
            Name = "PrismWave mpv event loop"
        };
        _eventThread.Start();
        _equalizer = equalizer;
        if (_equalizer is not null)
        {
            _equalizer.FilterChanged += SetEqualizer;
            if (_equalizer.Filter is { Length: > 0 } filter) SetEqualizer(filter);
        }
    }

    private bool _meterEnabled;
    internal void SetHitsMeter(bool enabled)
    {
        if (_meterEnabled == enabled) return;
        _meterEnabled = enabled;
        SetEqualizer(_equalizer?.Filter ?? "");
    }

    internal double ReadHitsLevel()
    {
        if (!_meterEnabled || _disposed || !_loaded) return 0;
        var value = ReadProperty("af-metadata/hits/by-key/lavfi.astats.Overall.RMS_level");
        return double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var db) && double.IsFinite(db)
            ? Math.Clamp((db + 46) / 39, 0, 1) : 0;
    }

    private void SetEqualizer(string filter)
    {
        const string meter = "@hits:lavfi=[astats=metadata=1:reset=1:measure_perchannel=none:measure_overall=RMS_level]";
        var chain = !_meterEnabled ? filter : filter.Length == 0 ? meter : filter + "," + meter;
        var result = Command("set", "af", chain);
        if (result < 0 && _meterEnabled)
        {
            _meterEnabled = false;
            result = Command("set", "af", filter);
        }
        if (result < 0) StartupLog.Write($"mpv equalizer failed: {ErrorString(result)}");
    }

    public double PositionSeconds => GetDouble("time-pos");
    public double DurationSeconds => GetDouble("duration");
    public bool IsPlaying => _loaded && !GetFlag("pause");
    public string? Error { get; private set; }
    public event EventHandler<PlaybackLoadEventArgs>? PlaybackEnded;
    public event EventHandler<PlaybackLoadEventArgs>? PlaybackStarted;
    public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailed;
    public event EventHandler? StateChanged;

    public bool Load(TrackModel track, double volume, bool autoplay, out string? error)
    {
        var loadSequence = Interlocked.Decrement(ref _nextInternalLoadSequence);
        return Load(
            track,
            volume,
            autoplay,
            loadSequence,
            OnlinePlaybackCandidateKey.Create(track),
            out error);
    }

    public bool Load(
        TrackModel track,
        double volume,
        bool autoplay,
        long loadSequence,
        string sourceKey,
        out string? error)
    {
        error = null;
        Error = null;
        if (!TryResolveSource(track, out var source, out error))
        {
            Error = error;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        EngineLoadContext? loadContext = null;
        try
        {
            ApplyHeaders(track);
            SetVolume(volume);
            SetFlag("pause", !autoplay);
            Interlocked.Increment(ref _suppressedStopEvents);
            loadContext = RegisterPendingLoad(loadSequence, sourceKey);
            // Per-file option: start at the live position without first buffering
            // the intro. Never carry the offset into the restored library queue.
            var result = track.LiveStartSeconds > 0 && double.IsFinite(track.LiveStartSeconds)
                ? Command("loadfile", source, "replace", "-1",
                    FormattableString.Invariant($"start={track.LiveStartSeconds:F3}"))
                : Command("loadfile", source, "replace");
            if (result < 0)
            {
                loadContext.Cancelled = true;
                error = ErrorString(result);
                Error = error;
                StateChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }

            _loaded = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception exception)
        {
            if (loadContext is not null)
            {
                loadContext.Cancelled = true;
            }

            error = exception.Message;
            Error = error;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }
    }

    public void Play()
    {
        SetFlag("pause", false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        SetFlag("pause", true);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        Interlocked.Increment(ref _suppressedStopEvents);
        Command("stop");
        _loaded = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Seek(double seconds)
    {
        Command("seek", Math.Max(0, seconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "absolute");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetVolume(double volume)
    {
        SetDouble("volume", Math.Clamp(volume, 0, 1) * 100d);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public AudioStreamQualityInfo? ReadAudioQuality()
    {
        if (_disposed || !_loaded)
        {
            return null;
        }

        try
        {
            lock (_gate)
            {
                if (_disposed || !_loaded || _handle == IntPtr.Zero)
                {
                    return null;
                }

                var codecName = NormalizeQualityText(ReadPropertyLocked("audio-codec-name"));
                var codecDescription = NormalizeQualityText(ReadPropertyLocked("audio-codec"));
                var sampleFormat = NormalizeQualityText(ReadPropertyLocked("audio-params/format"));

                var sampleRateHz = ReadPositiveIntLocked("audio-params/samplerate");
                if (sampleRateHz <= 0)
                {
                    sampleRateHz = ReadPositiveIntLocked("audio-out-params/samplerate");
                }

                var channels = ReadPositiveIntLocked("audio-params/channel-count");
                if (channels <= 0)
                {
                    channels = ReadPositiveIntLocked("audio-out-params/channel-count");
                }

                var channelLayout = NormalizeQualityText(ReadPropertyLocked("audio-params/hr-channels"))
                    ?? NormalizeQualityText(ReadPropertyLocked("audio-params/channels"))
                    ?? NormalizeQualityText(ReadPropertyLocked("audio-out-params/hr-channels"));

                var bitrateKbps = ConvertBitsPerSecondToKbps(GetDoubleLocked("audio-bitrate"));
                string? codecProfile = null;
                var isDolbyCapable = AudioQualityClassifier.IsDolbyCapableCodec(codecName, codecDescription);

                if (isDolbyCapable)
                {
                    codecProfile = NormalizeQualityText(ReadPropertyLocked("current-tracks/audio/codec-profile"));
                }

                if (bitrateKbps <= 0)
                {
                    bitrateKbps = ConvertBitsPerSecondToKbps(GetDoubleLocked("current-tracks/audio/demux-bitrate"));
                }

                if (bitrateKbps <= 0 || codecName is null || (isDolbyCapable && codecProfile is null))
                {
                    TryFillFromTrackListLocked(
                        ref codecName,
                        ref codecDescription,
                        ref codecProfile,
                        ref bitrateKbps,
                        ref sampleRateHz,
                        ref channels,
                        ref channelLayout);
                }

                if (codecName is null
                    && codecDescription is null
                    && sampleRateHz <= 0
                    && bitrateKbps <= 0
                    && channels <= 0)
                {
                    return null;
                }

                if (codecProfile is not null
                    && (codecDescription is null
                        || !codecDescription.Contains(codecProfile, StringComparison.OrdinalIgnoreCase)))
                {
                    codecDescription = codecDescription is null
                        ? codecProfile
                        : $"{codecDescription} ({codecProfile})";
                }

                var isDsd = AudioQualityClassifier.IsDsdCodec(codecName, codecDescription);
                var isDolbyAtmos = AudioQualityClassifier.IsDolbyAtmosStream(
                    codecName,
                    codecDescription,
                    channelLayout,
                    codecProfile);
                var isLossless = !isDsd && AudioQualityClassifier.IsLosslessCodec(codecName, codecDescription);
                var bitDepth = ResolveDecodedBitDepth(codecName, codecDescription, sampleFormat, isLossless, isDsd);

                if (bitrateKbps <= 0
                    && !isDsd
                    && sampleRateHz > 0
                    && channels > 0
                    && bitDepth > 0
                    && AudioQualityClassifier.IsUncompressedPcmCodec(codecName, codecDescription))
                {
                    var computedBps = (double)sampleRateHz * channels * bitDepth;
                    bitrateKbps = ConvertBitsPerSecondToKbps(computedBps);
                }

                return new AudioStreamQualityInfo(
                    CodecName: codecName,
                    CodecDescription: codecDescription,
                    BitrateKbps: bitrateKbps,
                    SampleRateHz: sampleRateHz,
                    BitDepth: bitDepth,
                    Channels: channels,
                    ChannelLayout: channelLayout,
                    IsDolbyAtmos: isDolbyAtmos,
                    IsLossless: isLossless,
                    IsDsd: isDsd);
            }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        IntPtr handle;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _loaded = false;
            handle = _handle;
            mpv_wakeup(handle);
            // Wait only for the native event copy, never for a managed callback
            // (a callback can itself replace this engine).
            lock (_eventReadGate) _handle = IntPtr.Zero;
        }
        if (_equalizer is not null) _equalizer.FilterChanged -= SetEqualizer;
        mpv_terminate_destroy(handle);
    }

    private void EventLoop()
    {
        while (!_disposed)
        {
            try
            {
                int eventId;
                ulong replyUserData;
                MpvEventEndFile? endFile = null;
                lock (_eventReadGate)
                {
                    if (_disposed) return;
                    var eventPointer = mpv_wait_event(_handle, 0.25);
                    if (_disposed) return;
                    if (eventPointer == IntPtr.Zero) continue;
                    // Both the event and its payload belong to the mpv handle.
                    var evt = Marshal.PtrToStructure<MpvEvent>(eventPointer);
                    eventId = evt.EventId;
                    replyUserData = evt.ReplyUserData;
                    if (eventId == MpvEventEndFileId && evt.Data != IntPtr.Zero)
                        endFile = Marshal.PtrToStructure<MpvEventEndFile>(evt.Data);
                }
                if (_disposed || eventId == MpvEventShutdown) return;
                HandleEvent(eventId, replyUserData, endFile);
                if (_disposed) return;
                // An occupied endpoint can become available without a hotplug.
                if (_silentOutput && _hasPhysicalOutput && _loaded && Environment.TickCount64 >= _nextOutputRetry)
                    RetryAudioOutput();
                // Avoid waking the UI thread every 250ms on MPV_EVENT_NONE timeouts.
                if (eventId != 0)
                    StateChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                StartupLog.Write($"mpv event loop error: {exception}");
            }
        }
    }

    private void HandleEvent(int eventId, ulong replyUserData, MpvEventEndFile? payload)
    {
        if (eventId == MpvEventPropertyChangeId)
        {
            UpdateOutputState(replyUserData == DevicesChanged);
            return;
        }

        if (eventId == MpvEventEndFileId)
        {
            if (payload is { } endFile)
            {
                if (endFile.Reason == MpvEndFileReasonStop && TryConsumeSuppressedStop())
                {
                    DiscardStoppedLoadContext();
                    return;
                }

                var completedContext = TakeCompletedLoadContext();
                var isLatest = completedContext is not null
                    && completedContext.LoadSequence == Volatile.Read(ref _latestLoadSequence);
                if (isLatest)
                {
                    _loaded = false;
                }

                if (endFile.Reason == MpvEndFileReasonEof)
                {
                    if (isLatest)
                    {
                        Error = null;
                        PlaybackEnded?.Invoke(this, new PlaybackLoadEventArgs(
                            completedContext!.LoadSequence, completedContext.SourceKey));
                    }
                }
                else if (endFile.Error < 0 && completedContext is not null)
                {
                    var failure = ErrorString(endFile.Error);
                    if (isLatest)
                    {
                        Error = failure;
                    }

                    StartupLog.Write($"mpv playback ended with error: {failure}");
                    PlaybackFailed?.Invoke(
                        this,
                        new PlaybackFailedEventArgs(
                            failure,
                            completedContext.LoadSequence,
                            completedContext.SourceKey));
                }
            }
            else
            {
                _loaded = false;
            }
        }

        if (eventId == MpvEventFileLoadedId)
        {
            var openedContext = TakeOpenedLoadContext();
            if (openedContext is not null
                && openedContext.LoadSequence == Volatile.Read(ref _latestLoadSequence))
            {
                _loaded = false;
                Error = null;
            }
        }

        if (eventId == MpvEventPlaybackRestartId)
        {
            UpdateOutputState(devicesChanged: false);
            var startedContext = TakePlaybackStartedContext();
            if (startedContext is not null)
            {
                if (startedContext.LoadSequence == Volatile.Read(ref _latestLoadSequence))
                {
                    _loaded = true;
                    Error = null;
                }

                PlaybackStarted?.Invoke(
                    this,
                    new PlaybackLoadEventArgs(
                        startedContext.LoadSequence,
                        startedContext.SourceKey));
            }
        }
    }

    private void UpdateOutputState(bool devicesChanged)
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) return;
            var silent = ReadProperty("current-ao") == "null";
            if (silent && !_silentOutput) _nextOutputRetry = Environment.TickCount64 + 8000;
            _silentOutput = silent;
            if (devicesChanged)
            {
                _hasPhysicalOutput = HasWindowsOutput(ReadProperty("audio-device-list"));
                if (_silentOutput && _hasPhysicalOutput) RetryAudioOutput();
            }
        }
    }

    private void RetryAudioOutput()
    {
        // Reopen just the output, not the media. Do not interrupt an audible
        // stream or change pause, EQ or device settings.
        _nextOutputRetry = Environment.TickCount64 + 8000;
        var result = Command("ao-reload");
        if (result < 0) StartupLog.Write($"mpv output reload failed: {ErrorString(result)}");
    }

    internal static bool HasWindowsOutput(string? devices)
    {
        if (string.IsNullOrEmpty(devices)) return false;
        try
        {
            using var json = JsonDocument.Parse(devices);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var entry in json.RootElement.EnumerateArray())
                if (entry.ValueKind == JsonValueKind.Object &&
                    entry.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                    name.GetString()?.StartsWith("wasapi/", StringComparison.OrdinalIgnoreCase) == true)
                    return true;
        }
        catch (JsonException) { }
        return false;
    }

    private string? ReadProperty(string property)
    {
        lock (_gate)
        {
            return ReadPropertyLocked(property);
        }
    }

    private string? ReadPropertyLocked(string property)
    {
        if (_disposed || _handle == IntPtr.Zero) return null;
        var value = mpv_get_property_string(_handle, property);
        if (value == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(value); }
        finally { mpv_free(value); }
    }

    private void TryFillFromTrackListLocked(
        ref string? codecName,
        ref string? codecDescription,
        ref string? codecProfile,
        ref int bitrateKbps,
        ref int sampleRateHz,
        ref int channels,
        ref string? channelLayout)
    {
        var trackListJson = ReadPropertyLocked("track-list");
        if (string.IsNullOrEmpty(trackListJson))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(trackListJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            JsonElement? fallbackAudioTrack = null;
            JsonElement? selectedAudioTrack = null;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("type", out var typeProperty)
                    || typeProperty.ValueKind != JsonValueKind.String
                    || !string.Equals(typeProperty.GetString(), "audio", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                fallbackAudioTrack ??= entry;
                if (entry.TryGetProperty("selected", out var selectedProperty)
                    && selectedProperty.ValueKind == JsonValueKind.True)
                {
                    selectedAudioTrack = entry;
                    break;
                }
            }

            var audioTrack = selectedAudioTrack ?? fallbackAudioTrack;
            if (audioTrack is not { } track)
            {
                return;
            }

            codecName ??= ReadJsonString(track, "codec");
            codecDescription ??= ReadJsonString(track, "codec-desc");
            codecProfile ??= ReadJsonString(track, "codec-profile");
            channelLayout ??= ReadJsonString(track, "demux-channels");

            if (bitrateKbps <= 0)
            {
                bitrateKbps = ConvertBitsPerSecondToKbps(ReadJsonDouble(track, "demux-bitrate"));
            }

            if (sampleRateHz <= 0)
            {
                sampleRateHz = ReadJsonPositiveInt(track, "demux-samplerate");
            }

            if (channels <= 0)
            {
                channels = ReadJsonPositiveInt(track, "demux-channel-count");
            }
        }
        catch (JsonException)
        {
        }
    }

    private static int ResolveDecodedBitDepth(
        string? codecName,
        string? codecDescription,
        string? sampleFormat,
        bool isLossless,
        bool isDsd)
    {
        if (!isLossless || isDsd)
        {
            return 0;
        }

        if (AudioQualityClassifier.TryParsePcmCodecBitDepth(codecName, codecDescription, out var pcmBitDepth))
        {
            return pcmBitDepth;
        }

        var normalizedFormat = sampleFormat?.ToLowerInvariant();
        if (string.IsNullOrEmpty(normalizedFormat))
        {
            return 0;
        }

        return normalizedFormat switch
        {
            "u8" or "u8p" or "s8" => 8,
            "s16" or "s16p" => 16,
            "s24" or "s24p" => 24,
            "s32" or "s32p" => AudioQualityClassifier.IsCompressedLosslessCodec(codecName, codecDescription)
                ? 24
                : 32,
            "float" or "floatp" => IsFloatLosslessCodec(codecName, codecDescription) ? 32 : 0,
            "double" or "doublep" => AudioQualityClassifier.IsUncompressedPcmCodec(codecName, codecDescription) ? 64 : 0,
            _ => 0
        };
    }

    private static bool IsFloatLosslessCodec(string? codecName, string? codecDescription)
    {
        if (AudioQualityClassifier.IsUncompressedPcmCodec(codecName, codecDescription))
        {
            return true;
        }

        var lowerName = codecName?.ToLowerInvariant();
        return lowerName is "wavpack" or "wv";
    }

    private static int ConvertBitsPerSecondToKbps(double bitsPerSecond)
    {
        if (!double.IsFinite(bitsPerSecond) || bitsPerSecond <= 0)
        {
            return 0;
        }

        var kbps = bitsPerSecond / 1000d;
        return kbps > 0 && kbps < int.MaxValue ? (int)Math.Round(kbps) : 0;
    }

    private static string? NormalizeQualityText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? ReadJsonString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.String
            ? NormalizeQualityText(property.GetString())
            : null;
    }

    private static double ReadJsonDouble(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property)
            && property.ValueKind == JsonValueKind.Number
            && property.TryGetDouble(out var value)
            && double.IsFinite(value)
            ? value
            : 0d;
    }

    private static int ReadJsonPositiveInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property)
            || property.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }

        if (property.TryGetInt32(out var intValue))
        {
            return intValue > 0 ? intValue : 0;
        }

        return property.TryGetDouble(out var doubleValue)
            && double.IsFinite(doubleValue)
            && doubleValue > 0
            && doubleValue <= int.MaxValue
            ? (int)Math.Round(doubleValue)
            : 0;
    }

    private bool TryConsumeSuppressedStop()
    {
        while (true)
        {
            var current = Volatile.Read(ref _suppressedStopEvents);
            if (current <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _suppressedStopEvents, current - 1, current) == current)
            {
                return true;
            }
        }
    }

    private EngineLoadContext RegisterPendingLoad(long loadSequence, string sourceKey)
    {
        var context = new EngineLoadContext(loadSequence, sourceKey);
        lock (_loadContextGate)
        {
            _pendingLoadContexts.Enqueue(context);
            Volatile.Write(ref _latestLoadSequence, loadSequence);
        }

        return context;
    }

    private EngineLoadContext? TakeOpenedLoadContext()
    {
        lock (_loadContextGate)
        {
            var context = DequeuePendingLoadContext();
            _openedLoadContext = context;
            return context;
        }
    }

    private EngineLoadContext? TakeCompletedLoadContext()
    {
        lock (_loadContextGate)
        {
            if (_openedLoadContext is not null)
            {
                var context = _openedLoadContext;
                _openedLoadContext = null;
                return context;
            }

            return DequeuePendingLoadContext();
        }
    }

    private EngineLoadContext? TakePlaybackStartedContext()
    {
        lock (_loadContextGate)
        {
            if (_openedLoadContext is null || _openedLoadContext.Started)
            {
                return null;
            }

            _openedLoadContext.Started = true;
            return _openedLoadContext;
        }
    }

    private void DiscardStoppedLoadContext()
    {
        lock (_loadContextGate)
        {
            if (_openedLoadContext is not null)
            {
                _openedLoadContext = null;
                return;
            }

            _ = DequeuePendingLoadContext();
        }
    }

    private EngineLoadContext? DequeuePendingLoadContext()
    {
        while (_pendingLoadContexts.Count > 0)
        {
            var context = _pendingLoadContexts.Dequeue();
            if (!context.Cancelled)
            {
                return context;
            }
        }

        return null;
    }

    private static bool TryResolveSource(TrackModel track, out string source, out string? error)
    {
        source = track.PlaybackSource;
        error = null;
        if (string.IsNullOrWhiteSpace(source))
        {
            error = "Track has no playback source.";
            return false;
        }

        if (track.IsRemote)
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile))
            {
                return true;
            }

            error = "This online result still needs provider URL resolution before playback.";
            return false;
        }

        if (File.Exists(source))
        {
            source = Path.GetFullPath(source);
            return true;
        }

        error = "Local audio file does not exist.";
        return false;
    }

    private void ApplyHeaders(TrackModel track)
    {
        if (track.PlaybackHeaders is null || track.PlaybackHeaders.Count == 0)
        {
            SetOption("http-header-fields", string.Empty, "<none>");
            return;
        }

        var fields = string.Join(",", track.PlaybackHeaders.Select(pair => $"{pair.Key}: {pair.Value}"));
        SetOption(
            "http-header-fields",
            fields,
            PlaybackHeaderLogSanitizer.FormatHeaderNames(track.PlaybackHeaders));
    }

    private int Command(params string[] args)
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero)
            {
                return -1;
            }

            var stringPointers = new IntPtr[args.Length];
            var argv = IntPtr.Zero;
            try
            {
                argv = Marshal.AllocHGlobal((args.Length + 1) * IntPtr.Size);
                for (var i = 0; i < args.Length; i++)
                {
                    stringPointers[i] = StringToUtf8(args[i]);
                    Marshal.WriteIntPtr(argv, i * IntPtr.Size, stringPointers[i]);
                }

                Marshal.WriteIntPtr(argv, args.Length * IntPtr.Size, IntPtr.Zero);
                return mpv_command(_handle, argv);
            }
            finally
            {
                foreach (var pointer in stringPointers)
                {
                    if (pointer != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(pointer);
                    }
                }

                if (argv != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(argv);
                }
            }
        }
    }

    private void SetOption(string name, string value, string? safeLogValue = null)
    {
        int result;
        lock (_gate)
        {
            if (_disposed) return;
            result = mpv_set_option_string(_handle, name, value);
        }
        if (result < 0)
        {
            StartupLog.Write(
                $"mpv option failed: {name}={safeLogValue ?? value}: {ErrorString(result)}");
        }
    }

    private void ApplyOutputOptions(AudioOutputRoute route, string outputDevice)
    {
        var device = string.IsNullOrWhiteSpace(outputDevice) ? "auto" : outputDevice.Trim();
        if (route is AudioOutputRoute.WasapiShared or AudioOutputRoute.WasapiExclusive)
        {
            SetOption("ao", "wasapi");
        }

        SetOption(
            "audio-exclusive",
            route == AudioOutputRoute.WasapiExclusive ? "yes" : "no");
        if (route == AudioOutputRoute.WasapiExclusive)
        {
            SetOption("wasapi-exclusive-buffer", "50000");
        }

        SetOption("audio-device", device);
        StartupLog.Write(
            $"mpv route configured: output={route}, device={device}");
    }

    private void SetFlag(string name, bool value)
    {
        var flag = value ? 1 : 0;
        lock (_gate)
        {
            if (!_disposed) mpv_set_property(_handle, name, MpvFormatFlag, ref flag);
        }
    }

    private bool GetFlag(string name)
    {
        var flag = 0;
        lock (_gate)
        {
            if (_disposed) return true;
            var result = mpv_get_property(_handle, name, MpvFormatFlag, ref flag);
            return result >= 0 && flag != 0;
        }
    }

    private void SetDouble(string name, double value)
    {
        lock (_gate)
        {
            if (!_disposed) mpv_set_property(_handle, name, MpvFormatDouble, ref value);
        }
    }

    private double GetDouble(string name)
    {
        lock (_gate)
        {
            return GetDoubleLocked(name);
        }
    }

    private double GetDoubleLocked(string name)
    {
        if (_disposed || _handle == IntPtr.Zero) return 0;
        var value = 0d;
        var result = mpv_get_property(_handle, name, MpvFormatDouble, ref value);
        return result >= 0 && !double.IsNaN(value) && !double.IsInfinity(value) ? value : 0;
    }

    private int ReadPositiveIntLocked(string name)
    {
        if (_disposed || _handle == IntPtr.Zero) return 0;
        long intValue = 0;
        var result = mpv_get_property(_handle, name, MpvFormatInt64, ref intValue);
        if (result >= 0)
        {
            return intValue > 0 && intValue <= int.MaxValue ? (int)intValue : 0;
        }

        var doubleValue = GetDoubleLocked(name);
        return doubleValue > 0 && double.IsFinite(doubleValue) && doubleValue <= int.MaxValue
            ? (int)Math.Round(doubleValue)
            : 0;
    }

    private static string ErrorString(int error)
    {
        var pointer = mpv_error_string(error);
        return pointer == IntPtr.Zero ? $"mpv error {error}" : Marshal.PtrToStringUTF8(pointer) ?? $"mpv error {error}";
    }

    private static IntPtr StringToUtf8(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var pointer = Marshal.AllocHGlobal(bytes.Length + 1);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        Marshal.WriteByte(pointer, bytes.Length, 0);
        return pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct MpvEvent
    {
        public readonly int EventId;
        public readonly int Error;
        public readonly ulong ReplyUserData;
        public readonly IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct MpvEventEndFile
    {
        public readonly int Reason;
        public readonly int Error;
        public readonly long PlaylistEntryId;
        public readonly int PlaylistInsertId;
        public readonly int PlaylistInsertNumEntries;
    }

    private sealed class EngineLoadContext(long loadSequence, string sourceKey)
    {
        public long LoadSequence { get; } = loadSequence;
        public string SourceKey { get; } = sourceKey;
        public bool Cancelled { get; set; }
        public bool Started { get; set; }
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_create();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_observe_property(IntPtr ctx, ulong userdata, string name, int format);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_get_property_string(IntPtr ctx, string name);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_free(IntPtr pointer);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr args);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_wakeup(IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_set_option_string(IntPtr ctx, string name, string value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_set_property(IntPtr ctx, string name, int format, ref int value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_set_property(IntPtr ctx, string name, int format, ref double value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_get_property(IntPtr ctx, string name, int format, ref int value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_get_property(IntPtr ctx, string name, int format, ref long value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private static extern int mpv_get_property(IntPtr ctx, string name, int format, ref double value);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_error_string(int error);
}
