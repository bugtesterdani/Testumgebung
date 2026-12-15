using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorViewResponseTests
{
    private static OperatorViewResources Create() => new(new OperatorViewDefinition("Test",
        [new("index.html", [65, 66])]));

    [Fact]
    public void Local_get_contains_bytes_and_security_headers()
    {
        var resources = Create();
        using var response = resources.Respond(resources.EntryPoint.AbsoluteUri, "GET");
        Assert.Equal(200, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.ContentType);
        Assert.Contains("Content-Security-Policy: " + OperatorViewResources.ContentSecurityPolicy, response.Headers);
        Assert.Contains("Cache-Control: no-store", response.Headers);
        Assert.Contains("X-Content-Type-Options: nosniff", response.Headers);
        Assert.Equal(65, response.Body.ReadByte());
        Assert.Equal(66, response.Body.ReadByte());
        Assert.Equal(-1, response.Body.ReadByte());
    }

    [Fact]
    public void Head_does_not_return_content()
    {
        var resources = Create();
        using var response = resources.Respond(resources.EntryPoint.AbsoluteUri, "HEAD");
        Assert.Equal(200, response.StatusCode);
        Assert.Equal(-1, response.Body.ReadByte());
    }

    [Theory]
    [InlineData("POST", 405)]
    [InlineData("PUT", 405)]
    [InlineData("DELETE", 405)]
    public void Mutating_requests_are_denied(string method, int expected)
    {
        var resources = Create();
        using var response = resources.Respond(resources.EntryPoint.AbsoluteUri, method);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(-1, response.Body.ReadByte());
    }

    [Fact]
    public void Foreign_origins_are_forbidden_and_missing_files_are_not_found()
    {
        var resources = Create();
        using var external = resources.Respond("https://example.com", "GET");
        using var otherView = resources.Respond(Create().EntryPoint.AbsoluteUri, "GET");
        using var missing = resources.Respond(new Uri(resources.Origin, "missing.css").AbsoluteUri, "GET");
        Assert.Equal(403, external.StatusCode);
        Assert.Equal(403, otherView.StatusCode);
        Assert.Equal(404, missing.StatusCode);
        Assert.Equal(-1, external.Body.ReadByte());
        Assert.Equal(-1, otherView.Body.ReadByte());
        Assert.Equal(-1, missing.Body.ReadByte());
    }
}
