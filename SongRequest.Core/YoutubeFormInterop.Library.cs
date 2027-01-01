using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite;

public partial class YoutubeFormInterop
{
    private async Task<object> ScanLibraryAsync()
    {
        _libraryService.SyncConfig();

        // Subscribe to progress events and forward them to the admin window
        void OnProgress(double pct, string msg)
        {
            SendEvent("libraryScanProgress", new { progress = pct, message = msg });
        }
        void OnCompleted(LibraryScanResult res)
        {
            _libraryService.ScanProgress -= OnProgress;
            _libraryService.ScanCompleted -= OnCompleted;
            NotifyLibraryScanned(res);
        }

        _libraryService.ScanProgress += OnProgress;
        _libraryService.ScanCompleted += OnCompleted;

        var result = await _libraryService.ScanAsync().ConfigureAwait(false);

        // Safety: ensure unsubscription if event already fired
        _libraryService.ScanProgress -= OnProgress;
        _libraryService.ScanCompleted -= OnCompleted;

        return new
        {
            success = true,
            filesFound = result.FilesFound,
            songsAdded = result.SongsAdded,
            songsUpdated = result.SongsUpdated,
            songsMissing = result.SongsMissing,
            errorCount = result.Errors.Count,
            errors = result.Errors.Take(20).ToList()
        };
    }

    private object GetLibraryStatus()
    {
        var data = _libraryService.Data;
        return new
        {
            totalSongs = data.Songs.Count,
            totalMissing = data.Songs.Count(s => s.IsMissing),
            totalHashDuplicates = data.Songs.Count(s => s.IsHashDuplicate),
            totalMetadataDuplicates = data.Songs.Count(s => s.HasMetadataDuplicates),
            lastScanUtc = data.LastScanUtc,
            scanFolders = data.Config.ScanFolders,
            extensions = data.Config.AllowedExtensions,
            autoScanOnStartup = data.Config.AutoScanOnStartup,
            autoAddDownloads = data.Config.AutoAddDownloadsToLibrary,
            removeMissing = data.Config.RemoveMissingOnScan,
            recommendationsEnabled = ConfigService.Instance.Current?.LibraryRecommendationsEnabled ?? true
        };
    }

    private async Task<object> GetLibrarySongsAsync(JObject msg)
    {
        var data = _libraryService.Data;
        var page = msg["page"]?.ToObject<int>() ?? 1;
        var pageSize = msg["pageSize"]?.ToObject<int>() ?? 50;
        var sortBy = msg["sortBy"]?.ToString() ?? "dateAdded";
        var desc = msg["descending"]?.ToObject<bool>() ?? true;
        var filterMissing = msg["filterMissing"]?.ToObject<bool>() ?? false;
        var filterDuplicates = msg["filterDuplicates"]?.ToString() ?? "all"; // all, hash, metadata, none

        IEnumerable<LibrarySong> query = data.Songs;

        if (filterMissing)
            query = query.Where(s => !s.IsMissing);

        query = filterDuplicates switch
        {
            "hash" => query.Where(s => s.IsHashDuplicate),
            "metadata" => query.Where(s => s.HasMetadataDuplicates),
            "none" => query.Where(s => !s.IsHashDuplicate && !s.HasMetadataDuplicates),
            _ => query
        };

        query = sortBy.ToLowerInvariant() switch
        {
            "title" => desc ? query.OrderByDescending(s => s.Title) : query.OrderBy(s => s.Title),
            "artist" => desc ? query.OrderByDescending(s => s.Artist) : query.OrderBy(s => s.Artist),
            "album" => desc ? query.OrderByDescending(s => s.Album) : query.OrderBy(s => s.Album),
            "duration" => desc ? query.OrderByDescending(s => s.Duration) : query.OrderBy(s => s.Duration),
            "playcount" => desc ? query.OrderByDescending(s => s.PlayCount) : query.OrderBy(s => s.PlayCount),
            "filesize" => desc ? query.OrderByDescending(s => s.FileSizeBytes) : query.OrderBy(s => s.FileSizeBytes),
            _ => desc ? query.OrderByDescending(s => s.DateAddedUtc) : query.OrderBy(s => s.DateAddedUtc)
        };

        var total = query.Count();
        var songs = query.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        int remoteTotal = 0;
        if (page == 1 && ListenTogether.State.Enabled && ListenTogether.State.Lobby != null)
        {
            try
            {
                var remote = await ListenTogetherLibrary.BrowseAsync(
                    ListenTogether.State.Lobby.Id, 1000).ConfigureAwait(false);
                foreach (var hit in remote)
                {
                    if (songs.Any(song => string.Equals(song.Title, hit.Song.Title,
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(song.Artist, hit.Song.Artist, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    songs.Add(new LibrarySong
                    {
                        Id = "lt:" + hit.Song.SourceMachineId + ":" + hit.Song.SongId,
                        Title = hit.Song.Title,
                        Artist = hit.Song.Artist,
                        Album = hit.Song.Album,
                        Duration = TimeSpan.FromMilliseconds(Math.Max(0, hit.Song.DurationMs)),
                        FilePath = string.Empty,
                        Source = SongSource.External,
                        ListenTogetherSourceMachineName = hit.Song.SourceMachineName,
                    });
                    remoteTotal++;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ListenTogether] library list merge failed: " + ex.Message);
            }
        }
        total += remoteTotal;
        var payload = songs.Select(s => new
        {
            id = s.Id,
            title = s.Title,
            artist = s.Artist,
            albumArtist = s.AlbumArtist,
            album = s.Album,
            genre = s.Genre,
            year = s.Year,
            track = s.Track,
            disc = s.Disc,
            bpm = s.Bpm,
            duration = s.Duration.TotalSeconds,
            durationDisplay = s.DurationDisplay,
            thumbnail = GetLibrarySongThumbnail(s),
            filePath = s.FilePath,
            source = s.Source.ToString(),
            fileStatus = s.FileStatus.ToString(),
            isMissing = s.IsMissing,
            isHashDuplicate = s.IsHashDuplicate,
            hasMetadataDuplicates = s.HasMetadataDuplicates,
            metadataDuplicateCount = s.MetadataDuplicateIds.Count,
            playCount = s.PlayCount,
            dateAdded = s.DateAddedUtc,
            lastPlayed = s.LastPlayedUtc,
            fileSizeBytes = s.FileSizeBytes,
            bitrateKbps = s.BitrateKbps,
            youTubeId = s.YouTubeId,
            isRemote = s.Id.StartsWith("lt:", StringComparison.Ordinal),
            listenTogetherSourceMachineId = s.Id.StartsWith("lt:", StringComparison.Ordinal)
                ? s.Id.Split(':', 3).ElementAtOrDefault(1) ?? "" : "",
            listenTogetherSongId = s.Id.StartsWith("lt:", StringComparison.Ordinal)
                ? s.Id.Split(':', 3).ElementAtOrDefault(2) ?? "" : "",
            sourceMachineName = s.ListenTogetherSourceMachineName ?? "",
        }).ToList();

        return new { total, page, pageSize, songs = payload };
    }

    private string? GetLibrarySongThumbnail(LibrarySong song)
    {
        try
        {
            if (!string.IsNullOrEmpty(song.ThumbnailPath) && File.Exists(song.ThumbnailPath))
                return Thumbnails.GetDataUrl(song.ThumbnailPath);
        }
        catch { }
        return null;
    }

    /// <summary>
    /// First four playlist entries with their artwork (null when not ready yet),
    /// preserving playlist order. The mobile big playlist cards render a 2x2
    /// mosaic from these: three tiles plus a "+N" tile for longer playlists, all
    /// four for exactly four tracks, and fewer cells for shorter playlists.
    /// </summary>
    private List<object> PlaylistThumbnailTiles(LibraryData data, Playlist playlist)
    {
        var tiles = new List<object>(4);
        foreach (var entry in playlist.Entries.OrderBy(e => e.SortOrder).Take(4))
        {
            var song = data.FindSong(entry.SongId);
            tiles.Add(new
            {
                songId = entry.SongId,
                thumbnail = song != null ? GetLibrarySongThumbnail(song) : null
            });
        }
        return tiles;
    }

    private async Task<object> SearchLibraryAsync(JObject msg)
    {
        var query = msg["query"]?.ToString() ?? "";
        var maxResults = msg["maxResults"]?.ToObject<int>() ?? 50;
        var results = _libraryService.Data.Search(query, maxResults).ToList();

        // While a ListenTogether room is active, merge every member's published
        // library into the normal music-player search. Remote rows carry the
        // source machine so the existing context-menu actions can queue them.
        if (ListenTogether.State.Enabled && ListenTogether.State.Lobby != null)
        {
            try
            {
                var remote = await ListenTogetherLibrary.SearchAsync(
                    ListenTogether.State.Lobby.Id, query, maxResults).ConfigureAwait(false);
                foreach (var hit in remote)
                {
                    if (results.Any(song => string.Equals(song.Title, hit.Song.Title,
                            StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(song.Artist, hit.Song.Artist, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var duration = TimeSpan.FromMilliseconds(Math.Max(0, hit.Song.DurationMs));
                    results.Add(new LibrarySong
                    {
                        Id = "lt:" + hit.Song.SourceMachineId + ":" + hit.Song.SongId,
                        Title = hit.Song.Title,
                        Artist = hit.Song.Artist,
                        Album = hit.Song.Album,
                        Duration = duration,
                        FilePath = string.Empty,
                        Source = SongSource.External,
                        ListenTogetherSourceMachineName = hit.Song.SourceMachineName,
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ListenTogether] library merge failed: " + ex.Message);
            }
        }

        var artists = _artists.Search(query, Math.Min(20, maxResults))
            .Select(ArtistSummaryPayload)
            .ToList();

        var albums = _albums.Search(query, Math.Min(20, maxResults))
            .Select(AlbumSummaryPayload)
            .ToList();

        var playlists = new List<object>();
        var data = _libraryService.Data;
        var presentCount = data.Songs.Count(s => !s.IsMissing);
        foreach (var dynamicPlaylist in DynamicPlaylists)
        {
            if (!MatchesSearch(dynamicPlaylist.Name, dynamicPlaylist.Description, query)) continue;
            playlists.Add(new
            {
                id = dynamicPlaylist.Id,
                name = dynamicPlaylist.Name,
                icon = dynamicPlaylist.Icon,
                description = dynamicPlaylist.Description,
                songCount = Math.Min(100, presentCount),
                isDynamic = true,
                thumbnail = (string?)null
            });
        }
        playlists.AddRange(data.Playlists
            .Where(p => MatchesSearch(p.Name, p.Description, query))
            .Take(maxResults)
            .Select(p => new
            {
                id = p.Id,
                name = p.Name,
                icon = p.Icon ?? "",
                description = p.Description ?? "",
                songCount = p.Entries.Count,
                isDynamic = false,
                thumbnail = p.Entries
                    .Select(e => data.FindSong(e.SongId))
                    .Where(s => s != null && !string.IsNullOrEmpty(s!.ThumbnailPath))
                    .Select(s => GetLibrarySongThumbnail(s!))
                    .FirstOrDefault(t => t != null)
            }));

        return new
        {
            results = results.Select(s =>
            {
                bool remote = s.Id.StartsWith("lt:", StringComparison.Ordinal);
                string[] parts = remote ? s.Id.Split(':', 3) : Array.Empty<string>();
                return new
                {
                    id = s.Id,
                    title = s.Title,
                    artist = s.Artist,
                    albumArtist = s.AlbumArtist,
                    album = s.Album,
                    genre = s.Genre,
                    year = s.Year,
                    track = s.Track,
                    disc = s.Disc,
                    bpm = s.Bpm,
                    duration = s.Duration.TotalSeconds,
                    durationDisplay = s.DurationDisplay,
                    thumbnail = remote ? (string?)null : GetLibrarySongThumbnail(s),
                    filePath = s.FilePath,
                    source = remote ? "ListenTogether" : s.Source.ToString(),
                    isMissing = s.IsMissing,
                    isHashDuplicate = s.IsHashDuplicate,
                    hasMetadataDuplicates = s.HasMetadataDuplicates,
                    metadataDuplicateCount = s.MetadataDuplicateIds.Count,
                    playCount = s.PlayCount,
                    isRemote = remote,
                    listenTogetherSourceMachineId = remote && parts.Length > 1 ? parts[1] : "",
                    listenTogetherSongId = remote && parts.Length > 2 ? parts[2] : "",
                    sourceMachineName = remote ? (s.ListenTogetherSourceMachineName ?? (parts.Length > 1 ? parts[1] : "")) : "",
                };
            }).ToList(),
            artists,
            albums,
            playlists,
            total = results.Count,
            totalArtists = artists.Count,
            totalAlbums = albums.Count,
            totalPlaylists = playlists.Count
        };
    }

    private static bool MatchesSearch(string? primary, string? secondary, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        return (primary ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) ||
               (secondary ?? "").Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private object DeleteLibrarySong(JObject msg)
    {
        var songId = msg["songId"]?.ToString();
        if (string.IsNullOrEmpty(songId)) return new { error = "No songId" };

        bool stillInSentIn = false;
        lock (_libraryService.Data)
        {
            var song = _libraryService.Data.FindSong(songId);
            if (song == null) return new { error = "Song not found" };

            // The sent-in list still needs the downloaded file, but the user asked
            // to remove the entry from the *library*. Keep the file/artwork in that
            // case; remove everything otherwise.
            stillInSentIn = !string.IsNullOrEmpty(song.YouTubeId) &&
                            _ytForm.fetchedYtids.Contains(song.YouTubeId);
        }

        string? filePath = null;
        string? thumbPath = null;
        LibrarySong? removedSong = null;
        lock (_libraryService.Data)
        {
            var song = _libraryService.Data.FindSong(songId);
            if (song == null) return new { error = "Song not found" };
            filePath = song.FilePath;
            thumbPath = song.ThumbnailPath;
            removedSong = song;
            _libraryService.Data.Songs.Remove(song);
        }

        _libraryService.Save();
        if (removedSong != null)
        {
            try { _libraryService.NotifySongRemoved(removedSong); } catch { }
        }

        if (!stillInSentIn)
        {
            // Delete file from disk
            try
            {
                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                    File.Delete(filePath);
            }
            catch { }

            // Delete thumbnail from disk
            try
            {
                if (!string.IsNullOrEmpty(thumbPath) && File.Exists(thumbPath))
                    File.Delete(thumbPath);
            }
            catch { }
        }

        return new { success = true, keptFile = stillInSentIn };
    }

    private object UpdateLibrarySongMetadata(JObject msg)
    {
        var songId = msg["songId"]?.ToString();
        if (string.IsNullOrEmpty(songId)) return new { error = "No songId" };

        lock (_libraryService.Data)
        {
            var song = _libraryService.Data.FindSong(songId);
            if (song == null) return new { error = "Song not found" };

            if (msg.TryGetValue("title", out var t)) song.Title = t.ToString();
            if (msg.TryGetValue("artist", out var a)) song.Artist = a.ToString();
            if (msg.TryGetValue("album", out var al)) song.Album = al.ToString();
            if (msg.TryGetValue("genre", out var g)) song.Genre = g.ToString();
            if (msg.TryGetValue("tags", out var tags)) song.Tags = tags.ToObject<System.Collections.Generic.List<string>>() ?? new();
            song.LastModifiedUtc = DateTime.UtcNow;
        }

        _libraryService.Save();
        return new { success = true };
    }

    // ── Song metadata editor ───────────────────────────────────────────────

    private object OpenMetadataEditor(JObject msg)
    {
        var songId = msg["songId"]?.ToString();
        if (string.IsNullOrWhiteSpace(songId)) return new { error = "No songId" };
        _metadataEditorSongId = songId;

        _ytForm.NewUiRef?.ShowMetadataEditorWindow();
        SendMetadataEditorSong();
        return new { success = true, songId };
    }

    private object CloseMetadataEditor()
    {
        _ytForm.NewUiRef?.CloseMetadataEditorWindow();
        return new { success = true };
    }

    private void SendMetadataEditorSong()
    {
        try
        {
            var shell = _ytForm.NewUiRef;
            if (shell?.MetadataEditorSendMessage == null || string.IsNullOrWhiteSpace(_metadataEditorSongId)) return;
            var payload = new
            {
                type = "event",
                eventName = "metadataEditorSong",
                data = new { songId = _metadataEditorSongId }
            };
            shell.MetadataEditorSendMessage(Newtonsoft.Json.JsonConvert.SerializeObject(payload));
        }
        catch { }
    }

    /// <summary>Re-sends the selected song to a newly created metadata editor window.</summary>
    public void SendMetadataEditorSongFromShell() => SendMetadataEditorSong();

    private object GetSongMetadata(JObject msg)
    {
        var songId = msg["songId"]?.ToString();
        if (string.IsNullOrWhiteSpace(songId)) songId = _metadataEditorSongId;
        if (string.IsNullOrWhiteSpace(songId)) return new { error = "No songId" };

        var snapshot = _libraryService.GetSongMetadata(songId!);
        if (snapshot == null) return new { error = "Song not found" };
        _metadataEditorSongId = songId;
        return BuildMetadataPayload(snapshot);
    }

    private object SaveSongMetadata(JObject msg)
    {
        var songId = msg["songId"]?.ToString() ?? _metadataEditorSongId;
        if (string.IsNullOrWhiteSpace(songId)) return new { error = "No songId" };

        var edit = new SongMetadataEdit
        {
            Title = Str(msg, "title"),
            Artist = Str(msg, "artist"),
            AlbumArtist = Str(msg, "albumArtist"),
            Album = Str(msg, "album"),
            Genre = Str(msg, "genre"),
            Year = UInt(msg, "year"),
            Track = UInt(msg, "track"),
            Disc = UInt(msg, "disc"),
            Bpm = UInt(msg, "bpm"),
            Comment = Str(msg, "comment"),
            Composer = Str(msg, "composer"),
            Lyricist = Str(msg, "lyricist"),
            Conductor = Str(msg, "conductor"),
            Publisher = Str(msg, "publisher"),
            Copyright = Str(msg, "copyright"),
            Isrc = Str(msg, "isrc"),
            Grouping = Str(msg, "grouping"),
            Lyrics = msg["lyrics"]?.ToString() ?? string.Empty,
        };

        var removeArtwork = msg["removeArtwork"]?.ToObject<bool>() == true;
        var (artwork, artworkMime) = DecodeArtwork(msg["artworkDataUrl"]?.ToString());
        var result = _libraryService.SaveSongMetadata(songId!, edit, artwork, artworkMime, removeArtwork);
        if (result == null) return new { error = "Song not found" };
        try { _albums.InvalidateForSong(songId!); } catch { }
        try { _artists.InvalidateForSong(songId!); } catch { }

        // The lyrics cache is keyed by path + artist/title. A metadata/lyrics edit
        // must not leave the old copy playing until the next track.
        try
        {
            var song = _libraryService.Data.FindSong(songId!);
            if (song != null)
            {
                lock (_musicPlayerLyricsCacheLock)
                {
                    foreach (var key in _musicPlayerLyricsCache.Keys
                                 .Where(k => k.StartsWith(song.FilePath + "|", StringComparison.OrdinalIgnoreCase))
                                 .ToList())
                        _musicPlayerLyricsCache.Remove(key);
                }
            }
        }
        catch { }

        try { SendEvent("libraryChanged", new { songId, metadata = true }); } catch { }
        try { MusicPlayerSendEvent("libraryChanged", new { songId, metadata = true }); } catch { }
        try { SendMetadataEditorSong(); } catch { }

        return new
        {
            success = result.Success,
            storedInLibrary = result.Target == MetadataWriteTarget.Library,
            target = result.Target == MetadataWriteTarget.File ? "file" : "library",
            warning = result.Warning,
            metadata = BuildMetadataPayload(result.Metadata!),
        };
    }

    private async Task<object> IdentifySongMetadataAsync(JObject msg)
    {
        var song = ResolveMetadataSong(msg, out var error);
        if (song == null) return new { error };

        var snapshot = SongMetadataService.Read(song);
        var service = new MetadataOnlineService(
            providers: MetadataProviderSettings.FromConfig(ConfigService.Instance.Current));
        var result = await service.IdentifyAsync(
            snapshot.Title,
            snapshot.Artist,
            snapshot.Album,
            snapshot.Duration,
            snapshot.FilePath).ConfigureAwait(false);
        return BuildOnlineResult(result);
    }

    private async Task<object> SearchSongMetadataAsync(JObject msg)
    {
        var query = msg["query"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            var song = ResolveMetadataSong(msg, out var error);
            if (song == null) return new { error };
            query = $"{song.Artist} {song.Title}".Trim();
        }

        var duration = TimeSpan.Zero;
        var songForDuration = ResolveMetadataSong(msg, out _);
        if (songForDuration != null) duration = songForDuration.Duration;

        var service = new MetadataOnlineService(
            providers: MetadataProviderSettings.FromConfig(ConfigService.Instance.Current));
        var result = await service.SearchAsync(query, duration).ConfigureAwait(false);
        return BuildOnlineResult(result);
    }

    private async Task<object> FetchSongArtworkAsync(JObject msg)
    {
        var url = msg["url"]?.ToString();
        var service = new MetadataOnlineService(
            providers: MetadataProviderSettings.FromConfig(ConfigService.Instance.Current));
        var result = await service.FetchArtworkAsync(url ?? string.Empty).ConfigureAwait(false);
        if (result.Bytes is not { Length: > 0 })
            return new { error = result.Error ?? "No artwork returned." };
        return new
        {
            success = true,
            mimeType = result.MimeType,
            dataUrl = ToDataUrl(result.Bytes, result.MimeType),
        };
    }

    private async Task<object> PickSongArtworkAsync()
    {
        try
        {
            if (PickArtworkFile == null) return new { error = "Image picking is not available on this host." };
            var path = await PickArtworkFile().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path)) return new { cancelled = true };
            if (!File.Exists(path)) return new { error = "The selected image could not be read." };

            var info = new FileInfo(path);
            if (info.Length > SongMetadataService.MaxArtworkBytes)
                return new { error = "The selected image is larger than 20 MB." };

            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            var mime = MetadataOnlineService.DetectImageMimeOrNull(bytes);
            if (mime == null) return new { error = "The selected file is not a supported image." };
            return new { success = true, mimeType = mime, dataUrl = ToDataUrl(bytes, mime) };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<object> FetchSongLyricsAsync(JObject msg)
    {
        var song = ResolveMetadataSong(msg, out var error);
        if (song == null) return new { error };

        var snapshot = SongMetadataService.Read(song);
        if (string.IsNullOrWhiteSpace(snapshot.Title))
            return new { found = false, error = "The song has no title to search for." };

        var service = new LyricsService();
        var result = await service.GetLyricsAsync(
            snapshot.Artist,
            snapshot.Title,
            snapshot.Duration,
            snapshot.Album).ConfigureAwait(false);

        return new
        {
            found = result.Found,
            syncedLyrics = result.SyncedLyrics ?? string.Empty,
            plainLyrics = result.PlainLyrics ?? string.Empty,
            provider = result.Provider.ToString(),
            error = result.Found ? null : "No lyrics found for this song.",
        };
    }

    private LibrarySong? ResolveMetadataSong(JObject msg, out string? error)
    {
        error = null;
        var songId = msg["songId"]?.ToString() ?? _metadataEditorSongId;
        if (string.IsNullOrWhiteSpace(songId))
        {
            error = "No songId";
            return null;
        }

        var song = _libraryService.Data.FindSong(songId);
        if (song == null) error = "Song not found";
        return song;
    }

    private object BuildMetadataPayload(SongMetadataSnapshot snapshot)
    {
        return new
        {
            songId = snapshot.SongId,
            filePath = snapshot.FilePath,
            fileExists = snapshot.FileExists,
            canWriteToFile = snapshot.CanWriteToFile,
            fileFormat = snapshot.FileFormat,
            title = snapshot.Title,
            artist = snapshot.Artist,
            albumArtist = snapshot.AlbumArtist,
            album = snapshot.Album,
            genre = snapshot.Genre,
            year = snapshot.Year,
            track = snapshot.Track,
            disc = snapshot.Disc,
            bpm = snapshot.Bpm,
            comment = snapshot.Comment,
            composer = snapshot.Composer,
            lyricist = snapshot.Lyricist,
            conductor = snapshot.Conductor,
            publisher = snapshot.Publisher,
            copyright = snapshot.Copyright,
            isrc = snapshot.Isrc,
            grouping = snapshot.Grouping,
            duration = snapshot.Duration.TotalSeconds,
            lyrics = snapshot.Lyrics,
            lyricsAreSynced = snapshot.LyricsAreSynced,
            artworkDataUrl = snapshot.ArtworkBytes is { Length: > 0 }
                ? ToDataUrl(snapshot.ArtworkBytes, snapshot.ArtworkMimeType)
                : null,
            artworkMimeType = snapshot.ArtworkMimeType,
            metadataStoredInLibrary = snapshot.MetadataStoredInLibrary,
            lyricsStoredInLibrary = snapshot.LyricsStoredInLibrary,
            artworkStoredInLibrary = snapshot.ArtworkStoredInLibrary,
            warning = snapshot.Warning,
            providers = new
            {
                musicBrainz = snapshot.Providers.MusicBrainz,
                iTunes = snapshot.Providers.ITunes,
                deezer = snapshot.Providers.Deezer,
                coverArtArchive = snapshot.Providers.CoverArtArchive,
                acoustId = snapshot.Providers.AcoustId,
                acoustIdApiKey = snapshot.Providers.AcoustIdApiKey,
                discogs = snapshot.Providers.Discogs,
                discogsToken = snapshot.Providers.DiscogsToken,
                priority = snapshot.Providers.Priority,
            }
        };
    }

    private static object BuildOnlineResult(MetadataSearchResult result)
    {
        return new
        {
            query = result.Query,
            error = result.Error,
            best = result.Best == null ? null : MetadataCandidateObject(result.Best),
            candidates = result.Candidates.Select(MetadataCandidateObject).ToList(),
        };
    }

    private static object MetadataCandidateObject(MetadataCandidate c) => new
    {
        provider = c.Provider,
        providerId = c.ProviderId,
        title = c.Title,
        artist = c.Artist,
        albumArtist = c.AlbumArtist,
        album = c.Album,
        genre = c.Genre,
        year = c.Year,
        track = c.Track,
        disc = c.Disc,
        duration = c.Duration.TotalSeconds,
        artworkUrl = c.ArtworkUrl,
        sourceUrl = c.SourceUrl,
        score = c.Score,
        confidence = c.Score >= 0.8 ? "high" : c.Score >= 0.55 ? "medium" : "low",
    };

    private object GetMetadataProviderStatus()
    {
        var cfg = ConfigService.Instance.Current;
        var enabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["MusicBrainz"] = cfg?.MetadataProviderMusicBrainz ?? true,
            ["iTunes"] = cfg?.MetadataProviderITunes ?? true,
            ["Deezer"] = cfg?.MetadataProviderDeezer ?? true,
            ["CoverArtArchive"] = cfg?.MetadataProviderCoverArtArchive ?? true,
            ["AcoustID"] = cfg?.MetadataProviderAcoustId ?? false,
            ["Discogs"] = cfg?.MetadataProviderDiscogs ?? false,
        };

        return new
        {
            priority = MetadataProviderSettings.FromConfig(cfg).Priority,
            providers = MetadataProviderGovernor.GetStatuses().Select(s => new
            {
                name = s.Name,
                state = s.State,
                available = s.Available && enabled.TryGetValue(s.Name, out var on) && on,
                enabled = enabled.TryGetValue(s.Name, out var isOn) && isOn,
                requestsInWindow = s.RequestsInWindow,
                maxRequests = s.MaxRequests,
                windowSeconds = s.WindowSeconds,
                minIntervalSeconds = s.MinIntervalSeconds,
                lastRequestUtc = s.LastRequestUtc,
                nextAllowedUtc = s.NextAllowedUtc,
                cooldownUntilUtc = s.CooldownUntilUtc,
                lastError = s.LastError,
                limitLabel = s.LimitLabel,
            }).ToList()
        };
    }

    private static string Str(JObject msg, string key)
        => msg[key]?.ToString() ?? string.Empty;

    private static uint UInt(JObject msg, string key)
    {
        var text = msg[key]?.ToString();
        return uint.TryParse(text, out var value) ? value : 0;
    }

    private static (byte[]? Bytes, string? MimeType) DecodeArtwork(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl)) return (null, null);
        try
        {
            var comma = dataUrl.IndexOf(',');
            var header = comma > 0 ? dataUrl[..comma] : string.Empty;
            var base64 = comma > 0 ? dataUrl[(comma + 1)..] : dataUrl;
            var mime = header.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? header[5..].Split(';')[0]
                : null;
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length > SongMetadataService.MaxArtworkBytes) return (null, null);
            return (bytes, mime);
        }
        catch
        {
            return (null, null);
        }
    }

    private static string ToDataUrl(byte[] bytes, string? mimeType)
        => "data:" + (string.IsNullOrWhiteSpace(mimeType) ? "image/jpeg" : mimeType) +
           ";base64," + Convert.ToBase64String(bytes);

    private object AddLibraryScanFolder(JObject msg)
    {
        var folder = msg["folder"]?.ToString();
        if (string.IsNullOrWhiteSpace(folder)) return new { error = "No folder path" };

        AddScanFolderPath(folder);
        return new { success = true, scanFolders = _libraryService.Data.Config.ScanFolders };
    }

    /// <summary>Registers a scan folder (library model + main config) and persists it.</summary>
    private void AddScanFolderPath(string folder)
    {
        lock (_libraryService.Data)
        {
            if (!_libraryService.Data.Config.ScanFolders.Contains(folder))
                _libraryService.Data.Config.ScanFolders.Add(folder);
        }

        ConfigService.Instance.Update(cfg =>
        {
            cfg.LibraryScanFolders = new System.Collections.Generic.List<string>(_libraryService.Data.Config.ScanFolders);
        });

        _libraryService.Save();
    }

    /// <summary>
    /// Tells both pages about a finished scan: the requests/settings page shows the
    /// result, and the music player owns the home feed, which is built from the
    /// library — without this an import made on one page would not appear on the
    /// other until a reload.
    /// </summary>
    private void NotifyLibraryScanned(LibraryScanResult res)
    {
        SendEvent("libraryScanCompleted", new
        {
            filesFound = res.FilesFound,
            songsAdded = res.SongsAdded,
            songsUpdated = res.SongsUpdated,
            songsMissing = res.SongsMissing,
            errorCount = res.Errors.Count,
            errors = res.Errors.Take(20).ToList()
        });

        try
        {
            _ytForm.NewUiRef?.MusicPlayerSendMessage?.Invoke(Newtonsoft.Json.JsonConvert.SerializeObject(new
            {
                type = "event",
                eventName = "libraryChanged",
                data = new { songsAdded = res.SongsAdded, songsUpdated = res.SongsUpdated }
            }));
        }
        catch { }
    }

    /// <summary>
    /// "Import music" for the library: pick files or a folder, let the host place
    /// them where it can read them, then register the folder and scan it.
    /// </summary>
    private async Task<object> ImportLibraryAsync(JObject msg)
    {
        var mode = msg["mode"]?.ToString() ?? "files";
        string? folder;

        try
        {
            if (mode == "folder")
            {
                var picked = PickFolderAsync != null
                    ? await PickFolderAsync("Import music folder").ConfigureAwait(false)
                    : ShowOpenFolderDialog?.Invoke("Import music folder");

                if (string.IsNullOrWhiteSpace(picked)) return new { cancelled = true };

                SendEvent("libraryScanProgress", new { progress = 0.01, message = "Copying music into the app…" });
                folder = PrepareImportFolder != null
                    ? await PrepareImportFolder(picked).ConfigureAwait(false)
                    : picked;
            }
            else
            {
                var files = PickFilesAsync != null
                    ? await PickFilesAsync("Import music").ConfigureAwait(false)
                    : ShowOpenFileDialog?.Invoke("Import music",
                        "*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.wma", true);

                if (files == null || files.Length == 0) return new { cancelled = true };

                SendEvent("libraryScanProgress", new { progress = 0.01, message = "Copying music into the app…" });
                folder = PrepareImportFiles != null
                    ? await PrepareImportFiles(files).ConfigureAwait(false)
                    : System.IO.Path.GetDirectoryName(files[0]);
            }
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }

        if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder))
            return new { error = "The picked music could not be read." };

        AddScanFolderPath(folder);

        void OnProgress(double pct, string msg)
            => SendEvent("libraryScanProgress", new { progress = pct, message = msg });

        _libraryService.ScanProgress += OnProgress;
        LibraryScanResult scan;
        try
        {
            scan = await _libraryService.ScanAsync().ConfigureAwait(false);
        }
        finally
        {
            _libraryService.ScanProgress -= OnProgress;
        }

        NotifyLibraryScanned(scan);

        return new
        {
            success = true,
            folder,
            filesFound = scan.FilesFound,
            songsAdded = scan.SongsAdded,
            songsUpdated = scan.SongsUpdated,
            songsMissing = scan.SongsMissing,
            errorCount = scan.Errors.Count,
            errors = scan.Errors,
        };
    }

    private object RemoveLibraryScanFolder(JObject msg)
    {
        var folder = msg["folder"]?.ToString();
        if (string.IsNullOrEmpty(folder)) return new { error = "No folder path" };

        lock (_libraryService.Data)
        {
            _libraryService.Data.Config.ScanFolders.Remove(folder);
        }

        ConfigService.Instance.Update(cfg =>
        {
            cfg.LibraryScanFolders = new System.Collections.Generic.List<string>(_libraryService.Data.Config.ScanFolders);
        });

        _libraryService.Save();
        return new { success = true, scanFolders = _libraryService.Data.Config.ScanFolders };
    }

    private object ImportToLibrary(JObject msg)
    {
        var filePath = msg["filePath"]?.ToString();
        var youTubeId = msg["youTubeId"]?.ToString();
        var videoUrl = msg["videoUrl"]?.ToString();
        var title = msg["title"]?.ToString();
        var artist = msg["artist"]?.ToString();

        if (string.IsNullOrEmpty(filePath)) return new { error = "No filePath" };

        var song = _libraryService.ImportDownloadedSong(filePath, youTubeId, videoUrl, title, artist);
        if (song == null) return new { success = false, reason = "Hash duplicate — file already in library" };

        return new
        {
            success = true,
            song = new
            {
                id = song.Id,
                title = song.Title,
                artist = song.Artist,
                hasMetadataDuplicates = song.HasMetadataDuplicates,
                metadataDuplicateCount = song.MetadataDuplicateIds.Count
            }
        };
    }

    private object GetLibraryStats()
    {
        var data = _libraryService.Data;
        return new
        {
            totalSongs = data.Songs.Count,
            presentSongs = data.Songs.Count(s => !s.IsMissing),
            missingSongs = data.Songs.Count(s => s.IsMissing),
            hashDuplicates = data.Songs.Count(s => s.IsHashDuplicate),
            metadataDuplicates = data.Songs.Count(s => s.HasMetadataDuplicates),
            bySource = new
            {
                local = data.Songs.Count(s => s.Source == SongSource.Local),
                downloaded = data.Songs.Count(s => s.Source == SongSource.Downloaded),
                external = data.Songs.Count(s => s.Source == SongSource.External)
            },
            totalPlayCount = data.Songs.Sum(s => s.PlayCount),
            lastScanUtc = data.LastScanUtc,
            scanFolders = data.Config.ScanFolders.Count
        };
    }

    /// <summary>
    /// Everything the music player home tab needs, in one round trip: playlists ordered
    /// by when they were last listened to, recommendations, recently played songs and
    /// the newest library additions.
    /// </summary>
    private object GetHomeFeed(JObject msg)
    {
        var count = msg["count"]?.ToObject<int>() ?? 20;
        if (count <= 0) count = 20;
        count = Math.Min(count, 100);

        // 0 inline conversions: the feed must return immediately. Anything not ready yet
        // is queued below and collected by the page with getThumbnails.
        Thumbnails.BeginRequest(0);
        var data = _libraryService.Data;

        // ── Playlists: dynamic mixes first, then most recently listened/changed ──
        var playlists = new List<object>();
        var presentCount = data.Songs.Count(s => !s.IsMissing);
        foreach (var dynamicPlaylist in DynamicPlaylists)
        {
            playlists.Add(new
            {
                id = dynamicPlaylist.Id,
                name = dynamicPlaylist.Name,
                icon = dynamicPlaylist.Icon,
                description = dynamicPlaylist.Description,
                songCount = Math.Min(100, presentCount),
                lastPlayedUtc = (DateTime?)null,
                thumbnail = (string?)null,
                isDynamic = true
            });
        }
        playlists.AddRange(data.Playlists
            .OrderByDescending(p => p.LastPlayedUtc ?? DateTime.MinValue)
            .ThenByDescending(p => p.LastModifiedUtc)
            .Take(count)
            .Select(p => new
            {
                id = p.Id,
                name = p.Name,
                icon = p.Icon ?? "",
                songCount = p.Entries.Count,
                lastPlayedUtc = p.LastPlayedUtc,
                thumbnail = p.Entries
                    .Select(e => data.FindSong(e.SongId))
                    .Where(s => s != null && !string.IsNullOrEmpty(s!.ThumbnailPath))
                    .Select(s => GetLibrarySongThumbnail(s!))
                    .FirstOrDefault(t => t != null),
                thumbnails = PlaylistThumbnailTiles(data, p),
                isDynamic = false
            }));

        // ── Songs recommended to you (library-indexed songs only) ──
        var recommendedEnabled = ConfigService.Instance.Current?.LibraryRecommendationsEnabled ?? true;
        var recommended = new List<object>();
        if (recommendedEnabled)
        {
            foreach (var r in RecommendationEngine.Recommend(data, count))
            {
                recommended.Add(new
                {
                    songId = r.Song.Id,
                    title = r.Song.Title,
                    artist = r.Song.Artist,
                    album = r.Song.Album,
                    genre = r.Song.Genre,
                    duration = r.Song.Duration.TotalSeconds,
                    durationDisplay = r.Song.DurationDisplay,
                    thumbnail = GetLibrarySongThumbnail(r.Song),
                    filePath = r.Song.FilePath,
                    score = Math.Round(r.Score, 4),
                    reason = r.Reason,
                    signal = r.Signal
                });
            }
        }

        // ── Recently played: the Recently Played tab's newest entries, one per song ──
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentlyPlayed = new List<object>();
        foreach (var entry in _libraryService.GetRecentlyPlayed(Math.Max(count * 3, 30)))
        {
            var songId = entry.TryGetValue("songId", out var idObj) ? idObj?.ToString() : null;
            if (string.IsNullOrEmpty(songId) || !seen.Add(songId!)) continue;

            var filePath = entry.TryGetValue("filePath", out var fpObj) ? fpObj?.ToString() : null;
            recentlyPlayed.Add(new
            {
                songId,
                title = entry.TryGetValue("title", out var titleObj) ? titleObj?.ToString() : "",
                artist = entry.TryGetValue("artist", out var artistObj) ? artistObj?.ToString() : "",
                durationDisplay = entry.TryGetValue("durationDisplay", out var durObj) ? durObj?.ToString() : "",
                playedUtc = entry.TryGetValue("playedUtc", out var playedObj) ? playedObj : null,
                thumbnail = GetFastThumbnailForSongPath(filePath, null)
            });

            if (recentlyPlayed.Count >= count) break;
        }

        // ── Newly added to the library ──
        // warm the cache in the background so the artwork is there next time
        try
        {
            Thumbnails.Prewarm(data.Songs
                .Where(s => !string.IsNullOrEmpty(s.ThumbnailPath))
                .Take(240)
                .Select(s => s.ThumbnailPath!));
        }
        catch { }

        var newlyAdded = data.Songs
            .Where(s => s.FileStatus == FileStatus.Present)
            .OrderByDescending(s => s.DateAddedUtc)
            .Take(count)
            .Select(s => new
            {
                songId = s.Id,
                title = s.Title,
                artist = s.Artist,
                album = s.Album,
                durationDisplay = s.DurationDisplay,
                thumbnail = GetLibrarySongThumbnail(s),
                filePath = s.FilePath,
                dateAddedUtc = s.DateAddedUtc,
                playCount = s.PlayCount
            })
            .ToList();

        // ── Albums/artists: recently played/added, plus recommendations ──
        var albums = _albums.HomeAlbums(count).Select(AlbumSummaryPayload).ToList();
        var recommendedAlbums = recommendedEnabled
            ? _albums.RecommendedAlbums(count).Select(AlbumSummaryPayload).ToList()
            : new List<object>();
        var artists = _artists.HomeArtists(count).Select(ArtistSummaryPayload).ToList();
        var recommendedArtists = recommendedEnabled
            ? _artists.RecommendedArtists(count).Select(ArtistSummaryPayload).ToList()
            : new List<object>();

        return new
        {
            playlists,
            recommended,
            recommendedEnabled,
            recentlyPlayed,
            newlyAdded,
            albums,
            recommendedAlbums,
            artists,
            recommendedArtists,
            stats = new
            {
                totalSongs = data.Songs.Count,
                presentSongs = data.Songs.Count(s => s.FileStatus == FileStatus.Present),
                totalPlaylists = data.Playlists.Count,
                totalAlbums = _albums.CountAlbums(),
                totalArtists = _artists.CountArtists(),
                totalPlays = data.PlayHistory.Count
            }
        };
    }

    /// <summary>Output devices for the music player's speaker menu.</summary>
    /// <summary>Small, cached artwork data URLs (downscaled once, then reused).</summary>
    internal ThumbnailStore Thumbnails { get; set; } = ThumbnailStore.Instance;

    /// <summary>
    /// Looks up artwork for a set of library songs. The UI calls this with the cards it
    /// is actually showing: the main feed response deliberately omits artwork that is not
    /// ready yet instead of blocking on converting dozens of images at once.
    /// </summary>
    private object GetThumbnails(JObject msg)
    {
        var ids = msg["songIds"] as JArray;
        var wanted = new List<string>();
        if (ids != null)
        {
            foreach (var id in ids)
            {
                var value = id?.ToString();
                if (!string.IsNullOrEmpty(value) && wanted.Count < 64) wanted.Add(value!);
            }
        }

        // Never run image conversions inline on the UI request thread; the page
        // polls again shortly while background workers downscale the artwork.
        Thumbnails.BeginRequest(0);
        var data = _libraryService.Data;
        var result = new Dictionary<string, string>();
        int slowBudget = 6;
        foreach (var id in wanted)
        {
            var song = data.FindSong(id);
            if (song == null || string.IsNullOrEmpty(song.FilePath)) continue;

            // Fast path first; embedded artwork is resolved for a small number of
            // visible cards per call so a large playlist cannot block the bridge.
            var url = GetFastThumbnailForSongPath(song.FilePath, song);
            if (url == null && slowBudget > 0)
            {
                slowBudget--;
                url = GetThumbnailForSongPath(song.FilePath, song);
            }
            if (url != null) result[id] = url;
        }

        return new { thumbs = result, pending = Thumbnails.PendingCount };
    }

    private object GetMusicAudioDevices()
    {
        var devices = new List<object> { new { number = -1, name = "System Default" } };
        try
        {
            foreach (var device in AudioDevices.Enumerate())
                devices.Add(new { number = device.Number, name = device.Name });
        }
        catch { }

        return new
        {
            devices,
            selected = _ytForm.Music?.OutputDeviceNumber ?? -1
        };
    }

    /// <summary>Switches the music output device (the change is audible immediately).</summary>
    private object SetMusicOutputDevice(JObject msg)
    {
        var deviceNumber = msg["deviceNumber"]?.ToObject<int?>() ?? -1;
        var engine = _ytForm.Music;
        if (engine == null) return new { success = false, error = "No music engine" };

        try
        {
            PostToUi(() => engine.SetOutputDevice(deviceNumber));
            ConfigService.Instance.Update(cfg => cfg.AudioOutputDeviceNumber = deviceNumber);
            return new { success = true, selected = deviceNumber };
        }
        catch (Exception ex)
        {
            return new { success = false, error = ex.Message };
        }
    }

    private object GetPlayHistory(JObject msg)
    {
        var count = msg["count"]?.ToObject<int?>() ?? 50;
        var history = _libraryService.GetRecentlyPlayed(count);

        foreach (var entry in history)
        {
            var filePath = entry.TryGetValue("filePath", out var fpObj) ? fpObj?.ToString() : null;
            var thumb = GetFastThumbnailForSongPath(filePath, null);
            if (thumb != null)
                entry["thumbnail"] = thumb;
        }

        return new { history };
    }

    private object RemovePlayHistoryEntry(JObject msg)
    {
        var entryId = msg["entryId"]?.ToString();
        if (string.IsNullOrEmpty(entryId)) return new { error = "No entryId" };

        _libraryService.RemovePlayHistoryEntry(entryId);
        return new { success = true };
    }

    private object FlagLibrarySongMissing(JObject msg)
    {
        var songId = msg["songId"]?.ToString();
        if (string.IsNullOrEmpty(songId)) return new { error = "No songId" };

        lock (_libraryService.Data)
        {
            var song = _libraryService.Data.FindSong(songId);
            if (song == null) return new { error = "Song not found" };
            song.FileStatus = FileStatus.Missing;
        }

        _libraryService.Save();
        return new { success = true };
    }
}
