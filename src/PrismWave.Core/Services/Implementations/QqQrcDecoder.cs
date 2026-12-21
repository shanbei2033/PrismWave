using System.IO.Compression;
using System.Text;

namespace PrismWave_WinUI.Services.Implementations;

/// <summary>
/// Pure-managed QQ Music QRC lyric decoder implementing Tencent's non-standard 3DES cipher
/// (little-endian 32-bit word bit ordering, modified S-boxes S2[23]=15 and S4[53]=10,
/// Brad Conte PC2 D-offset (-27), and [K3 dec, K2 enc, K1 dec] subkey order) plus
/// bounded zlib decompression with trailing zero-padding trim retry.
/// </summary>
public static class QqQrcDecoder
{
    private const int MaxOutputBytes = 2 * 1024 * 1024;
    private const int MaxInputBytes = 4 * 1024 * 1024;

    private static readonly byte[] Key =
    [
        0x21, 0x40, 0x23, 0x29, 0x28, 0x2A, 0x24, 0x25,
        0x31, 0x32, 0x33, 0x5A, 0x58, 0x43, 0x21, 0x40,
        0x21, 0x40, 0x23, 0x29, 0x28, 0x4E, 0x48, 0x4C
    ];

    private static readonly int[] KeyRoundShifts =
    [
        1, 1, 2, 2, 2, 2, 2, 2, 1, 2, 2, 2, 2, 2, 2, 1
    ];

    private static readonly int[] KeyPermC =
    [
        56, 48, 40, 32, 24, 16,  8,  0, 57, 49, 41, 33, 25, 17,
         9,  1, 58, 50, 42, 34, 26, 18, 10,  2, 59, 51, 43, 35
    ];

    private static readonly int[] KeyPermD =
    [
        62, 54, 46, 38, 30, 22, 14,  6, 61, 53, 45, 37, 29, 21,
        13,  5, 60, 52, 44, 36, 28, 20, 12,  4, 27, 19, 11,  3
    ];

    private static readonly int[] KeyCompression =
    [
        13, 16, 10, 23,  0,  4,  2, 27, 14,  5, 20,  9,
        22, 18, 11,  3, 25,  7, 15,  6, 26, 19, 12,  1,
        40, 51, 30, 36, 46, 54, 29, 39, 50, 44, 32, 47,
        43, 48, 38, 55, 33, 52, 45, 41, 49, 35, 28, 31
    ];

    private static readonly byte[][] SBoxes =
    [
        // S1 (standard FIPS 46-3)
        [
            14,  4, 13,  1,  2, 15, 11,  8,  3, 10,  6, 12,  5,  9,  0,  7,
             0, 15,  7,  4, 14,  2, 13,  1, 10,  6, 12, 11,  9,  5,  3,  8,
             4,  1, 14,  8, 13,  6,  2, 11, 15, 12,  9,  7,  3, 10,  5,  0,
            15, 12,  8,  2,  4,  9,  1,  7,  5, 11,  3, 14, 10,  0,  6, 13
        ],
        // S2 (non-standard QQ deviation: index 23 = 15, standard FIPS is 14)
        [
            15,  1,  8, 14,  6, 11,  3,  4,  9,  7,  2, 13, 12,  0,  5, 10,
             3, 13,  4,  7, 15,  2,  8, 15, 12,  0,  1, 10,  6,  9, 11,  5,
             0, 14,  7, 11, 10,  4, 13,  1,  5,  8, 12,  6,  9,  3,  2, 15,
            13,  8, 10,  1,  3, 15,  4,  2, 11,  6,  7, 12,  0,  5, 14,  9
        ],
        // S3 (standard FIPS 46-3)
        [
            10,  0,  9, 14,  6,  3, 15,  5,  1, 13, 12,  7, 11,  4,  2,  8,
            13,  7,  0,  9,  3,  4,  6, 10,  2,  8,  5, 14, 12, 11, 15,  1,
            13,  6,  4,  9,  8, 15,  3,  0, 11,  1,  2, 12,  5, 10, 14,  7,
             1, 10, 13,  0,  6,  9,  8,  7,  4, 15, 14,  3, 11,  5,  2, 12
        ],
        // S4 (non-standard QQ deviation: index 53 = 10, standard FIPS is 1)
        [
             7, 13, 14,  3,  0,  6,  9, 10,  1,  2,  8,  5, 11, 12,  4, 15,
            13,  8, 11,  5,  6, 15,  0,  3,  4,  7,  2, 12,  1, 10, 14,  9,
            10,  6,  9,  0, 12, 11,  7, 13, 15,  1,  3, 14,  5,  2,  8,  4,
             3, 15,  0,  6, 10, 10, 13,  8,  9,  4,  5, 11, 12,  7,  2, 14
        ],
        // S5 (standard FIPS 46-3)
        [
             2, 12,  4,  1,  7, 10, 11,  6,  8,  5,  3, 15, 13,  0, 14,  9,
            14, 11,  2, 12,  4,  7, 13,  1,  5,  0, 15, 10,  3,  9,  8,  6,
             4,  2,  1, 11, 10, 13,  7,  8, 15,  9, 12,  5,  6,  3,  0, 14,
            11,  8, 12,  7,  1, 14,  2, 13,  6, 15,  0,  9, 10,  4,  5,  3
        ],
        // S6 (standard FIPS 46-3)
        [
            12,  1, 10, 15,  9,  2,  6,  8,  0, 13,  3,  4, 14,  7,  5, 11,
            10, 15,  4,  2,  7, 12,  9,  5,  6,  1, 13, 14,  0, 11,  3,  8,
             9, 14, 15,  5,  2,  8, 12,  3,  7,  0,  4, 10,  1, 13, 11,  6,
             4,  3,  2, 12,  9,  5, 15, 10, 11, 14,  1,  7,  6,  0,  8, 13
        ],
        // S7 (standard FIPS 46-3)
        [
             4, 11,  2, 14, 15,  0,  8, 13,  3, 12,  9,  7,  5, 10,  6,  1,
            13,  0, 11,  7,  4,  9,  1, 10, 14,  3,  5, 12,  2, 15,  8,  6,
             1,  4, 11, 13, 12,  3,  7, 14, 10, 15,  6,  8,  0,  5,  9,  2,
             6, 11, 13,  8,  1,  4, 10,  7,  9,  5,  0, 15, 14,  2,  3, 12
        ],
        // S8 (standard FIPS 46-3)
        [
            13,  2,  8,  4,  6, 15, 11,  1, 10,  9,  3, 14,  5,  0, 12,  7,
             1, 15, 13,  8, 10,  3,  7,  4, 12,  5,  6, 11,  0, 14,  9,  2,
             7, 11,  4,  1,  9, 12, 14,  2,  0,  6, 10, 13, 15,  3,  5,  8,
             2,  1, 14,  7,  4, 10,  8, 13, 15, 12,  9,  0,  3,  5,  6, 11
        ]
    ];

    private static readonly byte[][][] DecryptSchedules =
    [
        CreateKeySchedule(Key, 16, encrypt: false),
        CreateKeySchedule(Key, 8, encrypt: true),
        CreateKeySchedule(Key, 0, encrypt: false)
    ];

    private static readonly byte[][][] EncryptSchedules =
    [
        CreateKeySchedule(Key, 0, encrypt: true),
        CreateKeySchedule(Key, 8, encrypt: false),
        CreateKeySchedule(Key, 16, encrypt: true)
    ];

    public static string? Decrypt(string encryptedLyrics)
    {
        if (string.IsNullOrWhiteSpace(encryptedLyrics))
        {
            return null;
        }

        var value = encryptedLyrics.Trim();
        if (value.Length == 0 || value.Length % 16 != 0 || value.Length > MaxInputBytes * 2)
        {
            return null;
        }

        try
        {
            var encrypted = Convert.FromHexString(value);
            var compressed = TransformBlocks(encrypted, DecryptSchedules);
            return DecompressZlibWithZeroTrim(compressed);
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or IOException)
        {
            return null;
        }
    }

    internal static byte[] EncryptForTest(byte[] plainBytes)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        if (plainBytes.Length == 0 || plainBytes.Length % 8 != 0)
        {
            throw new ArgumentException("Plaintext length must be a positive multiple of 8 bytes.", nameof(plainBytes));
        }

        return TransformBlocks(plainBytes, EncryptSchedules);
    }

    internal static byte[] DecryptBlocksForTest(byte[] cipherBytes)
    {
        ArgumentNullException.ThrowIfNull(cipherBytes);
        if (cipherBytes.Length == 0 || cipherBytes.Length % 8 != 0)
        {
            throw new ArgumentException("Ciphertext length must be a positive multiple of 8 bytes.", nameof(cipherBytes));
        }

        return TransformBlocks(cipherBytes, DecryptSchedules);
    }

    internal static string EncryptLyricsForTest(string plainLyrics, int trailingZeroBytes = 0)
    {
        if (trailingZeroBytes < 0 || trailingZeroBytes > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(trailingZeroBytes), "Trailing zero padding must be in 0..7.");
        }

        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                var utf8 = Encoding.UTF8.GetBytes(plainLyrics);
                zlib.Write(utf8, 0, utf8.Length);
            }

            compressed = output.ToArray();
        }

        var minLength = compressed.Length + trailingZeroBytes;
        var paddedLength = (minLength + 7) & ~7;
        var padded = new byte[paddedLength];
        Buffer.BlockCopy(compressed, 0, padded, 0, compressed.Length);
        var encrypted = EncryptForTest(padded);
        return Convert.ToHexString(encrypted);
    }

    internal static byte GetSBoxValueForTest(int boxIndex, int entryIndex) => SBoxes[boxIndex][entryIndex];

    private sealed class QrcPayloadTooLargeException : IOException
    {
        public QrcPayloadTooLargeException() : base("Inflated QRC payload exceeds maximum size limit.") { }
    }

    private static string DecompressZlibWithZeroTrim(byte[] compressed)
    {
        try
        {
            return InflateZlib(compressed, compressed.Length);
        }
        catch (InvalidDataException)
        {
            var zeroSuffix = 0;
            while (zeroSuffix < compressed.Length && compressed[compressed.Length - 1 - zeroSuffix] == 0x00)
            {
                zeroSuffix++;
            }

            var maxTrim = Math.Min(7, zeroSuffix);
            for (var trim = 1; trim <= maxTrim; trim++)
            {
                var trimmedLength = compressed.Length - trim;
                if (trimmedLength < 6)
                {
                    break;
                }

                try
                {
                    return InflateZlib(compressed, trimmedLength);
                }
                catch (InvalidDataException)
                {
                    // Continue trimming trailing DES block zero-padding bytes while keeping Adler-32 verification active.
                }
            }

            throw;
        }
    }

    private static string InflateZlib(byte[] compressed, int count)
    {
        using var input = new MemoryStream(compressed, 0, count, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[16_384];
        var total = 0;
        while (true)
        {
            var read = zlib.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            total += read;
            if (total > MaxOutputBytes)
            {
                throw new QrcPayloadTooLargeException();
            }

            output.Write(buffer, 0, read);
        }

        var text = new UTF8Encoding(false, false).GetString(output.GetBuffer(), 0, (int)output.Length);
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    private static byte[] TransformBlocks(byte[] input, byte[][][] schedules)
    {
        var output = new byte[input.Length];
        Span<byte> block = stackalloc byte[8];
        for (var offset = 0; offset < input.Length; offset += 8)
        {
            var src = input.AsSpan(offset, 8);
            CryptBlock(src, block, schedules[0]);
            CryptBlock(block, block, schedules[1]);
            CryptBlock(block, output.AsSpan(offset, 8), schedules[2]);
        }

        return output;
    }

    private static uint BitNum(ReadOnlySpan<byte> bytes, int offset, int bit, int target)
    {
        var index = offset + (bit / 32) * 4 + 3 - ((bit % 32) / 8);
        return (((uint)bytes[index] >> (7 - (bit % 8))) & 1u) << target;
    }

    private static byte BitNumIntR(uint value, int bit, int target) =>
        (byte)(((value >> (31 - bit)) & 1u) << target);

    private static uint BitNumIntL(uint value, int bit, int target) =>
        ((value << bit) & 0x8000_0000u) >> target;

    private static int SBoxIndex(byte value) =>
        (value & 0x20) | ((value & 0x1F) >> 1) | ((value & 0x01) << 4);

    private static byte[][] CreateKeySchedule(ReadOnlySpan<byte> key, int keyOffset, bool encrypt)
    {
        var schedule = new byte[16][];
        for (var r = 0; r < 16; r++)
        {
            schedule[r] = new byte[6];
        }

        uint c = 0;
        for (var i = 0; i < 28; i++)
        {
            c |= BitNum(key, keyOffset, KeyPermC[i], 31 - i);
        }

        uint d = 0;
        for (var i = 0; i < 28; i++)
        {
            d |= BitNum(key, keyOffset, KeyPermD[i], 31 - i);
        }

        for (var round = 0; round < 16; round++)
        {
            var shift = KeyRoundShifts[round];
            c = ((c << shift) | (c >> (28 - shift))) & 0xFFFF_FFF0u;
            d = ((d << shift) | (d >> (28 - shift))) & 0xFFFF_FFF0u;

            var targetRound = encrypt ? round : 15 - round;
            var roundKey = schedule[targetRound];

            for (var j = 0; j < 24; j++)
            {
                roundKey[j / 8] |= BitNumIntR(c, KeyCompression[j], 7 - (j % 8));
            }

            // Preserve Tencent / QQMusicDecoder's historical (KeyCompression[j] - 27) D-register offset.
            for (var j = 24; j < 48; j++)
            {
                roundKey[j / 8] |= BitNumIntR(d, KeyCompression[j] - 27, 7 - (j % 8));
            }
        }

        return schedule;
    }

    private static void InitialPermutation(ReadOnlySpan<byte> input, out uint left, out uint right)
    {
        left =
            BitNum(input, 0, 57, 31) | BitNum(input, 0, 49, 30) | BitNum(input, 0, 41, 29) | BitNum(input, 0, 33, 28) |
            BitNum(input, 0, 25, 27) | BitNum(input, 0, 17, 26) | BitNum(input, 0,  9, 25) | BitNum(input, 0,  1, 24) |
            BitNum(input, 0, 59, 23) | BitNum(input, 0, 51, 22) | BitNum(input, 0, 43, 21) | BitNum(input, 0, 35, 20) |
            BitNum(input, 0, 27, 19) | BitNum(input, 0, 19, 18) | BitNum(input, 0, 11, 17) | BitNum(input, 0,  3, 16) |
            BitNum(input, 0, 61, 15) | BitNum(input, 0, 53, 14) | BitNum(input, 0, 45, 13) | BitNum(input, 0, 37, 12) |
            BitNum(input, 0, 29, 11) | BitNum(input, 0, 21, 10) | BitNum(input, 0, 13,  9) | BitNum(input, 0,  5,  8) |
            BitNum(input, 0, 63,  7) | BitNum(input, 0, 55,  6) | BitNum(input, 0, 47,  5) | BitNum(input, 0, 39,  4) |
            BitNum(input, 0, 31,  3) | BitNum(input, 0, 23,  2) | BitNum(input, 0, 15,  1) | BitNum(input, 0,  7,  0);

        right =
            BitNum(input, 0, 56, 31) | BitNum(input, 0, 48, 30) | BitNum(input, 0, 40, 29) | BitNum(input, 0, 32, 28) |
            BitNum(input, 0, 24, 27) | BitNum(input, 0, 16, 26) | BitNum(input, 0,  8, 25) | BitNum(input, 0,  0, 24) |
            BitNum(input, 0, 58, 23) | BitNum(input, 0, 50, 22) | BitNum(input, 0, 42, 21) | BitNum(input, 0, 34, 20) |
            BitNum(input, 0, 26, 19) | BitNum(input, 0, 18, 18) | BitNum(input, 0, 10, 17) | BitNum(input, 0,  2, 16) |
            BitNum(input, 0, 60, 15) | BitNum(input, 0, 52, 14) | BitNum(input, 0, 44, 13) | BitNum(input, 0, 36, 12) |
            BitNum(input, 0, 28, 11) | BitNum(input, 0, 20, 10) | BitNum(input, 0, 12,  9) | BitNum(input, 0,  4,  8) |
            BitNum(input, 0, 62,  7) | BitNum(input, 0, 54,  6) | BitNum(input, 0, 46,  5) | BitNum(input, 0, 38,  4) |
            BitNum(input, 0, 30,  3) | BitNum(input, 0, 22,  2) | BitNum(input, 0, 14,  1) | BitNum(input, 0,  6,  0);
    }

    private static void InverseInitialPermutation(uint left, uint right, Span<byte> output)
    {
        // Little-endian 32-bit word byte order: [3, 2, 1, 0, 7, 6, 5, 4]
        output[3] = (byte)(
            BitNumIntR(right,  7, 7) | BitNumIntR(left,  7, 6) | BitNumIntR(right, 15, 5) | BitNumIntR(left, 15, 4) |
            BitNumIntR(right, 23, 3) | BitNumIntR(left, 23, 2) | BitNumIntR(right, 31, 1) | BitNumIntR(left, 31, 0));

        output[2] = (byte)(
            BitNumIntR(right,  6, 7) | BitNumIntR(left,  6, 6) | BitNumIntR(right, 14, 5) | BitNumIntR(left, 14, 4) |
            BitNumIntR(right, 22, 3) | BitNumIntR(left, 22, 2) | BitNumIntR(right, 30, 1) | BitNumIntR(left, 30, 0));

        output[1] = (byte)(
            BitNumIntR(right,  5, 7) | BitNumIntR(left,  5, 6) | BitNumIntR(right, 13, 5) | BitNumIntR(left, 13, 4) |
            BitNumIntR(right, 21, 3) | BitNumIntR(left, 21, 2) | BitNumIntR(right, 29, 1) | BitNumIntR(left, 29, 0));

        output[0] = (byte)(
            BitNumIntR(right,  4, 7) | BitNumIntR(left,  4, 6) | BitNumIntR(right, 12, 5) | BitNumIntR(left, 12, 4) |
            BitNumIntR(right, 20, 3) | BitNumIntR(left, 20, 2) | BitNumIntR(right, 28, 1) | BitNumIntR(left, 28, 0));

        output[7] = (byte)(
            BitNumIntR(right,  3, 7) | BitNumIntR(left,  3, 6) | BitNumIntR(right, 11, 5) | BitNumIntR(left, 11, 4) |
            BitNumIntR(right, 19, 3) | BitNumIntR(left, 19, 2) | BitNumIntR(right, 27, 1) | BitNumIntR(left, 27, 0));

        output[6] = (byte)(
            BitNumIntR(right,  2, 7) | BitNumIntR(left,  2, 6) | BitNumIntR(right, 10, 5) | BitNumIntR(left, 10, 4) |
            BitNumIntR(right, 18, 3) | BitNumIntR(left, 18, 2) | BitNumIntR(right, 26, 1) | BitNumIntR(left, 26, 0));

        output[5] = (byte)(
            BitNumIntR(right,  1, 7) | BitNumIntR(left,  1, 6) | BitNumIntR(right,  9, 5) | BitNumIntR(left,  9, 4) |
            BitNumIntR(right, 17, 3) | BitNumIntR(left, 17, 2) | BitNumIntR(right, 25, 1) | BitNumIntR(left, 25, 0));

        output[4] = (byte)(
            BitNumIntR(right,  0, 7) | BitNumIntR(left,  0, 6) | BitNumIntR(right,  8, 5) | BitNumIntR(left,  8, 4) |
            BitNumIntR(right, 16, 3) | BitNumIntR(left, 16, 2) | BitNumIntR(right, 24, 1) | BitNumIntR(left, 24, 0));
    }

    private static uint Feistel(uint state, byte[] roundKey)
    {
        var t1 =
            BitNumIntL(state, 31,  0) | ((state & 0xF000_0000u) >> 1) | BitNumIntL(state,  4,  5) |
            BitNumIntL(state,  3,  6) | ((state & 0x0F00_0000u) >> 3) | BitNumIntL(state,  8, 11) |
            BitNumIntL(state,  7, 12) | ((state & 0x00F0_0000u) >> 5) | BitNumIntL(state, 12, 17) |
            BitNumIntL(state, 11, 18) | ((state & 0x000F_0000u) >> 7) | BitNumIntL(state, 16, 23);

        var t2 =
            BitNumIntL(state, 15,  0) | ((state & 0x0000_F000u) << 15) | BitNumIntL(state, 20,  5) |
            BitNumIntL(state, 19,  6) | ((state & 0x0000_0F00u) << 13) | BitNumIntL(state, 24, 11) |
            BitNumIntL(state, 23, 12) | ((state & 0x0000_00F0u) << 11) | BitNumIntL(state, 28, 17) |
            BitNumIntL(state, 27, 18) | ((state & 0x0000_000Fu) <<  9) | BitNumIntL(state,  0, 23);

        var e0 = (byte)(((t1 >> 24) & 0xFFu) ^ roundKey[0]);
        var e1 = (byte)(((t1 >> 16) & 0xFFu) ^ roundKey[1]);
        var e2 = (byte)(((t1 >>  8) & 0xFFu) ^ roundKey[2]);
        var e3 = (byte)(((t2 >> 24) & 0xFFu) ^ roundKey[3]);
        var e4 = (byte)(((t2 >> 16) & 0xFFu) ^ roundKey[4]);
        var e5 = (byte)(((t2 >>  8) & 0xFFu) ^ roundKey[5]);

        var substituted =
            ((uint)SBoxes[0][SBoxIndex((byte)(e0 >> 2))] << 28) |
            ((uint)SBoxes[1][SBoxIndex((byte)(((e0 & 0x03) << 4) | (e1 >> 4)))] << 24) |
            ((uint)SBoxes[2][SBoxIndex((byte)(((e1 & 0x0F) << 2) | (e2 >> 6)))] << 20) |
            ((uint)SBoxes[3][SBoxIndex((byte)(e2 & 0x3F))] << 16) |
            ((uint)SBoxes[4][SBoxIndex((byte)(e3 >> 2))] << 12) |
            ((uint)SBoxes[5][SBoxIndex((byte)(((e3 & 0x03) << 4) | (e4 >> 4)))] << 8) |
            ((uint)SBoxes[6][SBoxIndex((byte)(((e4 & 0x0F) << 2) | (e5 >> 6)))] << 4) |
            (uint)SBoxes[7][SBoxIndex((byte)(e5 & 0x3F))];

        return
            BitNumIntL(substituted, 15,  0) | BitNumIntL(substituted,  6,  1) | BitNumIntL(substituted, 19,  2) |
            BitNumIntL(substituted, 20,  3) | BitNumIntL(substituted, 28,  4) | BitNumIntL(substituted, 11,  5) |
            BitNumIntL(substituted, 27,  6) | BitNumIntL(substituted, 16,  7) | BitNumIntL(substituted,  0,  8) |
            BitNumIntL(substituted, 14,  9) | BitNumIntL(substituted, 22, 10) | BitNumIntL(substituted, 25, 11) |
            BitNumIntL(substituted,  4, 12) | BitNumIntL(substituted, 17, 13) | BitNumIntL(substituted, 30, 14) |
            BitNumIntL(substituted,  9, 15) | BitNumIntL(substituted,  1, 16) | BitNumIntL(substituted,  7, 17) |
            BitNumIntL(substituted, 23, 18) | BitNumIntL(substituted, 13, 19) | BitNumIntL(substituted, 31, 20) |
            BitNumIntL(substituted, 26, 21) | BitNumIntL(substituted,  2, 22) | BitNumIntL(substituted,  8, 23) |
            BitNumIntL(substituted, 18, 24) | BitNumIntL(substituted, 12, 25) | BitNumIntL(substituted, 29, 26) |
            BitNumIntL(substituted,  5, 27) | BitNumIntL(substituted, 21, 28) | BitNumIntL(substituted, 10, 29) |
            BitNumIntL(substituted,  3, 30) | BitNumIntL(substituted, 24, 31);
    }

    private static void CryptBlock(ReadOnlySpan<byte> input, Span<byte> output, byte[][] schedule)
    {
        InitialPermutation(input, out var left, out var right);

        for (var round = 0; round < 15; round++)
        {
            var previousRight = right;
            right = Feistel(right, schedule[round]) ^ left;
            left = previousRight;
        }

        left = Feistel(right, schedule[15]) ^ left;
        InverseInitialPermutation(left, right, output);
    }
}
