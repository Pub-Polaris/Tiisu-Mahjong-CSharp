using Tiisu.App.Ui;
using Xunit;

namespace Tiisu.App.Tests;

public sealed class ExternalLinksTests
{
    [Theory]
    [InlineData("https://github.com/lxgw/LxgwNeoXiHei")]
    [InlineData("http://example.com/path?q=1")]
    [InlineData("mailto:someone@example.com")]
    public void IsAllowed_AcceptsBrowserSchemes(string url)
    {
        Assert.True(ExternalLinks.IsAllowed(url, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("app:licenses")]
    [InlineData("C:\\Windows\\System32\\calc.exe")]
    public void IsAllowed_RejectsEverythingElse(string? url)
    {
        Assert.False(ExternalLinks.IsAllowed(url, out _));
    }
}
