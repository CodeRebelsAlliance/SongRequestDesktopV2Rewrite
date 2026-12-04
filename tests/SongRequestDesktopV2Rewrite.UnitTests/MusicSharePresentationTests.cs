using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class MusicSharePresentationTests
{
    [Fact]
    public void BuildLyrics_PlainText_IsSentAsLines()
    {
        var payload = MusicSharePresentation.BuildLyrics(new MusicShareMetadata
        {
            Lyrics = "First line\nSecond line",
            HasSyncedLyrics = false,
        });

        var lines = Assert.IsAssignableFrom<IEnumerable<string>>(payload["plainLyrics"]).ToList();
        Assert.Equal(new[] { "First line", "Second line" }, lines);
        Assert.False((bool)payload["hasSynced"]);
    }

    [Fact]
    public void BuildLyrics_SyncedText_IsParsedIntoTimeAndText()
    {
        var payload = MusicSharePresentation.BuildLyrics(new MusicShareMetadata
        {
            Lyrics = "[00:12.50]First\n[00:15.80]Second",
            HasSyncedLyrics = true,
        });

        var lines = Assert.IsAssignableFrom<IEnumerable<object>>(payload["syncedLyrics"]).ToList();
        Assert.Equal(2, lines.Count);
        Assert.True((bool)payload["hasSynced"]);
    }

    [Fact]
    public void ThumbnailDataUrl_DetectsPngAndJpegSignatures()
    {
        Assert.StartsWith("data:image/png;base64,", MusicSharePresentation.ThumbnailDataUrl("iVBORw0KGgo"));
        Assert.StartsWith("data:image/jpeg;base64,", MusicSharePresentation.ThumbnailDataUrl("/9j/4AAQ"));
        Assert.Null(MusicSharePresentation.ThumbnailDataUrl(null));
    }

    [Fact]
    public void BuildLyrics_ForwardsKaraokeAndSongPartsWithCamelCaseKeys()
    {
        var metadata = new MusicShareMetadata
        {
            Lyrics = "[00:01.00]Hello",
            HasSyncedLyrics = true,
            Karaoke = new MusicShareKaraoke
            {
                Lines =
                {
                    new MusicShareKaraokeLine
                    {
                        Time = 1,
                        End = 2,
                        Text = "Hello",
                        Syllables =
                        {
                            new MusicShareKaraokeSyllable { Start = 1, End = 1.4, Text = "Hel", WordIndex = 0 },
                            new MusicShareKaraokeSyllable { Start = 1.4, End = 2, Text = "lo", WordIndex = 0 }
                        }
                    }
                },
                Pauses =
                {
                    new MusicShareKaraokePause { Start = 2, End = 5, Duration = 3 }
                }
            },
            Chapters = new List<SongPart>
            {
                new() { StartSeconds = 0, EndSeconds = 10, Type = "verse", Label = "Verse 1" }
            }
        };

        var payload = MusicSharePresentation.BuildLyrics(metadata);
        var karaoke = Assert.IsType<JObject>(payload["karaoke"]);
        var lines = Assert.IsType<JArray>(karaoke["lines"]);
        var pauses = Assert.IsType<JArray>(karaoke["pauses"]);
        var chapters = Assert.IsType<JArray>(payload["chapters"]);

        Assert.Single(lines);
        Assert.Single(pauses);
        Assert.Single(chapters);
        Assert.True((bool)payload["karaokeMode"]);
        var firstLine = Assert.IsType<JObject>(lines[0]);
        var firstSyllable = Assert.IsType<JObject>(firstLine["syllables"]![0]);
        Assert.Equal("Hel", (string?)firstSyllable["text"]);
        var chapter = Assert.IsType<JObject>(chapters[0]);
        Assert.Equal("verse", (string?)chapter["type"]);
        Assert.Equal(0d, (double)chapter["startSeconds"]!);

        var wireOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        var wire = System.Text.Json.JsonSerializer.Serialize(metadata, wireOptions);
        Assert.Contains("\"karaoke\"", wire);
        Assert.Contains("\"startSeconds\"", wire);
        Assert.DoesNotContain("\"karaoke\":null", wire);

        var plain = System.Text.Json.JsonSerializer.Serialize(new MusicShareMetadata { Title = "No advanced data" }, wireOptions);
        Assert.DoesNotContain("karaoke", plain);
        Assert.DoesNotContain("chapters", plain);
    }
}
