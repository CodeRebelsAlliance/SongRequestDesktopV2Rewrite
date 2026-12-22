using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class FilePickerFilterTests
{
    [Fact]
    public void ConvertsGlobPatternsToBareExtensions()
    {
        Assert.Equal(
            new[] { "mp3", "wav", "m4a", "flac", "ogg" },
            NewUiWindow.ParseFileExtensions("*.mp3;*.wav;*.m4a;*.flac;*.ogg"));
    }

    [Fact]
    public void AcceptsBareExtensionsAndDeduplicates()
    {
        Assert.Equal(new[] { "png", "jpg" }, NewUiWindow.ParseFileExtensions("png;*.jpg;PNG"));
    }

    [Fact]
    public void EmptyPatternProducesNoFilter()
    {
        Assert.Empty(NewUiWindow.ParseFileExtensions(""));
        Assert.Empty(NewUiWindow.ParseFileExtensions(null));
    }

    [Fact]
    public void GtkFilterAddsEachExtensionAsItsOwnPattern()
    {
        // Photino's Linux dialog joined these with ';' into one unusable pattern;
        // GTK must receive one pattern per extension instead.
        Assert.Equal(
            new[] { "*.mp3", "*.wav", "*.flac" },
            GtkFileDialog.BuildFilterPatterns(
                NewUiWindow.ParseFileExtensions("*.mp3;*.wav;*.flac")));
    }

    [Fact]
    public void GtkFilterNormalizesAndRejectsInvalidExtensions()
    {
        Assert.Equal(
            new[] { "*.png", "*.jpg" },
            GtkFileDialog.BuildFilterPatterns(new[] { "png", "*.jpg", "PNG", "bad;ext", "" }));
        Assert.Empty(GtkFileDialog.BuildFilterPatterns(null));
    }
}
