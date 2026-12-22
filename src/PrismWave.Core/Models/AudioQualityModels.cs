using System.Globalization;

namespace PrismWave_WinUI.Models;

public enum AudioQualityTier
{
    None,
    Standard,
    HighQuality,
    Lossless,
    HiResLossless,
    DolbyAtmos,
    Surround,
    Dsd
}

public sealed record AudioStreamQualityInfo(
    string? CodecName,
    string? CodecDescription,
    int BitrateKbps,
    int SampleRateHz,
    int BitDepth,
    int Channels,
    string? ChannelLayout,
    bool IsDolbyAtmos,
    bool IsLossless,
    bool IsDsd);

public sealed record AudioQualityDisplay(
    AudioQualityTier Tier,
    string BadgeLabel,
    string DetailText)
{
    public static AudioQualityDisplay Empty { get; } = new(AudioQualityTier.None, string.Empty, string.Empty);

    public bool HasBadge => Tier != AudioQualityTier.None && !string.IsNullOrWhiteSpace(BadgeLabel);

    public string IconKind => Tier switch
    {
        AudioQualityTier.DolbyAtmos => "dolby",
        AudioQualityTier.Lossless or AudioQualityTier.HiResLossless or AudioQualityTier.Dsd => "lossless",
        _ => "standard"
    };
}

public static class AudioQualityClassifier
{
    private enum LossyFamily
    {
        Unknown,
        Mp3,
        Aac,
        OpusOrVorbis,
        Other
    }

    public static AudioQualityDisplay Classify(
        AudioStreamQualityInfo? stream,
        TrackModel? track,
        string? language = "zh-CN")
    {
        var streamCodecName = NormalizeText(stream?.CodecName);
        var streamCodecDescription = NormalizeText(stream?.CodecDescription);
        var streamChannelLayout = NormalizeText(stream?.ChannelLayout);
        var hasStreamCodec = streamCodecName is not null || streamCodecDescription is not null;

        var trackCodec = NormalizeText(track?.Codec);
        var trackExtension = ExtractExtension(track);

        var effectiveCodecName = hasStreamCodec ? streamCodecName : trackCodec;
        var effectiveCodecDescription = hasStreamCodec ? streamCodecDescription : null;
        var fallbackExtension = hasStreamCodec ? null : trackExtension;

        var streamIsKnownLossy = hasStreamCodec && IsKnownLossyCodec(streamCodecName, streamCodecDescription);
        var streamIsDsd = stream?.IsDsd == true
            || (hasStreamCodec && IsDsdCodec(streamCodecName, streamCodecDescription));
        var streamIsLossless = !streamIsDsd
            && !streamIsKnownLossy
            && (stream?.IsLossless == true
                || (hasStreamCodec && IsLosslessCodec(streamCodecName, streamCodecDescription)));

        var trackIsDolbyAtmos = IsDolbyAtmosStream(trackCodec, null, null, null);
        var trackIsKnownLossy = IsKnownLossyCodec(trackCodec, null) || IsKnownLossyExtension(trackExtension);
        var trackIsDsd = IsDsdCodec(trackCodec, null) || IsDsdExtension(trackExtension);
        var trackIsLossless = !trackIsDsd
            && !trackIsKnownLossy
            && (IsLosslessCodec(trackCodec, null) || IsLosslessExtension(trackExtension));

        // Guard against transcoded streams (e.g. Navidrome FLAC transcoded to MP3) inheriting source track metrics.
        var canUseTrackFallback = track is not null && (
            !hasStreamCodec
            || (!trackIsDolbyAtmos && !trackIsDsd && !trackIsLossless && !trackIsKnownLossy)
            || (streamIsDsd && trackIsDsd)
            || (streamIsLossless && trackIsLossless)
            || (!streamIsDsd && !streamIsLossless && trackIsKnownLossy));

        var isDsd = hasStreamCodec
            ? streamIsDsd
            : (stream?.IsDsd == true || trackIsDsd);

        var atmosExtraHint = (!hasStreamCodec || IsDolbyCapableCodec(streamCodecName, streamCodecDescription))
            && canUseTrackFallback
            ? trackCodec
            : null;
        var isDolbyAtmos = stream?.IsDolbyAtmos == true
            || IsDolbyAtmosStream(
                effectiveCodecName,
                effectiveCodecDescription,
                streamChannelLayout,
                atmosExtraHint);

        var isLossless = !isDsd && (hasStreamCodec
            ? streamIsLossless
            : (stream?.IsLossless == true || trackIsLossless));

        var sampleRateHz = stream is { SampleRateHz: > 0 }
            ? stream.SampleRateHz
            : (canUseTrackFallback && track is { SampleRateHz: > 0 } ? track.SampleRateHz : 0);

        var bitrateKbps = stream is { BitrateKbps: > 0 }
            ? stream.BitrateKbps
            : (canUseTrackFallback && track is { BitrateKbps: > 0 } ? track.BitrateKbps : 0);

        var channels = stream is { Channels: > 0 }
            ? stream.Channels
            : (canUseTrackFallback && track is { Channels: > 0 } ? track.Channels : 0);

        var trackBitsPerSample = canUseTrackFallback && track is { BitsPerSample: > 0 }
            ? track.BitsPerSample
            : 0;

        var bitDepth = ResolveEffectiveBitDepth(
            stream,
            effectiveCodecName,
            effectiveCodecDescription,
            isLossless,
            isDsd,
            trackBitsPerSample);

        var hasUsableMetadata = effectiveCodecName is not null
            || effectiveCodecDescription is not null
            || fallbackExtension is not null
            || sampleRateHz > 0
            || bitrateKbps > 0
            || isDolbyAtmos
            || isDsd
            || isLossless
            || channels > 2
            || IsSurroundLayoutText(streamChannelLayout);

        if (!hasUsableMetadata)
        {
            return AudioQualityDisplay.Empty;
        }

        if (isDolbyAtmos)
        {
            var detail = FormatDolbyAtmosDetail(bitrateKbps, streamChannelLayout, channels);
            return new AudioQualityDisplay(
                AudioQualityTier.DolbyAtmos,
                GetBadgeLabel(AudioQualityTier.DolbyAtmos, language),
                detail);
        }

        if (isDsd)
        {
            var detail = FormatDsdDetail(sampleRateHz, bitrateKbps);
            return new AudioQualityDisplay(
                AudioQualityTier.Dsd,
                GetBadgeLabel(AudioQualityTier.Dsd, language),
                detail);
        }

        if (isLossless)
        {
            var tier = sampleRateHz > 48000 || bitDepth >= 24
                ? AudioQualityTier.HiResLossless
                : AudioQualityTier.Lossless;
            var detail = FormatLosslessDetail(bitDepth, sampleRateHz, bitrateKbps);
            return new AudioQualityDisplay(
                tier,
                GetBadgeLabel(tier, language),
                detail);
        }

        if (channels > 2 || IsSurroundLayoutText(streamChannelLayout))
        {
            var detail = FormatSurroundDetail(streamChannelLayout, channels, sampleRateHz, bitrateKbps);
            return new AudioQualityDisplay(
                AudioQualityTier.Surround,
                GetBadgeLabel(AudioQualityTier.Surround, language),
                detail);
        }

        var lossyFamily = ResolveLossyFamily(effectiveCodecName, effectiveCodecDescription, fallbackExtension);
        var isHighQuality = lossyFamily switch
        {
            LossyFamily.Aac => bitrateKbps >= 240,
            LossyFamily.Mp3 => bitrateKbps >= 300,
            LossyFamily.OpusOrVorbis => bitrateKbps >= 160,
            _ => false
        };

        var finalTier = isHighQuality ? AudioQualityTier.HighQuality : AudioQualityTier.Standard;
        return new AudioQualityDisplay(
            finalTier,
            GetBadgeLabel(finalTier, language),
            FormatLossyDetail(sampleRateHz, bitrateKbps));
    }

    internal static bool IsDsdCodec(string? codecName, string? codecDescription)
    {
        if (MatchesDsdText(codecName))
        {
            return true;
        }

        return MatchesDsdText(codecDescription);
    }

    internal static bool IsDolbyCapableCodec(string? codecName, string? codecDescription)
    {
        return MatchesDolbyCapableText(codecName) || MatchesDolbyCapableText(codecDescription);
    }

    internal static bool IsDolbyAtmosStream(
        string? codecName,
        string? codecDescription,
        string? channelLayout,
        string? extraHint)
    {
        if (ContainsDolbyAtmosPhrase(codecName)
            || ContainsDolbyAtmosPhrase(codecDescription)
            || ContainsDolbyAtmosPhrase(extraHint))
        {
            return true;
        }

        if (!IsDolbyCapableCodec(codecName, codecDescription)
            && !MatchesDolbyCapableText(extraHint))
        {
            return false;
        }

        return HasAtmosSignature(codecName)
            || HasAtmosSignature(codecDescription)
            || HasAtmosSignature(channelLayout)
            || HasAtmosSignature(extraHint);
    }

    internal static bool IsLosslessCodec(string? codecName, string? codecDescription)
    {
        if (IsKnownLossyCodec(codecName, codecDescription))
        {
            return false;
        }

        return MatchesLosslessText(codecName) || MatchesLosslessText(codecDescription);
    }

    internal static bool IsUncompressedPcmCodec(string? codecName, string? codecDescription)
    {
        var normalizedName = NormalizeText(codecName)?.ToLowerInvariant();
        if (normalizedName is not null)
        {
            if (IsCompandedTelephonyPcm(normalizedName))
            {
                return false;
            }

            if (normalizedName.StartsWith("pcm_", StringComparison.Ordinal)
                || normalizedName is "pcm" or "wav" or "wave" or "aiff" or "aif" or "aifc")
            {
                return true;
            }
        }

        var normalizedDesc = NormalizeText(codecDescription)?.ToLowerInvariant();
        return normalizedDesc is not null
            && !IsCompandedTelephonyPcm(normalizedDesc)
            && (ContainsToken(normalizedDesc, "pcm")
                || normalizedDesc.Contains("ieee float", StringComparison.Ordinal)
                || ContainsToken(normalizedDesc, "aiff"));
    }

    internal static bool IsCompressedLosslessCodec(string? codecName, string? codecDescription)
    {
        return IsLosslessCodec(codecName, codecDescription)
            && !IsUncompressedPcmCodec(codecName, codecDescription);
    }

    internal static bool TryParsePcmCodecBitDepth(string? codecName, string? codecDescription, out int bitDepth)
    {
        bitDepth = 0;
        var normalizedName = NormalizeText(codecName)?.ToLowerInvariant();
        if (normalizedName is not null
            && normalizedName.StartsWith("pcm_", StringComparison.Ordinal)
            && !IsCompandedTelephonyPcm(normalizedName))
        {
            bitDepth = ParsePcmTokenBitDepth(normalizedName);
            if (bitDepth > 0)
            {
                return true;
            }
        }

        var normalizedDesc = NormalizeText(codecDescription)?.ToLowerInvariant();
        if (normalizedDesc is not null
            && ContainsToken(normalizedDesc, "pcm")
            && !IsCompandedTelephonyPcm(normalizedDesc))
        {
            if (normalizedDesc.Contains("24-bit", StringComparison.Ordinal) || ContainsToken(normalizedDesc, "s24") || ContainsToken(normalizedDesc, "u24"))
            {
                bitDepth = 24;
                return true;
            }

            if (normalizedDesc.Contains("32-bit", StringComparison.Ordinal) || ContainsToken(normalizedDesc, "s32") || ContainsToken(normalizedDesc, "u32") || ContainsToken(normalizedDesc, "f32"))
            {
                bitDepth = 32;
                return true;
            }

            if (normalizedDesc.Contains("16-bit", StringComparison.Ordinal) || ContainsToken(normalizedDesc, "s16") || ContainsToken(normalizedDesc, "u16"))
            {
                bitDepth = 16;
                return true;
            }

            if (normalizedDesc.Contains("64-bit", StringComparison.Ordinal))
            {
                bitDepth = 64;
                return true;
            }

            if (normalizedDesc.Contains("8-bit", StringComparison.Ordinal))
            {
                bitDepth = 8;
                return true;
            }
        }

        return false;
    }

    private static int ResolveEffectiveBitDepth(
        AudioStreamQualityInfo? stream,
        string? codecName,
        string? codecDescription,
        bool isLossless,
        bool isDsd,
        int trackBitsPerSample)
    {
        if (!isLossless || isDsd)
        {
            return 0;
        }

        var streamBitDepth = stream is { BitDepth: > 0 } ? stream.BitDepth : 0;
        if (IsUncompressedPcmCodec(codecName, codecDescription))
        {
            if (streamBitDepth > 0)
            {
                return streamBitDepth;
            }

            if (TryParsePcmCodecBitDepth(codecName, codecDescription, out var parsedPcmBitDepth))
            {
                return parsedPcmBitDepth;
            }

            return trackBitsPerSample;
        }

        // For compressed lossless (FLAC/ALAC/WavPack/APE/etc.), FFmpeg unpacks >16-bit into s32,
        // so prefer the exact file metadata BitsPerSample when available for >16-bit or unspecified depth.
        if (trackBitsPerSample > 0 && (streamBitDepth <= 0 || streamBitDepth >= 24))
        {
            return trackBitsPerSample;
        }

        if (streamBitDepth > 0)
        {
            return streamBitDepth;
        }

        return trackBitsPerSample;
    }

    private static string GetBadgeLabel(AudioQualityTier tier, string? language)
    {
        if (IsEnglish(language))
        {
            return tier switch
            {
                AudioQualityTier.DolbyAtmos => "Dolby Atmos",
                AudioQualityTier.Dsd => "DSD",
                AudioQualityTier.HiResLossless => "Hi-Res Lossless",
                AudioQualityTier.Lossless => "Lossless",
                AudioQualityTier.Surround => "Surround",
                AudioQualityTier.HighQuality => "High Quality",
                AudioQualityTier.Standard => "Standard",
                _ => string.Empty
            };
        }

        if (IsTraditionalChinese(language))
        {
            return tier switch
            {
                AudioQualityTier.DolbyAtmos => "杜比全景聲",
                AudioQualityTier.Dsd => "DSD",
                AudioQualityTier.HiResLossless => "Hi-Res 無損",
                AudioQualityTier.Lossless => "無損",
                AudioQualityTier.Surround => "環繞聲",
                AudioQualityTier.HighQuality => "高音質",
                AudioQualityTier.Standard => "標準",
                _ => string.Empty
            };
        }

        return tier switch
        {
            AudioQualityTier.DolbyAtmos => "杜比全景声",
            AudioQualityTier.Dsd => "DSD",
            AudioQualityTier.HiResLossless => "Hi-Res 无损",
            AudioQualityTier.Lossless => "无损",
            AudioQualityTier.Surround => "环绕声",
            AudioQualityTier.HighQuality => "高品质",
            AudioQualityTier.Standard => "标准",
            _ => string.Empty
        };
    }

    private static string FormatDolbyAtmosDetail(int bitrateKbps, string? channelLayout, int channels)
    {
        if (bitrateKbps > 0)
        {
            return $"Dolby Atmos · {bitrateKbps} kbps";
        }

        var layout = FormatSurroundLayout(channelLayout, channels);
        return layout is not null
            ? $"Dolby Atmos · {layout}"
            : "Dolby Atmos";
    }

    private static string FormatDsdDetail(int sampleRateHz, int bitrateKbps)
    {
        var spec = FormatDsdSampleRate(sampleRateHz, bitrateKbps);
        if (spec is not null && bitrateKbps > 0)
        {
            return $"{spec} · {bitrateKbps} kbps";
        }

        if (spec is not null)
        {
            return spec;
        }

        return bitrateKbps > 0 ? $"DSD · {bitrateKbps} kbps" : string.Empty;
    }

    private static string? FormatDsdSampleRate(int sampleRateHz, int bitrateKbps)
    {
        if (sampleRateHz <= 0)
        {
            return null;
        }

        // FFmpeg dsddec reports sample_rate as 1/8 of the 1-bit DSD rate (8 DSD bits per PCM sample),
        // while file metadata or callers may pass the native 1-bit MHz rate directly.
        if (IsNear(sampleRateHz, 352_800))
        {
            return "DSD64 / 2.8 MHz";
        }

        if (IsNear(sampleRateHz, 384_000))
        {
            return "DSD64 / 3.1 MHz";
        }

        if (IsNear(sampleRateHz, 705_600))
        {
            return "DSD128 / 5.6 MHz";
        }

        if (IsNear(sampleRateHz, 768_000))
        {
            return "DSD128 / 6.1 MHz";
        }

        if (IsNear(sampleRateHz, 1_411_200))
        {
            return "DSD256 / 11.2 MHz";
        }

        if (IsNear(sampleRateHz, 1_536_000))
        {
            return "DSD256 / 12.3 MHz";
        }

        if (IsNear(sampleRateHz, 2_822_400))
        {
            return bitrateKbps >= 25_000
                ? "DSD512 / 22.5 MHz"
                : "DSD64 / 2.8 MHz";
        }

        if (IsNear(sampleRateHz, 3_072_000))
        {
            return bitrateKbps >= 25_000
                ? "DSD512 / 24.6 MHz"
                : "DSD64 / 3.1 MHz";
        }

        if (IsNear(sampleRateHz, 5_644_800))
        {
            return "DSD128 / 5.6 MHz";
        }

        if (IsNear(sampleRateHz, 6_144_000))
        {
            return "DSD128 / 6.1 MHz";
        }

        if (IsNear(sampleRateHz, 11_289_600))
        {
            return "DSD256 / 11.2 MHz";
        }

        if (IsNear(sampleRateHz, 12_288_000))
        {
            return "DSD256 / 12.3 MHz";
        }

        if (IsNear(sampleRateHz, 22_579_200))
        {
            return "DSD512 / 22.5 MHz";
        }

        if (IsNear(sampleRateHz, 24_576_000))
        {
            return "DSD512 / 24.6 MHz";
        }

        if (IsNear(sampleRateHz, 45_158_400))
        {
            return "DSD1024 / 45.2 MHz";
        }

        if (sampleRateHz >= 1_000_000)
        {
            var mhz = sampleRateHz / 1_000_000d;
            return $"{mhz.ToString("0.#", CultureInfo.InvariantCulture)} MHz";
        }

        return FormatSampleRate(sampleRateHz);
    }

    private static string FormatLosslessDetail(int bitDepth, int sampleRateHz, int bitrateKbps)
    {
        string? spec = (bitDepth > 0, sampleRateHz > 0) switch
        {
            (true, true) => $"{bitDepth}-bit / {FormatSampleRate(sampleRateHz)}",
            (true, false) => $"{bitDepth}-bit",
            (false, true) => FormatSampleRate(sampleRateHz),
            _ => null
        };

        if (spec is not null && bitrateKbps > 0)
        {
            return $"{spec} · {bitrateKbps} kbps";
        }

        if (spec is not null)
        {
            return spec;
        }

        return bitrateKbps > 0 ? $"{bitrateKbps} kbps" : string.Empty;
    }

    private static string FormatSurroundDetail(string? channelLayout, int channels, int sampleRateHz, int bitrateKbps)
    {
        var parts = new List<string>(3);
        var layout = FormatSurroundLayout(channelLayout, channels);
        if (layout is not null)
        {
            parts.Add(layout);
        }

        if (sampleRateHz > 0)
        {
            parts.Add(FormatSampleRate(sampleRateHz));
        }

        if (bitrateKbps > 0)
        {
            parts.Add($"{bitrateKbps} kbps");
        }

        return string.Join(" · ", parts);
    }

    private static string FormatLossyDetail(int sampleRateHz, int bitrateKbps)
    {
        if (sampleRateHz > 0 && bitrateKbps > 0)
        {
            return $"{FormatSampleRate(sampleRateHz)} · {bitrateKbps} kbps";
        }

        if (sampleRateHz > 0)
        {
            return FormatSampleRate(sampleRateHz);
        }

        return bitrateKbps > 0 ? $"{bitrateKbps} kbps" : string.Empty;
    }

    private static string FormatSampleRate(int sampleRateHz)
    {
        if (sampleRateHz < 1000)
        {
            return $"{sampleRateHz} Hz";
        }

        var khz = sampleRateHz / 1000d;
        return $"{khz.ToString("0.##", CultureInfo.InvariantCulture)} kHz";
    }

    private static string? FormatSurroundLayout(string? channelLayout, int channels)
    {
        var normalized = NormalizeText(channelLayout);
        if (normalized is not null)
        {
            var parenIndex = normalized.IndexOf('(');
            var trimmed = (parenIndex > 0 ? normalized[..parenIndex] : normalized).Trim();
            var lower = trimmed.ToLowerInvariant();
            if (lower is "quad")
            {
                return "4.0";
            }

            if (lower is "hexagonal")
            {
                return "6.0";
            }

            if (lower is "octagonal")
            {
                return "8.0";
            }

            if (IsMultiChannelNotation(trimmed))
            {
                return trimmed;
            }
        }

        return channels switch
        {
            3 => "2.1",
            4 => "4.0",
            5 => "5.0",
            6 => "5.1",
            7 => "6.1",
            8 => "7.1",
            > 2 => $"{channels}ch",
            _ => null
        };
    }

    private static bool IsSurroundLayoutText(string? channelLayout)
    {
        var normalized = NormalizeText(channelLayout);
        if (normalized is null)
        {
            return false;
        }

        var parenIndex = normalized.IndexOf('(');
        var trimmed = (parenIndex > 0 ? normalized[..parenIndex] : normalized).Trim();
        var lower = trimmed.ToLowerInvariant();
        if (lower is "quad" or "hexagonal" or "octagonal")
        {
            return true;
        }

        return IsMultiChannelNotation(trimmed);
    }

    private static bool IsMultiChannelNotation(string text)
    {
        if (text.Length < 3 || !text.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        var segments = text.Split('.');
        if (segments.Length is < 2 or > 3)
        {
            return false;
        }

        var total = 0;
        foreach (var segment in segments)
        {
            if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                return false;
            }

            total += count;
        }

        return total > 2;
    }

    private static LossyFamily ResolveLossyFamily(string? codecName, string? codecDescription, string? extension)
    {
        var family = ClassifyLossyText(codecName);
        if (family != LossyFamily.Unknown)
        {
            return family;
        }

        family = ClassifyLossyText(codecDescription);
        if (family != LossyFamily.Unknown)
        {
            return family;
        }

        return extension switch
        {
            "mp3" => LossyFamily.Mp3,
            "aac" or "m4a" or "mp4a" => LossyFamily.Aac,
            "opus" or "ogg" or "oga" => LossyFamily.OpusOrVorbis,
            "wma" or "ac3" or "eac3" or "ec3" or "dts" or "mp2" => LossyFamily.Other,
            _ => LossyFamily.Unknown
        };
    }

    private static LossyFamily ClassifyLossyText(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        if (lower is null)
        {
            return LossyFamily.Unknown;
        }

        if (lower.StartsWith("mp3", StringComparison.Ordinal)
            || ContainsToken(lower, "mp3")
            || lower.Contains("layer 3", StringComparison.Ordinal)
            || lower.Contains("layer iii", StringComparison.Ordinal))
        {
            return LossyFamily.Mp3;
        }

        if (lower.StartsWith("aac", StringComparison.Ordinal)
            || ContainsToken(lower, "aac")
            || ContainsToken(lower, "m4a")
            || ContainsToken(lower, "mp4a")
            || lower.Contains("he-aac", StringComparison.Ordinal)
            || lower.Contains("heaac", StringComparison.Ordinal)
            || lower.Contains("advanced audio coding", StringComparison.Ordinal))
        {
            return LossyFamily.Aac;
        }

        if (lower.StartsWith("opus", StringComparison.Ordinal)
            || ContainsToken(lower, "opus")
            || ContainsToken(lower, "libopus")
            || lower.StartsWith("vorbis", StringComparison.Ordinal)
            || ContainsToken(lower, "vorbis")
            || ContainsToken(lower, "libvorbis")
            || ContainsToken(lower, "ogg")
            || ContainsToken(lower, "oga"))
        {
            return LossyFamily.OpusOrVorbis;
        }

        if (ContainsToken(lower, "ac3")
            || ContainsToken(lower, "eac3")
            || lower.Contains("ac-3", StringComparison.Ordinal)
            || lower.Contains("ec-3", StringComparison.Ordinal)
            || ContainsToken(lower, "ec3")
            || ContainsToken(lower, "dts")
            || ContainsToken(lower, "dca")
            || (lower.StartsWith("wma", StringComparison.Ordinal) && !lower.Contains("lossless", StringComparison.Ordinal))
            || ContainsToken(lower, "mp2")
            || lower.Contains("layer 2", StringComparison.Ordinal))
        {
            return LossyFamily.Other;
        }

        return LossyFamily.Unknown;
    }

    private static bool IsKnownLossyCodec(string? codecName, string? codecDescription)
    {
        // ALAC can appear inside "MPEG-4 Audio (alac)"; never confuse it with lossy AAC.
        if (MatchesExplicitAlac(codecName) || MatchesExplicitAlac(codecDescription))
        {
            return false;
        }

        if (MatchesExplicitWmaLossless(codecName) || MatchesExplicitWmaLossless(codecDescription))
        {
            return false;
        }

        if (IsCompandedTelephonyPcm(NormalizeText(codecName)?.ToLowerInvariant())
            || IsCompandedTelephonyPcm(NormalizeText(codecDescription)?.ToLowerInvariant()))
        {
            return true;
        }

        return ClassifyLossyText(codecName) != LossyFamily.Unknown
            || ClassifyLossyText(codecDescription) != LossyFamily.Unknown;
    }

    private static bool MatchesLosslessText(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        if (lower is null || IsCompandedTelephonyPcm(lower))
        {
            return false;
        }

        if (lower.StartsWith("pcm_", StringComparison.Ordinal)
            || ContainsToken(lower, "flac")
            || ContainsToken(lower, "alac")
            || lower.Contains("apple lossless", StringComparison.Ordinal)
            || ContainsToken(lower, "wav")
            || ContainsToken(lower, "wave")
            || ContainsToken(lower, "pcm")
            || lower.Contains("ieee float", StringComparison.Ordinal)
            || ContainsToken(lower, "ape")
            || lower.Contains("monkey's audio", StringComparison.Ordinal)
            || lower.Contains("monkeys audio", StringComparison.Ordinal)
            || ContainsToken(lower, "wavpack")
            || ContainsToken(lower, "wv")
            || ContainsToken(lower, "tta")
            || lower.Contains("true audio", StringComparison.Ordinal)
            || ContainsToken(lower, "aiff")
            || ContainsToken(lower, "aif")
            || ContainsToken(lower, "aifc")
            || ContainsToken(lower, "tak")
            || ContainsToken(lower, "truehd")
            || ContainsToken(lower, "mlp")
            || ContainsToken(lower, "shorten")
            || ContainsToken(lower, "shn")
            || ContainsToken(lower, "mp4als")
            || MatchesExplicitWmaLossless(lower))
        {
            return true;
        }

        return false;
    }

    private static bool MatchesDsdText(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        if (lower is null)
        {
            return false;
        }

        return lower.StartsWith("dsd", StringComparison.Ordinal)
            || ContainsToken(lower, "dsd")
            || ContainsToken(lower, "dsf")
            || ContainsToken(lower, "dff")
            || lower.Contains("direct stream digital", StringComparison.Ordinal);
    }

    private static bool MatchesDolbyCapableText(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        if (lower is null)
        {
            return false;
        }

        return ContainsToken(lower, "eac3")
            || ContainsToken(lower, "ec3")
            || lower.Contains("ec-3", StringComparison.Ordinal)
            || lower.Contains("ec+3", StringComparison.Ordinal)
            || lower.Contains("e-ac-3", StringComparison.Ordinal)
            || ContainsToken(lower, "ac3")
            || lower.Contains("ac-3", StringComparison.Ordinal)
            || ContainsToken(lower, "truehd")
            || ContainsToken(lower, "mlp")
            || lower.Contains("dolby digital plus", StringComparison.Ordinal)
            || lower.Contains("dolby truehd", StringComparison.Ordinal);
    }

    private static bool HasAtmosSignature(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        if (lower is null)
        {
            return false;
        }

        return ContainsToken(lower, "atmos")
            || ContainsToken(lower, "joc")
            || lower.Contains("ec+3", StringComparison.Ordinal);
    }

    private static bool ContainsDolbyAtmosPhrase(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        return lower is not null && lower.Contains("dolby atmos", StringComparison.Ordinal);
    }

    private static bool MatchesExplicitAlac(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        return lower is not null
            && (ContainsToken(lower, "alac") || lower.Contains("apple lossless", StringComparison.Ordinal));
    }

    private static bool MatchesExplicitWmaLossless(string? value)
    {
        var lower = NormalizeText(value)?.ToLowerInvariant();
        return lower is not null
            && (ContainsToken(lower, "wmalossless")
                || (lower.Contains("windows media audio", StringComparison.Ordinal)
                    && ContainsToken(lower, "lossless")));
    }

    private static bool IsCompandedTelephonyPcm(string? lower)
    {
        return lower is not null
            && (lower.Contains("alaw", StringComparison.Ordinal)
                || lower.Contains("mulaw", StringComparison.Ordinal)
                || lower.Contains("vidc", StringComparison.Ordinal));
    }

    private static int ParsePcmTokenBitDepth(string lowerCodecName)
    {
        if (lowerCodecName.Contains("s24", StringComparison.Ordinal)
            || lowerCodecName.Contains("u24", StringComparison.Ordinal))
        {
            return 24;
        }

        if (lowerCodecName.Contains("s32", StringComparison.Ordinal)
            || lowerCodecName.Contains("u32", StringComparison.Ordinal)
            || lowerCodecName.Contains("f32", StringComparison.Ordinal))
        {
            return 32;
        }

        if (lowerCodecName.Contains("s16", StringComparison.Ordinal)
            || lowerCodecName.Contains("u16", StringComparison.Ordinal))
        {
            return 16;
        }

        if (lowerCodecName.Contains("s64", StringComparison.Ordinal)
            || lowerCodecName.Contains("u64", StringComparison.Ordinal)
            || lowerCodecName.Contains("f64", StringComparison.Ordinal))
        {
            return 64;
        }

        if (lowerCodecName.Contains("s8", StringComparison.Ordinal)
            || lowerCodecName.Contains("u8", StringComparison.Ordinal))
        {
            return 8;
        }

        return 0;
    }

    private static bool IsDsdExtension(string? ext) => ext is "dsf" or "dff" or "dsd";

    private static bool IsLosslessExtension(string? ext) =>
        ext is "flac" or "wav" or "wave" or "ape" or "wv" or "tta" or "aiff" or "aif" or "aifc" or "tak" or "alac";

    private static bool IsKnownLossyExtension(string? ext) =>
        ext is "mp3" or "aac" or "opus" or "ogg" or "oga" or "wma" or "ac3" or "eac3" or "ec3" or "dts" or "mp2";

    private static bool IsRecognizedAudioExtension(string ext) =>
        IsDsdExtension(ext)
        || IsLosslessExtension(ext)
        || IsKnownLossyExtension(ext)
        || ext is "m4a" or "mp4a";

    private static string? ExtractExtension(TrackModel? track)
    {
        if (track is null)
        {
            return null;
        }

        var fromPath = ExtractExtensionFromCandidate(track.Path);
        if (fromPath is not null)
        {
            return fromPath;
        }

        return ExtractExtensionFromCandidate(track.PlaybackUrl);
    }

    private static string? ExtractExtensionFromCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var trimmed = candidate.Trim();
        var pathPart = trimmed;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile))
        {
            pathPart = uri.AbsolutePath;
        }
        else
        {
            var queryOrFragment = pathPart.IndexOfAny(['?', '#']);
            if (queryOrFragment >= 0)
            {
                pathPart = pathPart[..queryOrFragment];
            }
        }

        var lastSeparator = pathPart.LastIndexOfAny(['/', '\\']);
        var fileName = lastSeparator >= 0 ? pathPart[(lastSeparator + 1)..] : pathPart;
        var dotIndex = fileName.LastIndexOf('.');
        if (dotIndex <= 0 || dotIndex >= fileName.Length - 1)
        {
            return null;
        }

        var ext = fileName[(dotIndex + 1)..].ToLowerInvariant();
        return IsRecognizedAudioExtension(ext) ? ext : null;
    }

    private static bool ContainsToken(string text, string token)
    {
        var searchStart = 0;
        while (searchStart <= text.Length - token.Length)
        {
            var index = text.IndexOf(token, searchStart, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var leftOk = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var rightIndex = index + token.Length;
            var rightOk = rightIndex == text.Length || !char.IsLetterOrDigit(text[rightIndex]);
            if (leftOk && rightOk)
            {
                return true;
            }

            searchStart = index + 1;
        }

        return false;
    }

    private static bool IsNear(int value, int target)
    {
        var tolerance = Math.Max(100, target / 100);
        return Math.Abs(value - target) <= tolerance;
    }

    private static bool IsEnglish(string? language) =>
        !string.IsNullOrWhiteSpace(language)
        && language.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

    private static bool IsTraditionalChinese(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        var normalized = language.Trim();
        return normalized.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("未知", StringComparison.Ordinal))
        {
            return null;
        }

        return trimmed;
    }
}
