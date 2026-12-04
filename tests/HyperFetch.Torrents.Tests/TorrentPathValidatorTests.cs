using HyperFetch.Torrents;

namespace HyperFetch.Torrents.Tests;

public sealed class TorrentPathValidatorTests
{
    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("folder/../../evil.txt")]
    [InlineData(@"C:\evil.txt")]
    [InlineData(@"C:evil.txt")]
    [InlineData(@"\evil.txt")]
    [InlineData(@"folder\..\..\evil.txt")]
    [InlineData("folder/file.txt:stream")]
    [InlineData("folder/trailing.")]
    [InlineData("folder/CON.txt")]
    [InlineData("folder/report?.txt")]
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

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(16777217)]
    public void ValidateTorrentFileSize_InvalidSize_Throws(long length)
    {
        Assert.Throws<ArgumentException>(() => TorrentPathValidator.ValidateTorrentFileSize(length));
    }

    [Fact]
    public void ValidateTorrentFileSize_AtMaximum_IsAccepted()
    {
        TorrentPathValidator.ValidateTorrentFileSize(TorrentPathValidator.MaximumTorrentFileSizeBytes);
    }

    [Fact]
    public void ValidateContentSize_AboveMaximum_IsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            TorrentPathValidator.ValidateContentSize([TorrentPathValidator.MaximumTorrentContentSizeBytes + 1]));
    }

    [Fact]
    public void ValidateContentSize_Overflow_IsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            TorrentPathValidator.ValidateContentSize([long.MaxValue, 1]));
    }
}
