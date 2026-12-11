using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>Roles understood by the ListenTogether lobby service.</summary>
[JsonConverter(typeof(StringEnumConverter))]
public enum ListenTogetherRole
{
    [EnumMember(Value = "owner")] Owner,
    [EnumMember(Value = "cohost")] CoHost,
    [EnumMember(Value = "moderator")] Moderator,
    [EnumMember(Value = "member")] Member,
    [EnumMember(Value = "guest")] Guest,
    [EnumMember(Value = "listener")] Listener,
}

/// <summary>A single server-enforced capability.</summary>
[JsonConverter(typeof(StringEnumConverter))]
public enum ListenTogetherCapability
{
    [EnumMember(Value = "lobby.settings")] LobbySettings,
    [EnumMember(Value = "lobby.invite")] LobbyInvite,
    [EnumMember(Value = "lobby.kick")] LobbyKick,
    [EnumMember(Value = "lobby.ban")] LobbyBan,
    [EnumMember(Value = "lobby.end")] LobbyEnd,
    [EnumMember(Value = "member.role")] MemberRole,
    [EnumMember(Value = "queue.add")] QueueAdd,
    [EnumMember(Value = "queue.removeOwn")] QueueRemoveOwn,
    [EnumMember(Value = "queue.removeAny")] QueueRemoveAny,
    [EnumMember(Value = "queue.reorder")] QueueReorder,
    [EnumMember(Value = "queue.clear")] QueueClear,
    [EnumMember(Value = "playback.playPause")] PlaybackPlayPause,
    [EnumMember(Value = "playback.skip")] PlaybackSkip,
    [EnumMember(Value = "playback.seek")] PlaybackSeek,
    [EnumMember(Value = "playback.repeat")] PlaybackRepeat,
    [EnumMember(Value = "playback.volume")] PlaybackVolume,
    [EnumMember(Value = "library.browse")] LibraryBrowse,
    [EnumMember(Value = "library.queue")] LibraryQueue,
}

public enum ListenTogetherConnectionState
{
    Disabled,
    Idle,
    Connecting,
    Connected,
    Reconnecting,
    Error,
}

/// <summary>A listener quality option published by the host.</summary>
public sealed record ListenTogetherQualityOption(int Kbps, string Label);

/// <summary>
/// Listener stream quality. The host chooses the published bitrate; listeners may
/// choose a lower local ceiling. 320 kbps is the product default.
/// </summary>
public static class ListenTogetherAudioQuality
{
    public const int DefaultKbps = 320;

    public static readonly IReadOnlyList<ListenTogetherQualityOption> Options =
    [
        new(192, "192 kbps"),
        new(256, "256 kbps"),
        new(320, "320 kbps (default)"),
        new(510, "510 kbps"),
    ];

    public static int Normalize(int kbps)
        => Options.Any(option => option.Kbps == kbps) ? kbps : DefaultKbps;

    public static string Label(int kbps)
        => Options.FirstOrDefault(option => option.Kbps == Normalize(kbps))?.Label ?? DefaultKbps + " kbps";
}

/// <summary>One member of a ListenTogether lobby.</summary>
public sealed class ListenTogetherMember
{
    [JsonProperty("machineId")]
    public string MachineId { get; set; } = string.Empty;

    [JsonProperty("machineName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonProperty("avatarUrl")]
    public string? AvatarUrl { get; set; }

    public ListenTogetherRole Role { get; set; } = ListenTogetherRole.Member;

    [JsonProperty("online")]
    public bool IsOnline { get; set; }

    [JsonProperty("isHost")]
    public bool IsHost { get; set; }

    [JsonProperty("isGuest")]
    public bool IsGuest { get; set; }

    [JsonProperty("permissionOverrides")]
    public Dictionary<ListenTogetherCapability, bool> PermissionOverrides { get; set; } = new();

    [JsonProperty("capabilities")]
    public List<ListenTogetherCapability> Capabilities { get; set; } = new();
}

/// <summary>A queue row built from any member's library.</summary>
public sealed class ListenTogetherQueueItem
{
    public string Id { get; set; } = string.Empty;
    public long Position { get; set; }
    public string SourceMachineId { get; set; } = string.Empty;
    public string SourceMachineName { get; set; } = string.Empty;
    public string SongId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public string? ArtworkUrl { get; set; }
    public string? AudioUrl { get; set; }
    public string FileKey { get; set; } = string.Empty;
    public string AddedByMachineId { get; set; } = string.Empty;
    public string AddedByName { get; set; } = string.Empty;
    public string Availability { get; set; } = "ready";
    public long Version { get; set; }
}

/// <summary>Sanitized library row published to the lobby. Never contains a path.</summary>
public sealed class ListenTogetherLibrarySong
{
    public string SongId { get; set; } = string.Empty;
    public string SourceMachineId { get; set; } = string.Empty;
    public string SourceMachineName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public string? ArtworkUrl { get; set; }
    public string FileKey { get; set; } = string.Empty;
    public string Availability { get; set; } = "ready";
}

/// <summary>Federated search hit, merged across local and remote libraries.</summary>
public sealed class ListenTogetherSearchResult
{
    public ListenTogetherLibrarySong Song { get; set; } = new();
    public bool IsLocal { get; set; }
    public List<string> Sources { get; set; } = new();
}

/// <summary>Host clock/playback sample published with each lobby snapshot.</summary>
public sealed class ListenTogetherSyncState
{
    public long Sequence { get; set; }
    public long ServerTimeMs { get; set; }
    public long HostUtcMs { get; set; }
    public long PositionMs { get; set; }
    public bool Playing { get; set; }
    public string TrackId { get; set; } = string.Empty;
}

/// <summary>Lobby header/member/queue snapshot pushed to every client.</summary>
public sealed class ListenTogetherLobby
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string HostMachineId { get; set; } = string.Empty;
    public int MaxMembers { get; set; } = 8;
    public int QualityKbps { get; set; } = ListenTogetherAudioQuality.DefaultKbps;
    public string Visibility { get; set; } = "code";
    public long Version { get; set; }
    public List<ListenTogetherMember> Members { get; set; } = new();
    public List<ListenTogetherQueueItem> Queue { get; set; } = new();
    public ListenTogetherQueueItem? Current { get; set; }
    public bool IsPlaying { get; set; }
    public double PositionSeconds { get; set; }
    public ListenTogetherSyncState? Sync { get; set; }
    public bool IsClosed { get; set; }
}

public sealed class ListenTogetherSelf
{
    public string MachineId { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string FriendCode { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
}

public sealed class ListenTogetherFriend
{
    public string Id { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public bool Online { get; set; }
}

public sealed class ListenTogetherFriendRequest
{
    public string Id { get; set; } = string.Empty;
    public string FromDevice { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public DateTime? CreatedAt { get; set; }
}

public sealed class ListenTogetherActivity
{
    public string Id { get; set; } = string.Empty;
    public string ActorMachineId { get; set; } = string.Empty;
    public string ActorName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string TargetMachineId { get; set; } = string.Empty;
    public string TargetName { get; set; } = string.Empty;
    public DateTime? CreatedAt { get; set; }
}

public sealed class ListenTogetherLobbyInvite
{
    public string Id { get; set; } = string.Empty;
    public string LobbyId { get; set; } = string.Empty;
    public string LobbyCode { get; set; } = string.Empty;
    public string LobbyName { get; set; } = string.Empty;
    public string FromDevice { get; set; } = string.Empty;
    public string FromName { get; set; } = string.Empty;
    public DateTime? CreatedAt { get; set; }
}

public sealed class ListenTogetherLobbyPreview
{
    public string Id { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string OwnerDevice { get; set; } = string.Empty;
    public int MemberCount { get; set; }
    public int MaxMembers { get; set; }
    public int QualityKbps { get; set; } = ListenTogetherAudioQuality.DefaultKbps;
    public string Visibility { get; set; } = "code";
}

/// <summary>Public state exposed to the UI/API without leaking local paths.</summary>
public sealed class ListenTogetherState
{
    public bool Enabled { get; set; }
    public bool Beta => true;
    public int QualityKbps { get; set; } = ListenTogetherAudioQuality.DefaultKbps;
    public ListenTogetherConnectionState Connection { get; set; } = ListenTogetherConnectionState.Disabled;
    public ListenTogetherSelf? Self { get; set; }
    public List<ListenTogetherFriend> Friends { get; set; } = new();
    public List<ListenTogetherFriendRequest> Requests { get; set; } = new();
    public List<string> Blocked { get; set; } = new();
    public List<ListenTogetherLobbyInvite> Invites { get; set; } = new();
    public List<ListenTogetherActivity> Activity { get; set; } = new();
    public ListenTogetherLobby? Lobby { get; set; }
    public ListenTogetherRole MyRole { get; set; } = ListenTogetherRole.Member;
    public List<ListenTogetherCapability> Capabilities { get; set; } = new();
    public bool IsRelayLive { get; set; }
    public bool IsListening { get; set; }
    public float ListenerVolume { get; set; } = 1f;
    public string? RelayError { get; set; }
    public string? Error { get; set; }
}
