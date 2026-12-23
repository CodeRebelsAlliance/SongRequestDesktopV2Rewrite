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
    private readonly object _queueUpdateSync = new();
    private Timer? _queueUpdateTimer;
    private int _queueUpdatePending;

    private void OnQueueChanged(object? sender, EventArgs e)
    {
        // Queue changes arrive in bursts (auto-advance also fires HistoryChanged,
        // playlist refills fire several collection events). Coalesce them into one
        // serialization/render pass instead of building the full queue per event.
        if (Interlocked.Exchange(ref _queueUpdatePending, 1) != 0) return;
        lock (_queueUpdateSync)
        {
            _queueUpdateTimer ??= new Timer(_ => FlushQueuedUpdates(), null, Timeout.Infinite, Timeout.Infinite);
            try { _queueUpdateTimer.Change(60, Timeout.Infinite); }
            catch { Interlocked.Exchange(ref _queueUpdatePending, 0); }
        }
    }

    private void FlushQueuedUpdates()
    {
        void Run()
        {
            Interlocked.Exchange(ref _queueUpdatePending, 0);
            try
            {
                SendQueueUpdate();
                SendPresentationQueueUpdate();
                _ = PrefetchNextLyricsAsync();
                PrewarmKaraokeVersions();
            }
            catch { }
        }

        try
        {
            var shell = _ytForm.NewUiRef;
            if (shell != null) shell.PostToUi(Run);
            else _ytForm.PostToUi(Run);
        }
        catch
        {
            Interlocked.Exchange(ref _queueUpdatePending, 0);
        }
    }

    private void DisposeQueueUpdates()
    {
        Timer? timer;
        lock (_queueUpdateSync)
        {
            timer = _queueUpdateTimer;
            _queueUpdateTimer = null;
        }
        Interlocked.Exchange(ref _queueUpdatePending, 0);
        if (timer == null) return;
        try { timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        try { timer.Dispose(); } catch { }
    }

    /// <summary>
    /// Starts karaoke generation for the current/next few queue items so an
    /// auto-advance does not have to wait for the whole separation at the last
    /// moment. User-requested playback still waits for the result.
    /// </summary>
    private void PrewarmKaraokeVersions()
    {
        try
        {
            if (ConfigService.Instance.Current?.PlayKaraokeVersions != true) return;
            var songs = _ytForm.Music.Queue.Take(3).ToList();
            foreach (var song in songs)
            {
                var title = song.Title;
                var artist = song.Artist;
                var path = AppPaths.ResolvePortablePath(song.songPath);
                if (!File.Exists(path) || _karaoke.GetCurrent(path) != null) continue;
                _ = Task.Run(async () =>
                {
                    try { await _karaoke.EnsureAsync(path, title, artist).ConfigureAwait(false); } catch { }
                });
            }
        }
        catch { }
    }

    private void SendQueueUpdate()
    {
        var mpSend = _ytForm.NewUiRef?.MusicPlayerSendMessage;
        if (mpSend == null) return;

        try
        {
            var mp = _ytForm.Music;
            if (mp == null) return;

            Thumbnails.BeginRequest(0);

            // Build a path→library lookup for enriching queue items
            var libByPath = BuildLibraryLookupByPath();

            bool anyThumbnailMissing = false;

            var queueData = mp.Queue.Select((song, i) =>
            {
                LibrarySong? lib = null;
                if (!string.IsNullOrEmpty(song.songPath))
                    libByPath.TryGetValue(song.songPath, out lib);

                // Only the first screenful carries artwork inline. Shipping every
                // cover in every full-queue update was the main cause of the
                // multi-megabyte WebKit messages; the rest arrive in small
                // queueThumbnails batches.
                string? thumb = null;
                if (i < InlineQueueThumbnails)
                {
                    thumb = GetFastThumbnailForSongPath(song.songPath, lib);
                    if (thumb != null) RememberQueueThumbnail(song.songPath, thumb);
                }
                if (thumb == null) anyThumbnailMissing = true;

                var ext = !string.IsNullOrEmpty(song.songPath)
                    ? System.IO.Path.GetExtension(song.songPath).TrimStart('.').ToUpperInvariant()
                    : null;

                return new
                {
                    title = song.Title ?? "",
                    artist = song.Artist ?? "",
                    duration = song.length ?? "",
                    songPath = song.songPath ?? "",
                    estimatedStart = song.EstimatedStartDisplay ?? "",
                    index = i,
                    thumbnail = thumb,
                    // Library-enriched metadata
                    isMissing = lib?.IsMissing ?? false,
                    isHashDuplicate = lib?.IsHashDuplicate ?? false,
                    hasMetadataDuplicates = lib?.HasMetadataDuplicates ?? false,
                    metadataDuplicateCount = lib?.MetadataDuplicateIds.Count ?? 0,
                    bitrateKbps = lib?.BitrateKbps ?? 0,
                    fileType = ext
                };
            }).ToList();

            var historyData = mp.GetPlaybackHistory().Select(song =>
            {
                LibrarySong? lib = null;
                if (!string.IsNullOrEmpty(song.songPath))
                    libByPath.TryGetValue(song.songPath, out lib);
                var thumb = GetFastThumbnailForSongPath(song.songPath, lib);
                var ext = !string.IsNullOrEmpty(song.songPath)
                    ? System.IO.Path.GetExtension(song.songPath).TrimStart('.').ToUpperInvariant()
                    : null;

                return new
                {
                    title = song.Title ?? "",
                    artist = song.Artist ?? "",
                    duration = song.length ?? TimeDisplay.Clock(song.Duration),
                    songPath = song.songPath ?? "",
                    thumbnail = thumb,
                    isMissing = lib?.IsMissing ?? false,
                    bitrateKbps = lib?.BitrateKbps ?? 0,
                    fileType = ext,
                    isHistory = true
                };
            }).ToList();

            var playlistQueueData = mp.PlaylistQueue.Select((song, i) =>
            {
                LibrarySong? lib = null;
                if (!string.IsNullOrEmpty(song.songPath))
                    libByPath.TryGetValue(song.songPath, out lib);

                string? thumb = null;
                if (i < InlineQueueThumbnails)
                {
                    thumb = GetFastThumbnailForSongPath(song.songPath, lib);
                    if (thumb != null) RememberQueueThumbnail(song.songPath, thumb);
                }
                if (thumb == null) anyThumbnailMissing = true;

                var ext = !string.IsNullOrEmpty(song.songPath)
                    ? System.IO.Path.GetExtension(song.songPath).TrimStart('.').ToUpperInvariant()
                    : null;

                return new
                {
                    title = song.Title ?? "",
                    artist = song.Artist ?? "",
                    duration = song.length ?? "",
                    songPath = song.songPath ?? "",
                    index = i,
                    thumbnail = thumb,
                    isMissing = lib?.IsMissing ?? false,
                    bitrateKbps = lib?.BitrateKbps ?? 0,
                    fileType = ext,
                    listenTogetherItemId = song.ListenTogetherItemId ?? "",
                    listenTogetherSource = song.ListenTogetherSourceMachineName ?? "",
                    listenTogetherAddedBy = song.ListenTogetherAddedByName ?? "",
                };
            }).ToList();

            var autoplayData = mp.AutoplayQueue.Select((song, i) =>
            {
                LibrarySong? lib = null;
                if (!string.IsNullOrEmpty(song.songPath))
                    libByPath.TryGetValue(song.songPath, out lib);

                var thumb = GetFastThumbnailForSongPath(song.songPath, lib);
                if (thumb == null) anyThumbnailMissing = true;

                var ext = !string.IsNullOrEmpty(song.songPath)
                    ? System.IO.Path.GetExtension(song.songPath).TrimStart('.').ToUpperInvariant()
                    : null;

                return new
                {
                    title = song.Title ?? "",
                    artist = song.Artist ?? "",
                    duration = song.length ?? "",
                    songPath = song.songPath ?? "",
                    index = i,
                    thumbnail = thumb,
                    reason = song.AutoplayReason ?? "",
                    fileType = ext,
                    bitrateKbps = lib?.BitrateKbps ?? 0
                };
            }).ToList();

            var json = JsonConvert.SerializeObject(new
            {
                type = "event",
                eventName = "queueUpdate",
                data = new
                {
                    queue = queueData,
                    playlistQueue = playlistQueueData,
                    autoplayQueue = autoplayData,
                    autoplayEnabled = mp.AutoplayEnabled,
                    history = historyData,
                    currentSongPath = _currentSongPath,
                    // isPlaying is the actual transport state (a paused player is
                    // not "playing"); isPlaybackActive keeps the queue's Now Playing
                    // header while paused.
                    isPlaying = mp.IsPlaying || mp.IsPreparingPlayback,
                    isPlaybackActive = mp.IsPlaybackActive || mp.IsPreparingPlayback,
                    repeatEnabled = mp.RepeatEnabled
                }
            });
            mpSend(json);

            // A single batched queue update no longer repeats while artwork is still
            // being downscaled in the background; kick off a targeted retry for the
            // entries that had no thumbnail yet.
            _queueThumbnailRefreshes = 0;
            if (anyThumbnailMissing) ScheduleQueueThumbnailRefresh();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SendQueueUpdate] {ex.Message}");
        }
    }

    private readonly object _libraryLookupSync = new();
    private Dictionary<string, LibrarySong>? _libraryLookupCache;
    private int _libraryLookupCount = -1;
    private DateTime _libraryLookupModified;

    private Dictionary<string, LibrarySong> BuildLibraryLookupByPath()
    {
        var data = _libraryService.Data;
        lock (_libraryLookupSync)
        {
            lock (data)
            {
                // The library only changes via scan/edit/delete (which update the
                // count or LastModifiedUtc); rebuilding a dictionary of thousands of
                // songs for every queue tick was needless work.
                if (_libraryLookupCache != null &&
                    _libraryLookupCount == data.Songs.Count &&
                    _libraryLookupModified == data.LastModifiedUtc)
                {
                    return _libraryLookupCache;
                }

                var byPath = new Dictionary<string, LibrarySong>(StringComparer.OrdinalIgnoreCase);
                foreach (var song in data.Songs)
                    if (!string.IsNullOrEmpty(song.FilePath))
                        byPath[song.FilePath] = song;

                _libraryLookupCache = byPath;
                _libraryLookupCount = data.Songs.Count;
                _libraryLookupModified = data.LastModifiedUtc;
                return byPath;
            }
        }
    }

    private void RememberQueueThumbnail(string? songPath, string thumbnail)
    {
        if (string.IsNullOrEmpty(songPath)) return;
        lock (_queueThumbnailSync)
        {
            // Simple bound: queueing many large playlists over a long session used
            // to keep every artwork string alive for the whole process.
            if (_queueThumbnailsSent.Count >= MaxRememberedQueueThumbnails)
                _queueThumbnailsSent.Clear();
            _queueThumbnailsSent[songPath] = thumbnail;
        }
    }

    /// <summary>Repeats a small thumbnail-only update while the cache is still filling.</summary>
    private void ScheduleQueueThumbnailRefresh()
    {
        if (_queueThumbnailRefreshes >= MaxQueueThumbnailRefreshes) return;
        if (Interlocked.CompareExchange(ref _queueThumbnailRefreshScheduled, 1, 0) != 0) return;

        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try { await System.Threading.Tasks.Task.Delay(800).ConfigureAwait(false); }
            catch { }

            void Run()
            {
                Interlocked.Exchange(ref _queueThumbnailRefreshScheduled, 0);
                SendQueueThumbnailUpdate();
            }

            // Reading the queue collections must happen on the shell's UI thread.
            try
            {
                var shell = _ytForm.NewUiRef;
                if (shell != null) shell.PostToUi(Run);
                else _ytForm.PostToUi(Run);
            }
            catch { Interlocked.Exchange(ref _queueThumbnailRefreshScheduled, 0); }
        });
    }

    /// <summary>
    /// Sends only the queue artwork that became available since the last update
    /// (<c>queueThumbnails</c>). Keeps the page in sync without re-sending the whole
    /// queue for every image the background converter finishes.
    /// </summary>
    private void SendQueueThumbnailUpdate()
    {
        var mpSend = _ytForm.NewUiRef?.MusicPlayerSendMessage;
        var presSend = _ytForm.NewUiRef?.PresentationSendMessage;
        var mp = _ytForm.Music;
        if (mp == null || (mpSend == null && presSend == null))
        {
            _queueThumbnailRefreshes = 0;
            return;
        }

        _queueThumbnailRefreshes++;

        try
        {
            var libByPath = BuildLibraryLookupByPath();
            var items = new List<object>();
            var slow = new List<(string Path, LibrarySong? Lib)>();
            bool anyMissing = false;

            void Add(Song song)
            {
                var path = song.songPath;
                if (string.IsNullOrEmpty(path)) return;

                lock (_queueThumbnailSync)
                    if (_queueThumbnailsSent.ContainsKey(path)) return;

                if (items.Count >= QueueThumbnailBatch)
                {
                    anyMissing = true;
                    return;
                }

                LibrarySong? lib = null;
                libByPath.TryGetValue(path, out lib);

                var thumb = GetFastThumbnailForSongPath(path, lib);
                if (thumb == null)
                {
                    anyMissing = true;
                    if (slow.Count < 8) slow.Add((path, lib));
                    return;
                }

                lock (_queueThumbnailSync) _queueThumbnailsSent[path] = thumb;
                items.Add(new { songPath = path, thumbnail = thumb });
            }

            foreach (var song in mp.Queue) Add(song);
            foreach (var song in mp.PlaylistQueue) Add(song);
            foreach (var song in mp.AutoplayQueue) Add(song);

            if (items.Count > 0 && mpSend != null)
            {
                var json = JsonConvert.SerializeObject(new
                {
                    type = "event",
                    eventName = "queueThumbnails",
                    data = new { items }
                });
                mpSend(json);
            }

            // The presentation only shows three upcoming items, but its own
            // queue event is not part of the thumbnail-only channel. Refresh it
            // as soon as the fast lookup has resolved anything.
            if (presSend != null) SendPresentationQueueUpdate();

            // Embedded artwork needs a TagLib read. Do a small batch off the UI
            // thread instead of freezing the queue render for every local file.
            if (slow.Count > 0)
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    var resolved = new List<object>();
                    foreach (var (path, lib) in slow)
                    {
                        try
                        {
                            var thumb = GetThumbnailForSongPath(path, lib);
                            if (thumb == null) continue;
                            lock (_queueThumbnailSync)
                            {
                                if (!_queueThumbnailsSent.ContainsKey(path))
                                    _queueThumbnailsSent[path] = thumb;
                            }
                            resolved.Add(new { songPath = path, thumbnail = thumb });
                        }
                        catch { }
                    }

                    if (resolved.Count == 0) return;
                    if (mpSend != null)
                    {
                        var json = JsonConvert.SerializeObject(new
                        {
                            type = "event",
                            eventName = "queueThumbnails",
                            data = new { items = resolved }
                        });
                        RunOnUi(() => mpSend(json));
                    }
                    if (presSend != null)
                    {
                        // Embedded artwork arrives after the first queue event, so
                        // the presentation needs the resolved thumbnails too.
                        RunOnUi(() => SendPresentationQueueUpdate());
                    }
                });
            }

            if (anyMissing)
            {
                // Keep sending small batches until every row has artwork or the
                // retry budget is exhausted.
                ScheduleQueueThumbnailRefresh();
            }
            else
            {
                _queueThumbnailRefreshes = 0;
            }
        }
        catch
        {
            _queueThumbnailRefreshes = 0;
        }
    }

    private void SendPresentationQueueUpdate()
    {
        try
        {
            var source = ConfigService.Instance.Current?.PresentationSource ?? "player";
            if (source != "player") return;

            var mp = _ytForm.Music;
            if (mp == null) return;

            Thumbnails.BeginRequest(0);
            var queue = mp.Queue;

            // The music-player queue resolves artwork against the library entry
            // as well as the YouTube cache. The presentation used to pass null
            // here, so downloaded songs with only a LibrarySong.ThumbnailPath
            // showed the music-note placeholder.
            var libByPath = BuildLibraryLookupByPath();
            bool anyMissing = false;
            var slow = new List<(string Path, LibrarySong? Lib)>();

            // Skip index 0 (now playing), take next 3
            var upcoming = new List<object>();
            if (queue != null)
            {
                for (int i = 1; i < queue.Count && upcoming.Count < 3; i++)
                {
                    var song = queue[i];
                    LibrarySong? lib = null;
                    if (!string.IsNullOrEmpty(song.songPath))
                        libByPath.TryGetValue(song.songPath, out lib);

                    string? thumb = GetFastThumbnailForSongPath(song.songPath, lib);
                    if (thumb == null)
                    {
                        anyMissing = true;
                        if (!string.IsNullOrEmpty(song.songPath) && slow.Count < 3)
                            slow.Add((song.songPath, lib));
                    }

                    upcoming.Add(new
                    {
                        title = song.Title ?? "",
                        artist = song.Artist ?? "",
                        thumbnail = thumb,
                        estimatedStart = song.EstimatedStartDisplay ?? ""
                    });
                }
            }

            PresentationSendEvent("presentationQueueUpdate", new { queue = upcoming, currentIndex = 0 });
            if (anyMissing && Thumbnails.PendingCount > 0) ScheduleQueueThumbnailRefresh();

            // Library/embedded artwork that was not already cached needs one
            // TagLib read. Do the three visible items off the UI thread and
            // refresh the presentation once they resolve.
            if (slow.Count > 0 &&
                Interlocked.CompareExchange(ref _presentationArtworkLookupRunning, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    bool resolved = false;
                    try
                    {
                        foreach (var (path, lib) in slow)
                        {
                            try
                            {
                                if (GetThumbnailForSongPath(path, lib) != null)
                                    resolved = true;
                            }
                            catch { }
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _presentationArtworkLookupRunning, 0);
                    }

                    if (resolved) RunOnUi(() => SendPresentationQueueUpdate());
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SendPresentationQueueUpdate] {ex.Message}");
        }
    }

    /// <summary>
    /// Artwork for a song path as a data URL. Public seam for the mobile stage
    /// server, which renders queue thumbnails outside the web UI process.
    /// </summary>
    public string? GetThumbnailDataUrl(string? songPath) => GetThumbnailForSongPath(songPath);

    private string? GetThumbnailForSongPath(string? songPath)
    {
        LibrarySong? libSong = null;
        try
        {
            if (!string.IsNullOrEmpty(songPath))
                BuildLibraryLookupByPath().TryGetValue(songPath, out libSong);
        }
        catch { /* fall through to the other sources */ }

        return GetThumbnailForSongPath(songPath, libSong);
    }

    /// <summary>
    /// Artwork resolver for callers that already have the library entry. Queue updates
    /// used to call the single-argument overload per item, scanning the whole library
    /// again for every queue entry.
    /// </summary>
    private string? GetThumbnailForSongPath(string? songPath, LibrarySong? libSong, bool convertInline = false)
    {
        string? GetUrl(string path) => convertInline
            ? Thumbnails.GetDataUrlImmediate(path)
            : Thumbnails.GetDataUrl(path);
        string? GetBytesUrl(byte[] bytes, string key) => convertInline
            ? Thumbnails.GetDataUrlImmediate(bytes, key)
            : Thumbnails.GetDataUrl(bytes, key);

        try
        {
            // 1. Try library thumbnail (saved during download/import)
            if (libSong != null && !string.IsNullOrEmpty(libSong.ThumbnailPath) && File.Exists(libSong.ThumbnailPath))
            {
                // Downscaled + cached: the raw artwork is often ~1 MB and inlining it
                // made every queue/home update push tens of megabytes to the webview.
                return GetUrl(libSong.ThumbnailPath);
            }

            // 2. Try embedded album art (local files and YouTube downloads with embedded art)
            try
            {
                using var tfile = global::TagLib.File.Create(songPath);
                var pic = tfile.Tag.Pictures?.FirstOrDefault();
                if (pic != null && pic.Data != null && pic.Data.Data != null && pic.Data.Data.Length > 0)
                {
                    return GetBytesUrl(pic.Data.Data, songPath ?? "");
                }
            }
            catch { /* no embedded art, fall through */ }

            // 3. Try the shared YouTube thumbnail cache. This is the only artwork a
            // download of an audio-only stream has (no embedded cover), and the path
            // used to be hardcoded relative to the executable — which is wrong on
            // mobile, where the cache lives under the app's data root.
            var videoId = System.IO.Path.GetFileNameWithoutExtension(songPath);
            if (!string.IsNullOrEmpty(videoId))
            {
                var cacheDir = AppPaths.ThumbnailCachePath;

                foreach (var extension in new[] { ".jpg", ".png" })
                {
                    var cachePath = System.IO.Path.Combine(cacheDir, videoId + extension);
                    if (File.Exists(cachePath)) return GetUrl(cachePath);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Artwork lookup that only touches already-ready caches: no FFmpeg, no
    /// TagLib, no background enqueue. Used on the playback tick path.
    /// </summary>
    private string? GetReadyThumbnailForSongPath(string? songPath, LibrarySong? libSong)
    {
        try
        {
            if (libSong != null && !string.IsNullOrEmpty(libSong.ThumbnailPath) &&
                File.Exists(libSong.ThumbnailPath))
            {
                return Thumbnails.TryGetReadyDataUrl(libSong.ThumbnailPath);
            }

            if (string.IsNullOrEmpty(songPath)) return null;
            var videoId = System.IO.Path.GetFileNameWithoutExtension(songPath);
            if (string.IsNullOrEmpty(videoId)) return null;

            var cacheDir = AppPaths.ThumbnailCachePath;
            foreach (var extension in new[] { ".jpg", ".png" })
            {
                var cachePath = System.IO.Path.Combine(cacheDir, videoId + extension);
                if (File.Exists(cachePath)) return Thumbnails.TryGetReadyDataUrl(cachePath);
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Cheap artwork lookup for bulk payloads: only already-saved/cached artwork,
    /// never a TagLib file open. The queue/home pages fill gaps later through
    /// <c>getThumbnails</c>, so a 500-song queue no longer blocks on 500 tag reads.
    /// </summary>
    private string? GetFastThumbnailForSongPath(string? songPath, LibrarySong? libSong)
    {
        try
        {
            if (libSong != null && !string.IsNullOrEmpty(libSong.ThumbnailPath) &&
                File.Exists(libSong.ThumbnailPath))
            {
                return Thumbnails.TryGetReadyDataUrl(libSong.ThumbnailPath);
            }

            if (string.IsNullOrEmpty(songPath)) return null;
            var videoId = System.IO.Path.GetFileNameWithoutExtension(songPath);
            if (string.IsNullOrEmpty(videoId)) return null;

            var cacheDir = AppPaths.ThumbnailCachePath;
            foreach (var extension in new[] { ".jpg", ".png" })
            {
                var cachePath = System.IO.Path.Combine(cacheDir, videoId + extension);
                if (File.Exists(cachePath)) return Thumbnails.TryGetReadyDataUrl(cachePath);
            }
        }
        catch { }
        return null;
    }
}
