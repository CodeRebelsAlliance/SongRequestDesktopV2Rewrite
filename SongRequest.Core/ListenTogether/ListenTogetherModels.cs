using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>Roles understood by the ListenTogether lobby service.</summary>
public enum ListenTogetherRole
{
    Owner,
    CoHost,
    Moderator,
    Member,
    Guest,
    Listener,
}

/// <summary>A single server-enforced capability.</summary>
public enum ListenTogetherCapability
{
    LobbySettings,
    LobbyInvite,
    LobbyKick,
    LobbyBan,
    LobbyEnd,
    MemberRole,
    QueueAdd,
    QueueRemoveOwn,
    QueueRemoveAny,
    QueueReorder,
    QueueClear,
    PlaybackPlayPause,
    PlaybackSkip,
    PlaybackSeek,
    PlaybackRepeat,
    PlaybackVolume,
    LibraryBrowse,
    LibraryQueue,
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
    public string MachineId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public ListenTogetherRole Role { get; set; } = ListenTogetherRole.Member;
    public bool IsOnline { get; set; }
    public bool IsHost { get; set; }
    public bool IsGuest { get; set; }
    public Dictionary<ListenTogetherCapability, bool> PermissionOverrides { get; set; } = new();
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
    public string FileKey { get; set; } = string.Empty;
    public string AddedByMachineId { get; set; } = string.Empty;
    public string AddedByName { get; set; } = string.Empty;
    public string Availability { get; set; } = "ready";
    public long Version { get; set; }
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
    public long Version { get; set; }
    public List<ListenTogetherMember> Members { get; set; } = new();
    public List<ListenTogetherQueueItem> Queue { get; set; } = new();
    public ListenTogetherQueueItem? Current { get; set; }
    public bool IsPlaying { get; set; }
    public double PositionSeconds { get; set; }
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
    public ListenTogetherLobby? Lobby { get; set; }
    public string? Error { get; set; }
}
