using Testumgebung.Domain.Definitions;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Immutable resource snapshot for one HTML operator view instance.</summary>
public sealed class OperatorViewResources
{
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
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

    public bool TryOpen(string address, out Stream? stream, out string? contentType)
    {
        stream = null;
        contentType = null;
        if (!IsLocal(address)) return false;
        var uri = new Uri(address);
        var path = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        if (!OperatorViewValidation.ValidPath(path) || !_files.TryGetValue(path, out var data)) return false;
        contentType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" or ".mjs" => "text/javascript; charset=utf-8",
            ".json" => "application/json",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".ttf" => "font/ttf",
            _ => "application/octet-stream"
        };
        stream = new MemoryStream(data, writable: false);
        return true;
    }
}
