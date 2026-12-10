using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Normalizes artist credit strings coming from tags, provider metadata and the
/// metadata editor. Real-world files use both repeated tag fields and a single
/// string with separators ("A; B", "A, B", "A feat. B"), so both forms must end
/// up as a list of individual artists.
/// </summary>
public static class ArtistNames
{
    private static readonly Regex Featured = new(
        @"\s+(?:feat\.?|ft\.?|featuring)\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Separators = new(
        @"\s*(?:;|\||\r?\n)\s*",
        RegexOptions.Compiled);

    private static readonly Regex Comma = new(
        @"\s*,\s*",
        RegexOptions.Compiled);

    /// <summary>Splits a credit string into unique individual artists.</summary>
    public static IReadOnlyList<string> Split(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();

        var text = Featured.Replace(value, ";");

        // A comma is often a multi-artist separator, but it is also part of many
        // real names ("Tyler, The Creator", "Earth, Wind & Fire", "Williams,
        // John"). Only split when the parts look like separate artists.
        if (LooksLikeArtistList(text))
            text = Comma.Replace(text, ";");

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in Separators.Split(text))
        {
            var name = Clean(part);
            if (name.Length == 0) continue;
            if (seen.Add(name)) result.Add(name);
        }

        return result;
    }

    /// <summary>
    /// Distinguishes a comma-separated credit list from a single name that
    /// happens to contain a comma.
    /// </summary>
    private static bool LooksLikeArtistList(string text)
    {
        if (text.IndexOf(',') < 0) return false;

        // "&" and "and" strongly suggest one band name, not a credit list.
        if (text.IndexOf('&') >= 0 || Regex.IsMatch(text, @"\s+and\s+", RegexOptions.IgnoreCase))
            return false;

        var parts = Comma.Split(text)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0)
            .ToArray();
        if (parts.Length < 2) return false;

        // "Tyler, The Creator" / "Florence, The Machine": the second part is a
        // continuation of the name rather than another artist.
        if (parts.Length == 2 &&
            Regex.IsMatch(parts[1], @"^(?:the|a|an)\s+", RegexOptions.IgnoreCase))
            return false;

        // "Williams, John" is almost always surname, given name.
        if (parts.Length == 2 && WordCount(parts[0]) == 1 && WordCount(parts[1]) == 1)
            return false;

        return true;
    }

    private static int WordCount(string value)
        => value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Formats a normalized, comma-separated display string.</summary>
    public static string Join(IEnumerable<string>? names)
    {
        if (names == null) return string.Empty;
        return string.Join(", ", names
            .Select(Clean)
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static string Clean(string value)
    {
        var text = (value ?? string.Empty).Trim();
        text = text.Trim('"', '\'', ' ');
        text = text.Trim(';', ',', '|');
        // Avoid leaving a dangling "feat."/"ft." credit after a separator.
        text = Regex.Replace(text, @"\s+(?:feat\.?|ft\.?|featuring)\s*$", string.Empty,
            RegexOptions.IgnoreCase);
        return text.Trim();
    }
}
