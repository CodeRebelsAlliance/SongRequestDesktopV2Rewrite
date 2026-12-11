using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Desktop ListenTogether identity/friends client. Network access is only made
/// after the beta flag is enabled; lobby/queue/audio state is added in later
/// milestones behind the same client.
/// </summary>
public sealed class ListenTogetherClient : IDisposable
{
    private readonly object _sync = new();
    private ListenTogetherState _state = new();
    public ListenTogetherStreamSynchronizer Synchronizer { get; } = new();
    private int _disposed;

    public Func<Config?> ConfigAccessor { get; set; } = () => ConfigService.Instance.Current;
    public Action<Action<Config>> ConfigUpdater { get; set; } = updater => ConfigService.Instance.Update(updater);

    /// <summary>Test seam; when set, no shared client is created.</summary>
    public HttpClient? HttpClientOverride { get; set; }

    public event Action<ListenTogetherState>? StateChanged;

    public ListenTogetherState State
    {
        get { lock (_sync) return Clone(_state); }
    }

    public ListenTogetherClient()
    {
        RefreshFromConfig();
    }

    /// <summary>Only the app singleton persists the machine token; test configs do not.</summary>
    private bool UsesPersistentTokenStore
        => ReferenceEquals(ConfigAccessor(), ConfigService.Instance.Current);

    public void RefreshFromConfig()
    {
        var cfg = ConfigAccessor();
        bool enabled = cfg?.ListenTogetherEnabled == true;
        if (!enabled) StopLobbyPolling();
        UpdateState(state =>
        {
            state.Enabled = enabled;
            state.QualityKbps = ListenTogetherAudioQuality.Normalize(
                cfg?.ListenTogetherQualityKbps ?? ListenTogetherAudioQuality.DefaultKbps);
            state.Connection = enabled
                ? ListenTogetherConnectionState.Idle
                : ListenTogetherConnectionState.Disabled;
            if (!enabled)
            {
                state.Lobby = null;
                state.Capabilities = new List<ListenTogetherCapability>();
                state.Invites = new List<ListenTogetherLobbyInvite>();
            }
            state.Self = BuildSelf(cfg);
            state.ListenerVolume = Math.Clamp(
                cfg?.ListenTogetherListenerVolume ?? 1f, 0f, 1f);
        });
    }

    public void SetEnabled(bool enabled)
    {
        ConfigUpdater(cfg => cfg.ListenTogetherEnabled = enabled);
        if (!enabled) StopLobbyPolling();
        UpdateState(state =>
        {
            state.Enabled = enabled;
            state.Connection = enabled
                ? ListenTogetherConnectionState.Idle
                : ListenTogetherConnectionState.Disabled;
            state.Error = null;
            if (!enabled)
            {
                state.Lobby = null;
                state.Capabilities = new List<ListenTogetherCapability>();
                state.Invites = new List<ListenTogetherLobbyInvite>();
            }
            state.Self = BuildSelf(ConfigAccessor());
        });
    }

    public void SetQuality(int kbps)
    {
        int normalized = ListenTogetherAudioQuality.Normalize(kbps);
        ConfigUpdater(cfg => cfg.ListenTogetherQualityKbps = normalized);
        UpdateState(state => state.QualityKbps = normalized);
    }

    public void SetRelayStatus(bool live, string? error = null)
        => UpdateState(state =>
        {
            state.IsRelayLive = live;
            state.RelayError = error;
        });

    public void SetListeningStatus(bool listening, string? error = null)
        => UpdateState(state =>
        {
            state.IsListening = listening;
            state.RelayError = error;
        });

    public void SetListenerVolume(float volume)
    {
        float normalized = Math.Clamp(float.IsNaN(volume) ? 1f : volume, 0f, 1f);
        ConfigUpdater(cfg => cfg.ListenTogetherListenerVolume = normalized);
        UpdateState(state => state.ListenerVolume = normalized);
    }

    /// <summary>
    /// Registers this machine the first time ListenTogether is used, or refreshes
    /// the profile when it already has a token.
    /// </summary>
    public async Task EnsureRegisteredAsync(string? machineName = null,
        string? avatarDataUrl = null, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var cfg = ConfigAccessor();
        if (cfg == null) throw new InvalidOperationException("Configuration is not available.");

        if (string.IsNullOrWhiteSpace(cfg.ListenTogetherMachineId))
        {
            string id = Guid.NewGuid().ToString();
            ConfigUpdater(c => c.ListenTogetherMachineId = id);
        }
        if (string.IsNullOrWhiteSpace(cfg.ListenTogetherDisplayName))
        {
            string name = string.IsNullOrWhiteSpace(machineName)
                ? Environment.MachineName
                : machineName!.Trim();
            ConfigUpdater(c => c.ListenTogetherDisplayName = name);
        }

        cfg = ConfigAccessor()!;
        string machineToken = cfg.ListenTogetherMachineToken;
        if (string.IsNullOrWhiteSpace(machineToken) && UsesPersistentTokenStore)
            machineToken = ListenTogetherTokenStore.Load();
        if (!string.IsNullOrWhiteSpace(machineToken))
        {
            if (UsesPersistentTokenStore) ListenTogetherTokenStore.Save(machineToken);
            if (string.IsNullOrWhiteSpace(cfg.ListenTogetherMachineToken))
                ConfigUpdater(c => c.ListenTogetherMachineToken = machineToken);
            try
            {
                var me = await SendAsync(HttpMethod.Get, "/me", null, authorized: true,
                    cancellationToken).ConfigureAwait(false);
                var current = me["device"] as JObject ?? new JObject();
                UpdateState(state => ApplySelf(state, current, cfg.ListenTogetherMachineId));
                await RefreshFriendsAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (InvalidOperationException)
            {
                // A stale token (backend reset, rotated token, changed database)
                // must not strand the feature. Drop it and register again below.
                ListenTogetherTokenStore.Clear();
                ConfigUpdater(c => c.ListenTogetherMachineToken = string.Empty);
                cfg = ConfigAccessor()!;
            }
        }

        var body = new JObject
        {
            ["machineId"] = cfg.ListenTogetherMachineId,
            ["machineName"] = machineName ?? cfg.ListenTogetherDisplayName,
            ["avatar"] = avatarDataUrl,
        };
        var result = await SendAsync(HttpMethod.Post, "/devices/register", body, authorized: false,
            cancellationToken).ConfigureAwait(false);
        string token = result["token"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("The backend did not return a machine token.");

        var device = result["device"] as JObject ?? new JObject();
        if (UsesPersistentTokenStore) ListenTogetherTokenStore.Save(token);
        ConfigUpdater(c =>
        {
            c.ListenTogetherMachineToken = token;
            c.ListenTogetherMachineId = device["id"]?.ToString() ?? c.ListenTogetherMachineId;
            c.ListenTogetherDisplayName = device["machineName"]?.ToString() ?? c.ListenTogetherDisplayName;
            c.ListenTogetherAvatarUrl = device["avatarUrl"]?.ToString() ?? c.ListenTogetherAvatarUrl;
        });
        UpdateState(state => ApplySelf(state, device, cfg.ListenTogetherMachineId));
        await RefreshFriendsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateProfileAsync(string machineName, string? avatarDataUrl = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject
        {
            ["machineName"] = machineName,
            ["avatar"] = avatarDataUrl,
        };
        var result = await SendAsync(HttpMethod.Patch, "/me", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        var device = result["device"] as JObject ?? new JObject();
        ConfigUpdater(c =>
        {
            c.ListenTogetherDisplayName = device["machineName"]?.ToString() ?? machineName;
            c.ListenTogetherAvatarUrl = device["avatarUrl"]?.ToString() ?? c.ListenTogetherAvatarUrl;
        });
        UpdateState(state => ApplySelf(state, device, ConfigAccessor()?.ListenTogetherMachineId));
    }

    public async Task RefreshFriendsAsync(CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Get, "/friends", null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => ApplyFriends(state, result));
    }

    public async Task SendFriendRequestAsync(string friendCode, string message = "",
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["friendCode"] = friendCode, ["message"] = message };
        await SendAsync(HttpMethod.Post, "/friends/request", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        await RefreshFriendsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AcceptFriendRequestAsync(string requestId,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["requestId"] = requestId };
        var result = await SendAsync(HttpMethod.Post, "/friends/accept", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => ApplyFriends(state, result));
    }

    public async Task RemoveFriendAsync(string friendId, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Delete, "/friends/" + Uri.EscapeDataString(friendId),
            null, authorized: true, cancellationToken).ConfigureAwait(false);
        UpdateState(state => ApplyFriends(state, result));
    }

    public async Task BlockAsync(string machineId, string reason = "",
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["machineId"] = machineId, ["reason"] = reason };
        var result = await SendAsync(HttpMethod.Post, "/friends/block", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => ApplyFriends(state, result));
    }

    public async Task UnblockAsync(string machineId, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Delete,
            "/friends/block/" + Uri.EscapeDataString(machineId), null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => ApplyFriends(state, result));
    }

    public async Task<ListenTogetherLobbyPreview> PreviewLobbyAsync(string code,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Get,
            "/lobbies/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()),
            null, authorized: true, cancellationToken).ConfigureAwait(false);
        return new ListenTogetherLobbyPreview
        {
            Id = result["id"]?.ToString() ?? string.Empty,
            Code = result["code"]?.ToString() ?? string.Empty,
            Name = result["name"]?.ToString() ?? string.Empty,
            OwnerDevice = result["ownerDevice"]?.ToString() ?? string.Empty,
            MemberCount = result["memberCount"]?.ToObject<int>() ?? 0,
            MaxMembers = result["maxMembers"]?.ToObject<int>() ?? 8,
            QualityKbps = ListenTogetherAudioQuality.Normalize(
                result["qualityKbps"]?.ToObject<int>() ?? ListenTogetherAudioQuality.DefaultKbps),
            Visibility = result["visibility"]?.ToString() ?? "code",
        };
    }

    public async Task<ListenTogetherLobby> CreateLobbyAsync(string name,
        int? qualityKbps = null, int maxMembers = 8, string visibility = "code",
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject
        {
            ["name"] = name,
            ["qualityKbps"] = qualityKbps ?? ConfigAccessor()?.ListenTogetherQualityKbps
                ?? ListenTogetherAudioQuality.DefaultKbps,
            ["maxMembers"] = maxMembers,
            ["visibility"] = visibility,
        };
        var result = await SendAsync(HttpMethod.Post, "/lobbies", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        var lobby = ApplyLobbySnapshot(result);
        if (AutoPolling) StartLobbyPolling();
        return lobby;
    }

    public async Task<ListenTogetherLobby> JoinLobbyAsync(string code, string role = "member",
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["role"] = role };
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant()) + "/join",
            body, authorized: true, cancellationToken).ConfigureAwait(false);
        var lobby = ApplyLobbySnapshot(result);
        if (AutoPolling) StartLobbyPolling();
        return lobby;
    }

    public async Task<ListenTogetherLobby> RefreshLobbyAsync(string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        try
        {
            var result = await SendAsync(HttpMethod.Get,
                "/lobbies/" + Uri.EscapeDataString(id) + "/snapshot", null, authorized: true,
                cancellationToken).ConfigureAwait(false);
            return ApplyLobbySnapshot(result);
        }
        catch (InvalidOperationException ex) when (IsClosedLobbyError(ex.Message))
        {
            ClearLobby("This lobby has ended.");
            throw;
        }
    }

    public async Task<bool> LeaveLobbyAsync(string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(id) + "/leave", null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        bool closed = result["closed"]?.ToObject<bool>() ?? false;
        ClearLobby(closed ? "You ended the lobby." : null);
        return closed;
    }

    public async Task EndLobbyAsync(string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        await SendAsync(HttpMethod.Post, "/lobbies/" + Uri.EscapeDataString(id) + "/end",
            null, authorized: true, cancellationToken).ConfigureAwait(false);
        ClearLobby("You ended the lobby.");
    }

    public async Task UpdateLobbySettingsAsync(string? lobbyId, string? name,
        int? qualityKbps = null, int? maxMembers = null, string? visibility = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        var body = new JObject();
        if (name != null) body["name"] = name;
        if (qualityKbps != null) body["qualityKbps"] = qualityKbps;
        if (maxMembers != null) body["maxMembers"] = maxMembers;
        if (visibility != null) body["visibility"] = visibility;
        var result = await SendAsync(HttpMethod.Patch,
            "/lobbies/" + Uri.EscapeDataString(id), body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        ApplyLobbySnapshot(result);
    }

    public async Task SetMemberRoleAsync(string targetMachineId, string role,
        string? lobbyId = null, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["role"] = role };
        var result = await SendAsync(HttpMethod.Post,
            MemberPath(lobbyId, targetMachineId) + "/role", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        ApplyLobbySnapshot(result);
    }

    public async Task SetMemberPermissionAsync(string targetMachineId,
        ListenTogetherCapability capability, bool allowed, string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject
        {
            ["capability"] = CapabilityName(capability),
            ["allowed"] = allowed,
        };
        var result = await SendAsync(HttpMethod.Post,
            MemberPath(lobbyId, targetMachineId) + "/permission", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        ApplyLobbySnapshot(result);
    }

    public async Task KickMemberAsync(string targetMachineId, string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Post,
            MemberPath(lobbyId, targetMachineId) + "/kick", null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        ApplyLobbySnapshot(result);
    }

    public async Task InviteFriendAsync(string targetMachineId, string? lobbyId = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        var body = new JObject { ["machineId"] = targetMachineId };
        await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(id) + "/invite", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshInvitesAsync(CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Get, "/invites", null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => state.Invites = ParseList<ListenTogetherLobbyInvite>(result["invites"]));
    }

    public async Task DismissInviteAsync(string inviteId,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Delete,
            "/invites/" + Uri.EscapeDataString(inviteId), null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        UpdateState(state => state.Invites = ParseList<ListenTogetherLobbyInvite>(result["invites"]));
    }

    public async Task PublishLibraryPageAsync(string lobbyId,
        IReadOnlyList<ListenTogetherLibrarySong> songs, bool reset,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var array = new JArray();
        foreach (var song in songs)
        {
            array.Add(new JObject
            {
                ["songId"] = song.SongId,
                ["title"] = song.Title,
                ["artist"] = song.Artist,
                ["album"] = song.Album,
                ["durationMs"] = song.DurationMs,
                ["artworkKey"] = song.ArtworkUrl,
                ["fileKey"] = song.FileKey,
            });
        }
        var body = new JObject { ["songs"] = array, ["reset"] = reset };
        await SendAsync(HttpMethod.Put,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/library", body,
            authorized: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ListenTogetherLibrarySong>> SearchLibraryAsync(
        string lobbyId, string query, int limit = 50,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        string path = "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/library?query=" +
            Uri.EscapeDataString(query ?? string.Empty) + "&limit=" + limit;
        var result = await SendAsync(HttpMethod.Get, path, null, authorized: true,
            cancellationToken).ConfigureAwait(false);
        return ParseList<ListenTogetherLibrarySong>(result["songs"]);
    }

    public async Task UploadArtworkAsync(string lobbyId, string songId, byte[] data,
        string mime, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        using var request = new HttpRequestMessage(HttpMethod.Put,
            BuildUrl("/lobbies/" + Uri.EscapeDataString(lobbyId) + "/library/" +
                     Uri.EscapeDataString(songId) + "/artwork"));
        request.Headers.TryAddWithoutValidation("Authorization",
            "Bearer " + (ConfigAccessor()?.ListenTogetherMachineToken ?? string.Empty));
        request.Content = new ByteArrayContent(data);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue(mime);
        using var response = await Client.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Artwork upload failed: HTTP {(int)response.StatusCode} {text}");
        }
    }

    public async Task UploadMediaAsync(string lobbyId, string songId, byte[] data,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        using var request = new HttpRequestMessage(HttpMethod.Put,
            BuildUrl("/lobbies/" + Uri.EscapeDataString(lobbyId) + "/library/" +
                     Uri.EscapeDataString(songId) + "/audio"));
        request.Headers.TryAddWithoutValidation("Authorization",
            "Bearer " + (ConfigAccessor()?.ListenTogetherMachineToken ?? string.Empty));
        request.Content = new ByteArrayContent(data);
        request.Content.Headers.ContentType =
            new System.Net.Http.Headers.MediaTypeHeaderValue("audio/ogg");
        using var response = await Client.SendAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                $"Audio upload failed: HTTP {(int)response.StatusCode} {text}");
        }
    }

    public async Task<string> GetStreamTokenAsync(string lobbyId,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/stream-token", null,
            authorized: true, cancellationToken).ConfigureAwait(false);
        string token = result["token"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("The backend did not issue a stream token.");
        return token;
    }

    public string BuildStreamUrl(string lobbyId, string token)
        => BuildUrl("/lobbies/" + Uri.EscapeDataString(lobbyId) + "/stream.ogg") +
           "?token=" + Uri.EscapeDataString(token);

    public string BuildRelayWebSocketUrl(string lobbyId, string token)
    {
        string address = ConfigAccessor()?.Address?.Trim() ?? "http://127.0.0.1:5000";
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        var baseUri = new Uri(address, UriKind.Absolute);
        bool secure = baseUri.Scheme == Uri.UriSchemeHttps;
        var builder = new UriBuilder(baseUri)
        {
            Scheme = secure ? "wss" : "ws",
            // HTTPS deployments route the ingest socket through the normal
            // same-origin reverse proxy. Plain HTTP (local dev/preview) keeps
            // the dedicated relay port.
            Port = secure
                ? (baseUri.IsDefaultPort ? -1 : baseUri.Port)
                : ListenTogetherProtocol.RelayPort,
            Path = secure ? ListenTogetherProtocol.WebSocketPath : "/",
            Query = "lobby=" + Uri.EscapeDataString(lobbyId) +
                    "&token=" + Uri.EscapeDataString(token),
        };
        return builder.Uri.ToString();
    }

    public async Task<ListenTogetherLobby> SyncHostQueueAsync(string lobbyId,
        IReadOnlyList<ListenTogetherQueueItem> items, long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var array = new JArray();
        foreach (var item in items)
        {
            array.Add(new JObject
            {
                ["id"] = item.Id,
                ["sourceMachineId"] = item.SourceMachineId,
                ["songId"] = item.SongId,
                ["title"] = item.Title,
                ["artist"] = item.Artist,
                ["album"] = item.Album,
                ["durationMs"] = item.DurationMs,
                ["artworkKey"] = item.ArtworkUrl,
                ["fileKey"] = item.FileKey,
                ["addedByMachineId"] = item.AddedByMachineId,
            });
        }
        var body = new JObject { ["items"] = array };
        if (expectedVersion != null) body["expectedVersion"] = expectedVersion;
        var result = await SendAsync(HttpMethod.Put,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/queue/sync", body,
            authorized: true, cancellationToken).ConfigureAwait(false);
        return ApplyLobbySnapshot(result);
    }

    public async Task<ListenTogetherLobby> AddQueueItemAsync(string lobbyId,
        string sourceMachineId, string songId, long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject
        {
            ["sourceMachineId"] = sourceMachineId,
            ["songId"] = songId,
        };
        if (expectedVersion != null) body["expectedVersion"] = expectedVersion;
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/queue", body,
            authorized: true, cancellationToken).ConfigureAwait(false);
        return ApplyLobbySnapshot(result);
    }

    public async Task<ListenTogetherLobby> RemoveQueueItemAsync(string lobbyId,
        string itemId, long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject();
        if (expectedVersion != null) body["expectedVersion"] = expectedVersion;
        var result = await SendAsync(HttpMethod.Delete,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/queue/" +
            Uri.EscapeDataString(itemId), body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        return ApplyLobbySnapshot(result);
    }

    public async Task<ListenTogetherLobby> MoveQueueItemAsync(string lobbyId,
        string itemId, int position, long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject { ["position"] = position };
        if (expectedVersion != null) body["expectedVersion"] = expectedVersion;
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/queue/" +
            Uri.EscapeDataString(itemId) + "/move", body, authorized: true,
            cancellationToken).ConfigureAwait(false);
        return ApplyLobbySnapshot(result);
    }

    public async Task<ListenTogetherLobby> ClearQueueAsync(string lobbyId,
        long? expectedVersion = null, CancellationToken cancellationToken = default)
    {
        RequireEnabled();
        var body = new JObject();
        if (expectedVersion != null) body["expectedVersion"] = expectedVersion;
        var result = await SendAsync(HttpMethod.Post,
            "/lobbies/" + Uri.EscapeDataString(lobbyId) + "/queue/clear", body,
            authorized: true, cancellationToken).ConfigureAwait(false);
        return ApplyLobbySnapshot(result);
    }

    /// <summary>Polling keeps member/permission state fresh and recovers after drops.</summary>
    public bool AutoPolling { get; set; } = true;

    public void StartLobbyPolling(TimeSpan? interval = null)
    {
        StopLobbyPolling();
        if (ConfigAccessor()?.ListenTogetherEnabled != true) return;
        var cts = new CancellationTokenSource();
        _pollCancellation = cts;
        TimeSpan delay = interval ?? TimeSpan.FromSeconds(5);
        _pollTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                    if (State.Lobby == null) break;
                    try
                    {
                        await RefreshLobbyAsync(cancellationToken: cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        if (State.Lobby == null) break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, cts.Token);
    }

    public void StopLobbyPolling()
    {
        var cts = _pollCancellation;
        _pollCancellation = null;
        _pollTask = null;
        try { cts?.Cancel(); } catch { }
        try { cts?.Dispose(); } catch { }
    }

    private CancellationTokenSource? _pollCancellation;
    private Task? _pollTask;

    private string MemberPath(string? lobbyId, string targetMachineId)
    {
        string id = lobbyId ?? State.Lobby?.Id ?? string.Empty;
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException("You are not in a lobby.");
        return "/lobbies/" + Uri.EscapeDataString(id) + "/members/" +
            Uri.EscapeDataString(targetMachineId);
    }

    private ListenTogetherLobby ApplyLobbySnapshot(JObject result)
    {
        var source = result["lobby"] as JObject ?? new JObject();
        var lobby = new ListenTogetherLobby
        {
            Id = source["id"]?.ToString() ?? string.Empty,
            Code = source["code"]?.ToString() ?? string.Empty,
            Name = source["name"]?.ToString() ?? string.Empty,
            HostMachineId = source["hostMachineId"]?.ToString() ?? string.Empty,
            MaxMembers = source["maxMembers"]?.ToObject<int>() ?? 8,
            QualityKbps = ListenTogetherAudioQuality.Normalize(
                source["qualityKbps"]?.ToObject<int>() ?? ListenTogetherAudioQuality.DefaultKbps),
            Visibility = source["visibility"]?.ToString() ?? "code",
            Version = source["version"]?.ToObject<long>() ?? 0,
            Members = ParseList<ListenTogetherMember>(source["members"]),
            Queue = ParseList<ListenTogetherQueueItem>(source["queue"]),
            Current = source["current"]?.ToObject<ListenTogetherQueueItem>(),
            IsPlaying = source["isPlaying"]?.ToObject<bool>() ?? false,
            PositionSeconds = source["positionSeconds"]?.ToObject<double>() ?? 0,
            Sync = source["sync"]?.ToObject<ListenTogetherSyncState>(),
            IsClosed = source["isClosed"]?.ToObject<bool>() ?? false,
        };
        var activity = ParseList<ListenTogetherActivity>(source["activity"]);
        Synchronizer.Update(lobby.Sync);
        var role = ParseRole(result["myRole"]?.ToString());
        var capabilities = ParseList<ListenTogetherCapability>(result["capabilities"]);
        UpdateState(state =>
        {
            state.Lobby = lobby;
            state.Activity = activity;
            state.MyRole = role;
            state.Capabilities = capabilities;
            state.Error = null;
        });
        return lobby;
    }

    private void ClearLobby(string? message)
    {
        StopLobbyPolling();
        Synchronizer.Reset();
        UpdateState(state =>
        {
            state.Lobby = null;
            state.MyRole = ListenTogetherRole.Member;
            state.Capabilities = new List<ListenTogetherCapability>();
            state.IsRelayLive = false;
            state.IsListening = false;
            state.Error = message;
        });
    }

    private static bool IsClosedLobbyError(string message)
        => message.Contains("not found", StringComparison.OrdinalIgnoreCase)
           || message.Contains("closed", StringComparison.OrdinalIgnoreCase);

    public static string CapabilityName(ListenTogetherCapability capability)
        => JToken.FromObject(capability).ToString();

    public static ListenTogetherCapability ParseCapability(string? value)
    {
        string normalized = (value ?? string.Empty).Trim();
        foreach (var capability in Enum.GetValues<ListenTogetherCapability>())
        {
            if (string.Equals(CapabilityName(capability), normalized,
                    StringComparison.OrdinalIgnoreCase))
                return capability;
        }
        throw new InvalidOperationException($"Unknown capability: {value}");
    }

    public static ListenTogetherRole ParseRole(string? role) => role?.Trim().ToLowerInvariant() switch
    {
        "owner" => ListenTogetherRole.Owner,
        "cohost" => ListenTogetherRole.CoHost,
        "moderator" => ListenTogetherRole.Moderator,
        "guest" => ListenTogetherRole.Guest,
        "listener" => ListenTogetherRole.Listener,
        _ => ListenTogetherRole.Member,
    };

    private async Task<JObject> SendAsync(HttpMethod method, string path, JObject? body,
        bool authorized, CancellationToken cancellationToken)
    {
        UpdateState(state =>
        {
            state.Connection = ListenTogetherConnectionState.Connecting;
            state.Error = null;
        });

        try
        {
            using var request = new HttpRequestMessage(method, BuildUrl(path));
            request.Headers.TryAddWithoutValidation("User-Agent",
                $"SongRequest Desktop v{AppInfo.version} ({Environment.OSVersion.Platform})");
            if (body != null)
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            if (authorized)
            {
                string token = ConfigAccessor()?.ListenTogetherMachineToken ?? string.Empty;
                if (string.IsNullOrWhiteSpace(token))
                    throw new InvalidOperationException("ListenTogether machine is not registered.");
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            }

            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead,
                cancellationToken).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            JObject json;
            try { json = JObject.Parse(text); }
            catch { json = new JObject(); }

            if (!response.IsSuccessStatusCode)
            {
                string error = json["error"]?.ToString() ?? $"HTTP {(int)response.StatusCode}";
                throw new InvalidOperationException(error);
            }

            UpdateState(state => state.Connection = ListenTogetherConnectionState.Connected);
            return json;
        }
        catch (OperationCanceledException)
        {
            UpdateState(state =>
            {
                state.Connection = ListenTogetherConnectionState.Idle;
                state.Error = "Request cancelled.";
            });
            throw;
        }
        catch (Exception ex)
        {
            ListenTogetherDiagnostics.Record("network: " + ex.Message);
            UpdateState(state =>
            {
                state.Connection = ListenTogetherConnectionState.Error;
                state.Error = ex.Message;
            });
            throw;
        }
    }

    private HttpClient Client => HttpClientOverride ??= new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    private string BuildUrl(string path)
    {
        string baseUrl = ConfigAccessor()?.Address?.Trim() ?? "http://127.0.0.1:5000";
        if (!baseUrl.EndsWith("/", StringComparison.Ordinal)) baseUrl += "/";
        return baseUrl + ListenTogetherProtocol.ApiPrefix.TrimStart('/') + path;
    }

    private void RequireEnabled()
    {
        if (ConfigAccessor()?.ListenTogetherEnabled != true)
            throw new InvalidOperationException("ListenTogether is disabled.");
    }

    private static ListenTogetherSelf BuildSelf(Config? cfg) => new()
    {
        MachineId = cfg?.ListenTogetherMachineId ?? string.Empty,
        MachineName = cfg?.ListenTogetherDisplayName ?? string.Empty,
        FriendCode = string.Empty,
        AvatarUrl = string.IsNullOrWhiteSpace(cfg?.ListenTogetherAvatarUrl) ? null : cfg!.ListenTogetherAvatarUrl,
    };

    private static void ApplySelf(ListenTogetherState state, JObject device, string? machineId)
    {
        state.Self = new ListenTogetherSelf
        {
            MachineId = device["id"]?.ToString() ?? machineId ?? string.Empty,
            MachineName = device["machineName"]?.ToString() ?? state.Self?.MachineName ?? string.Empty,
            FriendCode = device["friendCode"]?.ToString() ?? state.Self?.FriendCode ?? string.Empty,
            AvatarUrl = device["avatarUrl"]?.ToString(),
        };
    }

    private static void ApplyFriends(ListenTogetherState state, JObject result)
    {
        state.Friends = ParseList<ListenTogetherFriend>(result["friends"]);
        state.Requests = ParseList<ListenTogetherFriendRequest>(result["requests"]);
        state.Blocked = result["blocked"]?.ToObject<List<string>>() ?? new List<string>();
    }

    private static List<T> ParseList<T>(JToken? token)
    {
        if (token == null) return new List<T>();
        try { return token.ToObject<List<T>>() ?? new List<T>(); }
        catch { return new List<T>(); }
    }

    private void UpdateState(Action<ListenTogetherState> update)
    {
        ListenTogetherState snapshot;
        lock (_sync)
        {
            update(_state);
            snapshot = Clone(_state);
        }
        try { StateChanged?.Invoke(snapshot); } catch { }
    }

    private static ListenTogetherState Clone(ListenTogetherState state) => new()
    {
        Enabled = state.Enabled,
        QualityKbps = state.QualityKbps,
        Connection = state.Connection,
        Self = state.Self,
        Friends = state.Friends,
        Requests = state.Requests,
        Blocked = state.Blocked,
        Invites = state.Invites,
        Activity = state.Activity,
        Lobby = state.Lobby,
        MyRole = state.MyRole,
        Capabilities = state.Capabilities,
        IsRelayLive = state.IsRelayLive,
        IsListening = state.IsListening,
        ListenerVolume = state.ListenerVolume,
        RelayError = state.RelayError,
        Error = state.Error,
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        StopLobbyPolling();
        if (HttpClientOverride != null) HttpClientOverride.Dispose();
    }
}
