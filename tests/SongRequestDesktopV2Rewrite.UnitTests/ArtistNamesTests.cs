using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class ArtistNamesTests
{
    [Theory]
    [InlineData("Artist A; Artist B", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A, Artist B", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A | Artist B", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A feat. Artist B", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A ft. Artist B", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A featuring Artist B", new[] { "Artist A", "Artist B" })]
    public void Split_DetectsMultipleArtists(string credit, string[] expected)
        => Assert.Equal(expected, ArtistNames.Split(credit));

    [Theory]
    [InlineData("Tyler, The Creator")]
    [InlineData("Earth, Wind & Fire")]
    [InlineData("Crosby, Stills, Nash & Young")]
    [InlineData("Williams, John")]
    public void Split_KeepsCommasInsideRealArtistNames(string credit)
    {
        var names = ArtistNames.Split(credit);
        Assert.Single(names);
        Assert.Equal(credit, names[0]);
    }

    [Fact]
    public void Split_StillHandlesExplicitMultiArtistLists()
    {
        Assert.Equal(new[] { "Artist One", "Artist Two" }, ArtistNames.Split("Artist One, Artist Two"));
        Assert.Equal(new[] { "A", "B", "C" }, ArtistNames.Split("A; B | C"));
    }

    [Fact]
    public void Split_DeduplicatesAndTrims()
    {
        var names = ArtistNames.Split("  A ; a , B ; ; ");
        Assert.Equal(new[] { "A", "B" }, names);
    }

    [Fact]
    public void Join_ProducesAStableDisplayString()
    {
        Assert.Equal("A, B", ArtistNames.Join(new[] { " A ", "B", "a" }));
    }

    [Fact]
    public void PlainArtist_IsUnchanged()
    {
        Assert.Equal("Simon & Garfunkel", ArtistNames.Join(ArtistNames.Split("Simon & Garfunkel")));
    }
}
