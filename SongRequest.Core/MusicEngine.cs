using System.Collections.ObjectModel;
using System.Linq;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// WPF-free player engine state.
///
/// Owns the play queue and the NAudio playback objects, extracted from the WPF
/// <c>MusicPlayer</c> window so the player's core can eventually run without WPF.
///
/// Playback uses the cross-platform OpenAL Soft output and the FFmpeg decoder;
/// NAudio.Core supplies only the portable sample graph.
/// </summary>
public sealed class MusicEngine : IDisposable
{
    public ObservableCollection<Song> Queue { get; } = new();

    // Playlist queue: songs from a playlist, consumed only after the main queue is empty.
    public ObservableCollection<Song> PlaylistQueue { get; } = new();

    // Autoplay suggestions: recommended tracks, consumed only when the queue and
    // the playlist queue are empty. Kept separate so user queues always win.
    public ObservableCollection<Song> AutoplayQueue { get; } = new();

    /// <summary>Whether an empty queue should continue with recommendations.</summary>
    public bool AutoplayEnabled { get; private set; }

    /// <summary>How many recommendations to keep ready ahead of playback.</summary>
    public int AutoplayLookahead { get; set; } = 5;

    /// <summary>
    /// Supplies recommended songs. The argument contains paths that must not be
    /// suggested (current queue, playlist queue and already queued autoplay items).
    /// </summary>
    public Func<IReadOnlyCollection<string>, IReadOnlyList<Song>>? AutoplayProvider { get; set; }

    // For overlapping crossfade we use MixingSampleProvider.
    public IAudioOutput Output { get; set; } = null!;
    public ThreadSafeMixingSampleProvider Mixer { get; set; } = null!;
    public IAudioSource CurrentReader { get; set; } = null!;
    public IAudioSource NextReader { get; set; } = null!;

    // VolumeSampleProvider wrappers so volume ramps don't touch the underlying reader.Volume.
    public VolumeSampleProvider CurrentVolProvider { get; set; } = null!;
    public VolumeSampleProvider NextVolProvider { get; set; } = null!;

    public float Volume { get; set; } = 0.9f;
    public float AnnouncementOutputFactor { get; set; } = 1f;

    /// <summary>
    /// Sleep-timer fade factor. Kept separate from the announcement ducking factor
    /// so a running sleep fade cannot be undone by announcement restore logic.
    /// </summary>
    public float SleepFadeFactor { get; private set; } = 1f;

    /// <summary>
    /// While a sleep timer is letting the last song finish, the engine must not
    /// crossfade into (or advance to) the next queue item.
    /// </summary>
    public bool SleepTimerHoldsPlayback { get; set; }

    /// <summary>The countdown/fade service owned by this engine.</summary>
    public SleepTimerService SleepTimer { get; }

    /// <summary>The live equalizer state/service used by this engine.</summary>
    public EqualizerService Equalizer { get; set; } = EqualizerService.Instance;

    /// <summary>Equalizer stage in the live pipeline (null when stopped).</summary>
    public EqualizerProcessor? EqualizerProcessor { get; private set; }

    public bool RepeatEnabled { get; set; }

    private const int MaxPlaybackHistory = 3;
    private readonly List<Song> _playbackHistory = new();
    private Song? _currentPlaybackSong;

    /// <summary>Current playing/loaded track, or the first queued track when idle.</summary>
    public Song? CurrentSong => _currentPlaybackSong ?? Queue.FirstOrDefault();

    /// <summary>
    /// True while a requested track is being prepared (decoder/path resolution).
    /// The UI treats this as "starting to play" so the first tap does not appear
    /// to be ignored before the audio output exists.
    /// </summary>
    public bool IsPreparingPlayback => _playPrepareCts != null || _playStartQueued;

    /// <summary>Playing, or about to play once preparation finishes.</summary>
    public bool IsPlayingOrPreparing => IsPlaying || IsPreparingPlayback;

    /// <summary>
    /// A track hand-off is in progress. Hosts should not publish a transient
    /// "stopped" state (and tear down a foreground service) between the old and
    /// new track.
    /// </summary>
    public bool IsTransitionInProgress =>
        IsCrossfading || System.Threading.Volatile.Read(ref _transitionBusy) != 0 ||
        IsPreparingPlayback || System.Threading.Volatile.Read(ref _startingPlayback) != 0;

    /// <summary>Current playback position (zero when no reader is open).</summary>
    public TimeSpan CurrentPosition
    {
        get
        {
            try { return CurrentReader?.CurrentTime ?? TimeSpan.Zero; }
            catch { return TimeSpan.Zero; }
        }
    }

    public bool CurrentIsPlaying => IsPlaying;

    /// <summary>
    /// Common mixer format. 48 kHz is the default because it matches most modern
    /// desktop and Android devices; keeping the graph at the device rate avoids
    /// the old 48 → 44.1 → 48 double resample for FLAC. Hosts can configure
    /// 44.1/48/96 kHz or Auto before playback starts.
    /// </summary>
    public WaveFormat Format { get; private set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    /// <summary>Applies a user/host sample-rate choice before playback starts.</summary>
    public void SetOutputSampleRate(int sampleRate)
    {
        if (sampleRate <= 0) return;
        sampleRate = Math.Clamp(sampleRate, 8000, 192000);
        if (IsPlaybackActive || IsPreparingPlayback || sampleRate == Format.SampleRate) return;
        Format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    private IAudioSource OpenPlaybackSource(string path)
        => AudioSourceFactory.IsStreamPath(path)
            ? AudioSourceFactory.OpenStream(path, Format.SampleRate, Format.Channels)
            : AudioSourceFactory.OpenForPlayback(path, Format.SampleRate, Format.Channels);

    /// <summary>Local files must exist; HTTP relay rows are always "present".</summary>
    private static bool IsPlayablePath(string? path)
        => !string.IsNullOrWhiteSpace(path) &&
           (AudioSourceFactory.IsStreamPath(path) || System.IO.File.Exists(path));

    /// <summary>Target loudness in LUFS used by volume normalization.</summary>
    public double TargetLoudness { get; set; } = -14.0;

    /// <summary>
    /// Provides the current configuration. Defaults to the app-wide singleton;
    /// overridable so tests can supply their own <see cref="Config"/>.
    /// </summary>
    public Func<Config?> ConfigAccessor { get; set; } = () => ConfigService.Instance.Current;

    /// <summary>Delay used by announcement fades and crossfades. Overridable so tests run instantly.</summary>
    public Func<int, System.Threading.Tasks.Task> Delay { get; set; } = ms => System.Threading.Tasks.Task.Delay(ms);

    /// <summary>Mutates and persists the configuration (overridable in tests).</summary>
    public Action<Action<Config>> ConfigUpdater { get; set; } = updater => ConfigService.Instance.Update(updater);

    /// <summary>Whether audio is currently playing / active, and whether the user may control volume.</summary>
    public bool IsPlaying => Output?.PlaybackState == PlaybackState.Playing;
    public bool IsPlaybackActive => Output != null && Output.PlaybackState != PlaybackState.Stopped;
    public bool CanControlVolume => ConfigAccessor()?.NormalizeVolume != true;
    public double VolumeValue => System.Math.Clamp((double)Volume, 0.0, 1.0);

    private bool LoudnessNormalizationEnabled
    {
        get
        {
            var cfg = ConfigAccessor();
            return cfg?.NormalizeVolume == true && cfg.NormalizationActive;
        }
    }

    // ──────────────────────────────────────────────────────────────
    //  Sample provider / loudness helpers (WPF-free)
    // ──────────────────────────────────────────────────────────────

    private readonly SemaphoreSlim _announcementVolumeGate = new SemaphoreSlim(1, 1);

    // While a bulk operation is running, per-item notifications are coalesced into one
    // update at the end (see BeginBulkUpdate). Adding a 500-song playlist used to fire
    // 500 full queue updates — each one serializing and resolving artwork for the whole
    // growing queue — which is what delayed playback by seconds on mobile.
    private int _bulkUpdateDepth;
    private bool _queueChangedDuringBatch;
    private bool _playlistQueueChangedDuringBatch;
    private bool _autoplayQueueChangedDuringBatch;

    public MusicEngine()
    {
        SleepTimer = new SleepTimerService(this);

        // Wait times depend on every song before them, so they are recomputed *before*
        // the UI is told about the change: this notification is what pushes the queue
        // to the music player window, and it used to fire before the newly added song
        // got its wait time (the item then showed a stale value until the next update).
        Queue.CollectionChanged += (_, _) =>
        {
            try
            {
                if (_bulkUpdateDepth > 0)
                {
                    _queueChangedDuringBatch = true;
                    return;
                }
                ComputeQueueTimings();
                QueueChanged?.Invoke(this, EventArgs.Empty);
                RefillAutoplayIfNeeded();
            }
            catch (Exception ex)
            {
                // Queue events can originate from background transitions; an
                // escaping exception there used to terminate the process.
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] queue change handler failed: {ex.Message}");
            }
        };
        PlaylistQueue.CollectionChanged += (_, _) =>
        {
            try
            {
                if (_bulkUpdateDepth > 0)
                {
                    _playlistQueueChangedDuringBatch = true;
                    return;
                }
                PlaylistQueueChanged?.Invoke(this, EventArgs.Empty);
                RefillAutoplayIfNeeded();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] playlist change handler failed: {ex.Message}");
            }
        };
        AutoplayQueue.CollectionChanged += (_, _) =>
        {
            try
            {
                if (_bulkUpdateDepth > 0)
                {
                    _autoplayQueueChangedDuringBatch = true;
                    return;
                }
                AutoplayQueueChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] autoplay change handler failed: {ex.Message}");
            }
        };
    }

    /// <summary>
    /// Coalesces queue notifications while many songs are added/removed. Dispose the
    /// result to send the single update (or one update per queue that actually changed).
    /// </summary>
    public IDisposable BeginBulkUpdate()
    {
        _bulkUpdateDepth++;
        return new BulkUpdateScope(this);
    }

    private sealed class BulkUpdateScope : IDisposable
    {
        private MusicEngine? _engine;

        public BulkUpdateScope(MusicEngine engine) => _engine = engine;

        public void Dispose()
        {
            var engine = _engine;
            if (engine == null) return;
            _engine = null;
            engine.EndBulkUpdate();
        }
    }

    private void EndBulkUpdate()
    {
        if (_bulkUpdateDepth == 0) return;
        if (--_bulkUpdateDepth > 0) return;

        bool queueChanged = _queueChangedDuringBatch;
        bool playlistChanged = _playlistQueueChangedDuringBatch;
        bool autoplayChanged = _autoplayQueueChangedDuringBatch;
        _queueChangedDuringBatch = false;
        _playlistQueueChangedDuringBatch = false;
        _autoplayQueueChangedDuringBatch = false;

        if (queueChanged && playlistChanged)
        {
            ComputeQueueTimings();
            QueuesChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            if (queueChanged)
            {
                ComputeQueueTimings();
                QueueChanged?.Invoke(this, EventArgs.Empty);
            }

            if (playlistChanged)
                PlaylistQueueChanged?.Invoke(this, EventArgs.Empty);
        }

        if (autoplayChanged)
            AutoplayQueueChanged?.Invoke(this, EventArgs.Empty);

        RefillAutoplayIfNeeded();
    }

    // ──────────────────────────────────────────────────────────────
    //  Queue mutation helpers (moved from the WPF window)
    // ──────────────────────────────────────────────────────────────

    public void ToggleRepeat() => RepeatEnabled = !RepeatEnabled;

    public void AddSong(Song s)
    {
        if (s == null) return;
        Queue.Add(s);   // CollectionChanged recomputes the wait times and notifies the UI
        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive)
            _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(s));
    }

    public void AddSongExternal(Song? s)
    {
        if (s == null) return;
        try
        {
            using var afr = AudioSourceFactory.Open(s.songPath);
            s.Duration = afr.TotalTime;
            s.length = TimeDisplay.Clock(s.Duration);
        }
        catch { }
        AddSong(s);
    }

    /// <summary>
    /// Appends a batch of songs with a single queue notification. Used by "play/queue
    /// playlist": calling <see cref="AddSong"/> per item made large playlists take
    /// seconds before playback could start.
    /// </summary>
    public void AddSongs(IEnumerable<Song> songs)
    {
        if (songs == null) return;

        var added = new List<Song>();
        using (BeginBulkUpdate())
        {
            foreach (var song in songs)
            {
                if (song == null) continue;
                Queue.Add(song);
                added.Add(song);
            }
        }

        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive)
        {
            // Warm the next few tracks only; StartPlayback calculates each track when
            // it actually starts, and calculating hundreds at once saturates the CPU.
            foreach (var song in added.Take(3))
                _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
        }
    }

    public void AddNextSongExternal(Song? s)
    {
        if (s == null) return;
        try
        {
            using var afr = AudioSourceFactory.Open(s.songPath);
            s.Duration = afr.TotalTime;
            s.length = TimeDisplay.Clock(s.Duration);
        }
        catch { }

        if (Queue.Count > 1) Queue.Insert(1, s); else Queue.Add(s);
        // CollectionChanged recomputes the wait times and notifies the UI.

        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive)
            _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(s));
    }

    /// <summary>
    /// Adds a batch of already-probed songs (for example files picked in a local
    /// import) with one queue notification. <paramref name="addNext"/> keeps the
    /// historical "insert at index 1" behaviour of <see cref="AddNextSongExternal"/>.
    /// </summary>
    public void AddPreparedSongs(IReadOnlyList<Song>? songs, bool addNext = false)
    {
        if (songs == null || songs.Count == 0) return;

        var added = new List<Song>(songs.Count);
        using (BeginBulkUpdate())
        {
            foreach (var song in songs)
            {
                if (song == null) continue;
                if (addNext)
                {
                    if (Queue.Count > 1) Queue.Insert(1, song);
                    else Queue.Add(song);
                }
                else Queue.Add(song);
                added.Add(song);
            }
        }

        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive)
        {
            foreach (var song in added.Take(3))
                _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
        }
    }

    /// <summary>Creates a Song from a local file (WPF-free: no platform thumbnail).</summary>
    public bool TryCreateSongFromFile(string filePath, out Song? song, out string errorMessage)
    {
        song = null;
        errorMessage = string.Empty;
        try
        {
            using var afr = AudioSourceFactory.Open(filePath);
            var duration = afr.TotalTime;

            string title = System.IO.Path.GetFileNameWithoutExtension(filePath);
            string artist = "Unknown";
            string? imageBase64 = null;

            try
            {
                using var tfile = global::TagLib.File.Create(filePath);
                if (!string.IsNullOrWhiteSpace(tfile.Tag.Title)) title = tfile.Tag.Title;
                if (tfile.Tag.Performers != null && tfile.Tag.Performers.Length > 0)
                {
                    var names = tfile.Tag.Performers
                        .SelectMany(ArtistNames.Split)
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .ToList();
                    artist = names.Count > 0 ? ArtistNames.Join(names) : "Unknown";
                }

                var pic = tfile.Tag.Pictures?.FirstOrDefault();
                if (pic?.Data?.Data != null && pic.Data.Data.Length > 0)
                    imageBase64 = "data:" + (pic.MimeType ?? "image/jpeg") + ";base64," + Convert.ToBase64String(pic.Data.Data);
            }
            catch { }

            song = new Song(title, artist, imageBase64, duration, filePath);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    // ──────────────────────────────────────────────────────────────
    //  Announcement ducking + remote integration
    // ──────────────────────────────────────────────────────────────

    public bool RemoteAnnouncementIsActive => RemoteAnnouncementActiveProvider?.Invoke() ?? false;

    public double CrossfadeNormalized => CrossfadeMax <= 0 ? 0 : System.Math.Clamp(CrossfadeSeconds / CrossfadeMax, 0.0, 1.0);

    public void AdjustVolume(double delta)
    {
        if (!CanControlVolume) return;
        Volume = (float)System.Math.Clamp(Volume + delta, 0.0, 1.0);
        if (CurrentVolProvider != null) CurrentVolProvider.Volume = Volume;
        RequestVolumeSliderUpdate?.Invoke(Volume);
    }

    public void SetVolumeFromMidi(double normalizedValue)
    {
        if (!CanControlVolume) return;
        Volume = (float)System.Math.Clamp(normalizedValue, 0.0, 1.0);
        if (CurrentVolProvider != null) CurrentVolProvider.Volume = Volume;
        RequestVolumeSliderUpdate?.Invoke(Volume);
    }

    /// <summary>Sets the sleep-timer fade (1 = full volume, 0 = silent) and applies it.</summary>
    public void SetSleepFadeFactor(float factor)
    {
        SleepFadeFactor = System.Math.Clamp(factor, 0f, 1f);
        ApplyOutputVolume();
    }

    /// <summary>Re-applies every master-volume factor (announcement ducking × sleep fade).</summary>
    public void ApplyOutputVolume()
    {
        var output = Output;
        if (output == null) return;
        try { output.Volume = System.Math.Clamp(AnnouncementOutputFactor * SleepFadeFactor, 0f, 1f); } catch { }
    }

    /// <summary>Remaining time of the current track (null when nothing is playing).</summary>
    public TimeSpan? CurrentTrackRemaining
    {
        get
        {
            var reader = CurrentReader;
            if (reader == null) return null;
            try
            {
                var remaining = reader.TotalTime - reader.CurrentTime;
                return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
            }
            catch { return null; }
        }
    }

    public void AdjustCrossfade(double delta)
    {
        CrossfadeSeconds = System.Math.Clamp(CrossfadeSeconds + delta, 0.0, CrossfadeMax);
        RequestCrossfadeSliderUpdate?.Invoke(CrossfadeSeconds);
    }

    public void SetCrossfadeFromMidi(double normalizedValue)
    {
        CrossfadeSeconds = System.Math.Clamp(normalizedValue, 0.0, 1.0) * CrossfadeMax;
        RequestCrossfadeSliderUpdate?.Invoke(CrossfadeSeconds);
    }

    /// <summary>Sets the crossfade (in seconds) and syncs the host slider.</summary>
    public void SetCrossfade(double seconds)
    {
        CrossfadeSeconds = System.Math.Clamp(seconds, 0.0, CrossfadeMax);
        RequestCrossfadeSliderUpdate?.Invoke(CrossfadeSeconds);
    }

    public double RemoteAnnouncementDimNormalized
    {
        get
        {
            double dimDb = ConfigAccessor()?.AnnouncementDimDb ?? 20.0;
            return System.Math.Clamp(dimDb / 50.0, 0.0, 1.0);
        }
    }

    public bool RemoteAnnouncementPushToTalkEnabled => ConfigAccessor()?.AnnouncementPushToTalk ?? true;

    public async System.Threading.Tasks.Task FadeAnnouncementDuckingAsync(double dimDb, int durationMs)
    {
        var targetFactor = (float)System.Math.Clamp(System.Math.Pow(10.0, -System.Math.Abs(dimDb) / 20.0), 0.01, 1.0);
        await FadeAnnouncementOutputToAsync(targetFactor, durationMs).ConfigureAwait(false);
    }

    public async System.Threading.Tasks.Task FadeAnnouncementRestoreAsync(int durationMs)
    {
        await FadeAnnouncementOutputToAsync(1f, durationMs).ConfigureAwait(false);
    }

    private async System.Threading.Tasks.Task FadeAnnouncementOutputToAsync(float targetFactor, int durationMs)
    {
        await _announcementVolumeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            float startFactor = AnnouncementOutputFactor;
            AnnouncementOutputFactor = targetFactor;

            var output = Output;
            if (output == null) return;

            int steps = System.Math.Max(10, durationMs / 20);
            int delay = System.Math.Max(10, durationMs / steps);
            for (int i = 1; i <= steps; i++)
            {
                float t = i / (float)steps;
                float eased = 1f - (1f - t) * (1f - t);
                float current = startFactor + (targetFactor - startFactor) * eased;
                try { output.Volume = System.Math.Clamp(current * SleepFadeFactor, 0f, 1f); } catch { break; }
                if (i < steps) await Delay(delay).ConfigureAwait(false);
            }

            try { output.Volume = System.Math.Clamp(targetFactor * SleepFadeFactor, 0f, 1f); } catch { }
        }
        finally
        {
            _announcementVolumeGate.Release();
        }
    }

    public async System.Threading.Tasks.Task RemoteAnnouncementActionAsync()
    {
        if (RemoteAnnouncementHandler != null) await RemoteAnnouncementHandler().ConfigureAwait(false);
    }

    public async System.Threading.Tasks.Task RemoteAnnouncementReleaseAsync()
    {
        if (RemoteAnnouncementReleaseHandler != null) await RemoteAnnouncementReleaseHandler().ConfigureAwait(false);
    }

    public void RemoteToggleAnnouncementPlaySound()
    {
        bool enabled = !(ConfigAccessor()?.AnnouncementPlaySound ?? true);
        ConfigUpdater(cfg => cfg.AnnouncementPlaySound = enabled);
        AnnouncementSettingsChanged?.Invoke();
    }

    public void RemoteToggleAnnouncementPushToTalk()
    {
        bool enabled = !(ConfigAccessor()?.AnnouncementPushToTalk ?? true);
        ConfigUpdater(cfg => cfg.AnnouncementPushToTalk = enabled);
        AnnouncementSettingsChanged?.Invoke();
    }

    public void RemoteAdjustAnnouncementDimDb(double delta)
    {
        double current = ConfigAccessor()?.AnnouncementDimDb ?? 20.0;
        double target = System.Math.Clamp(current + delta, 0.0, 50.0);
        ConfigUpdater(cfg => cfg.AnnouncementDimDb = target);
        AnnouncementSettingsChanged?.Invoke();
    }

    public void RemoteSetAnnouncementDimDbFromMidi(double normalizedValue)
    {
        double target = System.Math.Clamp(normalizedValue, 0.0, 1.0) * 50.0;
        ConfigUpdater(cfg => cfg.AnnouncementDimDb = target);
        AnnouncementSettingsChanged?.Invoke();
    }

    public ISampleProvider GetMixerInput(IAudioSource reader)
    {
        ISampleProvider sp = reader.ToSampleProvider();

        // Ensure stereo. The mixer only accepts its own channel count, so
        // multichannel sources (5.1 FLAC/AC3, quad) need an explicit downmix.
        if (sp.WaveFormat.Channels == 1 && Format.Channels == 2)
            sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2)
            sp = new StereoDownmixSampleProvider(sp);

        // Resample if needed
        if (sp.WaveFormat.SampleRate != Format.SampleRate)
            sp = new WdlResamplingSampleProvider(sp, Format.SampleRate);

        return sp;
    }

    public ISampleProvider GetSampleProviderCompatible(IAudioSource reader) => GetMixerInput(reader);

    /// <summary>
    /// Selects the output device (-1 = system default).
    ///
    /// <see cref="OutputDeviceNumber"/> alone is only read when an output is created, so
    /// when music is playing the running output is re-created on the new device. The
    /// sample reader is untouched, so playback continues from the same position (with
    /// the usual short gap a device switch causes).
    /// </summary>
    public void SetOutputDevice(int deviceNumber)
    {
        if (OutputDeviceNumber == deviceNumber) return;
        OutputDeviceNumber = deviceNumber;

        if (!IsPlaybackActive || Output == null) return;

        bool wasPlaying = IsPlaying;
        IAudioOutput? replacement = null;
        try
        {
            var old = Output;
            replacement = OutputFactory();
            replacement.DeviceNumber = deviceNumber;
            replacement.Volume = Math.Clamp(AnnouncementOutputFactor * SleepFadeFactor, 0f, 1f);
            replacement.Init(CapturingProvider ?? (ISampleProvider)Mixer);
            replacement.PlaybackStopped += Output_PlaybackStopped;

            // Only resume audio if the old output was actually playing. A paused
            // player must stay paused after a device switch.
            if (wasPlaying && !replacement.Play())
                throw new InvalidOperationException("The selected audio device could not start playback.");

            Output = replacement;
            replacement = null;

            // Detach first so the teardown of the old output cannot look like the end
            // of the track.
            try { old.PlaybackStopped -= Output_PlaybackStopped; } catch { }
            try { old.Stop(); } catch { }
            try { old.Dispose(); } catch { }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] output device switch failed: {ex.Message}");
            try { replacement?.Dispose(); } catch { }
            // Keep playing on whatever device still works.
        }
    }

    public async Task CalculateLoudnessForQueueAsync()
    {
        foreach (var song in Queue)
        {
            if (song.PerceivedLoudness < 0)
                await Task.Run(() => CalculateSongLoudness(song)).ConfigureAwait(false);
        }
    }

    public void CalculateSongLoudness(Song song)
    {
        try
        {
            // Live relay URLs have no finite length and must never be sampled as
            // if they were local files.
            if (AudioSourceFactory.IsStreamPath(song.songPath)) return;
            if (!IsPlayablePath(song.songPath)) return;

            using var reader = AudioSourceFactory.Open(song.songPath);
            float[] buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
            double sumSquares = 0;
            long totalSamples = 0;
            int samplesRead;

            // Sample throughout the file (every 10 seconds) to avoid reading everything.
            int sampleInterval = reader.WaveFormat.SampleRate * reader.WaveFormat.Channels * 10;

            while ((samplesRead = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < samplesRead; i++)
                    sumSquares += buffer[i] * buffer[i];
                totalSamples += samplesRead;

                if (reader.Position + sampleInterval < reader.Length)
                    reader.Position += sampleInterval;
            }

            if (totalSamples > 0)
            {
                double rms = Math.Sqrt(sumSquares / totalSamples);
                double lufs = 20 * Math.Log10(rms + 0.0000001) - 0.691;
                song.PerceivedLoudness = lufs;
                System.Diagnostics.Debug.WriteLine($"Calculated loudness for {song.Title}: {lufs:F1} LUFS");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to calculate loudness for {song.Title}: {ex.Message}");
            song.PerceivedLoudness = TargetLoudness;
        }
    }

    public float CalculateNormalizedVolume(Song song, float baseVolume)
    {
        var cfg = ConfigAccessor();
        // -1 is the "not calculated yet" sentinel; treat it like a missing value
        // instead of applying a huge gain while the background scan is running.
        var loudnessUnknown = song.PerceivedLoudness < -50 ||
                              System.Math.Abs(song.PerceivedLoudness + 1.0) < 0.0001;
        if (cfg == null || !cfg.NormalizeVolume || !cfg.NormalizationActive ||
            cfg.DefaultVolume < 0 || loudnessUnknown)
        {
            return baseVolume;
        }

        double loudnessDiff = TargetLoudness - song.PerceivedLoudness;
        float gainAdjustment = (float)Math.Pow(10, loudnessDiff / 20.0);
        float normalizedVolume = cfg.DefaultVolume * gainAdjustment;
        return Math.Clamp(normalizedVolume, 0.0f, 1.0f);
    }

    // Audio capture for Music Share / visualization.
    public CapturingSampleProvider? CapturingProvider { get; set; }

    public int CaptureChannels => CapturingProvider?.WaveFormat.Channels ?? 2;
    public int CaptureSampleRate => CapturingProvider?.WaveFormat.SampleRate ?? 44100;

    // ──────────────────────────────────────────────────────────────
    //  Playback pipeline (WPF-free; UI updates via hooks)
    // ──────────────────────────────────────────────────────────────

    public int OutputDeviceNumber { get; set; } = -1;

    /// <summary>Creates the audio output; tests replace it to avoid touching real devices.</summary>
    public Func<IAudioOutput> OutputFactory { get; set; } = AudioOutputFactory.Create;

    /// <summary>
    /// Optional host hook that can return an alternate playback file (for example a
    /// generated karaoke version). It may take as long as needed; the player waits
    /// for it so a karaoke version is ready before the song starts.
    /// </summary>
    public Func<Song, CancellationToken, Task<string?>>? PreparePlaybackPathAsync { get; set; }

    private int _playRequestVersion;
    private CancellationTokenSource? _playPrepareCts;
    private bool _playStartQueued;
    private int _playbackEpoch;

    private readonly object _prefetchGate = new();
    private readonly List<(Song Song, IAudioSource Reader)> _prefetchedReaders = new();
    private int _prefetchBusy;

    /// <summary>
    /// How many upcoming tracks to decode ahead. ListenTogether raises this to
    /// two while a lobby is active; ordinary playback keeps the historical one.
    /// </summary>
    public int PrefetchAhead
    {
        get => _prefetchAhead;
        set => _prefetchAhead = Math.Clamp(value, 1, 4);
    }
    private int _prefetchAhead = 1;

    public double CrossfadeSeconds { get; set; } = 4;
    public double CrossfadeMax { get; set; } = 10;
    public bool IsUserSeeking { get; set; }
    public bool IsUserAdjustingVolume { get; set; }
    public bool IsCrossfading { get; private set; }

    /// <summary>Marshals work onto the UI thread (set by the WPF host).</summary>
    public Action<Action>? InvokeOnUi;

    /// <summary>Runs an action on the host UI thread when one is available.</summary>
    private void RunOnUiThread(Action action)
    {
        var marshal = InvokeOnUi;
        if (marshal == null) action();
        else marshal(action);
    }

    // UI hooks (set by the WPF host).
    public Action<Song?>? NowPlayingChanged;
    public Action<bool>? PlayStateChanged;
    public Action<float>? RequestVolumeSliderUpdate;
    public Action<double>? RequestCrossfadeSliderUpdate;
    public Action<double, TimeSpan, TimeSpan>? PositionChanged;
    public Action? QueueEmptied;

    // Events (subscribed by hosts/services so the engine is not tied to the WPF window).
    public event EventHandler<NowPlayingEventArgs>? NowPlayingTick;

    private readonly object _captureSync = new();
    private EventHandler<float[]>? _audioSamplesCaptured;
    private CapturingSampleProvider? _captureForwarderProvider;

    /// <summary>
    /// Post-EQ audio tap for visualization, Music Share and similar consumers.
    /// The capture copy is only enabled while at least one handler is attached.
    /// </summary>
    public event EventHandler<float[]>? AudioSamplesCaptured
    {
        add
        {
            lock (_captureSync)
            {
                _audioSamplesCaptured += value;
                AttachCaptureForwarderLocked();
            }
        }
        remove
        {
            lock (_captureSync)
            {
                _audioSamplesCaptured -= value;
                if (_audioSamplesCaptured == null)
                    DetachCaptureForwarderLocked();
            }
        }
    }

    private void OnProviderSamplesCaptured(object? sender, float[] samples)
        => _audioSamplesCaptured?.Invoke(this, samples);

    private void AttachCaptureForwarderLocked()
    {
        var provider = CapturingProvider;
        if (provider == null || _audioSamplesCaptured == null) return;
        if (ReferenceEquals(_captureForwarderProvider, provider)) return;

        DetachCaptureForwarderLocked();
        provider.SamplesCaptured += OnProviderSamplesCaptured;
        _captureForwarderProvider = provider;
    }

    private void DetachCaptureForwarderLocked()
    {
        var provider = _captureForwarderProvider;
        if (provider == null) return;
        _captureForwarderProvider = null;
        try { provider.SamplesCaptured -= OnProviderSamplesCaptured; } catch { }
    }

    public event EventHandler? QueueChanged;
    public event EventHandler? PlaylistQueueChanged;
    public event EventHandler? AutoplayQueueChanged;
    public event EventHandler? HistoryChanged;

    /// <summary>
    /// Raised once by a bulk update that changed both queues (instead of one event
    /// per collection). Subscribers that render both queues get a single update.
    /// </summary>
    public event EventHandler? QueuesChanged;

    // Announcement / share / visualization integration hooks (set by the host).
    public Func<System.Threading.Tasks.Task>? RemoteAnnouncementHandler { get; set; }
    public Func<System.Threading.Tasks.Task>? RemoteAnnouncementReleaseHandler { get; set; }
    public Func<bool>? RemoteAnnouncementActiveProvider { get; set; }
    public Action? AnnouncementSettingsChanged { get; set; }
    public Action? OpenMusicShareHandler { get; set; }
    public Action? OpenVisualizationHandler { get; set; }
    public Action? AnnouncementOpenHandler { get; set; }

    /// <summary>How often the playback tick runs (drives the progress bar and track changes).</summary>
    public int TickIntervalMs { get; set; } = 100;

    /// <summary>
    /// Whether the engine drives its own playback tick while playing. On by default;
    /// tests can turn it off and call <see cref="ProcessTick"/> themselves.
    /// </summary>
    public bool AutoTick { get; set; } = true;

    private System.Threading.Timer? _tickTimer;
    private int _tickTimerRunning;
    private int _tickRunning;
    private int _startingPlayback;
    private long _lastTickPositionTicks;
    private DateTime _lastProgressUtc = DateTime.UtcNow;
    private DateTime _transitionStartedUtc;
    private int _recoveryBusy;

    /// <summary>Position/time of the last tick, for the stale-playback watchdog.</summary>
    private void NotePlaybackProgress(TimeSpan position, bool ended)
    {
        long ticks = position.Ticks;
        long last = System.Threading.Interlocked.Read(ref _lastTickPositionTicks);

        // A position that moved backwards means the reader was replaced (track
        // hand-off) or the user seeked, not that the decoder stalled. Rebase the
        // watchdog: otherwise the crossfade's new track is measured against the
        // outgoing track's much larger position and the 6 s guard restarts it
        // mid-song.
        if (ended || ticks < last || ticks > last + TimeSpan.TicksPerSecond / 20)
        {
            System.Threading.Interlocked.Exchange(ref _lastTickPositionTicks, ticks);
            _lastProgressUtc = DateTime.UtcNow;
        }
    }

    private bool IsPlaybackStalled()
        => DateTime.UtcNow - _lastProgressUtc > TimeSpan.FromSeconds(6);

    /// <summary>
    /// Starts the periodic tick that reports the position and notices the end of a
    /// track. The audio pipeline cannot signal EOF itself (the crossfade mixer pads
    /// with silence), so without this nothing would advance to the next song.
    /// </summary>
    private void EnsureTickTimer()
    {
        if (!AutoTick) return;
        if (System.Threading.Interlocked.CompareExchange(ref _tickTimerRunning, 1, 0) != 0) return;

        _tickTimer = new System.Threading.Timer(_ =>
        {
            // A throwing timer callback would kill the process.
            try { ProcessTick(); } catch { }
        }, null, TickIntervalMs, TickIntervalMs);
    }

    private void StopTickTimer()
    {
        var timer = System.Threading.Interlocked.Exchange(ref _tickTimer, null);
        if (timer != null)
        {
            try { timer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite); } catch { }
            try { timer.Dispose(); } catch { }
        }

        System.Threading.Volatile.Write(ref _tickTimerRunning, 0);
    }

    public void SetVolume(float volume)
    {
        Volume = Math.Clamp(volume, 0f, 1f);
        if (CurrentVolProvider != null) CurrentVolProvider.Volume = Volume;
    }

    private readonly object _seekSync = new();
    private CancellationTokenSource? _seekCts;

    /// <summary>
    /// Moves the reader to <paramref name="target"/>. Decoders whose seek can block
    /// (FFmpeg process restart/drain) run on a worker with the previous pending
    /// seek cancelled; lightweight sources keep the synchronous path.
    /// </summary>
    private void SeekReader(IAudioSource reader, TimeSpan target)
    {
        if (reader is not IBackgroundSeekAudioSource)
        {
            reader.CurrentTime = target;
            return;
        }

        CancellationTokenSource cts;
        lock (_seekSync)
        {
            try { _seekCts?.Cancel(); } catch { }
            try { _seekCts?.Dispose(); } catch { }
            cts = new CancellationTokenSource();
            _seekCts = cts;
        }

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                if (!cts.IsCancellationRequested) reader.CurrentTime = target;
            }
            catch { }
            finally
            {
                lock (_seekSync)
                {
                    if (ReferenceEquals(_seekCts, cts))
                    {
                        _seekCts = null;
                        cts.Dispose();
                    }
                }
            }
        });
    }

    private void CancelPendingSeek()
    {
        lock (_seekSync)
        {
            try { _seekCts?.Cancel(); } catch { }
            try { _seekCts?.Dispose(); } catch { }
            _seekCts = null;
        }
    }

    public void Seek(double normalizedPosition)
    {
        var reader = CurrentReader;
        if (reader == null) return;
        double clamped = Math.Clamp(normalizedPosition, 0.0, 1.0);
        SeekReader(reader, TimeSpan.FromSeconds(clamped * reader.TotalTime.TotalSeconds));
        ComputeQueueTimings();
    }

    private int _transitionBusy;

    private bool BeginTransition()
    {
        if (System.Threading.Interlocked.CompareExchange(ref _transitionBusy, 1, 0) != 0) return false;
        _transitionStartedUtc = DateTime.UtcNow;
        return true;
    }

    private void EndTransition()
    {
        _transitionStartedUtc = default;
        System.Threading.Volatile.Write(ref _transitionBusy, 0);
    }

    /// <summary>
    /// A transition that never completes (hung decoder, lost UI continuation in an
    /// older build, blocked file system) must not disable every later auto-advance.
    /// </summary>
    private void RecoverStuckTransitionIfNeeded()
    {
        if (System.Threading.Volatile.Read(ref _transitionBusy) == 0) return;
        var started = _transitionStartedUtc;
        if (started == default || DateTime.UtcNow - started < TimeSpan.FromSeconds(10)) return;

        IsCrossfading = false;
        EndTransition();
        try { System.Diagnostics.Debug.WriteLine("[MusicEngine] forced a stuck transition to end"); } catch { }
    }

    /// <summary>
    /// Opens the next track while the current one is still playing. Automatic
    /// transitions then do not pay the decoder start-up cost at the end of the
    /// track (the main cause of the 0-crossfade/auto-advance gap).
    /// </summary>
    private Song? _lastPrefetchCandidate;
    private DateTime _lastPrefetchAttemptUtc = DateTime.MinValue;

    private void PrefetchNextIfNeeded()
    {
        // This runs on the 10 Hz tick. Check the immediate next track first and
        // avoid re-walking the queue / touching the filesystem when it is already
        // prefetched or was checked a moment ago.
        Song? nextCandidate = null;
        if (Queue.Count > 1) nextCandidate = Queue[1];
        else if (HasAutoplayNext && AutoplayQueue.Count > 0) nextCandidate = AutoplayQueue[0];
        if (nextCandidate == null) return;

        lock (_prefetchGate)
        {
            for (int i = 0; i < _prefetchedReaders.Count; i++)
                if (SameSong(_prefetchedReaders[i].Song, nextCandidate)) return;
        }

        var now = DateTime.UtcNow;
        if (SameSong(_lastPrefetchCandidate, nextCandidate) &&
            now - _lastPrefetchAttemptUtc < TimeSpan.FromMilliseconds(500))
            return;
        _lastPrefetchCandidate = nextCandidate;
        _lastPrefetchAttemptUtc = now;

        var plan = BuildPrefetchPlan();
        if (plan.Count == 0) return;

        lock (_prefetchGate)
        {
            for (int index = _prefetchedReaders.Count - 1; index >= 0; index--)
            {
                var entry = _prefetchedReaders[index];
                bool wanted = false;
                for (int p = 0; p < plan.Count; p++)
                    if (SameSong(plan[p], entry.Song)) { wanted = true; break; }
                if (wanted) continue;
                _prefetchedReaders.RemoveAt(index);
                DisposeReaderInBackground(entry.Reader);
            }
            if (_prefetchBusy != 0) return;
            bool allPrefetched = true;
            for (int p = 0; p < plan.Count; p++)
            {
                bool found = false;
                for (int e = 0; e < _prefetchedReaders.Count; e++)
                    if (SameSong(_prefetchedReaders[e].Song, plan[p])) { found = true; break; }
                if (!found) { allPrefetched = false; break; }
            }
            if (allPrefetched) return;
            _prefetchBusy = 1;
        }

        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var opened = new List<(Song Song, IAudioSource Reader)>();
            try
            {
                foreach (var song in plan)
                {
                    lock (_prefetchGate)
                    {
                        if (_prefetchedReaders.Any(entry => SameSong(entry.Song, song)))
                            continue;
                    }
                    var path = await ResolvePlaybackPathAsync(song, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (!IsPlayablePath(path)) continue;
                    var reader = OpenPlaybackSource(path);
                    // Start the decoder process/thread on the worker so an
                    // automatic transition does not pay decoder start-up latency.
                    try
                    {
                        if (reader is IPreloadableAudioSource preload) preload.Prime();
                        else reader.ToSampleProvider();
                    }
                    catch { }
                    opened.Add((song, reader));
                }

                RunOnUiThread(() =>
                {
                    try
                    {
                        bool stale = epoch != System.Threading.Volatile.Read(ref _playbackEpoch) ||
                                     IsCrossfading;
                        var currentPlan = BuildPrefetchPlan();
                        lock (_prefetchGate)
                        {
                            foreach (var entry in opened)
                            {
                                bool wanted = !stale && currentPlan.Any(song => SameSong(song, entry.Song));
                                bool duplicate = _prefetchedReaders.Any(existing =>
                                    SameSong(existing.Song, entry.Song));
                                if (!wanted || duplicate || _prefetchedReaders.Count >= PrefetchAhead)
                                {
                                    DisposeReaderInBackground(entry.Reader);
                                    continue;
                                }
                                _prefetchedReaders.Add(entry);
                            }
                        }
                    }
                    finally
                    {
                        lock (_prefetchGate) _prefetchBusy = 0;
                    }
                    // The next playback tick retries prefetching if anything was
                    // stale/missing. Do not recursively re-enter here: a long
                    // crossfade with a slow probe used to spin up an endless
                    // chain of decode/probe tasks.
                });
            }
            catch
            {
                foreach (var entry in opened)
                {
                    DisposeReaderInBackground(entry.Reader);
                }
                lock (_prefetchGate) _prefetchBusy = 0;
            }
        });
    }

    private List<Song> BuildPrefetchPlan()
    {
        var plan = new List<Song>(PrefetchAhead);
        for (int i = 1; i < Queue.Count && plan.Count < PrefetchAhead; i++)
        {
            var song = Queue[i];
            if (IsPlayablePath(song.songPath)) plan.Add(song);
        }
        if (plan.Count < PrefetchAhead && HasAutoplayNext && AutoplayQueue.Count > 0)
        {
            var autoplay = AutoplayQueue[0];
            if (IsPlayablePath(autoplay.songPath)) plan.Add(autoplay);
        }
        return plan;
    }

    private IAudioSource? TakePrefetched(Song song)
    {
        lock (_prefetchGate)
        {
            int index = _prefetchedReaders.FindIndex(entry => SameSong(entry.Song, song));
            if (index < 0) return null;
            var reader = _prefetchedReaders[index].Reader;
            _prefetchedReaders.RemoveAt(index);
            return reader;
        }
    }

    /// <summary>
    /// Disposes a decoder/source off the playback transition path. A slow decoder
    /// teardown (killing an FFmpeg process, draining its pipes) or a source stuck
    /// in Read() must never block the tick/UI thread that is handing off tracks.
    /// </summary>
    private static void DisposeReaderInBackground(IAudioSource? reader)
    {
        if (reader == null) return;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { reader.Dispose(); } catch { }
        });
    }

    private void ClearPrefetched()
    {
        var readers = new List<IAudioSource>();
        lock (_prefetchGate)
        {
            readers.AddRange(_prefetchedReaders.Select(entry => entry.Reader));
            _prefetchedReaders.Clear();
        }
        foreach (var reader in readers)
            DisposeReaderInBackground(reader);
    }

    public void StartPlayback(IAudioSource reader)
        => StartPlayback(reader, null, autoPlay: true, fromHistory: false);

    /// <summary>
    /// Builds the playback pipeline. <paramref name="startPosition"/> restores a
    /// saved session; <paramref name="autoPlay"/> false keeps the track paused at
    /// that position so reopening the app never starts audio unexpectedly.
    /// <paramref name="currentSongOverride"/> lets a transition start the next
    /// track before the ObservableCollection head has been updated, so playback
    /// never depends on a UI-thread callback.
    /// </summary>
    public void StartPlayback(
        IAudioSource reader,
        TimeSpan? startPosition,
        bool autoPlay,
        bool fromHistory,
        Song? currentSongOverride = null)
    {
        System.Threading.Interlocked.Exchange(ref _startingPlayback, 1);
        try { StartPlaybackCore(reader, startPosition, autoPlay, fromHistory, currentSongOverride); }
        finally { System.Threading.Interlocked.Exchange(ref _startingPlayback, 0); }
    }

    private void StartPlaybackCore(
        IAudioSource reader,
        TimeSpan? startPosition,
        bool autoPlay,
        bool fromHistory,
        Song? currentSongOverride)
    {
        var nextSong = currentSongOverride ?? (Queue.Count > 0 ? Queue[0] : null);
        if (!fromHistory && _currentPlaybackSong != null && nextSong != null &&
            !SameSong(_currentPlaybackSong, nextSong))
            PushHistory(_currentPlaybackSong);

        StopPlayback();
        IsCrossfading = false;

        Mixer = new ThreadSafeMixingSampleProvider(Format) { ReadFully = true };
        CurrentReader = reader;
        if (startPosition is { } position && position > TimeSpan.Zero)
        {
            try
            {
                var total = reader.TotalTime;
                CurrentReader.CurrentTime = position > total ? total : position;
            }
            catch { }
        }

        float targetVolume = Volume;
        if (nextSong != null)
        {
            if (LoudnessNormalizationEnabled && nextSong.PerceivedLoudness < 0)
            {
                var song = nextSong;
                System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
            }

            targetVolume = CalculateNormalizedVolume(nextSong, Volume);
            RequestVolumeSliderUpdate?.Invoke(targetVolume);
        }

        var sp = GetSampleProviderCompatible(reader);
        CurrentVolProvider = new VolumeSampleProvider(sp) { Volume = targetVolume };
        Mixer.AddMixerInput(CurrentVolProvider);

        if (CapturingProvider == null)
        {
            // The equalizer sits before the capture tap so visualization, recording
            // and Music Share all see exactly what leaves the speakers.
            lock (_captureSync)
            {
                if (CapturingProvider == null)
                {
                    EqualizerProcessor = new EqualizerProcessor(Mixer, Equalizer);
                    CapturingProvider = new CapturingSampleProvider(EqualizerProcessor);
                    AttachCaptureForwarderLocked();
                }
            }
        }

        var output = OutputFactory();
        Output = output;
        if (OutputDeviceNumber >= 0)
        {
            try { Output.DeviceNumber = OutputDeviceNumber; } catch { }
        }

        try
        {
            Output.Init(CapturingProvider);
            Output.Volume = System.Math.Clamp(AnnouncementOutputFactor * SleepFadeFactor, 0f, 1f);
            Output.PlaybackStopped += Output_PlaybackStopped;
            if (autoPlay && !Output.Play())
                throw new InvalidOperationException("The audio output did not start playback.");
        }
        catch
        {
            try { output.PlaybackStopped -= Output_PlaybackStopped; } catch { }
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
            if (ReferenceEquals(Output, output)) Output = null!;
            throw;
        }

        _currentPlaybackSong = nextSong;
        _lastTickPositionTicks = 0;
        _lastProgressUtc = DateTime.UtcNow;
        if (autoPlay) EnsureTickTimer();
        ComputeQueueTimings();
        PlayStateChanged?.Invoke(autoPlay);
        NowPlayingChanged?.Invoke(nextSong);

        if (nextSong != null && CurrentReader != null)
            NowPlayingTick?.Invoke(this, new NowPlayingEventArgs
            {
                Current = nextSong,
                CurrentTime = CurrentReader.CurrentTime,
                TotalTime = CurrentReader.TotalTime
            });
    }

    public void PlaySong(Song s) => PlaySong(s, fromHistory: false);

    private void PlaySong(Song s, bool fromHistory, int skipped = 0)
    {
        if (s == null)
        {
            PlayStateChanged?.Invoke(IsPlaying);
            return;
        }

        if (!IsPlayablePath(s.songPath))
        {
            // A stale library/playlist/artist row must not kill the current audio
            // or silently look like a dead button. Drop the row and, when idle,
            // continue with the next playable item.
            bool removed = RemoveSongFromQueue(s);
            if (removed && _bulkUpdateDepth == 0) QueueChanged?.Invoke(this, EventArgs.Empty);

            if (!IsPlaybackActive)
            {
                var next = Queue.FirstOrDefault(candidate => IsPlayablePath(candidate.songPath));
                if (next != null && skipped < 100)
                {
                    PlaySong(next, fromHistory, skipped + 1);
                    return;
                }

                if (PlaylistQueue.Count > 0 && skipped < 100 && AdvanceFromPlaylistQueue())
                    return;

                StopPlayback();
                QueueEmptied?.Invoke();
            }
            else
            {
                PlayStateChanged?.Invoke(IsPlaying);
            }
            return;
        }

        int request = System.Threading.Interlocked.Increment(ref _playRequestVersion);
        var cts = new CancellationTokenSource();
        var previous = System.Threading.Interlocked.Exchange(ref _playPrepareCts, cts);
        try { previous?.Cancel(); previous?.Dispose(); } catch { }

        // The button must answer the first tap: report the pending start now and
        // reset it if preparation fails or the user cancels with another tap.
        PlayStateChanged?.Invoke(true);
        // Path resolution, probing and decoder priming can take hundreds of
        // milliseconds; keep them off the caller's (UI) thread.
        _ = System.Threading.Tasks.Task.Run(() => PlaySongPreparedAsync(s, request, cts, fromHistory));
    }

    /// <summary>Cancels a pending start (the play button pressed while preparing).</summary>
    public void CancelPendingPlayback()
    {
        bool wasPreparing = IsPreparingPlayback;
        System.Threading.Interlocked.Increment(ref _playRequestVersion);
        _playStartQueued = false;
        var cts = System.Threading.Interlocked.Exchange(ref _playPrepareCts, null);
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
        if (wasPreparing) PlayStateChanged?.Invoke(false);
    }

    private async Task PlaySongPreparedAsync(Song song, int request, CancellationTokenSource cts, bool fromHistory)
    {
        try
        {
            var path = await ResolvePlaybackPathAsync(song, cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            if (request != System.Threading.Volatile.Read(ref _playRequestVersion)) return;
            if (!IsPlayablePath(path))
            {
                bool removed = RemoveSongFromQueue(song);
                if (removed && _bulkUpdateDepth == 0) QueueChanged?.Invoke(this, EventArgs.Empty);

                if (!IsPlaybackActive)
                {
                    var next = Queue.FirstOrDefault(candidate => IsPlayablePath(candidate.songPath));
                    if (next != null)
                    {
                        PlaySong(next, fromHistory);
                        return;
                    }

                    StopPlayback();
                    QueueEmptied?.Invoke();
                }
                return;
            }

            var reader = OpenPlaybackSource(path);
            if (request != System.Threading.Volatile.Read(ref _playRequestVersion))
            {
                DisposeReaderInBackground(reader);
                return;
            }

            _playStartQueued = true;
            if (request != System.Threading.Volatile.Read(ref _playRequestVersion))
            {
                _playStartQueued = false;
                DisposeReaderInBackground(reader);
                return;
            }
            _playStartQueued = false;
            try
            {
                // Starting audio must not wait for a UI callback. Notifications
                // raised by StartPlayback are marshalled by the hosts themselves.
                StartPlayback(reader, null, autoPlay: true, fromHistory: fromHistory);
            }
            catch
            {
                DisposeReaderInBackground(reader);
                try { StopPlayback(); } catch { }
                PlayStateChanged?.Invoke(false);
            }
        }
        catch (OperationCanceledException)
        {
            _playStartQueued = false;
            if (request == System.Threading.Volatile.Read(ref _playRequestVersion))
                StopPlayback();
        }
        catch
        {
            _playStartQueued = false;
            if (request == System.Threading.Volatile.Read(ref _playRequestVersion))
            {
                // A failed new track must not stop audio that is already playing.
                if (!IsPlaybackActive)
                {
                    try { StopPlayback(); } catch { }
                    QueueEmptied?.Invoke();
                }
                else
                {
                    PlayStateChanged?.Invoke(IsPlaying);
                }
            }
        }
        finally
        {
            System.Threading.Interlocked.CompareExchange(ref _playPrepareCts, null, cts);
            try { cts.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Restores a saved session: opens the current track at the saved position but
    /// leaves it paused. Failures are swallowed so a broken session can never
    /// prevent the app from starting.
    /// </summary>
    public async Task<bool> RestoreCurrentSongAsync(Song song, TimeSpan position, bool autoPlay = false)
    {
        if (song == null || !IsPlayablePath(song.songPath))
            return false;

        try
        {
            return await System.Threading.Tasks.Task.Run(async () =>
            {
                var path = await ResolvePlaybackPathAsync(song, CancellationToken.None).ConfigureAwait(false);
                if (!IsPlayablePath(path)) return false;
                var reader = OpenPlaybackSource(path);
                try
                {
                    StartPlayback(reader, position, autoPlay, fromHistory: true);
                }
                catch
                {
                    DisposeReaderInBackground(reader);
                    throw;
                }
                return true;
            }).ConfigureAwait(false);
        }
        catch
        {
            try { StopPlayback(); } catch { }
            return false;
        }
    }

    private async Task<string> ResolvePlaybackPathAsync(Song song, CancellationToken token)
    {
        string path = song.songPath;
        var prepare = PreparePlaybackPathAsync;
        if (prepare == null) return path;

        try
        {
            var prepared = await prepare(song, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(prepared)) path = prepared;
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return path;
    }

    public void TogglePlayPause()
    {
        // A pending start counts as "playing" for the button: the next tap
        // cancels it instead of queueing a second decoder start. If an older
        // track is still audible, leave it paused (not silently replaced later).
        if (IsPreparingPlayback)
        {
            CancelPendingPlayback();
            if (Output?.PlaybackState == PlaybackState.Playing)
            {
                Output.Pause();
                PlayStateChanged?.Invoke(false);
            }
            return;
        }

        if (Output == null)
        {
            var next = Queue.FirstOrDefault() ?? _currentPlaybackSong;
            if (next == null)
            {
                if (AutoplayEnabled) RequestAutoplayStart();
                return;
            }
            if (!Queue.Any(s => SameSong(s, next)))
                Queue.Add(next);
            PlaySong(next);
            return;
        }

        if (Output.PlaybackState == PlaybackState.Playing)
        {
            Output.Pause();
            PlayStateChanged?.Invoke(false);
        }
        else
        {
            if (Output.Play())
            {
                EnsureTickTimer();
                _lastProgressUtc = DateTime.UtcNow;
                PlayStateChanged?.Invoke(true);
            }
            else
            {
                PlayStateChanged?.Invoke(false);
            }
        }
    }

    public void Next()
    {
        // A queued PlaySong must not start later and override this explicit skip.
        if (IsPreparingPlayback) CancelPendingPlayback();

        if (Queue.Count <= 1)
        {
            if (AdvanceFromPlaylistQueue()) return;
            if (HasAutoplayNext)
            {
                _ = BeginCrossfadeToAutoplay(Math.Min(CrossfadeSeconds,
                    CurrentTrackRemaining?.TotalSeconds ?? CrossfadeSeconds));
                return;
            }
            if (Queue.Count == 1) Queue.RemoveAt(0);
            StopPlayback();
            QueueEmptied?.Invoke();
            return;
        }

        // Pressing Next while stopped/idle should start the next row, not call the
        // crossfade path that requires a current reader and silently does nothing.
        if (Output == null || CurrentReader == null)
        {
            Queue.RemoveAt(0);
            PlaySong(Queue[0]);
            return;
        }

        var nextSong = Queue[1];
        _ = BeginCrossfadeToNext(nextSong, Math.Min(CrossfadeSeconds, CurrentTrackRemaining?.TotalSeconds ?? CrossfadeSeconds));
    }

    public void Previous()
    {
        if (IsPreparingPlayback) CancelPendingPlayback();

        // Standard player behavior: more than three seconds in, Previous restarts
        // the current track. Near the beginning it goes back through the bounded
        // playback history (up to three songs).
        if (CurrentReader != null && CurrentReader.CurrentTime > TimeSpan.FromSeconds(3))
        {
            SeekReader(CurrentReader, TimeSpan.Zero);
            ComputeQueueTimings();
            return;
        }

        if (_playbackHistory.Count > 0)
        {
            var previous = _playbackHistory[^1];
            _playbackHistory.RemoveAt(_playbackHistory.Count - 1);
            if (Queue.Count > 0)
                Queue[0] = previous;
            else
                Queue.Add(previous);
            HistoryChanged?.Invoke(this, EventArgs.Empty);
            PlaySong(previous, fromHistory: true);
            return;
        }

        if (CurrentReader != null) SeekReader(CurrentReader, TimeSpan.Zero);
        if (CurrentReader == null && Queue.Count > 0)
            PlaySong(Queue[0]);
        ComputeQueueTimings();
    }

    /// <summary>The last up to three tracks that finished/were replaced, oldest first.</summary>
    public IReadOnlyList<Song> GetPlaybackHistory() => _playbackHistory.Select(CloneSong).ToList();

    /// <summary>Restores previous-track history from a saved session.</summary>
    public void RestorePlaybackHistory(IEnumerable<Song>? songs)
    {
        _playbackHistory.Clear();
        if (songs != null)
        {
            foreach (var song in songs)
            {
                if (song == null || string.IsNullOrWhiteSpace(song.songPath)) continue;
                if (_playbackHistory.Any(s => SameSong(s, song))) continue;
                _playbackHistory.Add(CloneSong(song));
                if (_playbackHistory.Count >= MaxPlaybackHistory) break;
            }
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private void PushHistory(Song? song)
    {
        if (song == null || string.IsNullOrWhiteSpace(song.songPath)) return;
        if (_playbackHistory.Count > 0 && SameSong(_playbackHistory[^1], song)) return;

        _playbackHistory.Add(CloneSong(song));
        while (_playbackHistory.Count > MaxPlaybackHistory)
            _playbackHistory.RemoveAt(0);
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool SameSong(Song? a, Song? b)
        => a != null && b != null &&
           string.Equals(a.songPath, b.songPath, StringComparison.OrdinalIgnoreCase);

    private static Song CloneSong(Song song) => new(song.Title, song.Artist, null, song.Duration, song.songPath)
    {
        PerceivedLoudness = song.PerceivedLoudness,
        AutoplayReason = song.AutoplayReason,
    };

    public void Stop()
    {
        CancelPendingPlayback();
        StopPlayback();
        QueueEmptied?.Invoke();
    }

    /// <summary>Stops playback and releases the timer/semaphore owned by the engine.</summary>
    public void Dispose()
    {
        try { CancelPendingPlayback(); } catch { }
        try { StopPlayback(); } catch { }
        try { _announcementVolumeGate.Dispose(); } catch { }
    }

    public void StopPlayback()
    {
        System.Threading.Interlocked.Increment(ref _playbackEpoch);
        CancelPendingSeek();
        IsCrossfading = false;
        _playStartQueued = false;
        _lastTickPositionTicks = 0;
        _lastProgressUtc = DateTime.UtcNow;
        EndTransition();
        ClearPrefetched();

        var output = Output;
        if (output != null)
        {
            try { output.PlaybackStopped -= Output_PlaybackStopped; } catch { }
            Output = null!;
        }

        // Stop the decoder first: an output thread blocked in Read() can otherwise
        // hold its device lock while Stop()/Dispose() waits for it on the UI thread.
        if (CurrentReader != null)
        {
            DisposeReaderInBackground(CurrentReader);
            CurrentReader = null!;
        }
        if (NextReader != null)
        {
            DisposeReaderInBackground(NextReader);
            NextReader = null!;
        }

        if (output != null)
        {
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
        }

        CurrentVolProvider = null!;
        NextVolProvider = null!;
        Mixer = null!;
        EqualizerProcessor = null;
        lock (_captureSync)
        {
            DetachCaptureForwarderLocked();
            CapturingProvider = null;
        }

        StopTickTimer();
        PlayStateChanged?.Invoke(false);
        NowPlayingTick?.Invoke(this, new NowPlayingEventArgs());
    }

    private void Output_PlaybackStopped(object? sender, EventArgs e)
    {
        // Ignore a queued event from an output that has already been replaced or
        // disposed; otherwise it can stop/advance a newer track.
        if (sender is IAudioOutput source && !ReferenceEquals(source, Output)) return;
        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);

        void Handle()
        {
            try
            {
                if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;

                // The sleep timer is letting this track finish: never advance/repeat
                // into another queue item when the output stops naturally.
                if (SleepTimerHoldsPlayback)
                {
                    StopPlayback();
                    QueueEmptied?.Invoke();
                    return;
                }

                if (RepeatEnabled && Queue.Count > 0)
                {
                    _ = RestartCurrentAsync();
                }
                else if (!IsCrossfading && Queue.Count > 1)
                {
                    _ = AdvanceToNextImmediate();
                }
                else if (PlaylistQueue.Count > 0)
                {
                    AdvanceFromPlaylistQueue();
                }
                else if (HasAutoplayNext)
                {
                    PlayAutoplayImmediate();
                }
                else
                {
                    // Nothing left to play.
                    StopPlayback();
                    QueueEmptied?.Invoke();
                }
            }
            catch (Exception ex)
            {
                // This can run on a thread-pool/OpenAL thread; an escaping exception
                // would terminate the process.
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] playback-stopped handler failed: {ex.Message}");
                try { StopPlayback(); } catch { }
            }
        }

        if (InvokeOnUi != null)
        {
            try { InvokeOnUi(Handle); } catch { Handle(); }
        }
        else Handle();
    }

    private async Task RestartCurrentAsync()
    {
        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);
        try
        {
            // Never run decoder work synchronously on the caller (tick/UI) thread.
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
            var song = _currentPlaybackSong ?? (Queue.Count > 0 ? Queue[0] : null);
            if (song == null) return;
            var path = await ResolvePlaybackPathAsync(song, CancellationToken.None).ConfigureAwait(false);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
            if (!IsPlayablePath(path)) { StopPlayback(); QueueEmptied?.Invoke(); return; }
            var reader = OpenPlaybackSource(path);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
            {
                DisposeReaderInBackground(reader);
                return;
            }
            StartPlayback(reader, null, autoPlay: true, fromHistory: true, currentSongOverride: song);
        }
        catch { StopPlayback(); QueueEmptied?.Invoke(); }
    }

    /// <summary>Called ~10×/s by the host while playback is active. Drives position/tick/crossfade.</summary>
    public void ProcessTick()
    {
        // A slow tick must not overlap the next timer callback: Metadata/TagLib/
        // artwork work can take longer than 100 ms and the collection/readers are
        // not designed for two concurrent transitions.
        if (System.Threading.Interlocked.CompareExchange(ref _tickRunning, 1, 0) != 0) return;
        try { ProcessTickCore(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[MusicEngine] tick failed: {ex.Message}"); }
        finally { System.Threading.Volatile.Write(ref _tickRunning, 0); }
    }

    private void ProcessTickCore()
    {
        var reader = CurrentReader;
        if (reader == null || IsUserSeeking) return;

        TimeSpan totalTime;
        try { totalTime = reader.TotalTime; } catch { return; }

        TimeSpan currentTime;
        try { currentTime = reader.CurrentTime; } catch { return; }

        bool ended = false;
        try { ended = reader.IsEndOfStream; } catch { }

        var rawRemaining = totalTime > currentTime ? totalTime - currentTime : TimeSpan.Zero;
        var remainingTime = ended ? TimeSpan.Zero : rawRemaining;

        if (totalTime.TotalSeconds > 0)
        {
            double normalized = Math.Clamp(currentTime.TotalSeconds / totalTime.TotalSeconds, 0.0, 1.0);
            PositionChanged?.Invoke(normalized, currentTime, remainingTime);
        }
        else
        {
            PositionChanged?.Invoke(0, currentTime, TimeSpan.Zero);
        }

        // A paused player must not reach the end and auto-advance behind the
        // user's back; keep the progress tick alive but skip transitions.
        if (Output?.PlaybackState != PlaybackState.Playing)
        {
            RaiseNowPlayingTick();
            return;
        }

        RecoverStuckTransitionIfNeeded();

        // A transition that is still preparing the next decoder must not be
        // scheduled twice by the next 100 ms tick.
        if (IsPreparingPlayback)
        {
            RaiseNowPlayingTick();
            return;
        }
        if (System.Threading.Volatile.Read(ref _transitionBusy) != 0)
        {
            RaiseNowPlayingTick();
            return;
        }

        NotePlaybackProgress(currentTime, ended);

        // A decoder/render stall used to leave the UI on "playing" with silence
        // forever. Restart the current track (or move on) once the safety net
        // decides the output is no longer making progress.
        if (!IsCrossfading && IsPlaybackStalled())
        {
            _ = RecoverStalledPlaybackAsync();
            RaiseNowPlayingTick();
            return;
        }

        // A sleep timer that is letting the last song finish must not crossfade
        // into the next queue item. Stop at the real end; the service fades the
        // final seconds before this point.
        if (SleepTimerHoldsPlayback)
        {
            if (ended || (totalTime.TotalSeconds > 0 && remainingTime.TotalSeconds <= 0.15))
            {
                StopPlayback();
                QueueEmptied?.Invoke();
                return;
            }

            // The timer is waiting for this track to finish. Keep publishing
            // position/play state so the player UI stays live during the wait
            // instead of appearing frozen until the fade completes.
            RaiseNowPlayingTick();
            return;
        }

        // Fill the next queue slot from the playlist *before* the crossfade check.
        // Previously the last queue song hit the "Queue.Count == 1" branch and was
        // replaced only after it had ended, so the playlist song could never
        // crossfade in.
        if (!IsCrossfading && Queue.Count == 1 && PlaylistQueue.Count > 0)
            RefillQueueFromPlaylist();

        // Pre-open the next track so an automatic transition (especially a 0 s
        // crossfade) does not wait for the decoder at the end of the song.
        if (!IsCrossfading && (Queue.Count > 1 || HasAutoplayNext))
            PrefetchNextIfNeeded();

        // Recommendations are prepared ahead of time, never song by song.
        if (!IsCrossfading && Queue.Count <= 2 && PlaylistQueue.Count == 0)
            RefillAutoplayIfNeeded();

        double cross = System.Math.Max(0, CrossfadeSeconds);
        double remaining = remainingTime.TotalSeconds;
        bool timeCanTransition = totalTime.TotalSeconds > 0;

        // Transition checks run on every tick (10 Hz). Throttling them to 4 Hz
        // made short crossfades start late and 0-second fades unreliable.
        if (!IsCrossfading && Queue.Count > 1)
        {
            if (!ended && cross > 0.02 && timeCanTransition &&
                remaining <= cross + 0.10 && remaining > 0.02)
            {
                if (RepeatEnabled) { _ = RestartCurrentAsync(); return; }
                else _ = BeginCrossfadeToNext(Queue[1], Math.Min(cross, remaining));
            }
            else if (ended || (timeCanTransition && remaining <= 0.15))
            {
                if (RepeatEnabled) { _ = RestartCurrentAsync(); return; }
                else _ = AdvanceToNextImmediate();
            }
        }
        else if (!IsCrossfading && HasAutoplayNext)
        {
            if (!ended && cross > 0.02 && timeCanTransition &&
                remaining <= cross + 0.10 && remaining > 0.02)
            {
                if (RepeatEnabled) { _ = RestartCurrentAsync(); return; }
                _ = BeginCrossfadeToAutoplay(Math.Min(cross, remaining));
            }
            else if (ended || (timeCanTransition && remaining <= 0.15))
            {
                if (RepeatEnabled) { _ = RestartCurrentAsync(); return; }
                PlayAutoplayImmediate();
            }
        }
        else if (Queue.Count == 1 && (ended || (timeCanTransition && remaining <= 0.15)))
        {
            if (RepeatEnabled) { _ = RestartCurrentAsync(); return; }
            if (PlaylistQueue.Count > 0) { AdvanceFromPlaylistQueue(); return; }
            StopPlayback();
            QueueEmptied?.Invoke();
        }
        else if (Queue.Count == 0 && (ended || (timeCanTransition && remaining <= 0.15)))
        {
            StopPlayback();
            QueueEmptied?.Invoke();
        }

        // Position/lyrics updates run at the full tick rate (10 Hz). They used to
        // be throttled to 4 Hz here, which made line changes and the desktop lyric
        // scroll feel a beat late even though the karaoke wipe interpolates.
        RaiseNowPlayingTick();
    }

    /// <summary>
    /// Last-resort recovery for an output that reports Playing while the decoder
    /// position no longer moves (Android write failure, lost device, stalled
    /// decoder). Reopens the current track at the frozen position; if that fails,
    /// advances or stops instead of waiting forever.
    /// </summary>
    private async System.Threading.Tasks.Task RecoverStalledPlaybackAsync()
    {
        if (System.Threading.Interlocked.CompareExchange(ref _recoveryBusy, 1, 0) != 0) return;
        try
        {
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            _lastProgressUtc = DateTime.UtcNow;
            var song = _currentPlaybackSong ?? (Queue.Count > 0 ? Queue[0] : null);
            if (song == null)
            {
                StopPlayback();
                QueueEmptied?.Invoke();
                return;
            }

            var position = CurrentPosition;
            int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);
            var path = await ResolvePlaybackPathAsync(song, CancellationToken.None).ConfigureAwait(false);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
            var reader = OpenPlaybackSource(path);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
            {
                DisposeReaderInBackground(reader);
                return;
            }

            StartPlayback(reader, position, autoPlay: true, fromHistory: true, currentSongOverride: song);
            System.Diagnostics.Debug.WriteLine("[MusicEngine] recovered a stalled playback");
        }
        catch
        {
            try
            {
                if (Queue.Count > 1) Next();
                else { StopPlayback(); QueueEmptied?.Invoke(); }
            }
            catch
            {
                try { StopPlayback(); } catch { }
                try { QueueEmptied?.Invoke(); } catch { }
            }
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _recoveryBusy, 0);
        }
    }

    private void RaiseNowPlayingTick()
    {
        // Prefer the track the audio graph is actually playing. During the brief
        // window before the queue head is updated, Queue[0] is still the outgoing
        // song; using it would publish new-track position with the old title.
        var current = _currentPlaybackSong ?? (Queue.Count > 0 ? Queue[0] : null);
        if (current == null || CurrentReader == null) return;
        try
        {
            NowPlayingTick?.Invoke(this, new NowPlayingEventArgs
            {
                Current = current,
                CurrentTime = CurrentReader.CurrentTime,
                TotalTime = CurrentReader.TotalTime
            });
        }
        catch { }
    }

    private async System.Threading.Tasks.Task BeginCrossfadeToNext(Song nextSong, double fadeSeconds)
    {
        if (IsCrossfading || !BeginTransition()) return;
        IsCrossfading = true;
        var outgoing = Queue.Count > 0 ? Queue[0] : null;
        try
        {
            // Keep the hand-off off the UI/tick thread; the mixer update itself
            // is lock-free and never waits for the audio feed thread.
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            if (!await CrossfadeToSong(nextSong, fadeSeconds).ConfigureAwait(false)) return;

            // Queue bookkeeping is engine state, not UI state. Updating it here
            // (instead of awaiting a UI callback) keeps audio advancing when the
            // host window is hidden, blocked or being torn down.
            try
            {
                using (BeginBulkUpdate())
                {
                    int index = outgoing == null ? -1 : IndexOfSong(outgoing);
                    if (index >= 0) Queue.RemoveAt(index);
                    RefillQueueFromPlaylist();
                }

                QueueChanged?.Invoke(this, EventArgs.Empty);
                RefillAutoplayIfNeeded();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] crossfade queue update failed: {ex.Message}");
            }
        }
        catch { }
        finally
        {
            IsCrossfading = false;
            EndTransition();
        }
    }

    private int IndexOfSong(Song song)
    {
        for (int i = 0; i < Queue.Count; i++)
            if (SameSong(Queue[i], song)) return i;
        return -1;
    }

    private bool RemoveSongFromQueue(Song song)
    {
        try
        {
            int index = IndexOfSong(song);
            if (index < 0) return false;
            Queue.RemoveAt(index);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the next reader and ramps the two tracks. The caller owns the queue
    /// mutation because a normal next track and an autoplay suggestion are
    /// represented differently.
    /// </summary>
    private async System.Threading.Tasks.Task<bool> CrossfadeToSong(Song nextSong, double fadeSeconds = -1)
    {
        if (CurrentReader == null) return false;
        if (!IsPlayablePath(nextSong.songPath)) return false;
        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);

        // Loudness analysis is slow (seconds). It must never delay the fade: start
        // it in the background and use the base volume for this transition. The
        // next transition/poll uses the cached value.
        if (LoudnessNormalizationEnabled && nextSong.PerceivedLoudness < 0)
            _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(nextSong));

        float targetNextVolume = CalculateNormalizedVolume(nextSong, Volume);

        var prefetched = TakePrefetched(nextSong);
        NextReader = prefetched ?? OpenPlaybackSource(
            await ResolvePlaybackPathAsync(nextSong, CancellationToken.None).ConfigureAwait(false));
        if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
        {
            DisposeReaderInBackground(NextReader);
            NextReader = null!;
            return false;
        }
        var nextSp = GetSampleProviderCompatible(NextReader);
        NextVolProvider = new VolumeSampleProvider(nextSp) { Volume = 0f };

        if (Mixer == null)
        {
            DisposeReaderInBackground(NextReader);
            NextReader = null!;
            NextVolProvider = null!;
            return false;
        }

        try
        {
            Mixer.AddMixerInput(NextVolProvider);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] could not add the next track to the mixer: {ex.Message}");
            DisposeReaderInBackground(NextReader);
            NextReader = null!;
            NextVolProvider = null!;
            return false;
        }

        double cross = Math.Clamp(fadeSeconds >= 0 ? fadeSeconds : CrossfadeSeconds, 0, CrossfadeMax);
        float currentStartVolume = CurrentVolProvider?.Volume ?? Volume;

        if (cross > 0.02)
        {
            // 20 ms steps: short crossfades (0.2-1 s) actually finish in the time
            // the user set instead of being stretched by a fixed 40-step loop.
            int steps = Math.Clamp((int)Math.Round(cross * 1000 / 20.0), 2, 100);
            int delay = Math.Max(1, (int)Math.Round(cross * 1000 / steps));
            int halfStep = steps / 2;
            bool metadataUpdated = false;

            for (int i = 0; i < steps; i++)
            {
                float t = (i + 1f) / steps;
                // Equal-power curves avoid the audible level dip a linear
                // crossfade produces when two unrelated tracks overlap.
                float angle = t * (MathF.PI / 2f);
                float nextGain = MathF.Sin(angle);
                float currentGain = MathF.Cos(angle);
                try { NextVolProvider.Volume = targetNextVolume * nextGain; } catch { }
                try { if (CurrentVolProvider != null) CurrentVolProvider.Volume = currentStartVolume * currentGain; } catch { }

                if (!metadataUpdated && i >= halfStep)
                {
                    metadataUpdated = true;
                    try { NowPlayingChanged?.Invoke(nextSong); } catch { }
                }

                await Delay(delay).ConfigureAwait(false);
            }
        }
        else
        {
            // True gapless switch: no overlap, no artificial minimum fade.
            try { NextVolProvider.Volume = targetNextVolume; } catch { }
            try { if (CurrentVolProvider != null) CurrentVolProvider.Volume = 0f; } catch { }
        }

        try { RequestVolumeSliderUpdate?.Invoke(targetNextVolume); } catch { }

        if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
        {
            try { Mixer?.RemoveMixerInput(NextVolProvider); } catch { }
            DisposeReaderInBackground(NextReader);
            NextReader = null!;
            NextVolProvider = null!;
            return false;
        }

        // Volume is the user's master level; the per-track normalized gain lives
        // on CurrentVolProvider. Copying the track target into Volume used to
        // overwrite the user's setting and broke later normalization math.

        var oldProvider = CurrentVolProvider;
        var oldReader = CurrentReader;

        CurrentReader = NextReader;
        CurrentVolProvider = NextVolProvider;
        NextReader = null!;
        NextVolProvider = null!;

        // Rebase the stall watchdog onto the new track. The tick skips progress
        // checks while the crossfade runs, and the incoming track's position is
        // far behind the outgoing track's. Without this the 6 s watchdog used to
        // treat the new track as stalled a few seconds after the hand-off and
        // restart it (audible cutout, Android notification blink).
        try
        {
            System.Threading.Interlocked.Exchange(ref _lastTickPositionTicks, CurrentReader.CurrentTime.Ticks);
            _lastProgressUtc = DateTime.UtcNow;
        }
        catch { }

        if (Mixer != null && oldProvider != null)
        {
            // Do not build a replacement mixer here: the output/capture tap still
            // wraps the old one, so the new mixer would never reach the speakers.
            // The old provider is already at zero gain; if it cannot be removed the
            // next StartPlayback rebuilds the pipeline cleanly.
            try { Mixer.RemoveMixerInput(oldProvider); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[MusicEngine] could not remove the old mixer input: {ex.Message}"); }
        }

        if (oldReader != null)
        {
            DisposeReaderInBackground(oldReader);
        }

        // Next/Previous can run while paused; report the actual output state rather
        // than claiming playback started when it did not.
        try { PlayStateChanged?.Invoke(Output?.PlaybackState == PlaybackState.Playing); } catch { }

        // The crossfade path bypasses StartPlayback, so record the outgoing track
        // in the previous-track history here.
        if (!SameSong(_currentPlaybackSong, nextSong))
            PushHistory(_currentPlaybackSong);
        _currentPlaybackSong = nextSong;

        if (cross <= 0.02)
            NowPlayingChanged?.Invoke(nextSong);

        return true;
    }

    private async System.Threading.Tasks.Task AdvanceToNextImmediate()
    {
        if (Queue.Count <= 1)
        {
            StopPlayback();
            QueueEmptied?.Invoke();
            return;
        }
        if (!BeginTransition()) return;

        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);
        var outgoing = Queue.Count > 0 ? Queue[0] : null;
        IAudioSource? reader = null;
        Song? started = null;

        try
        {
            // ProcessTick invokes the immediate advance synchronously when a
            // prefetched source is ready. Yield first so a blocked decoder/open
            // can never stall the playback tick or the UI thread that called Next.
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;

            // Skip unreadable rows instead of wedging the whole queue on one bad
            // file. This runs off the UI thread, so a slow decoder cannot block it.
            while (Queue.Count > 1)
            {
                var nextSong = Queue[1];
                try
                {
                    if (!IsPlayablePath(nextSong.songPath))
                        throw new System.IO.FileNotFoundException("Track file is missing.", nextSong.songPath);

                    if (LoudnessNormalizationEnabled && nextSong.PerceivedLoudness < 0)
                    {
                        var song = nextSong;
                        _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
                    }

                    // A 0-crossfade advance with a healthy running output can swap
                    // the mixer input in place instead of tearing down and rebuilding
                    // the audio output/device/thread for every track.
                    if (Output?.PlaybackState == PlaybackState.Playing &&
                        Mixer != null && CurrentReader != null && CurrentVolProvider != null)
                    {
                        if (await CrossfadeToSong(nextSong, 0).ConfigureAwait(false))
                        {
                            started = nextSong;
                            break;
                        }
                        if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
                    }

                    reader = TakePrefetched(nextSong);
                    if (reader == null)
                    {
                        var nextPath = await ResolvePlaybackPathAsync(nextSong, CancellationToken.None).ConfigureAwait(false);
                        if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
                        reader = OpenPlaybackSource(nextPath);
                    }

                    if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
                    {
                        DisposeReaderInBackground(reader);
                        reader = null;
                        return;
                    }

                    var toStart = reader;
                    reader = null;
                    StartPlayback(toStart, null, autoPlay: true, fromHistory: false, currentSongOverride: nextSong);
                    started = nextSong;
                    break;
                }
                catch (Exception ex)
                {
                    DisposeReaderInBackground(reader);
                    reader = null;
                    System.Diagnostics.Debug.WriteLine($"[MusicEngine] skipping unplayable track '{nextSong.songPath}': {ex.Message}");

                    // Remove the failed next row so the next tick does not retry it
                    // forever. The current row stays until a replacement starts.
                    try
                    {
                        if (Queue.Count > 1 && SameSong(Queue[1], nextSong))
                            Queue.RemoveAt(1);
                    }
                    catch { }
                }
            }

            if (started == null)
            {
                StopPlayback();
                try
                {
                    if (outgoing != null)
                    {
                        int index = IndexOfSong(outgoing);
                        if (index >= 0) Queue.RemoveAt(index);
                    }
                }
                catch { }
                QueueEmptied?.Invoke();
                return;
            }

            // StartPlayback already published the new now-playing track. Update the
            // queue bookkeeping without awaiting any UI callback.
            try
            {
                using (BeginBulkUpdate())
                {
                    if (outgoing != null)
                    {
                        int index = IndexOfSong(outgoing);
                        if (index >= 0) Queue.RemoveAt(index);
                    }
                    RefillQueueFromPlaylist();
                }

                QueueChanged?.Invoke(this, EventArgs.Empty);
                RefillAutoplayIfNeeded();
                if (Queue.Count > 0) NowPlayingChanged?.Invoke(Queue[0]);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] advance queue update failed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            DisposeReaderInBackground(reader);
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] immediate advance failed: {ex.Message}");
            try { StopPlayback(); } catch { }
        }
        finally
        {
            EndTransition();
        }
    }

    public bool AdvanceFromPlaylistQueue()
    {
        if (PlaylistQueue.Count == 0) return false;

        // Batch the two queue moves plus the two playlist removals into one update,
        // and start playback before the (potentially large) queue payload is built.
        using (BeginBulkUpdate())
        {
            var song = PlaylistQueue[0];
            PlaylistQueue.RemoveAt(0);
            if (Queue.Count > 0) Queue.RemoveAt(0);
            Queue.Add(song);
            if (PlaylistQueue.Count > 0)
            {
                var next = PlaylistQueue[0];
                PlaylistQueue.RemoveAt(0);
                Queue.Add(next);
            }
            ComputeQueueTimings();
            PlaySong(song);
        }
        return true;
    }

    // ──────────────────────────────────────────────────────────────
    //  Autoplay (recommendations)
    // ──────────────────────────────────────────────────────────────

    private int _autoplayRefillBusy;
    private int _autoplayGeneration;
    private bool _autoplayStartPending;
    private DateTime _autoplayRetryAfterUtc = DateTime.MinValue;

    /// <summary>
    /// The play button was pressed with an empty queue and autoplay enabled: asks
    /// for suggestions now and starts the first one when the batch arrives.
    /// </summary>
    public void RequestAutoplayStart()
    {
        if (!AutoplayEnabled || AutoplayProvider == null) return;
        _autoplayRetryAfterUtc = DateTime.MinValue;
        if (!IsPlaybackActive && Queue.Count == 0 && AutoplayQueue.Count > 0)
        {
            _autoplayStartPending = false;
            PlayAutoplayImmediate();
            return;
        }
        _autoplayStartPending = true;
        RefillAutoplayIfNeeded();
    }

    public void SetAutoplayEnabled(bool enabled)
    {
        if (AutoplayEnabled == enabled)
        {
            if (!enabled)
            {
                _autoplayStartPending = false;
                ClearAutoplayQueue();
            }
            else RefillAutoplayIfNeeded();
            return;
        }

        AutoplayEnabled = enabled;
        _autoplayGeneration++;
        _autoplayRetryAfterUtc = DateTime.MinValue;

        if (!enabled)
        {
            _autoplayStartPending = false;
            ClearAutoplayQueue();
            return;
        }

        RefillAutoplayIfNeeded();
    }

    /// <summary>Clears suggestions; the currently playing track is untouched.</summary>
    public void ClearAutoplayQueue()
    {
        _autoplayGeneration++;
        if (AutoplayQueue.Count == 0) return;
        using (BeginBulkUpdate()) AutoplayQueue.Clear();
    }

    public void RemoveAutoplayItem(int index)
    {
        if (index < 0 || index >= AutoplayQueue.Count) return;
        AutoplayQueue.RemoveAt(index);
        RefillAutoplayIfNeeded();
    }

    public void MoveAutoplayItem(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= AutoplayQueue.Count) return;
        if (toIndex < 0 || toIndex >= AutoplayQueue.Count) return;
        if (fromIndex == toIndex) return;
        AutoplayQueue.Move(fromIndex, toIndex);
    }

    /// <summary>Moves a suggestion into the queue so it plays next.</summary>
    public void QueueAutoplayItem(int index)
    {
        if (index < 0 || index >= AutoplayQueue.Count) return;
        var song = AutoplayQueue[index];
        AutoplayQueue.RemoveAt(index);
        if (Queue.Count > 2) Queue.Insert(1, song);
        else Queue.Add(song);
        RefillAutoplayIfNeeded();
    }

    /// <summary>Plays a suggestion immediately (interrupting the current track).</summary>
    public void PlayAutoplayItem(int index)
    {
        if (index < 0 || index >= AutoplayQueue.Count) return;
        var song = AutoplayQueue[index];
        AutoplayQueue.RemoveAt(index);

        if (!IsPlaybackActive)
        {
            ClearQueue(keepCurrent: false);
            Queue.Add(song);
            PlaySong(song);
            return;
        }

        Queue.Insert(1, song);
        Next();
    }

    /// <summary>
    /// Keeps a few recommendations ready while the user queue is (almost) empty.
    /// Playlist and explicit queue items always take priority: nothing is fetched
    /// while either still has tracks.
    /// </summary>
    public void RefillAutoplayIfNeeded()
    {
        if (!AutoplayEnabled || AutoplayProvider == null) return;
        if (DateTime.UtcNow < _autoplayRetryAfterUtc) return;
        if (PlaylistQueue.Count > 0 || Queue.Count > 2) return;
        if (AutoplayQueue.Count >= AutoplayLookahead) return;
        if (System.Threading.Interlocked.CompareExchange(ref _autoplayRefillBusy, 1, 0) != 0) return;

        int generation = System.Threading.Volatile.Read(ref _autoplayGeneration);
        var exclusions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Exclude(Song? song)
        {
            if (song != null && !string.IsNullOrEmpty(song.songPath)) exclusions.Add(song.songPath);
        }

        try
        {
            foreach (var song in Queue) Exclude(song);
            foreach (var song in PlaylistQueue) Exclude(song);
            foreach (var song in AutoplayQueue) Exclude(song);
            Exclude(_currentPlaybackSong);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] autoplay exclusion snapshot failed: {ex.Message}");
            System.Threading.Interlocked.Exchange(ref _autoplayRefillBusy, 0);
            return;
        }

        var provider = AutoplayProvider;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            IReadOnlyList<Song> suggestions;
            try { suggestions = provider(exclusions) ?? Array.Empty<Song>(); }
            catch { suggestions = Array.Empty<Song>(); }

            RunOnUiThread(() =>
            {
                try
                {
                    if (generation != System.Threading.Volatile.Read(ref _autoplayGeneration) ||
                        !AutoplayEnabled ||
                        PlaylistQueue.Count > 0 ||
                        Queue.Count > 2)
                        return;

                    using (BeginBulkUpdate())
                    {
                        int before = AutoplayQueue.Count;
                        foreach (var song in suggestions)
                        {
                            if (song == null || string.IsNullOrEmpty(song.songPath)) continue;
                            if (Queue.Any(s => SameSong(s, song)) ||
                                PlaylistQueue.Any(s => SameSong(s, song)) ||
                                AutoplayQueue.Any(s => SameSong(s, song)))
                                continue;

                            AutoplayQueue.Add(song);
                            if (AutoplayQueue.Count >= AutoplayLookahead) break;
                        }

                        if (AutoplayQueue.Count == before)
                            _autoplayRetryAfterUtc = DateTime.UtcNow.AddSeconds(3);
                    }

                    if (_autoplayStartPending && !IsPlaybackActive && Queue.Count == 0 &&
                        AutoplayQueue.Count > 0)
                    {
                        _autoplayStartPending = false;
                        PlayAutoplayImmediate();
                    }
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _autoplayRefillBusy, 0);
                }
            });
        });
    }

    private bool HasAutoplayNext => AutoplayEnabled && AutoplayQueue.Count > 0 &&
                                    PlaylistQueue.Count == 0 && Queue.Count <= 1;

    private void PlayAutoplayImmediate()
    {
        if (!HasAutoplayNext || !BeginTransition()) return;
        _ = PlayAutoplayImmediateAsync();
    }

    private async System.Threading.Tasks.Task PlayAutoplayImmediateAsync()
    {
        var next = AutoplayQueue.Count > 0 ? AutoplayQueue[0] : null;
        var outgoing = Queue.Count > 0 ? Queue[0] : null;
        int epoch = System.Threading.Volatile.Read(ref _playbackEpoch);
        IAudioSource? reader = null;

        try
        {
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
            if (next == null) return;

            reader = TakePrefetched(next);
            if (reader == null)
            {
                var path = await ResolvePlaybackPathAsync(next, CancellationToken.None).ConfigureAwait(false);
                if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch)) return;
                reader = OpenPlaybackSource(path);
            }
            if (epoch != System.Threading.Volatile.Read(ref _playbackEpoch))
            {
                DisposeReaderInBackground(reader);
                return;
            }

            var toStart = reader;
            reader = null;
            StartPlayback(toStart, null, autoPlay: true, fromHistory: false, currentSongOverride: next);

            try
            {
                if (AutoplayQueue.Count > 0 && SameSong(AutoplayQueue[0], next))
                    AutoplayQueue.RemoveAt(0);

                // Replace the finished now-playing row with the recommendation so the
                // queue keeps a single, truthful current track.
                int index = outgoing == null ? -1 : IndexOfSong(outgoing);
                if (index >= 0) Queue[index] = next;
                else if (Queue.Count == 0) Queue.Add(next);
                else Queue[0] = next;

                QueueChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] autoplay queue update failed: {ex.Message}");
            }

            RefillAutoplayIfNeeded();
        }
        catch (Exception ex)
        {
            DisposeReaderInBackground(reader);
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] autoplay start failed: {ex.Message}");
            try
            {
                if (AutoplayQueue.Count > 0 && SameSong(AutoplayQueue[0], next))
                    AutoplayQueue.RemoveAt(0);
            }
            catch { }
            try { StopPlayback(); } catch { }
            RefillAutoplayIfNeeded();
        }
        finally
        {
            EndTransition();
        }
    }

    private async System.Threading.Tasks.Task BeginCrossfadeToAutoplay(double fadeSeconds)
    {
        if (!HasAutoplayNext || IsCrossfading || !BeginTransition()) return;
        var next = AutoplayQueue[0];
        var outgoing = Queue.Count > 0 ? Queue[0] : null;
        IsCrossfading = true;
        try
        {
            await System.Threading.Tasks.Task.Delay(1).ConfigureAwait(false);
            if (!await CrossfadeToSong(next, fadeSeconds).ConfigureAwait(false)) return;

            try
            {
                if (AutoplayQueue.Count > 0 && SameSong(AutoplayQueue[0], next))
                    AutoplayQueue.RemoveAt(0);

                int index = outgoing == null ? -1 : IndexOfSong(outgoing);
                if (index >= 0) Queue[index] = next;
                else if (Queue.Count == 0) Queue.Add(next);
                else Queue[0] = next;

                QueueChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MusicEngine] autoplay crossfade queue update failed: {ex.Message}");
            }

            RefillAutoplayIfNeeded();
        }
        catch { }
        finally
        {
            IsCrossfading = false;
            EndTransition();
        }
    }


    // ──────────────────────────────────────────────────────────────
    //  Queue management (WPF-free)
    // ──────────────────────────────────────────────────────────────

    public void ComputeQueueTimings()
    {
        try { ComputeQueueTimingsCore(); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] queue timing update failed: {ex.Message}");
        }
    }

    private void ComputeQueueTimingsCore()
    {
        TimeSpan initialOffset = TimeSpan.Zero;
        if (CurrentReader != null)
        {
            try { initialOffset = CurrentReader.TotalTime - CurrentReader.CurrentTime; }
            catch { initialOffset = TimeSpan.Zero; }
        }

        TimeSpan cumulative = TimeSpan.Zero;
        if (Queue.Count > 0)
            Queue[0].EstimatedStartDisplay = "Playing Now";

        for (int i = 1; i < Queue.Count; i++)
        {
            var song = Queue[i];

            // Never open a decoder/ffprobe here. This runs on the UI thread for
            // every queue change; the old code spawned one process per
            // zero-duration row, freezing large playlists. Playback and the file
            // picker fill the duration on their own; a missing duration simply
            // shows "Now" until then.

            TimeSpan timeUntil = initialOffset + cumulative;
            song.EstimatedStart = timeUntil;
            song.EstimatedStartDisplay = "Wait Time: " + (timeUntil <= TimeSpan.FromSeconds(1) ? "Now" : TimeDisplay.Clock(timeUntil));
            cumulative += song.Duration;
        }
    }

    public void RemoveQueueItem(int index)
    {
        if (index < 0 || index >= Queue.Count) return;

        // Removing the playing row must also move playback. Keeping the audio on
        // a song that is no longer in the queue is the classic "queue is stuck"
        // state the UI used to allow.
        if (index == 0 && IsPlaybackActive)
        {
            bool wasPlaying = IsPlaying;
            Queue.RemoveAt(0);

            if (!wasPlaying)
            {
                StopPlayback();
                return;
            }

            if (Queue.Count > 0 && IsPlayablePath(Queue[0].songPath))
            {
                PlaySong(Queue[0]);
            }
            else if (PlaylistQueue.Count > 0)
            {
                AdvanceFromPlaylistQueue();
            }
            else if (AutoplayEnabled && AutoplayQueue.Count > 0)
            {
                PlayAutoplayImmediate();
            }
            else
            {
                StopPlayback();
                QueueEmptied?.Invoke();
            }

            return;
        }

        Queue.RemoveAt(index);
    }

    public void MoveQueueItem(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Queue.Count) return;
        if (toIndex < 0 || toIndex >= Queue.Count) return;
        if (fromIndex == toIndex) return;
        // The first row is the audio that is currently loaded. Moving it would
        // leave the queue metadata and the audible track out of sync.
        if (fromIndex == 0 && IsPlaybackActive) return;
        if (toIndex == 0) return; // never move into now-playing slot
        Queue.Move(fromIndex, toIndex);
    }

    public void ShuffleQueue()
    {
        try
        {
            var rnd = new Random();
            var items = Queue.ToList();
            var nowPlaying = items.Count > 0 ? items[0] : null;
            var remaining = items.Where(s => s != nowPlaying).OrderBy(x => rnd.Next()).ToList();

            using (BeginBulkUpdate())
            {
                Queue.Clear();
                if (nowPlaying != null) Queue.Add(nowPlaying);
                foreach (var song in remaining) Queue.Add(song);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] shuffle failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Clears the queue. By default the audible track stays in the now-playing
    /// slot (the user cleared the upcoming rows); play-now callers pass false to
    /// replace the current track as well.
    /// </summary>
    public void ClearQueue(bool keepCurrent = true)
    {
        try
        {
            if (keepCurrent && IsPlaybackActive && Queue.Count > 0)
            {
                // One notification for the whole clear. Removing the tail one row at
                // a time fired a full queue serialization/DOM render per song, which
                // made clearing a large queue freeze the desktop and could kill the
                // WebKit renderer.
                using (BeginBulkUpdate())
                {
                    while (Queue.Count > 1) Queue.RemoveAt(Queue.Count - 1);
                }
                return;
            }

            Queue.Clear();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MusicEngine] clear queue failed: {ex.Message}");
        }
    }

    public void LoadPlaylist(IEnumerable<Song> songs, bool shuffle)
    {
        var ordered = shuffle ? songs.OrderBy(_ => Random.Shared.Next()).ToList() : songs.ToList();

        // One notification for the whole load. The old per-item adds sent hundreds of
        // full queue updates before playback could begin.
        using (BeginBulkUpdate())
        {
            PlaylistQueue.Clear();
            foreach (var s in ordered) PlaylistQueue.Add(s);
        }

        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive)
        {
            // Warm the next few tracks only; calculating a 500-song playlist at once
            // would saturate the CPU. Refill/transition warms the rest as needed.
            foreach (var song in ordered.Take(3))
                _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
        }
    }

    public void ClearPlaylistQueue() => PlaylistQueue.Clear();

    public void RemovePlaylistQueueItem(int index)
    {
        if (index >= 0 && index < PlaylistQueue.Count) PlaylistQueue.RemoveAt(index);
    }

    public void MovePlaylistQueueItem(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= PlaylistQueue.Count) return;
        if (toIndex < 0 || toIndex >= PlaylistQueue.Count) return;
        if (fromIndex == toIndex) return;
        PlaylistQueue.Move(fromIndex, toIndex);
    }

    public void RefillQueueFromPlaylist()
    {
        if (Queue.Count > 1 || PlaylistQueue.Count == 0) return;

        var next = PlaylistQueue[0];
        using (BeginBulkUpdate())
        {
            PlaylistQueue.RemoveAt(0);
            Queue.Add(next);
        }

        var cfg = ConfigAccessor();
        if (cfg != null && cfg.NormalizeVolume && cfg.NormalizationActive &&
            next.PerceivedLoudness < 0)
        {
            var song = next;
            _ = System.Threading.Tasks.Task.Run(() => CalculateSongLoudness(song));
        }
    }
}
