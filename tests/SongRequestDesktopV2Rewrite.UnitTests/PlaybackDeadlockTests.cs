using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Regression coverage for playback freezes at track boundaries. The mixer and
/// the transition path must never wait for a decoder that is currently inside a
/// blocking Read()/Dispose().
/// </summary>
public class PlaybackDeadlockTests
{
    private static Config NoNormalization() => new() { NormalizeVolume = false };

    [Fact]
    public async Task Mixer_AddAndRemove_DoNotWaitForABlockedRead()
    {
        var mixer = new ThreadSafeMixingSampleProvider(
            WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)) { ReadFully = true };
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var blocked = new BlockingReadProvider(entered, release);
        var first = new VolumeSampleProvider(blocked) { Volume = 1f };
        mixer.AddMixerInput(first);

        var readTask = Task.Run(() => mixer.Read(new float[256], 0, 256));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)), "mixer read never started");

        var started = Stopwatch.StartNew();
        mixer.RemoveMixerInput(first);
        mixer.AddMixerInput(new FakeAudioSource(frames: 44100));
        var elapsed = started.Elapsed;

        Assert.True(elapsed < TimeSpan.FromMilliseconds(500),
            $"mixer mutation waited for the blocked reader: {elapsed.TotalMilliseconds:F0} ms");

        release.Set();
        await readTask.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task TrackEnd_DoesNotWaitForSlowReaderDisposal()
    {
        var dir = TestSupport.NewTempDir("slow-dispose");
        var a = Path.Combine(dir, "a.mp3");
        var b = Path.Combine(dir, "b.mp3");
        File.WriteAllBytes(a, new byte[64]);
        File.WriteAllBytes(b, new byte[64]);

        var previous = AudioSourceFactory.Provider;
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100 * 10);
        try
        {
            using var enteredDispose = new ManualResetEventSlim();
            using var releaseDispose = new ManualResetEventSlim();
            var engine = new MusicEngine
            {
                ConfigAccessor = () => NoNormalization(),
                AutoTick = false,
                CrossfadeSeconds = 0,
            };
            engine.OutputFactory = () => new FakeAudioOutput();
            engine.AddSong(new Song("a", "artist", null, TimeSpan.Zero, a) { PerceivedLoudness = -14 });
            engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(10), b) { PerceivedLoudness = -14 });

            var first = new BlockingDisposeSource(enteredDispose, releaseDispose);
            engine.StartPlayback(first);
            engine.ProcessTick();

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while ((engine.Queue.Count == 0 || engine.Queue[0].Title != "b") && DateTime.UtcNow < deadline)
                await Task.Delay(10);

            Assert.Equal("b", engine.Queue.Count > 0 ? engine.Queue[0].Title : null);
            Assert.True(enteredDispose.Wait(TimeSpan.FromSeconds(2)),
                "the old reader was never disposed on a worker thread");

            releaseDispose.Set();
        }
        finally
        {
            AudioSourceFactory.Provider = previous;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private sealed class BlockingReadProvider : ISampleProvider
    {
        private readonly ManualResetEventSlim _entered;
        private readonly ManualResetEventSlim _release;

        public BlockingReadProvider(ManualResetEventSlim entered, ManualResetEventSlim release)
        {
            _entered = entered;
            _release = release;
        }

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);

        public int Read(Span<float> buffer) => Read(buffer.ToArray(), 0, buffer.Length);

        public int Read(float[] buffer, int offset, int count)
        {
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(5));
            return 0;
        }
    }

    private sealed class BlockingDisposeSource : IAudioSource, ISampleProvider
    {
        private readonly ManualResetEventSlim _enteredDispose;
        private readonly ManualResetEventSlim _releaseDispose;

        public BlockingDisposeSource(ManualResetEventSlim enteredDispose, ManualResetEventSlim releaseDispose)
        {
            _enteredDispose = enteredDispose;
            _releaseDispose = releaseDispose;
        }

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public TimeSpan TotalTime => TimeSpan.FromSeconds(10);
        public TimeSpan CurrentTime { get; set; }
        public long Length => 10 * 44100 * 2 * 4;
        public long Position { get; set; }
        public bool IsEndOfStream => true;
        public float Volume { get; set; } = 1f;

        public int Read(Span<float> buffer) => 0;
        public int Read(float[] buffer, int offset, int count) => 0;

        public ISampleProvider ToSampleProvider() => this;

        public void Dispose()
        {
            _enteredDispose.Set();
            _releaseDispose.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
