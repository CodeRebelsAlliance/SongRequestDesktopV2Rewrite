using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Queue edits must stay in sync with the audible track. These cover the old
/// "manipulate the now-playing row, audio keeps going" states.
/// </summary>
public class PlaybackQueueIntegrityTests
{
    private static Config NoNormalization() => new() { NormalizeVolume = false };

    private static Song Track(string title)
        => new(title, "artist", null, TimeSpan.FromSeconds(60), "/nonexistent/" + title + ".mp3");

    private static MusicEngine PlayingEngine(params Song[] songs)
    {
        var engine = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        engine.OutputFactory = () => new FakeAudioOutput();
        foreach (var song in songs) engine.AddSong(song);
        engine.StartPlayback(new FakeAudioSource(frames: 44100));
        return engine;
    }

    [Fact]
    public void RemoveCurrent_WhilePlaying_DoesNotLeaveDetachedAudio()
    {
        var engine = PlayingEngine(Track("a"), Track("b"));

        engine.RemoveQueueItem(0);

        // The next file does not exist in this fixture, so the engine must stop
        // rather than keep playing the removed track.
        Assert.Equal("b", engine.Queue[0].Title);
        Assert.Null(engine.Output);
        Assert.False(engine.IsPlaybackActive);
    }

    [Fact]
    public void MoveCurrent_WhilePlaying_IsRejected()
    {
        var engine = PlayingEngine(Track("a"), Track("b"), Track("c"));

        engine.MoveQueueItem(0, 2);

        Assert.Equal(new[] { "a", "b", "c" }, engine.Queue.Select(s => s.Title));
    }

    [Fact]
    public void ClearQueue_WhilePlaying_KeepsTheCurrentTrack()
    {
        var engine = PlayingEngine(Track("a"), Track("b"), Track("c"));

        engine.ClearQueue();

        Assert.Single(engine.Queue);
        Assert.Equal("a", engine.Queue[0].Title);
        Assert.NotNull(engine.Output);
    }

    [Fact]
    public void ClearQueue_Force_EmptiesEvenWhilePlaying()
    {
        var engine = PlayingEngine(Track("a"), Track("b"));

        engine.ClearQueue(keepCurrent: false);

        Assert.Empty(engine.Queue);
    }

    [Fact]
    public void AutoplayQueue_CanBeModified()
    {
        var engine = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        engine.AutoplayQueue.Add(Track("a"));
        engine.AutoplayQueue.Add(Track("b"));
        engine.AutoplayQueue.Add(Track("c"));

        engine.MoveAutoplayItem(2, 0);
        engine.RemoveAutoplayItem(1);

        Assert.Equal(new[] { "c", "b" }, engine.AutoplayQueue.Select(s => s.Title));
    }

    [Fact]
    public void Autoplay_RefillsAheadAndSkipsExcludedSongs()
    {
        var engine = new MusicEngine
        {
            ConfigAccessor = () => NoNormalization(),
            AutoplayLookahead = 3
        };
        engine.AddSong(Track("current"));

        var requested = 0;
        engine.AutoplayProvider = exclusions =>
        {
            requested++;
            Assert.Contains("/nonexistent/current.mp3", exclusions);
            return new[]
            {
                Track("suggested1"),
                Track("current"),
                Track("suggested2"),
                Track("suggested3"),
                Track("suggested4")
            };
        };

        engine.SetAutoplayEnabled(true);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (engine.AutoplayQueue.Count < 3 && DateTime.UtcNow < deadline)
            System.Threading.Thread.Sleep(10);

        Assert.Equal(3, engine.AutoplayQueue.Count);
        Assert.DoesNotContain(engine.AutoplayQueue, s => s.Title == "current");
        Assert.Equal(1, requested);
    }

    [Fact]
    public void Autoplay_IsNotRefilledWhileAPlaylistHasPriority()
    {
        var engine = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        engine.AutoplayProvider = _ => new[] { Track("suggested") };
        engine.LoadPlaylist(new[] { Track("p1"), Track("p2") }, shuffle: false);
        engine.AddSong(Track("current"));

        engine.SetAutoplayEnabled(true);

        System.Threading.Thread.Sleep(150);
        Assert.Empty(engine.AutoplayQueue);
    }

    [Fact]
    public void DisablingAutoplay_ClearsSuggestions()
    {
        var engine = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        engine.AutoplayQueue.Add(Track("a"));
        engine.AutoplayQueue.Add(Track("b"));

        engine.SetAutoplayEnabled(false);

        Assert.Empty(engine.AutoplayQueue);
    }
}

public class CrossfadeTimingTests : IDisposable
{
    private readonly Func<string, IAudioSource>? _previousProvider;
    private readonly string _dir;

    public CrossfadeTimingTests()
    {
        _previousProvider = AudioSourceFactory.Provider;
        _dir = TestSupport.NewTempDir("crossfade");
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100);
    }

    public void Dispose()
    {
        AudioSourceFactory.Provider = _previousProvider;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private MusicEngine Engine(double crossfade, out List<int> delays)
    {
        var list = new List<int>();
        delays = list;
        var engine = new MusicEngine
        {
            ConfigAccessor = () => new Config { NormalizeVolume = false },
            CrossfadeSeconds = crossfade,
            Delay = ms => { lock (list) list.Add(ms); return Task.CompletedTask; }
        };
        engine.OutputFactory = () => new FakeAudioOutput();
        return engine;
    }

    private Song FileTrack(string name)
    {
        var path = Path.Combine(_dir, name + ".mp3");
        File.WriteAllBytes(path, new byte[128]);
        return new Song(name, "artist", null, TimeSpan.FromSeconds(60), path);
    }

    [Fact]
    public async Task ZeroCrossfade_IsAGaplessSwitchWithNoFadeDelay()
    {
        var engine = Engine(0, out var delays);
        engine.AddSong(FileTrack("a"));
        engine.AddSong(FileTrack("b"));
        engine.StartPlayback(new FakeAudioSource(frames: 44100));

        engine.Next();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((engine.IsCrossfading || engine.Queue[0].Title != "b") && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.Equal("b", engine.Queue[0].Title);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task ShortCrossfade_FinishesInTheConfiguredTime()
    {
        var engine = Engine(0.2, out var delays);
        engine.AddSong(FileTrack("a"));
        engine.AddSong(FileTrack("b"));
        engine.StartPlayback(new FakeAudioSource(frames: 44100));

        engine.Next();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((engine.IsCrossfading || engine.Queue[0].Title != "b") && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        int total;
        lock (delays) total = delays.Sum();
        Assert.Equal(200, total); // 0.2 s, not the old fixed 40 × 10 ms = 400 ms
    }
}

public class AutoplayStartTests : IDisposable
{
    private readonly Func<string, IAudioSource>? _previousProvider;
    private readonly string _dir;

    public AutoplayStartTests()
    {
        _previousProvider = AudioSourceFactory.Provider;
        _dir = TestSupport.NewTempDir("autoplay-start");
        AudioSourceFactory.Provider = _ => new FakeAudioSource(frames: 44100);
    }

    public void Dispose()
    {
        AudioSourceFactory.Provider = _previousProvider;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task PlayWithAnEmptyQueue_StartsTheFirstRecommendation()
    {
        var path = Path.Combine(_dir, "suggestion.mp3");
        File.WriteAllBytes(path, new byte[128]);

        var engine = new MusicEngine
        {
            ConfigAccessor = () => new Config { NormalizeVolume = false },
            AutoplayLookahead = 2
        };
        engine.OutputFactory = () => new FakeAudioOutput();
        engine.AutoplayProvider = _ => new[]
        {
            new Song("Suggestion", "Artist", null, TimeSpan.FromSeconds(10), path)
        };
        engine.SetAutoplayEnabled(true);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (engine.AutoplayQueue.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.NotEmpty(engine.AutoplayQueue);

        engine.RequestAutoplayStart();

        deadline = DateTime.UtcNow.AddSeconds(5);
        while (engine.Queue.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.Single(engine.Queue);
        Assert.Equal("Suggestion", engine.Queue[0].Title);
        Assert.True(engine.IsPlaying || engine.IsPreparingPlayback);
    }
}

public class AutoAdvancePrefetchTests : IDisposable
{
    private readonly Func<string, IAudioSource>? _previousProvider;
    private readonly string _dir;

    public AutoAdvancePrefetchTests()
    {
        _previousProvider = AudioSourceFactory.Provider;
        _dir = TestSupport.NewTempDir("auto-advance");
    }

    public void Dispose()
    {
        AudioSourceFactory.Provider = _previousProvider;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public async Task PrefetchAhead_TwoOpensTheNextTwoTracks()
    {
        var paths = new[] { "a.mp3", "b.mp3", "c.mp3", "d.mp3" }
            .Select(name => Path.Combine(_dir, name)).ToArray();
        foreach (var path in paths) File.WriteAllBytes(path, new byte[128]);

        var opened = new System.Collections.Concurrent.ConcurrentQueue<string>();
        AudioSourceFactory.Provider = path =>
        {
            if (path.StartsWith(_dir, StringComparison.Ordinal)) opened.Enqueue(path);
            return new FakeAudioSource(frames: 44100 * 10);
        };

        var engine = new MusicEngine
        {
            ConfigAccessor = () => new Config { NormalizeVolume = false },
            CrossfadeSeconds = 0,
            AutoTick = false,
            PrefetchAhead = 2,
        };
        engine.OutputFactory = () => new FakeAudioOutput();
        foreach (var path in paths)
            engine.AddSong(new Song(Path.GetFileName(path), "artist", null,
                TimeSpan.FromSeconds(10), path) { PerceivedLoudness = -14 });
        engine.StartPlayback(new FakeAudioSource(frames: 44100 * 10) { CurrentTime = TimeSpan.FromSeconds(1) });
        engine.ProcessTick();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (opened.Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        var names = opened.Select(Path.GetFileName).ToList();
        Assert.Contains("b.mp3", names);
        Assert.Contains("c.mp3", names);
        Assert.DoesNotContain("d.mp3", names);
    }

    [Fact]
    public async Task ZeroCrossfade_AutoAdvance_UsesThePrefetchedReader()
    {
        var a = Path.Combine(_dir, "a.mp3");
        var b = Path.Combine(_dir, "b.mp3");
        File.WriteAllBytes(a, new byte[128]);
        File.WriteAllBytes(b, new byte[128]);

        int opens = 0;
        var openedPaths = new System.Collections.Concurrent.ConcurrentQueue<string>();
        AudioSourceFactory.Provider = path =>
        {
            // Count only this test's files: an engine left ticking by an earlier
            // test can still call the process-wide provider with its own paths.
            if (path.StartsWith(_dir, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref opens);
                openedPaths.Enqueue(path);
            }
            return new FakeAudioSource(frames: 44100 * 10);
        };

        var engine = new MusicEngine
        {
            ConfigAccessor = () => new Config { NormalizeVolume = false },
            CrossfadeSeconds = 0,
            AutoTick = false
        };
        engine.OutputFactory = () => new FakeAudioOutput();
        engine.AddSong(new Song("a", "artist", null, TimeSpan.FromSeconds(10), a) { PerceivedLoudness = -14 });
        engine.AddSong(new Song("b", "artist", null, TimeSpan.FromSeconds(10), b) { PerceivedLoudness = -14 });
        var first = new FakeAudioSource(frames: 44100 * 10) { CurrentTime = TimeSpan.FromSeconds(5) };
        engine.StartPlayback(first);

        engine.ProcessTick(); // starts opening b in the background
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref opens) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(Volatile.Read(ref opens) >= 1, "next track was not prefetched");
        await Task.Delay(100); // let the prefetch task hand the reader to the UI

        first.CurrentTime = TimeSpan.FromSeconds(9.95);
        engine.ProcessTick();

        deadline = DateTime.UtcNow.AddSeconds(5);
        while ((engine.Queue.Count == 0 || engine.Queue[0].Title != "b") && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.Equal("b", engine.Queue[0].Title);
        Assert.True(opens == 1, "opens=" + opens + " paths=" + string.Join("|", openedPaths)); // the transition reused the prefetched reader
    }
}
