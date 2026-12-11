using System;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Desktop ListenTogether client/session state. M0 is intentionally local-only:
/// it owns the beta flag/quality and exposes a stable state object for the UI,
/// while the network/lobby implementation is added in later milestones.
/// </summary>
public sealed class ListenTogetherClient : IDisposable
{
    private readonly object _sync = new();
    private ListenTogetherState _state = new();
    private int _disposed;

    public Func<Config?> ConfigAccessor { get; set; } = () => ConfigService.Instance.Current;
    public Action<Action<Config>> ConfigUpdater { get; set; } = updater => ConfigService.Instance.Update(updater);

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
        });
    }

    public void SetQuality(int kbps)
    {
        int normalized = ListenTogetherAudioQuality.Normalize(kbps);
        ConfigUpdater(cfg => cfg.ListenTogetherQualityKbps = normalized);
        UpdateState(state => state.QualityKbps = normalized);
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
        Lobby = state.Lobby,
        Error = state.Error,
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // Session/audio cleanup is added with the network client in later
        // milestones; M0 owns no sockets or background tasks.
    }
}
