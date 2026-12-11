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

    public void RefreshFromConfig()
    {
        var cfg = ConfigAccessor();
        UpdateState(state =>
        {
            state.Enabled = cfg?.ListenTogetherEnabled == true;
            state.QualityKbps = ListenTogetherAudioQuality.Normalize(
                cfg?.ListenTogetherQualityKbps ?? ListenTogetherAudioQuality.DefaultKbps);
            state.Connection = state.Enabled
                ? ListenTogetherConnectionState.Idle
                : ListenTogetherConnectionState.Disabled;
            state.Self = BuildSelf(cfg);
        });
    }

    public void SetEnabled(bool enabled)
    {
        ConfigUpdater(cfg => cfg.ListenTogetherEnabled = enabled);
        UpdateState(state =>
        {
            state.Enabled = enabled;
            state.Connection = enabled
                ? ListenTogetherConnectionState.Idle
                : ListenTogetherConnectionState.Disabled;
            state.Error = null;
            if (!enabled) state.Lobby = null;
            state.Self = BuildSelf(ConfigAccessor());
        });
    }

    public void SetQuality(int kbps)
    {
        int normalized = ListenTogetherAudioQuality.Normalize(kbps);
        ConfigUpdater(cfg => cfg.ListenTogetherQualityKbps = normalized);
        UpdateState(state => state.QualityKbps = normalized);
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
        if (!string.IsNullOrWhiteSpace(cfg.ListenTogetherMachineToken))
        {
            var me = await SendAsync(HttpMethod.Get, "/me", null, authorized: true,
                cancellationToken).ConfigureAwait(false);
            var current = me["device"] as JObject ?? new JObject();
            UpdateState(state => ApplySelf(state, current, cfg.ListenTogetherMachineId));
            await RefreshFriendsAsync(cancellationToken).ConfigureAwait(false);
            return;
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
        Lobby = state.Lobby,
        Error = state.Error,
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (HttpClientOverride != null) HttpClientOverride.Dispose();
    }
}
