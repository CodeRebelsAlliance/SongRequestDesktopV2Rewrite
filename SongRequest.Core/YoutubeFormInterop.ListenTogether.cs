using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite.ListenTogether;

namespace SongRequestDesktopV2Rewrite;

public partial class YoutubeFormInterop
{
    private ListenTogetherClient? _listenTogetherClient;
    private ListenTogetherLibraryService? _listenTogetherLibrary;
    private ListenTogetherHostCoordinator? _listenTogetherHost;
    private ListenTogetherAudioRelay? _listenTogetherRelay;
    private ListenTogetherListenerAudioPlayer? _listenTogetherListener;
    private ListenTogetherHostQueueSync? _listenTogetherQueueSync;
    private string? _queueSyncLobbyId;
    private readonly HashSet<string> _publishedLibraryLobbies = new(StringComparer.Ordinal);
    private string? _relayLobbyId;
    private bool _stoppingListenTogetherAudio;

    private ListenTogetherClient ListenTogether
    {
        get
        {
            if (_listenTogetherClient == null)
            {
                _listenTogetherClient = new ListenTogetherClient();
                _listenTogetherClient.StateChanged += state =>
                {
                    try
                    {
                        if (state.Lobby != null) ApplyListenTogetherLobby(state.Lobby);
                        else if (!_stoppingListenTogetherAudio) StopListenTogetherAudio();
                        MusicPlayerSendEvent("listenTogetherState", CamelCase(state));
                    }
                    catch { }
                };
            }
            return _listenTogetherClient;
        }
    }

    private ListenTogetherLibraryService ListenTogetherLibrary
        => _listenTogetherLibrary ??= new ListenTogetherLibraryService(
            _libraryService, ListenTogether,
            () => ConfigService.Instance.Current?.ListenTogetherMachineId,
            () => ConfigService.Instance.Current?.ListenTogetherDisplayName);

    private ListenTogetherHostCoordinator ListenTogetherHost
        => _listenTogetherHost ??= new ListenTogetherHostCoordinator(
            _ytForm.Music, ListenTogetherLibrary,
            () => ConfigService.Instance.Current?.ListenTogetherMachineId);

    private ListenTogetherHostQueueSync ListenTogetherQueueSync
        => _listenTogetherQueueSync ??= new ListenTogetherHostQueueSync(
            _ytForm.Music, ListenTogether, ListenTogetherLibrary,
            () => ConfigService.Instance.Current?.ListenTogetherMachineId,
            () => ConfigService.Instance.Current?.ListenTogetherDisplayName);

    private ListenTogetherAudioRelay ListenTogetherRelay
    {
        get
        {
            if (_listenTogetherRelay == null)
            {
                _listenTogetherRelay = new ListenTogetherAudioRelay(
                    _ytForm.Music, ListenTogether);
                _listenTogetherRelay.StatusChanged += () =>
                {
                    ListenTogether.SetRelayStatus(
                        _listenTogetherRelay.IsLive, _listenTogetherRelay.LastError);
                    if (!_listenTogetherRelay.IsLive &&
                        !string.IsNullOrWhiteSpace(_listenTogetherRelay.LastError))
                        _relayLobbyId = null;
                    NotifyListenTogetherState();
                };
            }
            return _listenTogetherRelay;
        }
    }

    private ListenTogetherListenerAudioPlayer ListenTogetherListener
    {
        get
        {
            if (_listenTogetherListener == null)
            {
                _listenTogetherListener = new ListenTogetherListenerAudioPlayer();
                _listenTogetherListener.StatusChanged += () =>
                {
                    ListenTogether.SetListeningStatus(
                        _listenTogetherListener.IsPlaying,
                        _listenTogetherListener.LastError);
                    NotifyListenTogetherState();
                };
            }
            return _listenTogetherListener;
        }
    }

    private void StopListenTogetherAudio()
    {
        if (_stoppingListenTogetherAudio) return;
        _stoppingListenTogetherAudio = true;
        try
        {
            _listenTogetherRelay?.Stop();
            _listenTogetherListener?.Stop();
            _listenTogetherQueueSync?.Stop();
            _queueSyncLobbyId = null;
            if (_ytForm.Music != null) _ytForm.Music.PrefetchAhead = 1;
            _relayLobbyId = null;
            ListenTogether.SetRelayStatus(false);
            ListenTogether.SetListeningStatus(false);
        }
        finally
        {
            _stoppingListenTogetherAudio = false;
        }
    }

    private void StartHostQueueSyncIfNeeded(ListenTogetherLobby lobby)
    {
        string? self = ConfigService.Instance.Current?.ListenTogetherMachineId;
        if (!string.Equals(lobby.HostMachineId, self, StringComparison.Ordinal))
        {
            _listenTogetherQueueSync?.Stop();
            _queueSyncLobbyId = null;
            return;
        }
        if (_queueSyncLobbyId == lobby.Id) return;
        _queueSyncLobbyId = lobby.Id;
        ListenTogetherQueueSync.Start(lobby.Id);
    }

    private void StartHostRelayIfNeeded()
    {
        var lobby = ListenTogether.State.Lobby;
        if (lobby == null || lobby.IsClosed) return;
        string? self = ConfigService.Instance.Current?.ListenTogetherMachineId;
        if (!string.Equals(lobby.HostMachineId, self, StringComparison.Ordinal)) return;
        if (_relayLobbyId == lobby.Id && _listenTogetherRelay != null) return;
        _relayLobbyId = lobby.Id;
        ListenTogetherRelay.Start(lobby.Id, lobby.QualityKbps);
    }

    private async Task PublishLibraryAndArtworkAsync(string lobbyId)
    {
        try
        {
            await ListenTogetherLibrary.PublishLibraryAsync(lobbyId);
            await ListenTogetherLibrary.UploadLibraryArtworkAsync(lobbyId);
        }
        catch
        {
            // Publishing is retried from the lobby poll.
            _publishedLibraryLobbies.Remove(lobbyId);
        }
    }

    private void ApplyListenTogetherLobby(ListenTogetherLobby? lobby)
    {
        if (lobby == null || lobby.IsClosed) return;
        try { RunOnUi(() => ListenTogetherHost.Apply(lobby)); } catch { }
        _ = ListenTogetherLibrary.UploadQueueArtworkAsync(lobby.Id, lobby);
        _ = ListenTogetherLibrary.UploadQueueAudioAsync(lobby.Id, lobby, lobby.QualityKbps);
        if (_publishedLibraryLobbies.Add(lobby.Id))
            _ = PublishLibraryAndArtworkAsync(lobby.Id);
        else
            _ = ListenTogetherLibrary.UploadLibraryArtworkAsync(lobby.Id);
        StartHostQueueSyncIfNeeded(lobby);
        StartHostRelayIfNeeded();
    }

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
                    if (!enabled) StopListenTogetherAudio();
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

                case "listenTogetherPreviewLobby":
                {
                    var preview = await ListenTogether.PreviewLobbyAsync(
                        msg["code"]?.ToString() ?? string.Empty);
                    return new { success = true, preview = CamelCase(preview) };
                }

                case "listenTogetherCreateLobby":
                    ApplyListenTogetherLobby(await ListenTogether.CreateLobbyAsync(
                        msg["name"]?.ToString() ?? string.Empty,
                        msg["qualityKbps"]?.ToObject<int?>(),
                        msg["maxMembers"]?.ToObject<int>() ?? 8,
                        msg["visibility"]?.ToString() ?? "code"));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherJoinLobby":
                    ApplyListenTogetherLobby(await ListenTogether.JoinLobbyAsync(
                        msg["code"]?.ToString() ?? string.Empty,
                        msg["role"]?.ToString() ?? "member"));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherGetLobby":
                    await ListenTogether.RefreshLobbyAsync(msg["lobbyId"]?.ToString());
                    ApplyListenTogetherLobby(ListenTogether.State.Lobby);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherLeaveLobby":
                    await ListenTogether.LeaveLobbyAsync(msg["lobbyId"]?.ToString());
                    StopListenTogetherAudio();
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherEndLobby":
                    await ListenTogether.EndLobbyAsync(msg["lobbyId"]?.ToString());
                    StopListenTogetherAudio();
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherUpdateLobby":
                    await ListenTogether.UpdateLobbySettingsAsync(
                        msg["lobbyId"]?.ToString(),
                        msg["name"]?.ToString(),
                        msg["qualityKbps"]?.ToObject<int?>(),
                        msg["maxMembers"]?.ToObject<int?>(),
                        msg["visibility"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherSetMemberRole":
                    await ListenTogether.SetMemberRoleAsync(
                        msg["machineId"]?.ToString() ?? string.Empty,
                        msg["role"]?.ToString() ?? "member",
                        msg["lobbyId"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherSetMemberPermission":
                    await ListenTogether.SetMemberPermissionAsync(
                        msg["machineId"]?.ToString() ?? string.Empty,
                        ListenTogetherClient.ParseCapability(msg["capability"]?.ToString()),
                        msg["allowed"]?.ToObject<bool>() ?? false,
                        msg["lobbyId"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherKickMember":
                    await ListenTogether.KickMemberAsync(
                        msg["machineId"]?.ToString() ?? string.Empty,
                        msg["lobbyId"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherInviteFriend":
                    await ListenTogether.InviteFriendAsync(
                        msg["machineId"]?.ToString() ?? string.Empty,
                        msg["lobbyId"]?.ToString());
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherGetInvites":
                    await ListenTogether.RefreshInvitesAsync();
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherDismissInvite":
                    await ListenTogether.DismissInviteAsync(
                        msg["inviteId"]?.ToString() ?? string.Empty);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherPublishLibrary":
                {
                    string lobbyId = msg["lobbyId"]?.ToString()
                        ?? ListenTogether.State.Lobby?.Id ?? string.Empty;
                    int count = await ListenTogetherLibrary.PublishLibraryAsync(lobbyId);
                    return new { success = true, count };
                }

                case "listenTogetherSearchLibrary":
                {
                    string lobbyId = msg["lobbyId"]?.ToString()
                        ?? ListenTogether.State.Lobby?.Id ?? string.Empty;
                    var results = await ListenTogetherLibrary.SearchAsync(
                        lobbyId, msg["query"]?.ToString() ?? string.Empty,
                        msg["limit"]?.ToObject<int>() ?? 50);
                    return new { success = true, results = CamelCase(results) };
                }

                case "listenTogetherAddToQueue":
                    ApplyListenTogetherLobby(await ListenTogether.AddQueueItemAsync(
                        LobbyId(msg),
                        msg["sourceMachineId"]?.ToString() ?? string.Empty,
                        msg["songId"]?.ToString() ?? string.Empty,
                        msg["expectedVersion"]?.ToObject<long?>()));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherRemoveFromQueue":
                    ApplyListenTogetherLobby(await ListenTogether.RemoveQueueItemAsync(
                        LobbyId(msg), msg["itemId"]?.ToString() ?? string.Empty,
                        msg["expectedVersion"]?.ToObject<long?>()));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherMoveQueueItem":
                    ApplyListenTogetherLobby(await ListenTogether.MoveQueueItemAsync(
                        LobbyId(msg), msg["itemId"]?.ToString() ?? string.Empty,
                        msg["position"]?.ToObject<int>() ?? 1,
                        msg["expectedVersion"]?.ToObject<long?>()));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherClearQueue":
                    ApplyListenTogetherLobby(await ListenTogether.ClearQueueAsync(
                        LobbyId(msg), msg["expectedVersion"]?.ToObject<long?>()));
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherGetQueue":
                    await ListenTogether.RefreshLobbyAsync(LobbyId(msg));
                    ApplyListenTogetherLobby(ListenTogether.State.Lobby);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherStartRelay":
                {
                    var lobby = ListenTogether.State.Lobby;
                    if (lobby == null) throw new InvalidOperationException("Join a lobby first.");
                    string? self = ConfigService.Instance.Current?.ListenTogetherMachineId;
                    if (!string.Equals(lobby.HostMachineId, self, StringComparison.Ordinal))
                        throw new InvalidOperationException("Only the host publishes audio.");
                    _relayLobbyId = lobby.Id;
                    ListenTogetherRelay.Start(lobby.Id, lobby.QualityKbps);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };
                }

                case "listenTogetherStopRelay":
                    _listenTogetherRelay?.Stop();
                    _relayLobbyId = null;
                    ListenTogether.SetRelayStatus(false);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherStartListening":
                {
                    var lobby = ListenTogether.State.Lobby;
                    if (lobby == null) throw new InvalidOperationException("Join a lobby first.");
                    string token = await ListenTogether.GetStreamTokenAsync(lobby.Id);
                    float volume = ConfigService.Instance.Current?.ListenTogetherListenerVolume ?? 1f;
                    ListenTogetherListener.Volume = volume;
                    bool started = ListenTogetherListener.Start(
                        ListenTogether.BuildStreamUrl(lobby.Id, token));
                    ListenTogether.SetListeningStatus(started, ListenTogetherListener.LastError);
                    NotifyListenTogetherState();
                    return new { success = started, state = CamelCase(ListenTogether.State) };
                }

                case "listenTogetherStopListening":
                    _listenTogetherListener?.Stop();
                    ListenTogether.SetListeningStatus(false);
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };

                case "listenTogetherGetDiagnostics":
                    return new
                    {
                        success = true,
                        diagnostics = ListenTogetherDiagnostics.Snapshot(),
                    };

                case "listenTogetherSetListenerVolume":
                {
                    float volume = (float)(msg["volume"]?.ToObject<double>() ?? 1.0);
                    ListenTogether.SetListenerVolume(volume);
                    if (_listenTogetherListener != null)
                        _listenTogetherListener.Volume = volume;
                    NotifyListenTogetherState();
                    return new { success = true, state = CamelCase(ListenTogether.State) };
                }

                default:
                    return new { error = $"Unknown ListenTogether command: {method}" };
            }
        }
        catch (Exception ex)
        {
            return new { error = ex.Message };
        }
    }

    private string LobbyId(JObject msg)
    {
        string id = msg["lobbyId"]?.ToString() ?? ListenTogether.State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        return id;
    }

    private void NotifyListenTogetherState()
        => MusicPlayerSendEvent("listenTogetherState", CamelCase(ListenTogether.State));
}
