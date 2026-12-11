using System;
using SongRequestDesktopV2Rewrite;
using SongRequestDesktopV2Rewrite.ListenTogether;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class ListenTogetherAudioTests
{
    [Fact]
    public void RelayUrl_UsesTheDedicatedWebSocketPort()
    {
        using var client = NewClient("http://backend.test");
        string url = client.BuildRelayWebSocketUrl("lobby-1", "token-123");

        Assert.StartsWith("ws://backend.test:5001/", url);
        Assert.Contains("lobby=lobby-1", url);
        Assert.Contains("token=token-123", url);
    }

    [Fact]
    public void RelayUrl_UsesWssForHttpsBackends()
    {
        using var client = NewClient("https://backend.test");
        string url = client.BuildRelayWebSocketUrl("lobby-1", "token-123");
        Assert.StartsWith("wss://backend.test:5001/", url);
    }

    [Fact]
    public void StreamUrl_IncludesTheSignedToken()
    {
        using var client = NewClient("http://backend.test");
        string url = client.BuildStreamUrl("lobby-1", "a+b/c=");
        Assert.Contains("/lobbies/lobby-1/stream.ogg?token=", url);
        Assert.Contains("a%2Bb%2Fc%3D", url);
    }

    [Fact]
    public void StreamPathDetection_OnlyAcceptsHttpUrls()
    {
        Assert.True(AudioSourceFactory.IsStreamPath("http://backend.test/audio.ogg"));
        Assert.True(AudioSourceFactory.IsStreamPath("https://backend.test/audio.ogg"));
        Assert.False(AudioSourceFactory.IsStreamPath("/home/user/song.mp3"));
        Assert.False(AudioSourceFactory.IsStreamPath("C:\\Music\\song.mp3"));
    }

    [Fact]
    public void ListenerPlayer_ClampsVolumeAndStopsCleanlyWithoutStarting()
    {
        using var player = new ListenTogetherListenerAudioPlayer();
        player.Volume = 2f;
        Assert.Equal(1f, player.Volume);
        player.Volume = -1f;
        Assert.Equal(0f, player.Volume);
        player.Stop();
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void LiveStreamSource_UsesABoundedJitterBuffer()
    {
        using var source = new FFmpegAudioSource("http://backend.test/stream.ogg",
            "/bin/false", null, 48000, 2, probe: false, maxQueuedChunks: 8);
        Assert.True(source.IsLiveStream);
        Assert.Equal(0, source.BufferedChunks);
        Assert.True(source.BufferedDuration >= TimeSpan.Zero);
    }

    [Fact]
    public void StreamSynchronizer_TracksClockJitterAndSequenceGaps()
    {
        var synchronizer = new ListenTogetherStreamSynchronizer();
        synchronizer.Update(new ListenTogetherSyncState
        {
            HostUtcMs = 10_000, PositionMs = 2_000, Playing = true, Sequence = 10,
        }, localUtcMs: 14_000);
        synchronizer.Update(new ListenTogetherSyncState
        {
            HostUtcMs = 10_500, PositionMs = 2_500, Playing = true, Sequence = 12,
        }, localUtcMs: 14_500);

        Assert.Equal(4_000, synchronizer.EstimatedOffsetMs);
        Assert.Equal(0, synchronizer.JitterMs);
        Assert.Equal(1, synchronizer.SequenceGaps);
        Assert.Equal(2, synchronizer.Samples);
        Assert.False(synchronizer.IsHealthy);

        var position = synchronizer.EstimatedHostPositionMs(new ListenTogetherSyncState
        {
            HostUtcMs = 10_500, PositionMs = 2_500, Playing = true,
        }, localUtcMs: 11_500);
        Assert.Equal(3_500, position, 3);
        Assert.Equal(500, synchronizer.DriftMs(4_000, new ListenTogetherSyncState
        {
            HostUtcMs = 10_500, PositionMs = 2_500, Playing = true,
        }, localUtcMs: 11_500), 3);
    }

    [Fact]
    public void StreamSynchronizer_ResetClearsHealth()
    {
        var synchronizer = new ListenTogetherStreamSynchronizer();
        synchronizer.Update(new ListenTogetherSyncState
        {
            HostUtcMs = 1, PositionMs = 1, Sequence = 1,
        }, 10);
        synchronizer.Reset();
        Assert.Equal(0, synchronizer.Samples);
        Assert.True(synchronizer.IsHealthy);
    }

    [Fact]
    public void DiagnosticsRing_KeepsBoundedLifecycleMessages()
    {
        for (int index = 0; index < 120; index++)
            ListenTogetherDiagnostics.Record("event-" + index);
        var snapshot = ListenTogetherDiagnostics.Snapshot();
        Assert.Equal(100, snapshot.Count);
        Assert.DoesNotContain("machine-token", string.Join("\n", snapshot));
        Assert.Contains(snapshot, line => line.EndsWith("event-119"));
    }

    [Fact]
    public void RelayStop_IsIdempotentAndDoesNotLeaveACaptureSubscription()
    {
        var music = new MusicEngine { ConfigAccessor = () => new Config { NormalizeVolume = false } };
        using var client = NewClient("http://backend.test");
        using var relay = new ListenTogetherAudioRelay(music, client);
        relay.Stop();
        relay.Stop();
        Assert.False(relay.IsLive);
    }

    [Fact]
    public void Coordinator_DropsRemoteRowsWhenTheirSourceDisappears()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        using var client = NewClient("http://backend.test");
        var music = new MusicEngine { ConfigAccessor = () => new Config { NormalizeVolume = false } };
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");
        var coordinator = new ListenTogetherHostCoordinator(music, service, () => "machine-1");
        var lobby = new ListenTogetherLobby
        {
            Id = "lobby-1", HostMachineId = "machine-1",
            Queue =
            {
                new ListenTogetherQueueItem
                {
                    Id = "q1", Position = 1, SourceMachineId = "machine-2",
                    SongId = "remote", Title = "Remote", Artist = "A",
                    AudioUrl = "http://backend.test/api/audio.ogg?token=abc",
                },
            },
        };
        coordinator.Apply(lobby);
        Assert.Single(music.Queue);
        lobby.Queue[0].AudioUrl = null;
        coordinator.Apply(lobby);
        Assert.Empty(music.Queue);
    }

    [Fact]
    public void Coordinator_IgnoresClosedLobbies()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        using var client = NewClient("http://backend.test");
        var music = new MusicEngine { ConfigAccessor = () => new Config { NormalizeVolume = false } };
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");
        var coordinator = new ListenTogetherHostCoordinator(music, service, () => "machine-1");

        coordinator.Apply(new ListenTogetherLobby
        {
            Id = "lobby-1", HostMachineId = "machine-1", IsClosed = true,
        });

        Assert.Empty(music.Queue);
    }

    [Fact]
    public void Coordinator_AddsRemoteSourcesFromTheSignedAudioUrl()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        using var client = NewClient("http://backend.test");
        var music = new MusicEngine { ConfigAccessor = () => new Config { NormalizeVolume = false } };
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");
        var coordinator = new ListenTogetherHostCoordinator(music, service, () => "machine-1");

        coordinator.Apply(new ListenTogetherLobby
        {
            Id = "lobby-1",
            HostMachineId = "machine-1",
            Queue =
            {
                new ListenTogetherQueueItem
                {
                    Id = "remote-q",
                    Position = 1,
                    SourceMachineId = "machine-2",
                    SourceMachineName = "Friend-PC",
                    SongId = "remote-song",
                    Title = "Remote Song",
                    Artist = "Artist",
                    DurationMs = 180000,
                    AudioUrl = "/api/listentogether/v1/audio.ogg?token=abc",
                    AddedByName = "Friend-PC",
                },
            },
        });

        var song = Assert.Single(music.Queue);
        Assert.Equal("remote-q", song.ListenTogetherItemId);
        Assert.Equal("http://backend.test/api/listentogether/v1/audio.ogg?token=abc", song.songPath);
        Assert.Equal("Friend-PC", song.ListenTogetherSourceMachineName);
    }

    private static ListenTogetherClient NewClient(string address) => new()
    {
        AutoPolling = false,
        ConfigAccessor = () => new Config
        {
            ListenTogetherEnabled = true,
            Address = address,
            ListenTogetherMachineId = "machine-1",
            ListenTogetherMachineToken = "token-123",
        },
        ConfigUpdater = _ => { },
    };
}
