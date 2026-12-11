using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Wire contract shared by the desktop client and the NewSongRequests backend.
/// Keep this file and the backend protocol constants in sync; protocol changes
/// are additive and version-negotiated.
/// </summary>
public static class ListenTogetherProtocol
{
    public const int Version = 1;
    public const string ApiPrefix = "/api/listentogether/v1";
    public const string WebSocketPath = ApiPrefix + "/ws";
    public const int RelayPort = 5001;
    public const int MaxControlFrameBytes = 256 * 1024;
    public const int MaxAudioFrameBytes = 64 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Json);

    public static bool IsCompatible(int version) => version == Version;
}
