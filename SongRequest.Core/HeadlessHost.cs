using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// WPF-free host for the Song Requests engine and the Photino web UI.
///
/// Used when the app boots the Photino UI directly (no WPF <c>Application</c>),
/// which is what enables a cross-platform build. It replaces the hidden WPF
/// <c>YoutubeForm</c> host.
/// </summary>
public sealed class HeadlessHost : ISongRequestHost
{
    public SongRequestEngine Engine { get; } = new();
    public MusicEngine Music { get; } = new();

    private readonly object _fetchedSync = new();
    private static string FetchedYtidsPath => Path.Combine(AppPaths.AppDataDir, "fetched-ytids.json");
    public YoutubeService YoutubeService { get; }
    public IUiShell? NewUiRef { get; set; }
    public Action? OnDataRefreshed { get; set; }
    public Action<string, object?>? EventSink { get; set; }
    public Action<string, string>? SongDownloaded { get; set; }

    public bool InitialLoadComplete
    {
        get => Engine.InitialLoadComplete;
        set => Engine.InitialLoadComplete = value;
    }

    public HashSet<string> fetchedYtids
    {
        get => Engine.FetchedYtids;
        set
        {
            Engine.FetchedYtids = value ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            PersistFetchedYtids();
        }
    }

    private void LoadFetchedYtids()
    {
        try
        {
            if (!File.Exists(FetchedYtidsPath)) return;
            var ids = Newtonsoft.Json.JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(FetchedYtidsPath));
            if (ids == null) return;
            Engine.FetchedYtids = new HashSet<string>(ids.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    private void PersistFetchedYtids()
    {
        try
        {
            string[] snapshot;
            lock (_fetchedSync)
            {
                snapshot = Engine.FetchedYtids.ToArray();
            }
            Directory.CreateDirectory(AppPaths.AppDataDir);
            File.WriteAllText(FetchedYtidsPath, Newtonsoft.Json.JsonConvert.SerializeObject(snapshot));
        }
        catch { }
    }

    public ConcurrentDictionary<string, byte> ProcessingVideos => Engine.ProcessingVideos;
    public SemaphoreSlim DownloadSemaphore => Engine.DownloadSemaphore;

    /// <summary>
    /// Set once the user has finished the startup steps (including the decision about
    /// importing YouTube cookies). Until then — and while no cookies are saved — the
    /// app must not talk to YouTube.
    /// </summary>
    public bool SetupComplete { get; set; }

    /// <summary>
    /// Whether automatic downloads may start: either the user finished the startup
    /// steps (imported cookies or chose to skip) or cookies are already saved.
    /// </summary>
    private bool ReadyForDownloads => SetupComplete || YoutubeCookieService.LoadSaved().Count > 0;

    public HeadlessHost(IReadOnlyList<System.Net.Cookie>? cookies = null)
    {
        var effective = (cookies != null && cookies.Count > 0) ? cookies : YoutubeCookieService.LoadSaved();
        YoutubeService = new YoutubeService(effective);
        LoadFetchedYtids();
        Engine.Cache.Changed += () => OnDataRefreshed?.Invoke();

        // 0 = Auto. The shared default is 48 kHz; the setting exists for devices
        // that are happiest at 44.1/96 kHz.
        var configuredRate = ConfigService.Instance.Current?.AudioSampleRate ?? 0;
        if (configuredRate > 0) Music.SetOutputSampleRate(configuredRate);
    }


    // No WPF dispatcher: the interop runs on the Photino thread, so run inline.
    public void RunOnUi(Action action) => action();
    public void PostToUi(Action action) => action();

    public void SaveVideoDataCache() => Engine.Cache.Save();
    public VideoData GetOrCreateVideoData(string videoId) => Engine.Cache.GetOrCreate(videoId);
    public string? GetCachedTitle(string videoId) => Engine.Cache.GetCachedTitle(videoId);
    public string? GetCachedCreator(string videoId) => Engine.Cache.GetCachedCreator(videoId);
    public long GetCachedDurationTicks(string videoId) => Engine.Cache.GetCachedDurationTicks(videoId);

    public void HideHostWindow() { }

    public void ShowMusicPlayer() => NewUiRef?.ShowMusicPlayerWindow();
    public void ShowSoundboard() => NewUiRef?.ShowSoundboardWindow();

    public void ShowMusicShare()
    {
        ShowMusicPlayer();
        try
        {
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { type = "event", eventName = "openMusicShare" });
            NewUiRef?.MusicPlayerSendMessage?.Invoke(json);
        }
        catch { }
    }

    private Song? CreateSong(string videoId)
    {
        var path = DownloadedAudio.PathFor(videoId);
        if (!File.Exists(path)) return null;

        var data = Engine.Cache.GetOrCreate(videoId);
        var title = string.IsNullOrWhiteSpace(data.Title) ? videoId : data.Title;
        var artist = data.Creator ?? "";
        var duration = data.DurationTicks > 0 ? TimeSpan.FromTicks(data.DurationTicks) : TimeSpan.Zero;
        return new Song(title, artist, null, duration, path);
    }

    public Task QueueSongById(string videoId)
    {
        var song = CreateSong(videoId);
        if (song != null)
        {
            Music.AddSongExternal(song);
            MarkRequestQueued(videoId);
            ShowMusicPlayer();
        }
        return Task.CompletedTask;
    }

    public Task PlayNextById(string videoId)
    {
        var song = CreateSong(videoId);
        if (song != null)
        {
            Music.AddNextSongExternal(song);
            MarkRequestQueued(videoId);
            ShowMusicPlayer();
        }
        return Task.CompletedTask;
    }

    private void MarkRequestQueued(string videoId)
    {
        if (Engine.Cache.TryMarkRequestQueued(videoId))
            SaveVideoDataCache();
    }

    private bool IsSongAlreadyQueued(string? songPath)
    {
        if (string.IsNullOrWhiteSpace(songPath)) return false;
        bool Same(Song? s) => s != null && string.Equals(s.songPath, songPath, StringComparison.OrdinalIgnoreCase);
        try
        {
            return Same(Music.CurrentSong) ||
                   Music.Queue.Any(Same) ||
                   Music.PlaylistQueue.Any(Same);
        }
        catch { return false; }
    }

    private bool TryAutoQueueDownloadedSong(string videoId, bool addNext)
    {
        var song = CreateSong(videoId);
        if (song == null) return false;

        // Never add an old sent-in entry again: either it is already somewhere in
        // the queue or its persistent one-time flag was consumed by an earlier run.
        if (IsSongAlreadyQueued(song.songPath))
        {
            MarkRequestQueued(videoId);
            return false;
        }
        if (!Engine.Cache.TryMarkRequestQueued(videoId)) return false;
        SaveVideoDataCache();

        if (addNext) Music.AddNextSongExternal(song);
        else Music.AddSongExternal(song);
        return true;
    }

    /// <summary>
    /// Processes a newly sent-in request: fetch metadata, download the audio,
    /// cache it and (in Autopilot mode) queue it. No WPF panels.
    /// </summary>
    /// <summary>How often a failed automatic download is retried in one run.</summary>
    private const int MaxDownloadAttempts = 3;

    private readonly ConcurrentDictionary<string, int> _downloadAttempts = new(StringComparer.OrdinalIgnoreCase);

    public async Task AddVideoPanelAsync(string videoUrl, DateTime? timestamp = null, string? message = null, bool? isApproved = null)
    {
        string? videoId = null;
        try
        {
            videoId = YoutubeService.ExtractVideoId(videoUrl);
            if (string.IsNullOrWhiteSpace(videoId) || videoId == "404") return;

            // Never touch YouTube before the user has decided about cookies (or when
            // cookies are already saved): without them downloads fail for restricted
            // videos with a "video unavailable" error, and the user may not even want
            // this one. Leaving the id out of fetchedYtids makes the next fetch retry it.
            if (!ReadyForDownloads)
            {
                fetchedYtids.Remove(videoId);
                PersistFetchedYtids();
                return;
            }

            fetchedYtids.Add(videoId);
            PersistFetchedYtids();
            var data = GetOrCreateVideoData(videoId);
            data.IsApproved = isApproved ?? false;

            void Progress(string stage, double progress, string? text = null)
                => EventSink?.Invoke("downloadProgress", new { videoId, stage, progress, message = text });

            if (string.IsNullOrWhiteSpace(data.Title))
            {
                Progress("metadata", 0, "Fetching metadata...");
                var (title, length, creator) = await YoutubeService.GetVideoMetadataAsync(videoUrl).ConfigureAwait(false);
                data.Title = title ?? videoId;
                data.Creator = creator ?? "";
                data.DurationTicks = length.Ticks;
                SaveVideoDataCache();
                Progress("metadata", 100, data.Title);
            }

            var mp3 = DownloadedAudio.PathFor(videoId);
            if (!DownloadedAudio.IsComplete(mp3))
            {
                // Bounded retries: a video that is permanently unavailable used to be
                // retried on every poll (or not at all, depending on the marker).
                var attempt = _downloadAttempts.AddOrUpdate(videoId, 1, (_, current) => current + 1);
                if (attempt > MaxDownloadAttempts)
                {
                    fetchedYtids.Add(videoId);
                    PersistFetchedYtids();
                    return;
                }

                Progress("downloading", 0, "Downloading...");

                await DownloadSemaphore.WaitAsync().ConfigureAwait(false);
                try
                {
                    // Re-check after waiting: another path (the UI's download button,
                    // the previous queue entry) may have finished the same video while
                    // this call sat on the semaphore. Without this the file was
                    // downloaded a second time and overwritten.
                    mp3 = DownloadedAudio.PathFor(videoId);
                    if (DownloadedAudio.IsComplete(mp3)) return;

                    if (!ProcessingVideos.TryAdd(videoId, 0))
                        return;
                    try { await YoutubeService.DownloadAndConvertVideoAsync(videoUrl, AppPaths.DownloadPath).ConfigureAwait(false); }
                    finally { ProcessingVideos.TryRemove(videoId, out _); }
                }
                finally
                {
                    DownloadSemaphore.Release();
                }

                Progress("downloading", 100, "Download complete");
            }

            // The automatic request pipeline downloads sent-in songs; cache their
            // YouTube captions here so the lyrics fallback works later without a
            // network request. Manual/local library songs are not touched.
            if (DownloadedAudio.IsComplete(mp3) && !data.SubtitlesFetched)
            {
                try
                {
                    var subtitles = await YoutubeService.TryGetSubtitlesAsync(videoUrl).ConfigureAwait(false);
                    data.SubtitleText = subtitles?.PlainText ?? string.Empty;
                    data.SubtitleTimedText = subtitles?.TimedLrcText ?? string.Empty;
                    data.SubtitlesFetched = true;
                    SaveVideoDataCache();
                }
                catch
                {
                    // Captions are optional; never fail the download over them.
                }
            }

            // The automatic fetch loop is the normal path for song requests, so it
            // must honour the "add downloads to the library automatically" setting
            // too (it used to be applied only by the manual download button).
            if (DownloadedAudio.IsComplete(mp3))
                SongDownloaded?.Invoke(videoId, mp3);

            if (InitialLoadComplete && ConfigService.Instance.Current?.AutoEnqueue == true && File.Exists(mp3))
                TryAutoQueueDownloadedSong(videoId, addNext: false);

            Progress("complete", 100, data.Title);
        }
        catch (Exception ex)
        {
            // Retry on a later fetch while the attempt budget lasts.
            if (videoId != null)
            {
                var attempt = _downloadAttempts.TryGetValue(videoId, out var count) ? count : 0;
                if (attempt >= MaxDownloadAttempts) fetchedYtids.Add(videoId);
                else fetchedYtids.Remove(videoId);
                PersistFetchedYtids();
            }

            EventSink?.Invoke("downloadProgress", new
            {
                videoId,
                stage = "error",
                progress = 0,
                message = ex.Message
            });
        }
    }
}
