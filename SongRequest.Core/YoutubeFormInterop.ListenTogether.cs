using System;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite.ListenTogether;

namespace SongRequestDesktopV2Rewrite;

public partial class YoutubeFormInterop
{
    private ListenTogetherClient? _listenTogetherClient;

    private ListenTogetherClient ListenTogether
        => _listenTogetherClient ??= new ListenTogetherClient();

    /// <summary>
    /// Thin command adapter for the web UI/API. The actual lobby, friends and
    /// audio logic lives in the ListenTogether modules, never in this file.
    /// </summary>
    private object HandleListenTogetherCommand(string method, JObject msg)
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
                    MusicPlayerSendEvent("listenTogetherState", CamelCase(ListenTogether.State));
                    return new { success = true, state = CamelCase(ListenTogether.State) };
                }

                case "listenTogetherSetQuality":
                {
                    int kbps = msg["kbps"]?.ToObject<int>()
                        ?? msg["qualityKbps"]?.ToObject<int>()
                        ?? ListenTogetherAudioQuality.DefaultKbps;
                    ListenTogether.SetQuality(kbps);
                    MusicPlayerSendEvent("listenTogetherState", CamelCase(ListenTogether.State));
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
}
