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
}
