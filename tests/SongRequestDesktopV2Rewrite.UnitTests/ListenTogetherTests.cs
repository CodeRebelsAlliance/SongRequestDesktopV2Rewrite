using System.Collections.Generic;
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
