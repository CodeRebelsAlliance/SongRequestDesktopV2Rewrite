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
    private object AlbumSummaryPayload(AlbumInfo album) => new
    {
        id = album.Id,
        title = album.Title,
        artist = album.Artist,
        albumArtist = album.AlbumArtist,
        year = album.Year,
        genre = album.Genre,
        artwork = ArtworkValue(album.ArtworkPath, album.ArtworkUrl),
        localTrackCount = album.LocalTrackCount,
        missingTrackCount = album.MissingTrackCount,
        isComplete = album.IsComplete,
        provider = album.Provider,
        lastPlayedUtc = album.LastPlayedUtc,
        dateAddedUtc = album.DateAddedUtc,
        score = album.Score,
        reason = album.Reason
    };

    private object ArtistSummaryPayload(ArtistInfo artist) => new
    {
        id = artist.Id,
        name = artist.Name,
        sortName = artist.SortName,
        genre = artist.Genre,
        country = artist.Country,
        artwork = ArtworkValue(artist.ArtworkPath, artist.ArtworkUrl),
        localTrackCount = artist.LocalTrackCount,
        albumCount = artist.AlbumCount,
        playCount = artist.PlayCount,
        provider = artist.Provider,
        lastPlayedUtc = artist.LastPlayedUtc,
        dateAddedUtc = artist.DateAddedUtc,
        score = artist.Score,
        reason = artist.Reason
    };

    private object ArtistPayload(ArtistInfo artist) => new
    {
        id = artist.Id,
        name = artist.Name,
        sortName = artist.SortName,
        genre = artist.Genre,
        description = artist.Description,
        country = artist.Country,
        artwork = ArtworkValue(artist.ArtworkPath, artist.ArtworkUrl),
        provider = artist.Provider,
        cachedUtc = artist.CachedUtc,
        localTrackCount = artist.LocalTrackCount,
        albumCount = artist.AlbumCount,
        missingAlbumCount = artist.MissingAlbumCount,
        playCount = artist.PlayCount,
        tracks = artist.Tracks.Select(t => new
        {
            title = t.Title,
            artist = t.Artist,
            album = t.Album,
            year = t.Year,
            track = t.Track,
            disc = t.Disc,
            duration = t.Duration.TotalSeconds,
            durationDisplay = TimeDisplay.Clock(t.Duration),
            songId = t.SongId,
            filePath = t.FilePath,
            thumbnail = ArtworkValue(t.ThumbnailPath, null),
            playCount = t.PlayCount,
            isMissing = t.IsMissing
        }).ToList(),
        albums = artist.CatalogAlbums.Select(ArtistAlbumPayload).ToList()
    };

    private object ArtistAlbumPayload(ArtistAlbumInfo album) => new
    {
        id = album.Id,
        title = album.Title,
        year = album.Year,
        artwork = ArtworkValue(album.ArtworkPath, album.ArtworkUrl),
        provider = album.Provider,
        isLocal = album.IsLocal,
        hideArtist = true,
        localTrackCount = album.LocalTrackCount,
        missingTrackCount = album.MissingTrackCount,
        isComplete = album.IsComplete,
    };

    private object AlbumPayload(AlbumInfo album) => new
    {
        id = album.Id,
        title = album.Title,
        artist = album.Artist,
        albumArtist = album.AlbumArtist,
        year = album.Year,
        genre = album.Genre,
        artwork = ArtworkValue(album.ArtworkPath, album.ArtworkUrl),
        provider = album.Provider,
        cachedUtc = album.CachedUtc,
        localTrackCount = album.LocalTrackCount,
        missingTrackCount = album.MissingTrackCount,
        isComplete = album.IsComplete,
        tracks = album.Tracks.Select(t => new
        {
            title = t.Title,
            artist = t.Artist,
            track = t.Track,
            disc = t.Disc,
            duration = t.Duration.TotalSeconds,
            durationDisplay = TimeDisplay.Clock(t.Duration),
            songId = t.SongId,
            filePath = t.FilePath,
            thumbnail = ArtworkValue(t.ThumbnailPath, null),
            isLocal = t.IsLocal,
            isMissing = t.IsMissing
        }).ToList()
    };

    private string? ArtworkValue(string? localPath, string? remoteUrl)
    {
        if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath))
        {
            try { return Thumbnails.GetDataUrl(localPath); } catch { }
        }
        return remoteUrl;
    }

    private async Task<object> GetAlbumAsync(JObject msg)
    {
        var albumId = msg["albumId"]?.ToString();
        var songId = msg["songId"]?.ToString();
        var refresh = msg["refresh"]?.ToObject<bool>() ?? false;

        // Local-first: opening a detail page must be instant. Provider metadata is
        // fetched in the background and pushed when it arrives.
        if (!refresh)
        {
            var local = !string.IsNullOrWhiteSpace(songId)
                ? _albums.GetAlbumForSongLocal(songId!)
                : _albums.GetAlbumLocal(albumId ?? string.Empty);
            if (local != null)
            {
                if (local.CachedUtc == null)
                    ScheduleAlbumMetadataRefresh(local.Id, songId);
                return AlbumPayload(local);
            }
        }

        AlbumInfo? album = !string.IsNullOrWhiteSpace(songId)
            ? await _albums.GetAlbumForSongAsync(songId!, refresh).ConfigureAwait(false)
            : await _albums.GetAlbumAsync(albumId ?? string.Empty, refresh).ConfigureAwait(false);

        if (album == null) return new { error = "Album not found" };
        return AlbumPayload(album);
    }

    private readonly object _metadataRefreshLock = new();
    private readonly HashSet<string> _albumRefreshing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _artistRefreshing = new(StringComparer.OrdinalIgnoreCase);

    private void ScheduleAlbumMetadataRefresh(string albumId, string? songId)
    {
        lock (_metadataRefreshLock)
            if (!_albumRefreshing.Add(albumId)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var updated = !string.IsNullOrWhiteSpace(songId)
                    ? await _albums.GetAlbumForSongAsync(songId!, refresh: false).ConfigureAwait(false)
                    : await _albums.GetAlbumAsync(albumId, refresh: false).ConfigureAwait(false);
                if (updated != null)
                    MusicPlayerSendEvent("albumMetadataUpdate", AlbumPayload(updated));
            }
            catch { }
            finally
            {
                lock (_metadataRefreshLock) _albumRefreshing.Remove(albumId);
            }
        });
    }

    private void ScheduleArtistMetadataRefresh(string artistId, string? songId)
    {
        lock (_metadataRefreshLock)
            if (!_artistRefreshing.Add(artistId)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var updated = !string.IsNullOrWhiteSpace(songId)
                    ? await _artists.GetArtistForSongAsync(songId!, refresh: false).ConfigureAwait(false)
                    : await _artists.GetArtistAsync(artistId, refresh: false).ConfigureAwait(false);
                if (updated != null)
                    MusicPlayerSendEvent("artistMetadataUpdate", ArtistPayload(updated));
            }
            catch { }
            finally
            {
                lock (_metadataRefreshLock) _artistRefreshing.Remove(artistId);
            }
        });
    }

    private async Task<object> GetArtistAsync(JObject msg)
    {
        var artistId = msg["artistId"]?.ToString();
        var songId = msg["songId"]?.ToString();
        var refresh = msg["refresh"]?.ToObject<bool>() ?? false;

        if (!refresh)
        {
            var local = !string.IsNullOrWhiteSpace(songId)
                ? _artists.GetArtistForSongLocal(songId!)
                : _artists.GetArtistLocal(artistId ?? string.Empty);
            if (local != null)
            {
                if (local.CachedUtc == null)
                    ScheduleArtistMetadataRefresh(local.Id, songId);
                return ArtistPayload(local);
            }
        }

        ArtistInfo? artist = !string.IsNullOrWhiteSpace(songId)
            ? await _artists.GetArtistForSongAsync(songId!, refresh).ConfigureAwait(false)
            : await _artists.GetArtistAsync(artistId ?? string.Empty, refresh).ConfigureAwait(false);

        if (artist == null) return new { error = "Artist not found" };
        return ArtistPayload(artist);
    }
}
