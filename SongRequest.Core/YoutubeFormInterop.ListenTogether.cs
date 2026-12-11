using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite.ListenTogether;

namespace SongRequestDesktopV2Rewrite;

public partial class YoutubeFormInterop
{
    private ListenTogetherClient? _listenTogetherClient;

    private ListenTogetherClient ListenTogether
        => _listenTogetherClient ??= new ListenTogetherClient();

    /// <summary>
    /// Thin command adapter for the web UI/API. The actual identity, friends,
    /// lobby and audio logic lives in the ListenTogether modules.
    /// </summary>
    private async Task<object> HandleListenTogetherCommandAsync(string method, JObject msg)
    {
        try
        {
            switch (method)
            {
                case "listenTogetherGetState":
                    ListenTogether.RefreshFromConfig();
                    return CamelCase(ListenTogether.State) ?? new JObject();

                case "listenTogetherSetEnabled":
                {
                    bool enabled = msg["enabled"]?.ToObject<bool>() ?? false;
                    ListenTogether.SetEnabled(enabled);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };
                }

                case "listenTogetherSetQuality":
                {
                    int kbps = msg["kbps"]?.ToObject<int>()
                        ?? msg["qualityKbps"]?.ToObject<int>()
                        ?? ListenTogetherAudioQuality.DefaultKbps;
                    ListenTogether.SetQuality(kbps);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };
                }

                case "listenTogetherEnsureRegistered":
                    await ListenTogether.EnsureRegisteredAsync(
                        msg["machineName"]?.ToString(), msg["avatar"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherUpdateProfile":
                    await ListenTogether.UpdateProfileAsync(
                        msg["machineName"]?.ToString() ?? string.Empty,
                        msg["avatar"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherGetFriends":
                    await ListenTogether.RefreshFriendsAsync();
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherAddFriend":
                    await ListenTogether.SendFriendRequestAsync(
                        msg["friendCode"]?.ToString() ?? string.Empty,
                        msg["message"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherAcceptFriend":
                    await ListenTogether.AcceptFriendRequestAsync(
                        msg["requestId"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherRemoveFriend":
                    await ListenTogether.RemoveFriendAsync(
                        msg["friendId"]?.ToString() ?? msg["machineId"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherBlockFriend":
                    await ListenTogether.BlockAsync(
                        msg["machineId"]?.ToString() ?? string.Empty,
                        msg["reason"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherUnblockFriend":
                    await ListenTogether.UnblockAsync(
                        msg["machineId"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                default:
                    return new { error = $"Unknown ListenTogether command: {method}" };
            }
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private void NotifyListenTogetherState()
        => MusicPlayerSendEvent("listenTogetherState", CamelCase(ListenTogether.State));
}
