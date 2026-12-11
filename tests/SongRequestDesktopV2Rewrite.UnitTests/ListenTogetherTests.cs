using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite;
using SongRequestDesktopV2Rewrite.ListenTogether;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class ListenTogetherTests
{
    [Fact]
    public void AudioQuality_DefaultsTo320AndRejectsUnknownValues()
    {
        Assert.Equal(320, ListenTogetherAudioQuality.DefaultKbps);
        Assert.Equal(320, ListenTogetherAudioQuality.Normalize(0));
        Assert.Equal(320, ListenTogetherAudioQuality.Normalize(999));
        Assert.Equal(192, ListenTogetherAudioQuality.Normalize(192));
        Assert.Equal(510, ListenTogetherAudioQuality.Normalize(510));
        Assert.Contains(ListenTogetherAudioQuality.Options, option => option.Kbps == 320);
    }

    [Fact]
    public void Config_DefaultsToDisabledBetaAnd320Kbps()
    {
        var config = new Config();
        Assert.False(config.ListenTogetherEnabled);
        Assert.Equal(320, config.ListenTogetherQualityKbps);
    }

    [Fact]
    public void Permissions_AreRoleBasedAndOverridable()
    {
        Assert.True(ListenTogetherPermissions.Can(
            ListenTogetherRole.Member, null, ListenTogetherCapability.QueueAdd));
        Assert.False(ListenTogetherPermissions.Can(
            ListenTogetherRole.Member, null, ListenTogetherCapability.QueueRemoveAny));
        Assert.True(ListenTogetherPermissions.Can(
            ListenTogetherRole.Moderator, null, ListenTogetherCapability.QueueRemoveAny));
        Assert.True(ListenTogetherPermissions.Can(
            ListenTogetherRole.Guest, null, ListenTogetherCapability.LibraryBrowse));
        Assert.False(ListenTogetherPermissions.Can(
            ListenTogetherRole.Guest, null, ListenTogetherCapability.QueueAdd));

        var overrides = new Dictionary<ListenTogetherCapability, bool>
        {
            [ListenTogetherCapability.QueueAdd] = true,
            [ListenTogetherCapability.LibraryBrowse] = false,
        };
        Assert.True(ListenTogetherPermissions.Can(
            ListenTogetherRole.Guest, overrides, ListenTogetherCapability.QueueAdd));
        Assert.False(ListenTogetherPermissions.Can(
            ListenTogetherRole.Guest, overrides, ListenTogetherCapability.LibraryBrowse));

        Assert.True(ListenTogetherPermissions.Can(
            ListenTogetherRole.Owner, null, ListenTogetherCapability.LobbyEnd));
    }

    [Fact]
    public void Client_TogglesFlagAndQualityWithoutNetworkAccess()
    {
        var config = new Config();
        var client = new ListenTogetherClient
        {
            ConfigAccessor = () => config,
            ConfigUpdater = update => update(config),
        };

        Assert.False(client.State.Enabled);
        Assert.Equal(ListenTogetherConnectionState.Disabled, client.State.Connection);

        client.SetEnabled(true);
        Assert.True(config.ListenTogetherEnabled);
        Assert.True(client.State.Enabled);
        Assert.Equal(ListenTogetherConnectionState.Idle, client.State.Connection);

        client.SetQuality(510);
        Assert.Equal(510, config.ListenTogetherQualityKbps);
        Assert.Equal(510, client.State.QualityKbps);

        client.SetEnabled(false);
        Assert.False(config.ListenTogetherEnabled);
        Assert.Equal(ListenTogetherConnectionState.Disabled, client.State.Connection);
    }

    [Fact]
    public async Task Client_RegistersMachineAndLoadsFriends()
    {
        var config = new Config
        {
            ListenTogetherEnabled = true,
            Address = "http://backend.test",
            ListenTogetherMachineId = Guid.NewGuid().ToString(),
            ListenTogetherDisplayName = "Studio-PC",
        };
        var handler = new FakeBackend();
        var client = new ListenTogetherClient
        {
            ConfigAccessor = () => config,
            ConfigUpdater = update => update(config),
            HttpClientOverride = new HttpClient(handler),
        };

        await client.EnsureRegisteredAsync();

        Assert.Equal("token-123", config.ListenTogetherMachineToken);
        Assert.Equal("ABCD2345", client.State.Self?.FriendCode);
        Assert.Single(client.State.Friends);
        Assert.Equal("Friend-PC", client.State.Friends[0].MachineName);
        Assert.True(handler.Requests.Count >= 2); // register, friends
    }

    [Fact]
    public async Task Client_ReRegistersWhenTheStoredTokenIsRejected()
    {
        var config = EnabledConfig();
        var handler = new FakeBackend { RejectMe = true };
        using var client = NewClient(config, handler);

        await client.EnsureRegisteredAsync();

        Assert.Equal("token-123", config.ListenTogetherMachineToken);
        Assert.Contains(handler.Requests, request => request.Contains("/devices/register"));
    }

    [Fact]
    public async Task Client_DoesNotTouchTheNetworkWhenDisabled()
    {
        var config = new Config { ListenTogetherEnabled = false };
        var handler = new FakeBackend();
        var client = new ListenTogetherClient
        {
            ConfigAccessor = () => config,
            ConfigUpdater = update => update(config),
            HttpClientOverride = new HttpClient(handler),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.EnsureRegisteredAsync());
        Assert.Empty(handler.Requests);
    }

    private sealed class FakeBackend : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public bool RejectMe { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            string path = request.RequestUri.AbsolutePath;
            string json;
            if (path.EndsWith("/devices/register", StringComparison.Ordinal))
            {
                json = "{\"success\":true,\"token\":\"token-123\",\"device\":{\"id\":\"machine-1\",\"machineName\":\"Studio-PC\",\"friendCode\":\"ABCD2345\"}}";
            }
            else if (path.EndsWith("/me", StringComparison.Ordinal))
            {
                if (RejectMe)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent(
                            "{\"success\":false,\"error\":\"Unauthorized.\"}",
                            Encoding.UTF8, "application/json"),
                    };
                }
                json = "{\"success\":true,\"device\":{\"id\":\"machine-1\",\"machineName\":\"Studio-PC\",\"friendCode\":\"ABCD2345\"}}";
            }
            else if (path.EndsWith("/friends", StringComparison.Ordinal))
            {
                json = "{\"success\":true,\"friends\":[{\"id\":\"machine-2\",\"machineName\":\"Friend-PC\",\"online\":true}],\"requests\":[],\"blocked\":[]}";
            }
            else
            {
                json = "{\"success\":true}";
            }

            await Task.Yield();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public void CapabilityWireNames_MatchTheBackendProtocol()
    {
        Assert.Equal("lobby.settings",
            ListenTogetherClient.CapabilityName(ListenTogetherCapability.LobbySettings));
        Assert.Equal("queue.removeOwn",
            ListenTogetherClient.CapabilityName(ListenTogetherCapability.QueueRemoveOwn));
        Assert.Equal(ListenTogetherCapability.PlaybackSeek,
            ListenTogetherClient.ParseCapability("playback.seek"));
        Assert.Throws<InvalidOperationException>(
            () => ListenTogetherClient.ParseCapability("not.a.capability"));
    }

    [Fact]
    public async Task Client_CreatesLobbyAndMapsMembersAndPermissions()
    {
        var config = EnabledConfig();
        var handler = new LobbyBackend();
        using var client = NewClient(config, handler);
        client.AutoPolling = false;

        var lobby = await client.CreateLobbyAsync("Friday", 320, 4);

        Assert.Equal("ABC123", lobby.Code);
        Assert.Equal("Friday", lobby.Name);
        Assert.Equal(ListenTogetherRole.Owner, client.State.MyRole);
        Assert.Contains(ListenTogetherCapability.LobbyEnd, client.State.Capabilities);
        Assert.Equal(2, lobby.Members.Count);
        Assert.Equal(ListenTogetherRole.CoHost, lobby.Members[1].Role);
        Assert.Single(client.State.Activity);
        Assert.Equal("member.join", client.State.Activity[0].Action);
        Assert.NotNull(client.State.Lobby?.Sync);
        Assert.True(client.Synchronizer.Samples >= 1);
        Assert.Equal("Friend-PC", client.State.Activity[0].ActorName);
        Assert.False(lobby.Members[1].PermissionOverrides[ListenTogetherCapability.QueueClear]);
        Assert.Equal("POST", handler.Methods[0]);
    }

    [Fact]
    public async Task Client_PermissionCommandSendsTheWireCapabilityName()
    {
        var config = EnabledConfig();
        var handler = new LobbyBackend();
        using var client = NewClient(config, handler);
        client.AutoPolling = false;
        await client.CreateLobbyAsync("Friday", 320, 4);

        await client.SetMemberPermissionAsync("machine-2",
            ListenTogetherCapability.QueueClear, false);

        Assert.Contains("\"capability\":\"queue.clear\"", handler.Bodies[^1]);
        Assert.Contains("\"allowed\":false", handler.Bodies[^1]);
    }

    [Fact]
    public async Task Client_LeaveClearsTheLobby()
    {
        var config = EnabledConfig();
        var handler = new LobbyBackend();
        using var client = NewClient(config, handler);
        client.AutoPolling = false;
        await client.CreateLobbyAsync("Friday", 320, 4);

        bool closed = await client.LeaveLobbyAsync();

        Assert.False(closed);
        Assert.Null(client.State.Lobby);
        Assert.Empty(client.State.Capabilities);
    }

    [Fact]
    public async Task Client_ClosedLobbyRefreshClearsStateAndExplainsWhy()
    {
        var config = EnabledConfig();
        var handler = new LobbyBackend { ClosedLobby = true };
        using var client = NewClient(config, handler);
        client.AutoPolling = false;
        await client.CreateLobbyAsync("Friday", 320, 4);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.RefreshLobbyAsync());

        Assert.Null(client.State.Lobby);
        Assert.Equal("This lobby has ended.", client.State.Error);
    }

    private static Config EnabledConfig() => new()
    {
        ListenTogetherEnabled = true,
        Address = "http://backend.test",
        ListenTogetherMachineId = Guid.NewGuid().ToString(),
        ListenTogetherDisplayName = "Studio-PC",
        ListenTogetherMachineToken = "token-123",
    };

    private static ListenTogetherClient NewClient(Config config, HttpMessageHandler handler) => new()
    {
        ConfigAccessor = () => config,
        ConfigUpdater = update => update(config),
        HttpClientOverride = new HttpClient(handler),
    };

    private sealed class LobbyBackend : HttpMessageHandler
    {
        public List<string> Methods { get; } = new();
        public List<string> Bodies { get; } = new();
        public bool ClosedLobby { get; set; }

        private const string Snapshot = """
            {"success":true,
             "lobby":{"id":"lobby-1","code":"ABC123","name":"Friday","hostMachineId":"machine-1",
               "maxMembers":4,"qualityKbps":320,"visibility":"code","version":2,
               "members":[
                 {"machineId":"machine-1","machineName":"Studio-PC","role":"owner","online":true,
                  "isHost":true,"permissionOverrides":{},"capabilities":["lobby.settings","lobby.end"]},
                 {"machineId":"machine-2","machineName":"Friend-PC","role":"cohost","online":true,
                  "isHost":false,"permissionOverrides":{"queue.clear":false},
                  "capabilities":["queue.add","queue.clear"]}
               ],
               "queue":[],"current":null,"isPlaying":false,"positionSeconds":0,"isClosed":false,
               "sync":{"sequence":5,"serverTimeMs":1,"hostUtcMs":1,"positionMs":0,
                 "playing":false,"trackId":""},
               "activity":[{"id":"a1","actorMachineId":"machine-2","actorName":"Friend-PC",
                 "action":"member.join","targetMachineId":"","targetName":"",
                 "createdAt":"2026-12-11T18:00:00"}]},
             "myRole":"owner","capabilities":["lobby.settings","lobby.end"]}
            """;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Methods.Add(request.Method.Method);
            if (request.Content != null)
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));

            if (ClosedLobby && path.EndsWith("/snapshot", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(
                        "{\"success\":false,\"error\":\"Lobby not found or already closed.\"}",
                        Encoding.UTF8, "application/json"),
                };
            }

            string json = path.EndsWith("/leave", StringComparison.Ordinal)
                ? "{\"success\":true,\"closed\":false}"
                : path.EndsWith("/invites", StringComparison.Ordinal)
                    ? "{\"success\":true,\"invites\":[]}"
                    : Snapshot;

            await Task.Yield();
            return new HttpResponseMessage(
                path.EndsWith("/lobbies", StringComparison.Ordinal) && request.Method == HttpMethod.Post
                    ? HttpStatusCode.Created
                    : HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public void Protocol_RoundTripsLobbyPayload()
    {
        var lobby = new ListenTogetherLobby
        {
            Id = "lobby-1",
            Code = "ABC123",
            Name = "Friday",
            HostMachineId = "machine-1",
            QualityKbps = 320,
            Members =
            {
                new ListenTogetherMember
                {
                    MachineId = "machine-1",
                    DisplayName = "Studio-PC",
                    Role = ListenTogetherRole.Owner,
                    IsHost = true,
                },
            },
            Queue =
            {
                new ListenTogetherQueueItem
                {
                    Id = "q1",
                    Title = "Song",
                    Artist = "Artist",
                    SourceMachineName = "Studio-PC",
                    AddedByName = "Sam",
                },
            },
        };

        var json = ListenTogetherProtocol.Serialize(lobby);
        var copy = ListenTogetherProtocol.Deserialize<ListenTogetherLobby>(json);

        Assert.NotNull(copy);
        Assert.Equal("ABC123", copy!.Code);
        Assert.Equal(320, copy.QualityKbps);
        Assert.Single(copy.Members);
        Assert.Single(copy.Queue);
        Assert.Equal("Sam", copy.Queue[0].AddedByName);
        Assert.True(ListenTogetherProtocol.IsCompatible(ListenTogetherProtocol.Version));
        Assert.False(ListenTogetherProtocol.IsCompatible(ListenTogetherProtocol.Version + 1));
    }
}
