using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Testumgebung.OperatorLicensing;

namespace Testumgebung.Engine.Tests;

public sealed class OperatorLicenseCodecTests
{
    private static LicenseGrant Grant(DateTimeOffset? expiresAtUtc = null) =>
        new(1, "tu-test-1", "demo-installation", "Prüfplatz 01", [OperatorLicenseCodec.RdpHtmlFeature], expiresAtUtc);

    [Fact]
    public void Request_round_trips_station_and_machine_binding()
    {
        var request = new LicenseRequest(1, "demo-installation", "Prüfplatz 01");
        Assert.Equal(request, OperatorLicenseCodec.ReadRequest(OperatorLicenseCodec.WriteRequest(request)));
    }

    [Theory]
    [InlineData("""{"schema":1,"installationId":"demo","stationId":"A","stationId":"B"}""")]
    [InlineData("""{"schema":1,"installationId":"demo","stationId":"A","features":["operator.html.rdp"]}""")]
    [InlineData("""{"schema":1,"stationId":"A"}""")]
    [InlineData("""{"schema":2,"installationId":"demo","stationId":"A"}""")]
    public void Malformed_or_incompatible_requests_are_rejected(string text) =>
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ReadRequest(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Signed_grant_verifies_with_public_key_only()
    {
        using var signer = RSA.Create(3072);
        using var verifier = RSA.Create();
        verifier.ImportFromPem(signer.ExportSubjectPublicKeyInfoPem());
        var grant = Grant(DateTimeOffset.UnixEpoch.AddDays(1));
        var verified = OperatorLicenseCodec.Verify(OperatorLicenseCodec.Sign(grant, signer), verifier);
        Assert.Equal(grant.InstallationId, verified.InstallationId);
        Assert.Equal(grant.StationId, verified.StationId);
        Assert.Equal(grant.ExpiresAtUtc, verified.ExpiresAtUtc);
        Assert.Equal(grant.Features, verified.Features);
    }

    [Fact]
    public void Existing_license_verifies_using_a_public_certificate_for_the_same_key()
    {
        using var signer = RSA.Create(3072);
        var request = new CertificateRequest("CN=Test operator licenses", signer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var der = cert.Export(X509ContentType.Cert);
        var license = OperatorLicenseCodec.Sign(Grant(), signer);

        using var derVerifier = OperatorLicenseCodec.ReadVerificationCertificate(der);
        using var pemVerifier = OperatorLicenseCodec.ReadVerificationCertificate(Encoding.UTF8.GetBytes(cert.ExportCertificatePem()));
        Assert.Equal("tu-test-1", OperatorLicenseCodec.Verify(license, derVerifier).LicenseId);
        Assert.Equal("tu-test-1", OperatorLicenseCodec.Verify(license, pemVerifier).LicenseId);
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ReadVerificationCertificate([.. der, 0]));
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ReadVerificationCertificate(Encoding.UTF8.GetBytes(
            cert.ExportCertificatePem() + "\n" + cert.ExportCertificatePem())));
    }

    [Fact]
    public void Modified_grant_and_wrong_key_are_rejected()
    {
        using var signer = RSA.Create(3072);
        using var other = RSA.Create(3072);
        var document = OperatorLicenseCodec.Sign(Grant(), signer);
        Assert.Throws<CryptographicException>(() => OperatorLicenseCodec.Verify(document, other));

        var envelope = JsonNode.Parse(document)!.AsObject();
        var payload = JsonNode.Parse(Convert.FromBase64String(envelope["payload"]!.GetValue<string>()))!.AsObject();
        payload["stationId"] = "Prüfplatz 02";
        envelope["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        Assert.Throws<CryptographicException>(() => OperatorLicenseCodec.Verify(Encoding.UTF8.GetBytes(envelope.ToJsonString()), signer));
    }

    [Fact]
    public void Permission_is_bound_to_the_station_installation_feature_and_expiry()
    {
        var request = new LicenseRequest(1, "demo-installation", "Prüfplatz 01");
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var grant = Grant(now.AddSeconds(1));
        OperatorLicenseCodec.ValidateRdpEntitlement(grant, request, now);
        OperatorLicenseCodec.ValidateRdpEntitlement(Grant(), request, now);
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ValidateRdpEntitlement(grant, request, now.AddSeconds(1)));
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ValidateRdpEntitlement(grant, request with { StationId = "Prüfplatz 02" }, now));
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ValidateRdpEntitlement(grant, request with { InstallationId = "other" }, now));
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ValidateRdpEntitlement(grant with { Features = ["different.feature"] }, request, now));
    }

    [Fact]
    public void Oversize_input_is_rejected_before_decode()
    {
        var bytes = new byte[OperatorLicenseCodec.MaxFileBytes + 1];
        Assert.Throws<InvalidDataException>(() => OperatorLicenseCodec.ReadRequest(bytes));
    }
}
