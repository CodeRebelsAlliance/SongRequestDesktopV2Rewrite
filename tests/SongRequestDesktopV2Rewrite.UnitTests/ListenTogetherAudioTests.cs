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
