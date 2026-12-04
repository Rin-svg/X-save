using HyperFetch.Core;

namespace HyperFetch.Core.Tests;

public sealed class BrowserHandoffUriTests
{
    [Theory]
    [InlineData("https://youtube.com/playlist?list=PLabc123&si=one+two")]
    [InlineData("https://example.com/video?id=123&name=a%2Bb")]
    public void TryParse_ExtractsHttpTargetUrl(string targetUrl)
    {
        var handoff = $"xsave://download?url={Uri.EscapeDataString(targetUrl)}";

        var parsed = BrowserHandoffUri.TryParse(handoff, out var result);

        Assert.True(parsed);
        Assert.Equal(new Uri(targetUrl).AbsoluteUri, result);
    }

    [Theory]
    [InlineData("https://download?url=https%3A%2F%2Fyoutube.com%2Fwatch%3Fv%3D12345678901")]
    [InlineData("xsave://open?url=https%3A%2F%2Fyoutube.com%2Fwatch")]
    [InlineData("xsave://download?url=file%3A%2F%2F%2FC%3A%2Fsecret.txt")]
    [InlineData("xsave://download?url=https%3A%2F%2Fuser%3Apass%40example.com")]
    [InlineData("xsave://download?url=https%3A%2F%2Fexample.com&url=https%3A%2F%2Fevil.example")]
    [InlineData("xsave://download?url=https%3A%2F%2Fexample.com&other=value")]
    public void TryParse_RejectsInvalidOrUnsafeHandoff(string handoff)
    {
        Assert.False(BrowserHandoffUri.TryParse(handoff, out _));
    }

    [Fact]
    public void TryParse_RejectsOrdinaryProcessArguments()
    {
        Assert.False(BrowserHandoffUri.TryParse("--some-argument", out _));
        Assert.False(BrowserHandoffUri.TryParse(null, out _));
    }
}
