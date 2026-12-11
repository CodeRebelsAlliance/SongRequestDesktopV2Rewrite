using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Client-side mirror of the backend capability matrix. The server is still the
/// authority; this only keeps buttons/commands honest before a round-trip.
/// </summary>
public static class ListenTogetherPermissions
{
    private static readonly ListenTogetherCapability[] MemberCapabilities =
    [
        ListenTogetherCapability.QueueAdd,
        ListenTogetherCapability.QueueRemoveOwn,
        ListenTogetherCapability.LibraryBrowse,
        ListenTogetherCapability.LibraryQueue,
    ];

    private static readonly ListenTogetherCapability[] ModeratorCapabilities =
    [
        .. MemberCapabilities,
        ListenTogetherCapability.QueueRemoveAny,
        ListenTogetherCapability.QueueReorder,
        ListenTogetherCapability.QueueClear,
        ListenTogetherCapability.PlaybackSkip,
        ListenTogetherCapability.LobbyKick,
    ];

    private static readonly ListenTogetherCapability[] CoHostCapabilities =
    [
        .. ModeratorCapabilities,
        ListenTogetherCapability.LobbySettings,
        ListenTogetherCapability.LobbyInvite,
        ListenTogetherCapability.LobbyBan,
        ListenTogetherCapability.MemberRole,
        ListenTogetherCapability.PlaybackPlayPause,
        ListenTogetherCapability.PlaybackSeek,
        ListenTogetherCapability.PlaybackRepeat,
        ListenTogetherCapability.PlaybackVolume,
    ];

    public static IReadOnlySet<ListenTogetherCapability> ForRole(ListenTogetherRole role) => role switch
    {
        ListenTogetherRole.Owner => Enum.GetValues<ListenTogetherCapability>().ToHashSet(),
        ListenTogetherRole.CoHost => CoHostCapabilities.ToHashSet(),
        ListenTogetherRole.Moderator => ModeratorCapabilities.ToHashSet(),
        ListenTogetherRole.Member => MemberCapabilities.ToHashSet(),
        ListenTogetherRole.Guest => new HashSet<ListenTogetherCapability>
        {
            ListenTogetherCapability.LibraryBrowse,
        },
        _ => new HashSet<ListenTogetherCapability>(),
    };

    public static bool Can(
        ListenTogetherRole role,
        IReadOnlyDictionary<ListenTogetherCapability, bool>? overrides,
        ListenTogetherCapability capability)
    {
        if (overrides != null && overrides.TryGetValue(capability, out var allowed))
            return allowed;
        return ForRole(role).Contains(capability);
    }

    public static bool Can(ListenTogetherMember? member, ListenTogetherCapability capability)
        => member != null && Can(member.Role, member.PermissionOverrides, capability);
}
