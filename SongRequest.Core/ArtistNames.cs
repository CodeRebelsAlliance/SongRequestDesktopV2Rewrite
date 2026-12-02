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
        // A comma is a very common multi-artist separator in downloaded metadata.
        // Normalize it before splitting so "A, B; C" produces the same result as
        // "A; B; C".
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
