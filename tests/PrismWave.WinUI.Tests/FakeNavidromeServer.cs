using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PrismWave_WinUI.Tests;

/// <summary>
/// Real local HTTP/1.1 test server implementing OpenSubsonic / Navidrome REST API v1.16.1
/// with zero third-party dependencies, atomic ephemeral port binding, strict MD5 salt+token auth,
/// real PCM WAV streaming with HTTP Range support, real PNG cover generation, and structured lyrics.
/// </summary>
public sealed class FakeNavidromeServer : IDisposable
{
    public enum Search3Behavior
    {
        Normal,
        ReturnEmpty,
        ReturnSubsonicError
    }

    public sealed record SongSpec(
        string Id,
        string Title,
        string Artist,
        string Album,
        string AlbumId,
        int DurationSeconds = 5,
        string? AlbumArtist = null,
        string? Genre = "Indie",
        string? CoverArtId = null,
        int BitRateKbps = 1411,
        int SamplingRateHz = 44100,
        int ChannelCount = 2,
        long SizeBytes = 0,
        string Suffix = "wav",
        string ContentType = "audio/wav",
        bool Starred = false,
        IReadOnlyList<(long StartMs, string Text)>? StructuredLyrics = null,
        string? LegacyLyrics = null,
        byte[]? CustomAudioBytes = null);

    public sealed record RecordedRequest(
        string Method,
        string Path,
        IReadOnlyDictionary<string, string> Query,
        IReadOnlyDictionary<string, string> Headers);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly List<SongSpec> _songs = new();
    private readonly ConcurrentDictionary<string, bool> _starred = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]> _coverPngCache = new(StringComparer.Ordinal);
    private readonly byte[] _defaultWavBytes;
    private int _streamRequests;
    private int _rangeRequests;
    private int _coverRequests;
    private int _plaintextPasswordSeen;
    private volatile bool _disposed;

    public FakeNavidromeServer(
        string username = "testuser",
        string password = "testpassword",
        string basePath = "",
        double defaultWavDurationSeconds = 5.0)
    {
        Username = username;
        Password = password;
        BasePath = NormalizeBasePath(basePath);
        _defaultWavBytes = GeneratePcmWav(defaultWavDurationSeconds, sampleRate: 44100, channels: 1, frequencyHz: 440.0);

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string BasePath { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}{BasePath}";
    public string Username { get; set; }
    public string Password { get; set; }
    public string ServerType { get; set; } = "navidrome";
    public string ServerVersion { get; set; } = "0.53.3";
    public string ApiVersion { get; set; } = "1.16.1";
    public bool NonSubsonicMode { get; set; }
    public HttpStatusCode? ForceHttpStatus { get; set; }
    public HttpStatusCode? StreamFailureStatus { get; set; }
    public Search3Behavior Search3Mode { get; set; } = Search3Behavior.Normal;

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();
    public ConcurrentQueue<string> StarredSongIds { get; } = new();
    public ConcurrentQueue<string> UnstarredSongIds { get; } = new();
    public int StreamRequests => Volatile.Read(ref _streamRequests);
    public int RangeRequests => Volatile.Read(ref _rangeRequests);
    public int CoverRequests => Volatile.Read(ref _coverRequests);
    public bool PlaintextPasswordParamSeen => Volatile.Read(ref _plaintextPasswordSeen) > 0;

    public void AddSong(SongSpec song)
    {
        lock (_songs)
        {
            _songs.Add(song);
        }

        _starred[song.Id] = song.Starred;
    }

    public void SetSongs(IEnumerable<SongSpec> songs)
    {
        lock (_songs)
        {
            _songs.Clear();
            _starred.Clear();
            foreach (var song in songs)
            {
                _songs.Add(song);
                _starred[song.Id] = song.Starred;
            }
        }
    }

    public bool IsStarred(string songId) => _starred.TryGetValue(songId, out var value) && value;

    public void SetCoverColor(string coverArtId, byte r, byte g, byte b)
    {
        _coverPngCache[coverArtId] = CreateSolidPng(32, 32, r, g, b, 255);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
            _listener.Stop();
        }
        catch
        {
        }

        try
        {
            _acceptLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }

        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            try
            {
                await using var stream = client.GetStream();
                stream.ReadTimeout = 10_000;
                stream.WriteTimeout = 10_000;

                var requestHeader = await ReadRequestHeaderAsync(stream, ct).ConfigureAwait(false);
                if (requestHeader is null)
                {
                    return;
                }

                var lines = requestHeader.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0)
                {
                    return;
                }

                var requestLineParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (requestLineParts.Length < 2)
                {
                    await WriteResponseAsync(stream, HttpStatusCode.BadRequest, "text/plain", "Bad Request"u8.ToArray(), false, null, ct).ConfigureAwait(false);
                    return;
                }

                var method = requestLineParts[0].ToUpperInvariant();
                var rawTarget = requestLineParts[1];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (var i = 1; i < lines.Length; i++)
                {
                    var colon = lines[i].IndexOf(':');
                    if (colon > 0)
                    {
                        var key = lines[i][..colon].Trim();
                        var value = lines[i][(colon + 1)..].Trim();
                        headers[key] = value;
                    }
                }

                var questionIndex = rawTarget.IndexOf('?');
                var path = questionIndex >= 0 ? rawTarget[..questionIndex] : rawTarget;
                var queryString = questionIndex >= 0 ? rawTarget[(questionIndex + 1)..] : string.Empty;
                var query = ParseQuery(queryString);
                if (query.ContainsKey("p"))
                {
                    Interlocked.Exchange(ref _plaintextPasswordSeen, 1);
                }

                Requests.Enqueue(new RecordedRequest(method, path, query, headers));

                await RouteRequestAsync(stream, method, path, query, headers, ct).ConfigureAwait(false);
            }
            catch
            {
                // Client disconnects (e.g. mpv closing connection during seek) are expected.
            }
        }
    }

    private async Task RouteRequestAsync(
        NetworkStream stream,
        string method,
        string path,
        Dictionary<string, string> query,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        var headOnly = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);

        if (ForceHttpStatus is { } forcedStatus)
        {
            await WriteResponseAsync(stream, forcedStatus, "text/plain", Encoding.UTF8.GetBytes($"Forced {(int)forcedStatus}"), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        if (NonSubsonicMode)
        {
            var html = Encoding.UTF8.GetBytes("<!doctype html><html><body><h1>Welcome to Proxy</h1></body></html>");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "text/html; charset=utf-8", html, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var restPrefix = $"{BasePath}/rest/";
        if (!path.StartsWith(restPrefix, StringComparison.Ordinal))
        {
            await WriteResponseAsync(stream, HttpStatusCode.NotFound, "text/plain", "Not Found"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var endpoint = path[restPrefix.Length..];
        if (!ValidateAuth(query))
        {
            var authError = SerializeSubsonicError(40, "Wrong username or password");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", authError, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        switch (endpoint)
        {
            case "ping.view":
            {
                var body = SerializeSubsonicOk(new Dictionary<string, object?>());
                await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", body, headOnly, null, ct).ConfigureAwait(false);
                break;
            }
            case "search3.view":
            {
                await HandleSearch3Async(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "getAlbumList2.view":
            {
                await HandleGetAlbumList2Async(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "getAlbum.view":
            {
                await HandleGetAlbumAsync(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "stream.view":
            {
                await HandleStreamAsync(stream, query, headers, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "getCoverArt.view":
            {
                await HandleGetCoverArtAsync(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "getLyricsBySongId.view":
            {
                await HandleGetLyricsBySongIdAsync(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "getLyrics.view":
            {
                await HandleGetLyricsAsync(stream, query, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "star.view":
            {
                await HandleStarToggleAsync(stream, query, starred: true, headOnly, ct).ConfigureAwait(false);
                break;
            }
            case "unstar.view":
            {
                await HandleStarToggleAsync(stream, query, starred: false, headOnly, ct).ConfigureAwait(false);
                break;
            }
            default:
            {
                await WriteResponseAsync(stream, HttpStatusCode.NotFound, "text/plain", "Unknown endpoint"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
                break;
            }
        }
    }

    private async Task HandleSearch3Async(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        if (Search3Mode == Search3Behavior.ReturnSubsonicError)
        {
            var err = SerializeSubsonicError(0, "search3 not supported");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", err, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        if (Search3Mode == Search3Behavior.ReturnEmpty)
        {
            var empty = SerializeSubsonicOk(new Dictionary<string, object?>
            {
                ["searchResult3"] = new Dictionary<string, object?> { ["song"] = Array.Empty<object>() }
            });
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", empty, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var songCount = query.TryGetValue("songCount", out var rawCount) && int.TryParse(rawCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c)
            ? Math.Max(0, c)
            : 20;
        var songOffset = query.TryGetValue("songOffset", out var rawOffset) && int.TryParse(rawOffset, NumberStyles.Integer, CultureInfo.InvariantCulture, out var o)
            ? Math.Max(0, o)
            : 0;

        List<SongSpec> snapshot;
        lock (_songs)
        {
            snapshot = _songs.Skip(songOffset).Take(songCount).ToList();
        }

        var payload = SerializeSubsonicOk(new Dictionary<string, object?>
        {
            ["searchResult3"] = new Dictionary<string, object?>
            {
                ["song"] = snapshot.Select(BuildSongJson).ToArray()
            }
        });
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleGetAlbumList2Async(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        var size = query.TryGetValue("size", out var rawSize) && int.TryParse(rawSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
            ? Math.Max(0, s)
            : 10;
        var offset = query.TryGetValue("offset", out var rawOffset) && int.TryParse(rawOffset, NumberStyles.Integer, CultureInfo.InvariantCulture, out var o)
            ? Math.Max(0, o)
            : 0;

        List<object> albums;
        lock (_songs)
        {
            albums = _songs
                .GroupBy(song => song.AlbumId, StringComparer.Ordinal)
                .OrderBy(group => group.First().Album, StringComparer.OrdinalIgnoreCase)
                .Skip(offset)
                .Take(size)
                .Select(group =>
                {
                    var first = group.First();
                    var item = new Dictionary<string, object?>
                    {
                        ["id"] = group.Key,
                        ["name"] = first.Album,
                        ["artist"] = first.AlbumArtist ?? first.Artist,
                        ["songCount"] = group.Count(),
                        ["duration"] = group.Sum(item => item.DurationSeconds),
                        ["genre"] = first.Genre
                    };
                    if (!string.IsNullOrWhiteSpace(first.CoverArtId))
                    {
                        item["coverArt"] = first.CoverArtId;
                    }

                    return (object)item;
                })
                .ToList();
        }

        var payload = SerializeSubsonicOk(new Dictionary<string, object?>
        {
            ["albumList2"] = new Dictionary<string, object?>
            {
                ["album"] = albums
            }
        });
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleGetAlbumAsync(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        if (!query.TryGetValue("id", out var albumId) || string.IsNullOrWhiteSpace(albumId))
        {
            var err = SerializeSubsonicError(10, "Missing required parameter: id");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", err, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        List<SongSpec> albumSongs;
        lock (_songs)
        {
            albumSongs = _songs.Where(song => string.Equals(song.AlbumId, albumId, StringComparison.Ordinal)).ToList();
        }

        if (albumSongs.Count == 0)
        {
            var err = SerializeSubsonicError(70, "Album not found");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", err, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var first = albumSongs[0];
        var albumObj = new Dictionary<string, object?>
        {
            ["id"] = albumId,
            ["name"] = first.Album,
            ["artist"] = first.AlbumArtist ?? first.Artist,
            ["genre"] = first.Genre,
            ["song"] = albumSongs.Select(BuildSongJson).ToArray()
        };
        if (!string.IsNullOrWhiteSpace(first.CoverArtId))
        {
            albumObj["coverArt"] = first.CoverArtId;
        }

        var payload = SerializeSubsonicOk(new Dictionary<string, object?> { ["album"] = albumObj });
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleStreamAsync(
        NetworkStream stream,
        Dictionary<string, string> query,
        Dictionary<string, string> headers,
        bool headOnly,
        CancellationToken ct)
    {
        Interlocked.Increment(ref _streamRequests);

        if (StreamFailureStatus is { } failStatus)
        {
            await WriteResponseAsync(stream, failStatus, "text/plain", "Stream failed"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        if (!query.TryGetValue("id", out var songId) || string.IsNullOrWhiteSpace(songId))
        {
            await WriteResponseAsync(stream, HttpStatusCode.BadRequest, "text/plain", "Missing id"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        SongSpec? song;
        lock (_songs)
        {
            song = _songs.FirstOrDefault(item => string.Equals(item.Id, songId, StringComparison.Ordinal));
        }

        if (song is null)
        {
            await WriteResponseAsync(stream, HttpStatusCode.NotFound, "text/plain", "Song not found"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var audioBytes = song.CustomAudioBytes ?? _defaultWavBytes;
        var contentType = string.IsNullOrWhiteSpace(song.ContentType) ? "audio/wav" : song.ContentType;
        var totalLength = audioBytes.Length;

        if (headers.TryGetValue("Range", out var rangeHeader) && TryParseByteRange(rangeHeader, totalLength, out var start, out var end))
        {
            Interlocked.Increment(ref _rangeRequests);
            var sliceLength = end - start + 1;
            var slice = new byte[sliceLength];
            Buffer.BlockCopy(audioBytes, start, slice, 0, sliceLength);
            var extraHeaders = new Dictionary<string, string>
            {
                ["Accept-Ranges"] = "bytes",
                ["Content-Range"] = $"bytes {start}-{end}/{totalLength}"
            };
            await WriteResponseAsync(stream, HttpStatusCode.PartialContent, contentType, slice, headOnly, extraHeaders, ct).ConfigureAwait(false);
            return;
        }

        var fullHeaders = new Dictionary<string, string>
        {
            ["Accept-Ranges"] = "bytes"
        };
        await WriteResponseAsync(stream, HttpStatusCode.OK, contentType, audioBytes, headOnly, fullHeaders, ct).ConfigureAwait(false);
    }

    private async Task HandleGetCoverArtAsync(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        Interlocked.Increment(ref _coverRequests);

        if (!query.TryGetValue("id", out var coverId) || string.IsNullOrWhiteSpace(coverId))
        {
            await WriteResponseAsync(stream, HttpStatusCode.NotFound, "text/plain", "Cover not found"u8.ToArray(), headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        var pngBytes = _coverPngCache.GetOrAdd(coverId, static id =>
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id));
            return CreateSolidPng(32, 32, (byte)(64 + (hash[0] % 160)), (byte)(64 + (hash[1] % 160)), (byte)(64 + (hash[2] % 160)), 255);
        });

        await WriteResponseAsync(stream, HttpStatusCode.OK, "image/png", pngBytes, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleGetLyricsBySongIdAsync(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        query.TryGetValue("id", out var songId);
        SongSpec? song;
        lock (_songs)
        {
            song = _songs.FirstOrDefault(item => string.Equals(item.Id, songId, StringComparison.Ordinal));
        }

        object[] structured = song?.StructuredLyrics is { Count: > 0 } lines
            ?
            [
                new Dictionary<string, object?>
                {
                    ["displayArtist"] = song.Artist,
                    ["displayTitle"] = song.Title,
                    ["lang"] = "und",
                    ["synced"] = true,
                    ["line"] = lines.Select(line => new Dictionary<string, object?>
                    {
                        ["start"] = line.StartMs,
                        ["value"] = line.Text
                    }).ToArray()
                }
            ]
            : Array.Empty<object>();

        var payload = SerializeSubsonicOk(new Dictionary<string, object?>
        {
            ["lyricsList"] = new Dictionary<string, object?>
            {
                ["structuredLyrics"] = structured
            }
        });
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleGetLyricsAsync(NetworkStream stream, Dictionary<string, string> query, bool headOnly, CancellationToken ct)
    {
        query.TryGetValue("artist", out var artist);
        query.TryGetValue("title", out var title);
        SongSpec? song;
        lock (_songs)
        {
            song = _songs.FirstOrDefault(item =>
                (!string.IsNullOrWhiteSpace(title) && string.Equals(item.Title, title, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(artist) || string.Equals(item.Artist, artist, StringComparison.OrdinalIgnoreCase)));
        }

        var lyricsObj = new Dictionary<string, object?>();
        if (!string.IsNullOrWhiteSpace(song?.LegacyLyrics))
        {
            lyricsObj["artist"] = song.Artist;
            lyricsObj["title"] = song.Title;
            lyricsObj["value"] = song.LegacyLyrics;
        }

        var payload = SerializeSubsonicOk(new Dictionary<string, object?> { ["lyrics"] = lyricsObj });
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private async Task HandleStarToggleAsync(NetworkStream stream, Dictionary<string, string> query, bool starred, bool headOnly, CancellationToken ct)
    {
        if (!query.TryGetValue("id", out var songId) || string.IsNullOrWhiteSpace(songId))
        {
            var err = SerializeSubsonicError(10, "Missing required parameter: id");
            await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", err, headOnly, null, ct).ConfigureAwait(false);
            return;
        }

        _starred[songId] = starred;
        if (starred)
        {
            StarredSongIds.Enqueue(songId);
        }
        else
        {
            UnstarredSongIds.Enqueue(songId);
        }

        var payload = SerializeSubsonicOk(new Dictionary<string, object?>());
        await WriteResponseAsync(stream, HttpStatusCode.OK, "application/json; charset=utf-8", payload, headOnly, null, ct).ConfigureAwait(false);
    }

    private Dictionary<string, object?> BuildSongJson(SongSpec song)
    {
        var size = song.SizeBytes > 0
            ? song.SizeBytes
            : (song.CustomAudioBytes?.Length ?? _defaultWavBytes.Length);
        var obj = new Dictionary<string, object?>
        {
            ["id"] = song.Id,
            ["title"] = song.Title,
            ["artist"] = song.Artist,
            ["album"] = song.Album,
            ["albumId"] = song.AlbumId,
            ["duration"] = song.DurationSeconds,
            ["bitRate"] = song.BitRateKbps,
            ["samplingRate"] = song.SamplingRateHz,
            ["channelCount"] = song.ChannelCount,
            ["size"] = size,
            ["suffix"] = song.Suffix,
            ["contentType"] = song.ContentType
        };

        if (!string.IsNullOrWhiteSpace(song.AlbumArtist))
        {
            obj["albumArtist"] = song.AlbumArtist;
            obj["displayAlbumArtist"] = song.AlbumArtist;
        }

        if (!string.IsNullOrWhiteSpace(song.Genre))
        {
            obj["genre"] = song.Genre;
        }

        if (!string.IsNullOrWhiteSpace(song.CoverArtId))
        {
            obj["coverArt"] = song.CoverArtId;
        }

        if (IsStarred(song.Id))
        {
            obj["starred"] = "2026-01-15T08:30:00Z";
        }

        return obj;
    }

    private bool ValidateAuth(Dictionary<string, string> query)
    {
        if (!query.TryGetValue("u", out var user)
            || !query.TryGetValue("s", out var salt)
            || !query.TryGetValue("t", out var token)
            || string.IsNullOrEmpty(salt)
            || string.IsNullOrEmpty(token))
        {
            return false;
        }

        if (!string.Equals(user, Username, StringComparison.Ordinal))
        {
            return false;
        }

        var expectedHash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Password + salt))).ToLowerInvariant();
        return string.Equals(token, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private byte[] SerializeSubsonicOk(Dictionary<string, object?> bodyFields)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["status"] = "ok",
            ["version"] = ApiVersion,
            ["type"] = ServerType,
            ["serverVersion"] = ServerVersion,
            ["openSubsonic"] = true
        };
        foreach (var pair in bodyFields)
        {
            envelope[pair.Key] = pair.Value;
        }

        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["subsonic-response"] = envelope });
    }

    private byte[] SerializeSubsonicError(int code, string message)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["status"] = "failed",
            ["version"] = ApiVersion,
            ["type"] = ServerType,
            ["serverVersion"] = ServerVersion,
            ["openSubsonic"] = true,
            ["error"] = new Dictionary<string, object?>
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?> { ["subsonic-response"] = envelope });
    }

    private static async Task<string?> ReadRequestHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (ms.Length < 65536)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            ms.Write(buffer, 0, read);
            var text = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0)
            {
                return text[..headerEnd];
            }
        }

        return null;
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        HttpStatusCode status,
        string contentType,
        byte[] body,
        bool headOnly,
        Dictionary<string, string>? extraHeaders,
        CancellationToken ct)
    {
        var reason = status switch
        {
            HttpStatusCode.OK => "OK",
            HttpStatusCode.PartialContent => "Partial Content",
            HttpStatusCode.BadRequest => "Bad Request",
            HttpStatusCode.NotFound => "Not Found",
            HttpStatusCode.InternalServerError => "Internal Server Error",
            HttpStatusCode.ServiceUnavailable => "Service Unavailable",
            _ => status.ToString()
        };

        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {(int)status} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        if (extraHeaders is not null)
        {
            foreach (var pair in extraHeaders)
            {
                sb.Append($"{pair.Key}: {pair.Value}\r\n");
            }
        }

        sb.Append("Connection: close\r\n\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
        {
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string> ParseQuery(string queryString)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(queryString))
        {
            return map;
        }

        foreach (var pair in queryString.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0)
            {
                map[DecodeQueryComponent(pair)] = string.Empty;
            }
            else
            {
                map[DecodeQueryComponent(pair[..eq])] = DecodeQueryComponent(pair[(eq + 1)..]);
            }
        }

        return map;
    }

    private static string DecodeQueryComponent(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

    private static bool TryParseByteRange(string header, int totalLength, out int start, out int end)
    {
        start = 0;
        end = totalLength - 1;
        if (string.IsNullOrWhiteSpace(header)
            || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = header["bytes=".Length..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();
        if (left.Length == 0)
        {
            if (!int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
            {
                return false;
            }

            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return start <= end;
        }

        if (!int.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) || start < 0 || start >= totalLength)
        {
            return false;
        }

        if (right.Length == 0)
        {
            end = totalLength - 1;
            return true;
        }

        if (!int.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out end) || end < start)
        {
            return false;
        }

        end = Math.Min(end, totalLength - 1);
        return true;
    }

    private static string NormalizeBasePath(string basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath))
        {
            return string.Empty;
        }

        var trimmed = basePath.Trim().Trim('/');
        return trimmed.Length == 0 ? string.Empty : "/" + trimmed;
    }

    /// <summary>
    /// Generates a real decodable PCM 16-bit WAV byte array (valid RIFF/WAVE header + sine wave).
    /// </summary>
    public static byte[] GeneratePcmWav(double durationSeconds, int sampleRate = 44100, int channels = 1, double frequencyHz = 440.0)
    {
        var totalSamples = Math.Max(1, (int)(durationSeconds * sampleRate));
        const int bitsPerSample = 16;
        var blockAlign = channels * (bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;
        var dataSize = totalSamples * blockAlign;

        using var ms = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16); // PCM chunk size
        writer.Write((short)1); // PCM format
        writer.Write((short)channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write((short)blockAlign);
        writer.Write((short)bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataSize);

        for (var i = 0; i < totalSamples; i++)
        {
            var sample = (short)(Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate) * 6000);
            for (var ch = 0; ch < channels; ch++)
            {
                writer.Write(sample);
            }
        }

        writer.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Generates a minimal, spec-compliant RGBA PNG image using .NET ZLibStream + CRC32 (zero third-party deps).
    /// </summary>
    public static byte[] CreateSolidPng(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR
        var ihdr = new byte[13];
        WriteBigEndianInt32(ihdr, 0, width);
        WriteBigEndianInt32(ihdr, 4, height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WritePngChunk(output, "IHDR"u8, ihdr);

        // Raw scanlines: 1 filter byte (0) + width * 4 RGBA bytes per row
        var raw = new byte[height * (1 + width * 4)];
        var offset = 0;
        for (var y = 0; y < height; y++)
        {
            raw[offset++] = 0;
            for (var x = 0; x < width; x++)
            {
                raw[offset++] = r;
                raw[offset++] = g;
                raw[offset++] = b;
                raw[offset++] = a;
            }
        }

        byte[] compressed;
        using (var zlibBuffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zlibBuffer, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(raw, 0, raw.Length);
            }

            compressed = zlibBuffer.ToArray();
        }

        WritePngChunk(output, "IDAT"u8, compressed);
        WritePngChunk(output, "IEND"u8, Array.Empty<byte>());
        return output.ToArray();
    }

    private static void WritePngChunk(Stream output, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        WriteBigEndianInt32(lenBytes, 0, data.Length);
        output.Write(lenBytes);
        output.Write(type);
        output.Write(data, 0, data.Length);

        var crc = ComputeCrc32(type, data);
        Span<byte> crcBytes = stackalloc byte[4];
        WriteBigEndianInt32(crcBytes, 0, unchecked((int)crc));
        output.Write(crcBytes);
    }

    private static void WriteBigEndianInt32(Span<byte> destination, int offset, int value)
    {
        destination[offset] = (byte)((value >> 24) & 0xFF);
        destination[offset + 1] = (byte)((value >> 16) & 0xFF);
        destination[offset + 2] = (byte)((value >> 8) & 0xFF);
        destination[offset + 3] = (byte)(value & 0xFF);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return crc;
    }
}
