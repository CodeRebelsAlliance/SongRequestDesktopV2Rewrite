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
    private void ShowSoundboard()
    {
        _ = EnsureSoundboard();
        _ytForm.NewUiRef?.ShowSoundboardWindow();
    }

    // ──────────────────────────────────────────────────
    //  Soundboard helpers
    // ──────────────────────────────────────────────────

    private SoundboardEngine EnsureSoundboard()
    {
        lock (_soundboardLock)
        {
            if (_soundboard == null)
            {
                _soundboard = new SoundboardEngine();
                _soundboard.PlaybackUpdated += data => SoundboardSendEvent("soundboardPlayback", data);
                _soundboard.MidiCaptured += data => SoundboardSendEvent("soundboardMidiCaptured", data);
                _soundboard.MidiError += message => SoundboardSendEvent("soundboardMidiError", new { message });
            }
            return _soundboard;
        }
    }

    /// <summary>Stops playback and releases MIDI when the soundboard window closes.</summary>
    public void OnSoundboardClosed()
    {
        SoundboardEngine? engine;
        lock (_soundboardLock)
        {
            engine = _soundboard;
            _soundboard = null;
        }
        engine?.Dispose();
    }

    private void SoundboardSendEvent(string eventName, object? data)
    {
        try
        {
            var json = JsonConvert.SerializeObject(new { type = "event", eventName, data });
            _ytForm.NewUiRef?.SoundboardSendMessage?.Invoke(json);
        }
        catch { }
        try { EventRaised?.Invoke(eventName, data); } catch { }
    }

    // ──────────────────────────────────────────────────
    //  Visualization helpers
    // ──────────────────────────────────────────────────

    private void ShowVisualization()
    {
        // The streamer is started by the window once its native handle exists
        // (see NewUiWindow.WindowCreated); pushing frames into a half-created
        // WebView2 window crashes on Windows.
        _ytForm.NewUiRef?.ShowVisualizationWindow();
    }

    /// <summary>Starts the ~40 fps audio feed once the visualization window is ready.</summary>
    public void StartVisualizationStreaming() => EnsureVisualization();

    private VisualizationStreamer? EnsureVisualization()
    {
        lock (_vizLock)
        {
            var mp = _ytForm.Music;
            if (mp == null) return null;
            if (_vizStreamer == null)
            {
                _vizStreamer = new VisualizationStreamer(_ytForm.Music);
                _vizStreamer.FrameReady += data => VisualizationSendEvent("audioSamples", data);
            }
            return _vizStreamer;
        }
    }

    /// <summary>Releases the audio stream subscription when the visualization window closes.</summary>
    public void OnVisualizationClosed()
    {
        VisualizationStreamer? streamer;
        lock (_vizLock)
        {
            streamer = _vizStreamer;
            _vizStreamer = null;
        }
        streamer?.Dispose();
    }

    private void VisualizationSendEvent(string eventName, object? data)
    {
        try
        {
            var json = JsonConvert.SerializeObject(new { type = "event", eventName, data });
            _ytForm.NewUiRef?.VisualizationSendMessage?.Invoke(json);
        }
        catch { }
        try { EventRaised?.Invoke(eventName, data); } catch { }
    }

    // ──────────────────────────────────────────────────
    //  Announcement helpers
    // ──────────────────────────────────────────────────

    private AnnouncementEngine EnsureAnnouncement()
    {
        lock (_announcementLock)
        {
            if (_announcement == null)
            {
                var mp = _ytForm.Music ?? throw new InvalidOperationException("Music player unavailable");
                var engine = new AnnouncementEngine(_ytForm.Music);
                engine.StateChanged += data => AnnouncementSendEvent("announcementState", data);

                // Route remote-control announcement actions to the web window.
                mp.RemoteAnnouncementHandler = async () =>
                {
                    EnsureAnnouncement();
                    _ytForm.NewUiRef?.ShowAnnouncementWindow();
                    await _announcement!.PressOrToggleAsync();
                };
                mp.RemoteAnnouncementReleaseHandler = async () =>
                {
                    if (_announcement != null) await _announcement.ReleaseAsync();
                };
                mp.RemoteAnnouncementActiveProvider = () => _announcement?.IsActive ?? false;
                mp.AnnouncementSettingsChanged = () => _announcement?.NotifySettingsChanged();

                _announcement = engine;
            }
            return _announcement;
        }
    }

    private object OpenAnnouncement()
    {
        var engine = EnsureAnnouncement();
        _ytForm.NewUiRef?.ShowAnnouncementWindow();
        return engine.GetState();
    }

    private object CloseAnnouncement()
    {
        _ytForm.NewUiRef?.CloseAnnouncementWindow();
        return new { success = true };
    }

    private async Task<object> AnnouncementStartAsync()
    {
        await EnsureAnnouncement().StartAsync().ConfigureAwait(false);
        return new { success = true };
    }

    private async Task<object> AnnouncementStopAsync()
    {
        await EnsureAnnouncement().StopAsync().ConfigureAwait(false);
        return new { success = true };
    }

    private async Task<object> AnnouncementPressAsync()
    {
        await EnsureAnnouncement().PressOrToggleAsync().ConfigureAwait(false);
        return new { success = true };
    }

    private async Task<object> AnnouncementReleaseAsync()
    {
        await EnsureAnnouncement().ReleaseAsync().ConfigureAwait(false);
        return new { success = true };
    }

    /// <summary>Restores the music if an announcement is in progress when the window closes.</summary>
    public void OnAnnouncementClosed()
    {
        var engine = _announcement;
        if (engine != null) _ = engine.OnClosedAsync();
    }

    private void AnnouncementSendEvent(string eventName, object? data)
    {
        try
        {
            var json = JsonConvert.SerializeObject(new { type = "event", eventName, data });
            _ytForm.NewUiRef?.AnnouncementSendMessage?.Invoke(json);
        }
        catch { }
        try { EventRaised?.Invoke(eventName, data); } catch { }
    }

    private object AnnouncementSetDimDb(JObject msg)
    {
        var value = msg["value"]?.ToObject<double>() ?? 20.0;
        ConfigService.Instance.Update(cfg => cfg.AnnouncementDimDb = Math.Clamp(value, 0.0, 50.0));
        _announcement?.NotifySettingsChanged();
        return new { success = true };
    }

    private object AnnouncementSetPlaySound(JObject msg)
    {
        var enabled = msg["enabled"]?.ToObject<bool>() ?? true;
        ConfigService.Instance.Update(cfg => cfg.AnnouncementPlaySound = enabled);
        _announcement?.NotifySettingsChanged();
        return new { success = true };
    }

    private object AnnouncementSetPushToTalk(JObject msg)
    {
        var enabled = msg["enabled"]?.ToObject<bool>() ?? true;
        ConfigService.Instance.Update(cfg => cfg.AnnouncementPushToTalk = enabled);
        _announcement?.NotifySettingsChanged();
        return new { success = true };
    }

    private async Task<object> BrowseSoundboardFileAsync(int row, int col)
    {
        try
        {
            string? chosen;
            if (PickSoundFile != null)
            {
                chosen = await PickSoundFile("Select Sound File").ConfigureAwait(false);
            }
            else
            {
                var files = PickFilesAsync != null
                    ? await PickFilesAsync("Select Sound File").ConfigureAwait(false)
                    : ShowOpenFileDialog?.Invoke("Select Sound File",
                        "*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.wma", false);

                chosen = files != null && files.Length > 0 ? files[0] : null;
            }

            if (string.IsNullOrEmpty(chosen))
                return new { cancelled = true };

            // Mobile pickers return content:// URIs, which File.Exists cannot read.
            // Materialise the pick first (the host copies it to a real file); the
            // soundboard then copies that into its own folder.
            var source = chosen;
            if (!System.IO.File.Exists(source) && PrepareSoundFile != null)
                source = await PrepareSoundFile(chosen).ConfigureAwait(false);

            if (string.IsNullOrEmpty(source) || !System.IO.File.Exists(source))
                return new { error = "The selected file could not be read." };

            if (!SoundboardEngine.IsSupportedAudioFile(source))
                return new { error = "Unsupported file format." };

            var fileName = SoundboardEngine.CopyIntoSoundboardFolder(source);
            var duration = SoundboardEngine.ReadAudioDuration(
                Path.Combine(SoundboardConfiguration.GetSoundboardFolder(), fileName));

            if (!string.Equals(source, chosen, StringComparison.Ordinal))
            {
                try { System.IO.File.Delete(source); } catch { }
            }
            return new { success = true, fileName, duration, name = Path.GetFileNameWithoutExtension(fileName) };
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private object UpdateSoundboardButton(JObject msg)
    {
        var row = msg["row"]?.ToObject<int>() ?? -1;
        var col = msg["col"]?.ToObject<int>() ?? -1;
        int? customDevice = msg["customOutputDeviceNumber"] == null || msg["customOutputDeviceNumber"]!.Type == JTokenType.Null
            ? null
            : msg["customOutputDeviceNumber"]!.ToObject<int>();

        return EnsureSoundboard().UpdateButton(
            row, col,
            msg["name"]?.ToString() ?? "",
            msg["icon"]?.ToString() ?? "",
            msg["color"]?.ToString() ?? "",
            msg["soundFile"]?.ToString() ?? "",
            msg["fadeIn"]?.ToObject<bool>() ?? false,
            msg["fadeOut"]?.ToObject<bool>() ?? false,
            msg["repeatMode"]?.ToString() ?? "none",
            msg["volume"]?.ToObject<double>() ?? 1.0,
            customDevice,
            msg["shortcutEnabled"]?.ToObject<bool>() ?? false,
            msg["shortcutGesture"]?.ToString() ?? "");
    }

    private object SetSoundboardButtonMidi(JObject msg)
    {
        var row = msg["row"]?.ToObject<int>() ?? -1;
        var col = msg["col"]?.ToObject<int>() ?? -1;
        var mapping = msg["mapping"] as JObject;
        MidiMapping? result = null;
        if (mapping != null)
        {
            result = new MidiMapping
            {
                Channel = mapping["channel"]?.ToObject<int>() ?? 1,
                Note = mapping["note"]?.ToObject<int>() ?? 0,
                MessageType = mapping["messageType"]?.ToString() ?? "NoteOn",
                VelocityPressed = mapping["velocityPressed"]?.ToObject<int>() ?? 127,
                VelocityUnpressed = mapping["velocityUnpressed"]?.ToObject<int>() ?? 0
            };
        }
        return EnsureSoundboard().SetButtonMidi(row, col, result);
    }

    private async Task<object> ImportYoutubeToSoundboardAsync(JObject msg)
    {
        var row = msg["row"]?.ToObject<int>() ?? -1;
        var col = msg["col"]?.ToObject<int>() ?? -1;
        var url = msg["url"]?.ToString();
        if (string.IsNullOrWhiteSpace(url)) return new { error = "No URL" };

        try
        {
            SoundboardSendEvent("soundboardImportProgress", new { row, col, stage = "downloading", progress = 0 });
            var downloadPath = AppPaths.DownloadPath;
            var result = await _ytService.DownloadAndConvertVideoAsync(url, downloadPath).ConfigureAwait(false);
            if (string.IsNullOrEmpty(result) || !File.Exists(result))
                return new { error = "Download failed" };

            SoundboardSendEvent("soundboardImportProgress", new { row, col, stage = "importing", progress = 100 });
            var fileName = SoundboardEngine.CopyIntoSoundboardFolder(result);
            var duration = SoundboardEngine.ReadAudioDuration(
                Path.Combine(SoundboardConfiguration.GetSoundboardFolder(), fileName));
            SoundboardSendEvent("soundboardImportProgress", new { row, col, stage = "done", progress = 100 });
            return new { success = true, fileName, duration, name = Path.GetFileNameWithoutExtension(fileName) };
        }
        catch (Exception ex)
        {
            SoundboardSendEvent("soundboardImportProgress", new { row, col, stage = "error", progress = 0, message = ex.Message });
            return new { error = ex.Message };
        }
    }

    private Task<object> QueueSongAsync(string? videoId)
    {
        var ytid = NormalizeVideoId(videoId);
        if (string.IsNullOrEmpty(ytid)) return Task.FromResult<object>(new { error = "No videoId" });
        try
        {
            PostToUi(() => _ytForm.QueueSongById(ytid));
            return Task.FromResult<object>(new { success = true });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new { error = ex.Message });
        }
    }

    private Task<object> PlayNextAsync(string? videoId)
    {
        var ytid = NormalizeVideoId(videoId);
        if (string.IsNullOrEmpty(ytid)) return Task.FromResult<object>(new { error = "No videoId" });
        try
        {
            PostToUi(() => _ytForm.PlayNextById(ytid));
            return Task.FromResult<object>(new { success = true });
        }
        catch (Exception ex)
        {
            return Task.FromResult<object>(new { error = ex.Message });
        }
    }

    // ──────────────────────────────────────────────────
    //  Advanced audio: song analysis commands
    // ──────────────────────────────────────────────────

    /// <summary>Resolves a request to an audio file (library id, path, or current track).</summary>
    private (string Path, string Title, string Artist)? ResolveAnalysisTarget(JObject msg)
    {
        string? path = msg["songPath"]?.ToString() ?? msg["path"]?.ToString() ?? msg["filePath"]?.ToString();
        string title = msg["title"]?.ToString() ?? "";
        string artist = msg["artist"]?.ToString() ?? "";

        var songId = msg["songId"]?.ToString() ?? msg["id"]?.ToString();
        if (!string.IsNullOrWhiteSpace(songId))
        {
            var librarySong = _libraryService.Data.FindSong(songId);
            if (librarySong != null)
            {
                path = librarySong.FilePath;
                if (string.IsNullOrWhiteSpace(title)) title = librarySong.Title;
                if (string.IsNullOrWhiteSpace(artist)) artist = librarySong.Artist;
            }
        }

        // The API also exposes /api/v1/analysis/{key}; resolve that stable id
        // against the analysis cache when it is not a library song id.
        var analysisKey = msg["analysisKey"]?.ToString();
        if (string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(analysisKey))
        {
            var cached = _analysis.Cached.FirstOrDefault(a =>
                string.Equals(SongAnalysisService.KeyFor(a.SongPath), analysisKey, StringComparison.OrdinalIgnoreCase));
            if (cached != null)
            {
                path = cached.SongPath;
                if (string.IsNullOrWhiteSpace(title)) title = cached.Title;
                if (string.IsNullOrWhiteSpace(artist)) artist = cached.Artist;
            }
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            var current = _ytForm.Music.Queue.FirstOrDefault();
            if (current != null)
            {
                path = current.songPath;
                if (string.IsNullOrWhiteSpace(title)) title = current.Title;
                if (string.IsNullOrWhiteSpace(artist)) artist = current.Artist;
            }
        }

        if (string.IsNullOrWhiteSpace(path)) return null;
        path = AppPaths.ResolvePortablePath(path);
        return (path, title, artist);
    }

    private object? GetSongAnalysis(JObject msg)
    {
        var target = ResolveAnalysisTarget(msg);
        if (target == null) return null;
        // Stale algorithm versions are deliberately treated as missing so the
        // auto/library analyzer regenerates them.
        var analysis = _analysis.GetFresh(target.Value.Path);
        return analysis == null ? null : BuildAnalysisPayload(analysis);
    }

    /// <summary>Chapters for a song when a current cached analysis exists, for lyric pages.</summary>
    private IReadOnlyList<SongPart>? ChaptersForSong(Song? song)
    {
        try
        {
            if (song == null || string.IsNullOrWhiteSpace(song.songPath)) return null;
            var path = AppPaths.ResolvePortablePath(song.songPath);
            var analysis = _analysis.GetFresh(path);
            return analysis?.Parts is { Count: > 0 } parts ? parts : null;
        }
        catch { return null; }
    }

    private SongAnalysis? AnalysisForSong(Song? song)
    {
        try
        {
            if (song == null || string.IsNullOrWhiteSpace(song.songPath)) return null;
            return _analysis.GetFresh(AppPaths.ResolvePortablePath(song.songPath));
        }
        catch { return null; }
    }

    private object? BuildKaraokePayload(Song? song, IReadOnlyList<(TimeSpan Time, string Text)> syncedLines)
    {
        if (syncedLines.Count == 0) return null;
        var analysis = AnalysisForSong(song);
        double duration = analysis?.DurationSeconds ?? (song?.Duration.TotalSeconds ?? 0);

        // The analysis version/count is part of the key: when the background
        // analyzer finishes, the payload is rebuilt with the better timings.
        var cacheKey = song == null ? null :
            $"{song.songPath}|{song.Artist}|{song.Title}|{analysis?.AlgorithmVersion}|{analysis?.Timeline?.Count ?? 0}";
        if (cacheKey != null)
        {
            lock (_karaokePayloadCacheLock)
            {
                if (_karaokePayloadCache.TryGetValue(cacheKey, out var cached)) return cached;
            }
        }

        var karaoke = KaraokeLyrics.Build(syncedLines, analysis, duration);
        var payload = new
        {
            lines = karaoke.Lines.Select(line => new
            {
                time = line.Time,
                end = line.End,
                text = line.Text,
                words = line.Words.Select(word => new
                {
                    start = word.Start,
                    end = word.End,
                    text = word.Text
                }).ToList(),
                syllables = line.Syllables.Select(syllable => new
                {
                    start = syllable.Start,
                    end = syllable.End,
                    text = syllable.Text,
                    wordIndex = syllable.WordIndex
                }).ToList()
            }).ToList(),
            pauses = karaoke.Pauses.Select(pause => new
            {
                start = pause.Start,
                end = pause.End,
                duration = pause.Duration
            }).ToList()
        };

        if (cacheKey != null)
        {
            lock (_karaokePayloadCacheLock)
            {
                if (_karaokePayloadCache.Count > 48) _karaokePayloadCache.Clear();
                _karaokePayloadCache[cacheKey] = payload;
            }
        }
        return payload;
    }

    /// <summary>
    /// Feeds non-caption timed lyrics into chapter detection. YouTube captions are
    /// deliberately excluded: they are often auto-generated and their line breaks
    /// do not reflect the song structure.
    /// </summary>
    private void RegisterTimedLyrics(Song song, LyricsResult result)
    {
        try
        {
            if (!result.Found || !result.HasSynced || result.Provider == LyricsProvider.YouTubeCaptions)
                return;
            if (string.IsNullOrWhiteSpace(song.songPath)) return;

            var lines = result.ParseSyncedLines()
                .Where(l => !string.IsNullOrWhiteSpace(l.Text))
                .Select(l => new TimedLyricLine(l.Time.TotalSeconds, l.Text))
                .ToList();
            if (lines.Count < 4) return;

            var path = AppPaths.ResolvePortablePath(song.songPath);
            _analysis.SetTimedLyrics(path, lines);
            _ = Task.Run(() => _analysis.RefineWithLyrics(path, lines));
        }
        catch { }
    }

    /// <summary>
    /// Playback hook: when karaoke playback is enabled, generate (or reuse) the
    /// linked instrumental version before the track starts. The engine waits for
    /// this task, and progress is streamed to the player pill.
    /// </summary>
    private async Task<string?> PrepareKaraokePlaybackAsync(Song song, CancellationToken cancellationToken)
    {
        try
        {
            if (ConfigService.Instance.Current?.PlayKaraokeVersions != true) return null;
            if (song == null || string.IsNullOrWhiteSpace(song.songPath)) return null;

            var source = AppPaths.ResolvePortablePath(song.songPath);
            if (!File.Exists(source)) return null;

            var version = await _karaoke.EnsureAsync(
                source, song.Title, song.Artist, force: false, cancellationToken).ConfigureAwait(false);
            if (version != null) return version.KaraokePath;

            // If regeneration failed, an older linked karaoke file is still a
            // better fallback than silently playing the original vocal track.
            return _karaoke.Get(source)?.KaraokePath;
        }
        catch { return null; }
    }

    /// <summary>
    /// Pushes a cached analysis for the just-started track, or starts one in the
    /// background when the auto-analysis setting is on. Failures stay silent: a
    /// track that cannot be decoded simply has no chapters.
    /// </summary>
    private void SendOrStartSongAnalysis(Song current)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(current.songPath)) return;
            var path = AppPaths.ResolvePortablePath(current.songPath);
            if (!File.Exists(path))
            {
                MusicPlayerSendEvent("songAnalysisUnavailable", new { songPath = path });
                return;
            }

            var cached = _analysis.GetFresh(path);
            if (cached != null)
            {
                MusicPlayerSendEvent("songAnalysisUpdate", CamelCase(BuildAnalysisPayload(cached)));
                return;
            }

            if (ConfigService.Instance.Current?.AutoAnalyzeSongs != true) return;
            _ = Task.Run(async () =>
            {
                // One retry covers the common mobile case where the platform
                // decoder is briefly unavailable while the track is starting.
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        await _analysis.AnalyzeAsync(path, current.Title, current.Artist, force: attempt > 0)
                            .ConfigureAwait(false);
                        return;
                    }
                    catch
                    {
                        if (attempt == 0) await Task.Delay(1200).ConfigureAwait(false);
                    }
                }

                MusicPlayerSendEvent("songAnalysisUnavailable", new { songPath = path });
            });
        }
        catch { }
    }
}
