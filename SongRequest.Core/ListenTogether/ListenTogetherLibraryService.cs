using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Bridges the local library to a ListenTogether lobby: publishes sanitized
/// catalog pages, performs federated search and resolves queue rows back to
/// local files. Paths never leave this class.
/// </summary>
public sealed class ListenTogetherLibraryService
{
    public const int PageSize = 200;

    private readonly LibraryService _library;
    private readonly ListenTogetherClient _client;
    private readonly Func<string?> _selfMachineId;
    private readonly Func<string?> _selfMachineName;
    private readonly HashSet<string> _artworkUploaded = new(StringComparer.Ordinal);
    private readonly object _artworkLock = new();
    private readonly SemaphoreSlim _libraryArtworkGate = new(1, 1);
    private readonly HashSet<string> _audioUploaded = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _audioUploadGate = new(2, 2);

    public ListenTogetherLibraryService(LibraryService library, ListenTogetherClient client,
        Func<string?> selfMachineId, Func<string?> selfMachineName)
    {
        _library = library;
        _client = client;
        _selfMachineId = selfMachineId;
        _selfMachineName = selfMachineName;
    }

    /// <summary>Publishes the whole local library in bounded pages.</summary>
    public async Task<int> PublishLibraryAsync(string lobbyId,
        CancellationToken cancellationToken = default)
    {
        var songs = SnapshotSongs();
        for (int offset = 0; offset < songs.Count; offset += PageSize)
        {
            var page = songs.Skip(offset).Take(PageSize)
                .Select(ToCatalogSong).ToList();
            await _client.PublishLibraryPageAsync(lobbyId, page, offset == 0,
                cancellationToken).ConfigureAwait(false);
        }
        if (songs.Count == 0)
            await _client.PublishLibraryPageAsync(lobbyId,
                Array.Empty<ListenTogetherLibrarySong>(), reset: true,
                cancellationToken).ConfigureAwait(false);
        return songs.Count;
    }

    /// <summary>
    /// Returns the lobby's published catalogs without applying a text query.
    /// The music-player library view uses this to show every member's songs,
    /// not just the current machine's local library.
    /// </summary>
    public async Task<IReadOnlyList<ListenTogetherSearchResult>> BrowseAsync(string lobbyId,
        int limit = 100, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lobbyId))
            return Array.Empty<ListenTogetherSearchResult>();

        var remote = await _client.SearchLibraryAsync(lobbyId, string.Empty, limit,
            cancellationToken).ConfigureAwait(false);
        return remote
            .Select(song => new ListenTogetherSearchResult
            {
                Song = song,
                IsLocal = false,
                Sources = string.IsNullOrWhiteSpace(song.SourceMachineName)
                    ? new List<string>()
                    : new List<string> { song.SourceMachineName },
            })
            .OrderBy(result => result.Song.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(result => result.Song.Artist, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    /// <summary>Merges local hits with the lobby's remote library catalog.</summary>
    public async Task<IReadOnlyList<ListenTogetherSearchResult>> SearchAsync(string lobbyId,
        string query, int limit = 50, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<ListenTogetherSearchResult>();

        var merged = new Dictionary<string, ListenTogetherSearchResult>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var song in SearchLocal(query, limit))
        {
            Add(merged, ToCatalogSong(song), isLocal: true,
                _selfMachineName() ?? "This machine");
        }

        var remote = await _client.SearchLibraryAsync(lobbyId, query, limit,
            cancellationToken).ConfigureAwait(false);
        foreach (var song in remote)
            Add(merged, song, isLocal: false, song.SourceMachineName);

        return merged.Values
            .OrderBy(result => result.Song.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(result => result.Song.Artist, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    /// <summary>Makes a backend-relative media URL playable by FFmpeg.</summary>
    public string? ResolveStreamUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (AudioSourceFactory.IsStreamPath(url)) return url;
        string address = _client.ConfigAccessor()?.Address?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        try
        {
            var baseUri = new Uri(address, UriKind.Absolute);
            return new Uri(baseUri, url).ToString();
        }
        catch
        {
            return null;
        }
    }

    public LibrarySong? FindByPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (_library.Data)
            return _library.Data.Songs.FirstOrDefault(song =>
                string.Equals(song.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<LibrarySong> SearchLocal(string query, int limit = 50)
    {
        lock (_library.Data)
            return _library.Data.Search(query, limit).ToList();
    }

    /// <summary>Resolves a shared queue row to a local playable queue item.</summary>
    public Song? ResolveLocalSong(string songId)
    {
        LibrarySong? found;
        lock (_library.Data)
            found = _library.Data.FindSong(songId);
        if (found == null || !File.Exists(found.FilePath)) return null;

        return new Song(found.Title, found.Artist, null, found.Duration, found.FilePath)
        {
            PerceivedLoudness = found.PerceivedLoudness,
        };
    }

    /// <summary>Encodes and uploads source audio for local rows in the queue.</summary>
    public async Task UploadQueueAudioAsync(string lobbyId, ListenTogetherLobby? lobby,
        int qualityKbps, CancellationToken cancellationToken = default)
    {
        if (lobby == null) return;
        string? self = _selfMachineId();
        // The host already has the source file; only guests upload encoded audio
        // for the host to fetch.
        if (string.Equals(lobby.HostMachineId, self, StringComparison.Ordinal)) return;
        foreach (var item in lobby.Queue.Where(item =>
                     string.Equals(item.SourceMachineId, self, StringComparison.Ordinal)))
        {
            string key = lobbyId + "|" + item.SongId;
            if (!_audioUploaded.Add(key)) continue;
            LibrarySong? song;
            lock (_library.Data) song = _library.Data.FindSong(item.SongId);
            if (song == null || !File.Exists(song.FilePath))
            {
                _audioUploaded.Remove(key);
                continue;
            }
            await _audioUploadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                byte[] encoded = await EncodeOpusAsync(song.FilePath, qualityKbps,
                    cancellationToken).ConfigureAwait(false);
                if (encoded.Length == 0)
                {
                    _audioUploaded.Remove(key);
                    continue;
                }
                await _client.UploadMediaAsync(lobbyId, item.SongId, encoded,
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _audioUploaded.Remove(key);
                // The host falls back to skipping unavailable remote sources.
            }
            finally
            {
                _audioUploadGate.Release();
            }
        }
    }

    private static async Task<byte[]> EncodeOpusAsync(string path, int qualityKbps,
        CancellationToken ct)
    {
        string ffmpeg = FFmpegLocator.FindFfmpeg()
            ?? throw new FileNotFoundException("FFmpeg is required for ListenTogether.");
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = ffmpeg,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        void Arg(string value) => psi.ArgumentList.Add(value);
        Arg("-hide_banner"); Arg("-loglevel"); Arg("error");
        Arg("-i"); Arg(path);
        Arg("-vn"); Arg("-sn"); Arg("-dn");
        Arg("-c:a"); Arg("libopus");
        Arg("-b:a"); Arg($"{ListenTogetherAudioQuality.Normalize(qualityKbps)}k");
        Arg("-ar"); Arg("48000"); Arg("-ac"); Arg("2");
        Arg("-f"); Arg("ogg"); Arg("pipe:1");
        using var process = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start FFmpeg.");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        using var output = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(output, ct).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return output.ToArray();
    }

    /// <summary>Uploads cached artwork for local rows in the shared queue.</summary>
    public async Task UploadQueueArtworkAsync(string lobbyId, ListenTogetherLobby? lobby,
        CancellationToken cancellationToken = default)
    {
        if (lobby == null) return;
        string? self = _selfMachineId();
        foreach (var item in lobby.Queue.Where(item =>
                     string.Equals(item.SourceMachineId, self, StringComparison.Ordinal)))
        {
            string key = lobbyId + "|" + item.SongId;
            bool added;
            lock (_artworkLock) added = _artworkUploaded.Add(key);
            if (!added) continue;
            if (!TryReadArtwork(item.SongId, out var data, out var mime))
            {
                lock (_artworkLock) _artworkUploaded.Remove(key);
                continue;
            }
            try
            {
                await _client.UploadArtworkAsync(lobbyId, item.SongId, data, mime,
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                lock (_artworkLock) _artworkUploaded.Remove(key);
                // Artwork is optional; queue/playback must not fail because of it.
            }
        }
    }

    /// <summary>
    /// Uploads cached artwork for every published library song so the browser
    /// library can show more than the handful of rows that happen to be queued.
    /// </summary>
    public async Task UploadLibraryArtworkAsync(string lobbyId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(lobbyId)) return;
        if (!await _libraryArtworkGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return;
        try
        {
            var songs = SnapshotSongs();
            await Parallel.ForEachAsync(songs,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 4,
                    CancellationToken = cancellationToken,
                },
                async (song, token) =>
                {
                    string key = lobbyId + "|" + song.Id;
                    bool added;
                    lock (_artworkLock) added = _artworkUploaded.Add(key);
                    if (!added) return;
                    if (!TryReadArtwork(song.Id, out var data, out var mime))
                    {
                        lock (_artworkLock) _artworkUploaded.Remove(key);
                        return;
                    }
                    try
                    {
                        await _client.UploadArtworkAsync(lobbyId, song.Id, data, mime,
                            token).ConfigureAwait(false);
                    }
                    catch
                    {
                        lock (_artworkLock) _artworkUploaded.Remove(key);
                        // Artwork is optional; keep publishing/playback working.
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _libraryArtworkGate.Release();
        }
    }

    /// <summary>Reads cached artwork for upload; returns null when absent/too large.</summary>
    public bool TryReadArtwork(string songId, out byte[] data, out string mime)
    {
        data = Array.Empty<byte>();
        mime = "image/jpeg";
        LibrarySong? found;
        lock (_library.Data)
            found = _library.Data.FindSong(songId);
        if (found == null || string.IsNullOrWhiteSpace(found.ThumbnailPath))
            return false;
        try
        {
            var info = new FileInfo(found.ThumbnailPath);
            if (!info.Exists || info.Length <= 0 || info.Length > 128 * 1024) return false;
            data = File.ReadAllBytes(found.ThumbnailPath);
            mime = Path.GetExtension(found.ThumbnailPath).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                _ => "image/jpeg",
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    private List<LibrarySong> SnapshotSongs()
    {
        lock (_library.Data)
            return _library.Data.Songs
                .Where(song => song.FileStatus == FileStatus.Present)
                .ToList();
    }

    private ListenTogetherLibrarySong ToCatalogSong(LibrarySong song) => new()
    {
        SongId = song.Id,
        SourceMachineId = _selfMachineId() ?? string.Empty,
        SourceMachineName = _selfMachineName() ?? string.Empty,
        Title = song.Title,
        Artist = song.Artist,
        Album = song.Album,
        DurationMs = (long)Math.Max(0, song.Duration.TotalMilliseconds),
        FileKey = song.Id,
        Availability = song.FileStatus == FileStatus.Present ? "ready" : "unavailable",
    };

    private static void Add(Dictionary<string, ListenTogetherSearchResult> merged,
        ListenTogetherLibrarySong song, bool isLocal, string sourceName)
    {
        string key = string.Join("|",
            (song.Title ?? string.Empty).Trim().ToLowerInvariant(),
            (song.Artist ?? string.Empty).Trim().ToLowerInvariant(),
            Math.Round(song.DurationMs / 1000.0).ToString("0", CultureInfo.InvariantCulture));
        if (!merged.TryGetValue(key, out var result))
        {
            result = new ListenTogetherSearchResult
            {
                Song = song,
                IsLocal = isLocal,
            };
            merged[key] = result;
        }
        else
        {
            result.IsLocal |= isLocal;
        }
        if (!string.IsNullOrWhiteSpace(sourceName) && !result.Sources.Contains(sourceName))
            result.Sources.Add(sourceName);
    }
}
