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
    private async Task FetchAndSendLyricsForSongAsync(Song? song = null)
    {
        var mpSend = _ytForm.NewUiRef?.MusicPlayerSendMessage;
        var presSend = _ytForm.NewUiRef?.PresentationSendMessage;
        if (mpSend == null && presSend == null) return;

        if (song == null)
        {
            RunOnUi(() =>
            {
                song = _ytForm.Music.Queue?.FirstOrDefault();
            });
        }

        if (song == null)
        {
            if (mpSend != null) SendEmptyLyrics(mpSend);
            if (presSend != null) SendEmptyPresentationLyrics();
            return;
        }

        var songKey = $"{song.songPath}|{song.Artist}|{song.Title}";
        lock (_musicPlayerLyricsCacheLock)
        {
            if (_musicPlayerLyricsCache.TryGetValue(songKey, out var cached))
            {
                RegisterTimedLyrics(song, cached);
                if (mpSend != null) SendLyricsResult(mpSend, cached, song);
                var src = ConfigService.Instance.Current?.PresentationSource ?? "player";
                if (src == "player") PresentationSendLyricsResult(cached, song);
                return;
            }
        }

        var lyricsService = _musicPlayerLyricsService ??= new LyricsService();
        var result = await ResolveLyricsAsync(song, lyricsService).ConfigureAwait(false);

        lock (_musicPlayerLyricsCacheLock)
        {
            _musicPlayerLyricsCache[songKey] = result;
        }

        RegisterTimedLyrics(song, result);
        if (mpSend != null) SendLyricsResult(mpSend, result, song);

        var source = ConfigService.Instance.Current?.PresentationSource ?? "player";
        if (source == "player") PresentationSendLyricsResult(result, song);

        _ = PrefetchNextLyricsAsync();
    }

    /// <summary>
    /// The single lyrics resolution order used by playback, prefetch, presentation
    /// and the legacy lyrics panel:
    ///   embedded tag LRC → sidecar .lrc → cached LRCLIB → live LRCLIB (cached on
    ///   success) → cached YouTube captions (sent-in downloads only).
    /// </summary>
    private async Task<LyricsResult> ResolveLyricsAsync(Song song, LyricsService lyricsService)
    {
        try
        {
            var embedded = LyricsService.GetEmbeddedLyrics(song.songPath);
            if (embedded != null && embedded.Found) return embedded;

            var lrcFile = LyricsService.GetLrcFileLyrics(song.songPath);
            if (lrcFile != null && lrcFile.Found) return lrcFile;

            var persistent = GetCachedLrcLib(song);
            if (persistent != null) return persistent;

            var query = LyricsQueryNormalizer.Build(song);
            var result = await lyricsService
                .GetCachedLyricsAsync(query.Artist, query.Title, song.Duration)
                .ConfigureAwait(false);

            if (!result.Found)
            {
                result = await lyricsService
                    .GetLyricsAsync(query.Artist, query.Title, song.Duration)
                    .ConfigureAwait(false);
            }

            if (result.Found)
            {
                CacheLrcLib(song, result);
                return result;
            }
        }
        catch
        {
            // Fall through to captions / no lyrics.
        }

        var fallbackEnabled = ConfigService.Instance.Current?.UseCaptionLyricsFallback ?? true;
        if (fallbackEnabled &&
            TryGetCachedSubtitleFallback(song.songPath, out var timedSub, out var plainSub))
        {
            return new LyricsResult
            {
                Found = true,
                SyncedLyrics = timedSub ?? string.Empty,
                PlainLyrics = plainSub ?? string.Empty,
                Provider = LyricsProvider.YouTubeCaptions
            };
        }

        return new LyricsResult();
    }

    private LyricsResult? GetCachedLrcLib(Song song)
    {
        try
        {
            var videoId = Path.GetFileNameWithoutExtension(song.songPath);
            if (string.IsNullOrWhiteSpace(videoId)) return null;

            var data = _ytForm.GetOrCreateVideoData(videoId);
            if (!string.Equals(data.LyricsProvider, "LRCLIB", StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrWhiteSpace(data.LyricsSyncedText) &&
                string.IsNullOrWhiteSpace(data.LyricsText))
                return null;

            return new LyricsResult
            {
                Found = true,
                SyncedLyrics = data.LyricsSyncedText ?? string.Empty,
                PlainLyrics = data.LyricsText ?? string.Empty,
                Provider = LyricsProvider.LRCLIB
            };
        }
        catch { return null; }
    }

    private void CacheLrcLib(Song song, LyricsResult result)
    {
        try
        {
            if (!result.Found) return;
            var videoId = Path.GetFileNameWithoutExtension(song.songPath);
            if (string.IsNullOrWhiteSpace(videoId)) return;

            var data = _ytForm.GetOrCreateVideoData(videoId);
            data.LyricsSyncedText = result.SyncedLyrics ?? string.Empty;
            data.LyricsText = result.PlainLyrics ?? string.Empty;
            data.LyricsProvider = "LRCLIB";
            data.LyricsFetched = true;
            _ytForm.SaveVideoDataCache();
        }
        catch { }
    }

    private async Task PrefetchNextLyricsAsync()
    {
        try
        {
            var mp = _ytForm.Music;
            if (mp == null) return;

            // Warm both the current track and the next one. The current item is
            // what used to arrive with a network delay right after Play was
            // pressed; having it cached makes lyrics appear on the first frame.
            var songs = new List<Song>();
            RunOnUi(() =>
            {
                songs = mp.Queue.Take(2).ToList();
            });
            if (songs.Count == 0) return;

            var lyricsService = _musicPlayerLyricsService ??= new LyricsService();
            foreach (var song in songs)
            {
                var songKey = $"{song.songPath}|{song.Artist}|{song.Title}";
                LyricsResult? result = null;
                lock (_musicPlayerLyricsCacheLock)
                {
                    _musicPlayerLyricsCache.TryGetValue(songKey, out result);
                }

                if (result == null)
                {
                    result = await ResolveLyricsAsync(song, lyricsService).ConfigureAwait(false);
                    RegisterTimedLyrics(song, result);
                    lock (_musicPlayerLyricsCacheLock)
                    {
                        _musicPlayerLyricsCache[songKey] = result;
                    }
                }

                // Build the syllable/word payload now, off the playback path.
                if (result.Found && result.HasSynced)
                {
                    try { BuildKaraokePayload(song, result.ParseSyncedLines()); } catch { }
                }
            }
        }
        catch { }
    }

    private void SendLyricsResult(Action<string> mpSend, LyricsResult result, Song? song = null)
    {
        var provider = result.Provider switch
        {
            LyricsProvider.FileEmbedded => "Embedded",
            LyricsProvider.LrcFile => "LRC File",
            LyricsProvider.LRCLIB => "LRCLIB",
            LyricsProvider.YouTubeCaptions => "YouTube captions",
            _ => ""
        };
        var data = new System.Collections.Generic.Dictionary<string, object>();
        var syncedLines = result.Found && result.HasSynced
            ? result.ParseSyncedLines()
            : new List<(TimeSpan Time, string Text)>();

        if (syncedLines.Count > 0)
        {
            data["syncedLyrics"] = syncedLines.Select(l => new { time = l.Time.TotalSeconds, text = l.Text }).ToList();
            data["hasSynced"] = true;

            var karaoke = BuildKaraokePayload(song, syncedLines);
            if (karaoke != null) data["karaoke"] = karaoke;
        }
        else if (result.Found && !string.IsNullOrWhiteSpace(result.PlainLyrics))
        {
            var plainLines = result.PlainLyrics
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();
            data["plainLyrics"] = plainLines;
            data["hasSynced"] = false;
        }
        else
        {
            data["hasSynced"] = false;
        }

        data["provider"] = provider;
        data["karaokeMode"] = ConfigService.Instance.Current?.KaraokeMode == true;
        var chapters = ChaptersForSong(song);
        var chaptersJson = chapters == null ? null : CamelCase(chapters);
        if (chaptersJson != null) data["chapters"] = chaptersJson;

        CurrentLyricsProvider = result.Found ? provider : string.Empty;
        CurrentLyricsAvailable = result.Found;

        try
        {
            var json = JsonConvert.SerializeObject(new
            {
                type = "event",
                eventName = "lyricsUpdate",
                data
            });
            mpSend(json);
        }
        catch { }

        try { EventRaised?.Invoke("lyricsUpdate", data); } catch { }
    }

    private void SendEmptyLyrics(Action<string> mpSend)
    {
        CurrentLyricsProvider = string.Empty;
        CurrentLyricsAvailable = false;

        var data = new { provider = "", hasSynced = false, syncedLyrics = new object[0], plainLyrics = new string[0] };
        try
        {
            var json = JsonConvert.SerializeObject(new
            {
                type = "event",
                eventName = "lyricsUpdate",
                data
            });
            mpSend(json);
        }
        catch { }

        try { EventRaised?.Invoke("lyricsUpdate", data); } catch { }
    }

    private static bool TryGetCachedSubtitleFallback(string? songPath, out string timedSubtitleText, out string plainSubtitleText)
    {
        timedSubtitleText = string.Empty;
        plainSubtitleText = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(songPath)) return false;
            var videoId = Path.GetFileNameWithoutExtension(songPath);
            if (string.IsNullOrWhiteSpace(videoId)) return false;

            var cachePath = AppPaths.VideoMetadataCachePath;
            if (!File.Exists(cachePath)) return false;

            var json = File.ReadAllText(cachePath);
            var cache = JsonConvert.DeserializeObject<System.Collections.Generic.Dictionary<string, VideoData>>(json);
            if (cache == null) return false;
            if (!cache.TryGetValue(videoId, out var cached)) return false;
            if (string.IsNullOrWhiteSpace(cached?.SubtitleText) && string.IsNullOrWhiteSpace(cached?.SubtitleTimedText)) return false;

            timedSubtitleText = cached.SubtitleTimedText;
            plainSubtitleText = cached.SubtitleText;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
