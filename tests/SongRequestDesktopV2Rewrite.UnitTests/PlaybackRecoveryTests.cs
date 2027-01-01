using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Failure-injection coverage for the playback state machine. These are the
/// scenarios that used to leave the UI on "playing" while no audio was produced
/// and no next track was ever selected.
/// </summary>
public class PlaybackRecoveryTests
{
    private static Config NoNormalization() => new() { NormalizeVolume = false };

    [Fact]
    public void OutputThatCannotStart_DoesNotClaimPlaybackStarted()
    {
        var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
        var output = new FakeAudioOutput { FailPlay = true };
        engine.OutputFactory = () => output;

        bool? lastPlaying = null;
        engine.PlayStateChanged = playing => lastPlaying = playing;

        engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(2), "/tmp/a.mp3") { PerceivedLoudness = -14 });

        Assert.Throws<InvalidOperationException>(() => engine.StartPlayback(new FakeAudioSource(frames: 44100)));

        Assert.Null(engine.Output);
        Assert.False(engine.IsPlaying);
        Assert.False(engine.IsPlaybackActive);
        Assert.False(lastPlaying ?? true);
    }

    [Fact]
    public async Task AutoAdvance_DoesNotRequireTheUiThread()
    {
        var dir = TestSupport.NewTempDir("ui-independent-advance");
        var a = Path.Combine(dir, "a.mp3");
        var b = Path.Combine(dir, "b.mp3");
        File.WriteAllBytes(a, new byte[16]);
        File.WriteAllBytes(b, new byte[16]);

        var previous = AudioSourceFactory.Provider;
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100 * 10);
        try
        {
            var engine = new MusicEngine
            {
                ConfigAccessor = NoNormalization,
                AutoTick = false,
                CrossfadeSeconds = 0,
                // Simulates a suspended/blocked host UI thread. Playback must not
                // wait for this action to run.
                InvokeOnUi = _ => { }
            };
            engine.OutputFactory = () => new FakeAudioOutput();
            engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(10), a) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(10), b) { PerceivedLoudness = -14 });

            var first = new FakeAudioSource(frames: 44100 * 10) { CurrentTime = TimeSpan.FromSeconds(9.95) };
            engine.StartPlayback(first);

            engine.ProcessTick();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (engine.Queue.Count == 0 || engine.Queue[0].Title != "b")
            {
                if (DateTime.UtcNow > deadline) break;
                await Task.Delay(10);
            }

            Assert.Equal("b", engine.Queue[0].Title);
            Assert.True(engine.IsPlaying, "the next track should be playing without the UI thread");
            Assert.Equal("b", engine.CurrentSong?.Title);
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void OutputSampleRate_IsConfigurableBeforePlaybackOnly()
    {
        var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
        engine.OutputFactory = () => new FakeAudioOutput();

        Assert.Equal(48000, engine.Format.SampleRate);

        engine.SetOutputSampleRate(96000);
        Assert.Equal(96000, engine.Format.SampleRate);

        engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(2), "/tmp/a.mp3"));
        engine.StartPlayback(new FakeAudioSource(frames: 44100));
        engine.SetOutputSampleRate(44100);

        Assert.Equal(96000, engine.Format.SampleRate);
    }

    [Fact]
    public async Task MissingNextTrack_IsSkippedInsteadOfWedgingTheQueue()
    {
        var dir = TestSupport.NewTempDir("skip-missing");
        var a = Path.Combine(dir, "a.mp3");
        var c = Path.Combine(dir, "c.mp3");
        var b = Path.Combine(dir, "b-missing.mp3");
        File.WriteAllBytes(a, new byte[16]);
        File.WriteAllBytes(c, new byte[16]);

        var previous = AudioSourceFactory.Provider;
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100 * 10);
        try
        {
            var engine = new MusicEngine
            {
                ConfigAccessor = NoNormalization,
                AutoTick = false,
                CrossfadeSeconds = 0
            };
            engine.OutputFactory = () => new FakeAudioOutput();
            engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(10), a) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(10), b) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("c", "artist", null, TimeSpan.FromSeconds(10), c) { PerceivedLoudness = -14 });

            var first = new FakeAudioSource(frames: 44100 * 10) { CurrentTime = TimeSpan.FromSeconds(9.95) };
            engine.StartPlayback(first);
            engine.ProcessTick();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (engine.Queue.Count == 0 || engine.Queue[0].Title != "c")
            {
                if (DateTime.UtcNow > deadline) break;
                await Task.Delay(10);
            }

            Assert.Equal("c", engine.Queue[0].Title);
            Assert.DoesNotContain(engine.Queue, song => song.Title == "b");
            Assert.True(engine.IsPlaying);
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LargeQueue_ClearAndReorder_StayResponsive()
    {
        var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
        engine.OutputFactory = () => new FakeAudioOutput();
        engine.AddSongs(Enumerable.Range(0, 5000)
            .Select(i => new Song("s" + i, "artist", null, TimeSpan.FromMinutes(3), "/tmp/s" + i + ".mp3")));

        engine.MoveQueueItem(10, 20);
        engine.MoveQueueItem(200, 2);
        engine.ShuffleQueue();
        engine.StartPlayback(new FakeAudioSource(frames: 44100));

        var started = DateTime.UtcNow;
        engine.ClearQueue();
        var elapsed = DateTime.UtcNow - started;

        Assert.Single(engine.Queue);
        Assert.True(elapsed < TimeSpan.FromSeconds(2), "clearing a 5000-song queue took " + elapsed);
    }

    [Fact]
    public void QueueTimings_NeverOpenDecodersForUnknownDurations()
    {
        var previous = AudioSourceFactory.Provider;
        int opens = 0;
        AudioSourceFactory.Provider = _ =>
        {
            Interlocked.Increment(ref opens);
            return new FakeAudioSource(frames: 44100);
        };
        try
        {
            var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
            engine.AddSongs(Enumerable.Range(0, 100)
                .Select(i => new Song("s" + i, "artist", null, TimeSpan.Zero, "/tmp/s" + i + ".mp3")));

            engine.ComputeQueueTimings();

            Assert.Equal(0, opens);
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
        }
    }

    [Fact]
    public void ClearingALargeQueue_RaisesOneQueueChangedNotification()
    {
        var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
        engine.OutputFactory = () => new FakeAudioOutput();
        engine.AddSongs(Enumerable.Range(0, 200)
            .Select(i => new Song("s" + i, "artist", null, TimeSpan.FromSeconds(60), "/tmp/s" + i + ".mp3")));
        engine.StartPlayback(new FakeAudioSource(frames: 44100));

        int notifications = 0;
        engine.QueueChanged += (_, _) => notifications++;

        engine.ClearQueue();

        Assert.Single(engine.Queue);
        Assert.Equal(1, notifications);
    }

    private sealed class BlockingSeekSource : IAudioSource, NAudio.Wave.ISampleProvider, IBackgroundSeekAudioSource
    {
        private readonly ManualResetEventSlim _entered;
        private readonly ManualResetEventSlim _release;
        private TimeSpan _position;

        public BlockingSeekSource(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _entered = entered;
            _release = release;
        }

        public NAudio.Wave.WaveFormat WaveFormat { get; } =
            NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public TimeSpan TotalTime => TimeSpan.FromSeconds(10);
        public TimeSpan CurrentTime
        {
            get => _position;
            set
            {
                _entered.Set();
                _release.Wait(TimeSpan.FromSeconds(5));
                _position = value;
            }
        }
        public long Length => 10 * 44100 * 2 * 4;
        public long Position { get; set; }
        public bool IsEndOfStream => false;
        public float Volume { get; set; } = 1f;
        public int Read(Span<float> buffer) => 0;
        public int Read(float[] buffer, int offset, int count) => 0;
        public NAudio.Wave.ISampleProvider ToSampleProvider() => this;
        public void Dispose() { }
    }

    [Fact]
    public void Seek_OnBackgroundSeekSource_DoesNotBlockTheCaller()
    {
        var engine = new MusicEngine { ConfigAccessor = NoNormalization, AutoTick = false };
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        engine.CurrentReader = new BlockingSeekSource(entered, release);

        var started = DateTime.UtcNow;
        engine.Seek(0.5);
        var elapsed = DateTime.UtcNow - started;

        Assert.True(elapsed < TimeSpan.FromMilliseconds(500),
            $"Seek blocked the caller for {elapsed.TotalMilliseconds:F0} ms");
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)), "the background seek never reached the source");
        release.Set();
    }

    [Fact]
    public async Task Crossfade_DoesNotTripTheStallWatchdogOnTheNewTrack()
    {
        var dir = TestSupport.NewTempDir("crossfade-watchdog");
        var a = Path.Combine(dir, "a.mp3");
        var b = Path.Combine(dir, "b.mp3");
        File.WriteAllBytes(a, new byte[16]);
        File.WriteAllBytes(b, new byte[16]);

        var previous = AudioSourceFactory.Provider;
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100 * 60);
        try
        {
            var engine = new MusicEngine
            {
                ConfigAccessor = NoNormalization,
                AutoTick = false,
                CrossfadeSeconds = 1,
                Delay = _ => Task.CompletedTask,
            };
            int outputs = 0;
            engine.OutputFactory = () => { outputs++; return new FakeAudioOutput(); };
            engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(60), a) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(60), b) { PerceivedLoudness = -14 });

            var outgoing = new FakeAudioSource(frames: 44100 * 60) { CurrentTime = TimeSpan.FromSeconds(30) };
            engine.StartPlayback(outgoing);
            engine.ProcessTick(); // records the outgoing track's 30 s position
            Assert.Equal(1, outputs);

            engine.Next();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((engine.IsCrossfading || engine.CurrentSong?.Title != "b") && DateTime.UtcNow < deadline)
                await Task.Delay(10);

            Assert.False(engine.IsCrossfading, "the crossfade never completed");
            Assert.Equal("b", engine.CurrentSong?.Title);
            Assert.Equal(1, outputs);
            var nextSource = Assert.IsType<FakeAudioSource>(engine.CurrentReader);

            // Six seconds into the new track: the outgoing 30 s baseline used to
            // make the watchdog think the decoder was frozen, so it restarted the
            // track (small audible gap) and the Android media notification blinked.
            nextSource.CurrentTime = TimeSpan.FromSeconds(6);
            typeof(MusicEngine)
                .GetField("_lastProgressUtc", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(engine, DateTime.UtcNow.AddSeconds(-7));

            engine.ProcessTick();
            await Task.Delay(250);

            Assert.Equal(1, outputs);
            Assert.Same(nextSource, engine.CurrentReader);
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task UnknownDuration_StillAdvancesWhenTheDecoderReachesEof()
    {
        var dir = TestSupport.NewTempDir("unknown-duration");
        var a = Path.Combine(dir, "a.mp3");
        var b = Path.Combine(dir, "b.mp3");
        File.WriteAllBytes(a, new byte[16]);
        File.WriteAllBytes(b, new byte[16]);

        var previous = AudioSourceFactory.Provider;
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100 * 10);
        try
        {
            var engine = new MusicEngine
            {
                ConfigAccessor = NoNormalization,
                AutoTick = false,
                CrossfadeSeconds = 0
            };
            engine.OutputFactory = () => new FakeAudioOutput();
            engine.AddSong(new Song("a", "artist", null, TimeSpan.Zero, a) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(10), b) { PerceivedLoudness = -14 });

            var first = new FakeAudioSource(frames: 44100 * 10)
            {
                TotalTimeOverride = TimeSpan.Zero,
                ForceEndOfStream = false,
                CurrentTime = TimeSpan.FromSeconds(3)
            };
            engine.StartPlayback(first);

            // No duration and no EOF yet: must not invent an end.
            engine.ProcessTick();
            Assert.Equal("a", engine.Queue[0].Title);

            first.ForceEndOfStream = true;
            engine.ProcessTick();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (engine.Queue.Count == 0 || engine.Queue[0].Title != "b")
            {
                if (DateTime.UtcNow > deadline) break;
                await Task.Delay(10);
            }

            Assert.Equal("b", engine.Queue[0].Title);
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
