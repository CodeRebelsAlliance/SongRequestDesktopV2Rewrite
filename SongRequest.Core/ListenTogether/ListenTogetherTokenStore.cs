using System;
using System.IO;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Stores the backend machine token outside config.json. On Unix the file is
/// created with owner-only permissions; Windows inherits the user profile ACL.
/// The token is never written to logs or the UI payload.
/// </summary>
public static class ListenTogetherTokenStore
{
    private static string FilePath =>
        Path.Combine(AppPaths.AppDataDir, "listentogether.token");

    public static string Load()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static void Save(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataDir);
            File.WriteAllText(FilePath, token.Trim());
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch
        {
            // A read-only profile must not break registration; the token remains
            // available in memory for the current session.
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch { }
    }
}
