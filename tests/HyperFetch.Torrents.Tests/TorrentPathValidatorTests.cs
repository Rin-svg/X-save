using HyperFetch.Torrents;

namespace HyperFetch.Torrents.Tests;

public sealed class TorrentPathValidatorTests
{
    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("folder/../../evil.txt")]
    [InlineData(@"C:\evil.txt")]
    [InlineData(@"\evil.txt")]
    public void ValidateFilePaths_HostilePath_Throws(string hostilePath)
    {
        Assert.Throws<ArgumentException>(
            () => TorrentPathValidator.ValidateFilePaths([hostilePath]));
    }

    [Fact]
    public void ValidateFilePaths_SafePaths_AreAccepted()
    {
        TorrentPathValidator.ValidateFilePaths([
            "distribution.iso",
            "documentation/readme.txt",
            "images/cover.png"
        ]);
    }
}
