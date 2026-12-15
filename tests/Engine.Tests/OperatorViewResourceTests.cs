using System.Text;
using Testumgebung.Domain.Definitions;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorViewResourceTests
{
    private static OperatorViewDefinition View() => new("Test", [
        new("index.html", Encoding.UTF8.GetBytes("<html/>")),
        new("assets/a b.css", Encoding.UTF8.GetBytes("a{}"))
    ]);

    [Fact]
    public void Resources_are_snapshotted_and_served_from_memory()
    {
        var definition = View();
        var resources = new OperatorViewResources(definition);
        definition.Files[0].Data[0] = 0;
        Assert.True(resources.TryOpen(resources.EntryPoint.AbsoluteUri, out var stream, out var mime));
        Assert.Equal("text/html; charset=utf-8", mime);
        using var reader = new StreamReader(stream!);
        Assert.Equal("<html/>", reader.ReadToEnd());
        Assert.True(resources.TryOpen(new Uri(resources.Origin, "assets/a%20b.css?version=1").AbsoluteUri, out var css, out mime));
        using var cssReader = new StreamReader(css!);
        Assert.Equal("a{}", cssReader.ReadToEnd());
        Assert.Equal("text/css; charset=utf-8", mime);
    }

    [Fact]
    public void Instances_have_distinct_origins_and_refuse_foreign_resources()
    {
        var a = new OperatorViewResources(View());
        var b = new OperatorViewResources(View());
        Assert.NotEqual(a.Origin, b.Origin);
        Assert.False(a.TryOpen(b.EntryPoint.AbsoluteUri, out var stream, out var mime));
        Assert.Null(stream);
        Assert.Null(mime);
        Assert.False(a.IsLocal("https://example.com/index.html"));
        Assert.False(a.IsLocal($"http://{a.Origin.Host}/index.html"));
        Assert.False(a.IsLocal($"https://{a.Origin.Host}:444/index.html"));
        Assert.False(a.IsLocal($"https://user@{a.Origin.Host}/index.html"));
        Assert.False(a.IsLocal($"https://{a.Origin.Host}.example.com/index.html"));
        Assert.False(a.IsLocal("not a uri"));
        Assert.False(a.TryOpen(new Uri(a.Origin, "missing.html").AbsoluteUri, out _, out _));
        Assert.False(a.TryOpen(new Uri(a.Origin, "assets%2F..%2Findex.html").AbsoluteUri, out _, out _));
        Assert.False(a.TryOpen(a.Origin.AbsoluteUri, out _, out _));
    }

    [Fact]
    public void Invalid_definition_cannot_be_served()
    {
        Assert.Throws<ArgumentNullException>(() => new OperatorViewResources(null!));
        Assert.Throws<ArgumentException>(() => new OperatorViewResources(new("bad", [])));
    }

    [Theory]
    [InlineData("js", "text/javascript; charset=utf-8")]
    [InlineData("mjs", "text/javascript; charset=utf-8")]
    [InlineData("json", "application/json")]
    [InlineData("svg", "image/svg+xml")]
    [InlineData("png", "image/png")]
    [InlineData("jpg", "image/jpeg")]
    [InlineData("jpeg", "image/jpeg")]
    [InlineData("webp", "image/webp")]
    [InlineData("gif", "image/gif")]
    [InlineData("woff", "font/woff")]
    [InlineData("woff2", "font/woff2")]
    [InlineData("ttf", "font/ttf")]
    public void Supported_file_types_have_explicit_mime_types(string extension, string expected)
    {
        var resources = new OperatorViewResources(new("view", [new("index.html", []), new("asset." + extension, [])]));
        Assert.True(resources.TryOpen(new Uri(resources.Origin, "asset." + extension).AbsoluteUri, out var stream, out var mime));
        stream!.Dispose();
        Assert.Equal(expected, mime);
    }
}
