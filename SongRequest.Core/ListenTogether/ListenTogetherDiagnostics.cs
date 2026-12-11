using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Small, telemetry-free diagnostics ring. Only lifecycle/error messages are
/// recorded; audio, library paths, machine tokens and stream URLs are never
/// included.
/// </summary>
public static class ListenTogetherDiagnostics
{
    private const int Capacity = 100;
    private static readonly ConcurrentQueue<(DateTime Utc, string Message)> Entries = new();

    public static void Record(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Entries.Enqueue((DateTime.UtcNow, message.Trim()));
        while (Entries.Count > Capacity) Entries.TryDequeue(out _);
    }

    public static IReadOnlyList<string> Snapshot()
        => Entries.OrderBy(entry => entry.Utc)
            .Select(entry => $"{entry.Utc:O} {entry.Message}")
            .ToList();
}
