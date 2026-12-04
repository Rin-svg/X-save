using HyperFetch.Core.Downloads;

namespace HyperFetch.Core.Tests.Downloads;

public sealed class DownloadRequestTests
{
    [Theory]
    [InlineData("file:///C:/secret.txt")]
    [InlineData("ftp://example.com/file.zip")]
    [InlineData("/relative/path")]
    public void Validate_RejectsUnsupportedOrRelativeUrls(string value)
    {
        var request = new DownloadRequest(
            new Uri(value, UriKind.RelativeOrAbsolute),
            Path.GetTempPath());

        Assert.Throws<ArgumentException>(request.Validate);
    }

    [Fact]
    public void Validate_AcceptsHttpAndHttps()
    {
        var http = new DownloadRequest(new Uri("http://example.com/file"), Path.GetTempPath());
        var https = new DownloadRequest(new Uri("https://example.com/file"), Path.GetTempPath());

        http.Validate();
        https.Validate();
    }
}
