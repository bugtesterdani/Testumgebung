using Testumgebung.Domain.Definitions;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Immutable resource snapshot for one HTML operator view instance.</summary>
public sealed class OperatorViewResources
{
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
    private static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json", [".svg"] = "image/svg+xml",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp", [".gif"] = "image/gif",
        [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf"
    };
    private readonly Dictionary<string, byte[]> _files;
    public Uri Origin { get; }
    public Uri EntryPoint => new(Origin, "index.html");

    public OperatorViewResources(OperatorViewDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (OperatorViewValidation.Validate(definition).Any(issue => !issue.IsWarning))
            throw new ArgumentException("Ungültige Werkeransicht.", nameof(definition));
        Origin = new Uri($"https://{Guid.NewGuid():N}.werkeransicht.testumgebung/");
        _files = definition.Files.ToDictionary(file => file.Path, file => file.Data.ToArray(), StringComparer.Ordinal);
    }

    public bool IsLocal(string address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
            && uri.UserInfo.Length == 0
            && string.Equals(uri.Host, Origin.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Build a complete offline response without ever falling through to the network.</summary>
    public OperatorViewResourceResponse Respond(string address, string method)
    {
        if (!IsLocal(address))
            return new(403, "Forbidden", Stream.Null, "text/plain; charset=utf-8");
        if (method != "GET" && method != "HEAD")
            return new(405, "Method Not Allowed", Stream.Null, "text/plain; charset=utf-8");
        if (!TryOpen(address, out var stream, out var contentType))
            return new(404, "Not Found", Stream.Null, "text/plain; charset=utf-8");
        if (method == "HEAD")
        {
            stream!.Dispose();
            stream = Stream.Null;
        }
        return new(200, "OK", stream!, contentType!);
    }

    public bool TryOpen(string address, out Stream? stream, out string? contentType)
    {
        stream = null;
        contentType = null;
        if (!IsLocal(address)) return false;
        var uri = new Uri(address);
        var path = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        if (!OperatorViewValidation.ValidPath(path) || !_files.TryGetValue(path, out var data)) return false;
        contentType = ContentTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
        stream = new MemoryStream(data, writable: false);
        return true;
    }
}

/** A response owns its body stream; the browser adapter transfers or disposes it. */
public sealed record OperatorViewResourceResponse(int StatusCode, string ReasonPhrase, Stream Body, string ContentType)
    : IDisposable
{
    public string Headers => $"Content-Type: {ContentType}\r\nContent-Security-Policy: {OperatorViewResources.ContentSecurityPolicy}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
    public void Dispose() => Body.Dispose();
}
