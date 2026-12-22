using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Testumgebung.OperatorLicensing;

public sealed record LicenseRequest(int Schema, string InstallationId, string StationId);
public sealed record LicenseGrant(int Schema, string LicenseId, string InstallationId, string StationId,
    string[] Features, DateTimeOffset? ExpiresAtUtc);

/// <summary>Versioned, offline station license format; the verifier does not need access to the private key.</summary>
public static class OperatorLicenseCodec
{
    public const int SchemaVersion = 1;
    public const int MaxFileBytes = 16 * 1024;
    public const string RdpHtmlFeature = "operator.html.rdp";

    private sealed record SignedGrant(int Schema, byte[] Payload, byte[] Signature);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 8,
    };

    public static byte[] WriteRequest(LicenseRequest request)
    {
        ValidateRequest(request);
        return JsonSerializer.SerializeToUtf8Bytes(request, Json);
    }

    public static LicenseRequest ReadRequest(byte[] document)
    {
        var request = Read<LicenseRequest>(document);
        ValidateRequest(request);
        return request;
    }

    public static byte[] Sign(LicenseGrant grant, RSA privateKey)
    {
        ValidateGrant(grant);
        RequireKey(privateKey);
        var payload = JsonSerializer.SerializeToUtf8Bytes(grant, Json);
        var signature = privateKey.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        var envelope = JsonSerializer.SerializeToUtf8Bytes(new SignedGrant(SchemaVersion, payload, signature), Json);
        RequireSize(envelope);
        return envelope;
    }

    /// <summary>Extracts the verification key from the single certificate pinned by this build.</summary>
    public static RSA ReadVerificationCertificate(byte[] document)
    {
        if (document is not { Length: > 0 and <= 8192 })
            throw new InvalidDataException("Das öffentliche RDP-Lizenzzertifikat ist leer oder zu groß.");

        var der = document;
        if (document[0] != 0x30) // A DER X.509 certificate is a SEQUENCE.
        {
            var text = Encoding.ASCII.GetString(document).Trim().AsSpan();
            if (!PemEncoding.TryFind(text, out var fields)
                || fields.Location.GetOffsetAndLength(text.Length) != (0, text.Length)
                || !text[fields.Label].SequenceEqual("CERTIFICATE"))
                throw new InvalidDataException("Für RDP-HTML ist genau ein öffentliches X.509-Zertifikat erforderlich.");
            der = new byte[fields.DecodedDataLength];
            if (!Convert.TryFromBase64Chars(text[fields.Base64Data], der, out var written) || written != der.Length)
                throw new InvalidDataException("Das öffentliche X.509-Zertifikat ist ungültig.");
        }

        using var cert = X509CertificateLoader.LoadCertificate(der);
        if (!cert.RawData.AsSpan().SequenceEqual(der) || cert.HasPrivateKey)
            throw new InvalidDataException("Es darf nur ein einzelnes öffentliches X.509-Zertifikat eingebettet sein.");

        // Trust the key pinned by the application build, not a local CA/store or
        // a certificate supplied with a license. License expiry is independent.
        var rsa = cert.GetRSAPublicKey() ?? throw new InvalidDataException("Das Lizenzzertifikat enthält keinen RSA-Prüfschlüssel.");
        try { RequireKey(rsa); return rsa; }
        catch { rsa.Dispose(); throw; }
    }

    public static LicenseGrant Verify(byte[] document, RSA publicKey)
    {
        RequireKey(publicKey);
        var signed = Read<SignedGrant>(document);
        if (signed.Schema != SchemaVersion || signed.Payload is not { Length: > 0 }
            || signed.Signature?.Length != publicKey.KeySize / 8)
            throw new InvalidDataException("Ungültiges Lizenzformat.");
        if (!publicKey.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Die Lizenzsignatur ist ungültig.");

        // Check the issued bytes, not a reconstruction of attacker-controlled JSON.
        var grant = Read<LicenseGrant>(signed.Payload);
        ValidateGrant(grant);
        return grant;
    }

    public static void ValidateRdpEntitlement(LicenseGrant grant, LicenseRequest request, DateTimeOffset now)
    {
        ValidateGrant(grant);
        ValidateRequest(request);
        if (grant.InstallationId != request.InstallationId || grant.StationId != request.StationId)
            throw new InvalidDataException("Die Lizenz gehört nicht zu diesem Prüfplatz auf dieser Windows-Installation.");
        if (!grant.Features.Contains(RdpHtmlFeature, StringComparer.Ordinal))
            throw new InvalidDataException("Die Lizenz enthält keine Freischaltung für HTML-Werkeransichten über RDP.");
        if (grant.ExpiresAtUtc is { } expiry && expiry <= now)
            throw new InvalidDataException("Die Lizenz für HTML-Werkeransichten über RDP ist abgelaufen.");
    }

    private static T Read<T>(byte[] document) where T : class
    {
        RequireSize(document);
        try
        {
            return JsonSerializer.Deserialize<T>(document, Json)
                ?? throw new InvalidDataException("Lizenzdatei ist leer.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Ungültiges Lizenzformat.", ex);
        }
    }

    private static void RequireSize(byte[]? document)
    {
        if (document is not { Length: > 0 and <= MaxFileBytes })
            throw new InvalidDataException("Lizenzdatei ist leer oder zu groß.");
    }

    private static void RequireKey(RSA key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.KeySize is < 3072 or > 4096)
            throw new CryptographicException("Für Lizenzen wird ein RSA-Schlüssel mit 3072 bis 4096 Bit benötigt.");
    }

    private static bool ValidId(string? value) => value is { Length: > 0 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':');

    private static bool ValidStation(string? value) => value is { Length: > 0 and <= 128 }
        && value == value.Trim() && !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    private static void ValidateRequest(LicenseRequest request)
    {
        if (request.Schema != SchemaVersion || !ValidId(request.InstallationId) || !ValidStation(request.StationId))
            throw new InvalidDataException("Ungültige Lizenzanforderung: Installation oder Prüfplatz fehlt.");
    }

    private static void ValidateGrant(LicenseGrant grant)
    {
        ValidateRequest(new(grant.Schema, grant.InstallationId, grant.StationId));
        if (!ValidId(grant.LicenseId) || grant.Features is not { Length: > 0 and <= 16 }
            || grant.Features.Any(feature => !ValidId(feature))
            || grant.Features.Distinct(StringComparer.Ordinal).Count() != grant.Features.Length
            || (grant.ExpiresAtUtc is { } expires && expires.Offset != TimeSpan.Zero))
            throw new InvalidDataException("Ungültige Lizenzdaten.");
    }
}
