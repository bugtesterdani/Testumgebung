using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using Xunit;

namespace Testumgebung.EntraBroker.Tests;

public sealed class BrokerSetupTests
{
    private static CertificateChoice Empty => new("", "", "", "");
    private static SetupRequest Request(bool asService = true) => new(
        "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "11111111-2222-3333-4444-555555555555",
        "https://localhost:5001/Anmeldung", Empty, Empty, "secret-not-for-config", false, asService, true, "Machine\\Broker");

    [Theory]
    [InlineData(WellKnownSidType.BuiltinUsersSid)]
    [InlineData(WellKnownSidType.BuiltinAdministratorsSid)]
    [InlineData(WellKnownSidType.AuthenticatedUserSid)]
    [InlineData(WellKnownSidType.WorldSid)]
    public void Standalone_never_accepts_group_identities(WellKnownSidType type)
    {
        var sid = new SecurityIdentifier(type, null);
        var account = (NTAccount)sid.Translate(typeof(NTAccount));
        Assert.Throws<InvalidOperationException>(() => BrokerAccount.LookupUser(sid));
        Assert.Throws<InvalidOperationException>(() => BrokerAccount.Resolve(account.Value));
    }

    [Fact]
    public void Standalone_rejects_the_current_account_and_system_identities()
    {
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Throws<InvalidOperationException>(() => BrokerAccount.Resolve(identity.Name));
        var system = (NTAccount)new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Translate(typeof(NTAccount));
        Assert.Throws<InvalidOperationException>(() => BrokerAccount.Resolve(system.Value));
    }

    [Fact]
    public void Configuration_contains_only_canonical_ids_callback_and_fingerprints()
    {
        var request = Request();
        BrokerSetup.ValidateRequest(request);
        var json = BrokerSetup.WriteConfiguration(request, new string('A', 64), new string('B', 64));
        using var document = JsonDocument.Parse(json);
        var config = document.RootElement.GetProperty("EntraBroker");
        Assert.Equal(request.TenantId, config.GetProperty("TenantId").GetString());
        Assert.Equal(request.Callback, config.GetProperty("Callback").GetString());
        Assert.Equal(new string('A', 64), config.GetProperty("TlsCertificateSha256").GetString());
        Assert.Equal(new string('B', 64), config.GetProperty("AppCertificateSha256").GetString());
        Assert.DoesNotContain(request.Secret, json);
        Assert.DoesNotContain(request.Account, json);
        Assert.Throws<ArgumentException>(() => BrokerSetup.ValidateRequest(request with { TenantId = "invalid" }));
        Assert.Throws<ArgumentException>(() => BrokerSetup.ValidateRequest(request with { Callback = "https://example.test:5001" }));
        Assert.Throws<ArgumentException>(() => BrokerSetup.ValidateRequest(Request(false) with { Account = "" }));
    }

    [Fact]
    public void Packaged_setup_only_supports_standalone_with_separate_account()
    {
        BrokerSetup.ValidateRequest(Request(false) with { Packaged = true });
        Assert.Throws<ArgumentException>(() => BrokerSetup.ValidateRequest(Request() with { Packaged = true }));
        Assert.Throws<ArgumentException>(() => BrokerSetup.ValidateRequest(Request(false) with { Packaged = true, Account = "" }));
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("wrong.example.test", false)]
    public void Localhost_tls_certificate_requires_matching_SAN(string dns, bool valid)
    {
        using var key = RSA.Create(2048);
        using var certificate = CreateCertificate(key, dns);
        if (valid) BrokerSetup.ValidateCertificate(certificate, true);
        else Assert.Throws<InvalidOperationException>(() => BrokerSetup.ValidateCertificate(certificate, true));
        BrokerSetup.ValidateCertificate(certificate, false);
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
        Assert.Throws<InvalidOperationException>(() => BrokerSetup.ValidateCertificate(publicOnly, false));
    }

    [Fact]
    public void Existing_PFX_and_PEM_with_private_key_are_read_without_machine_installation()
    {
        var dir = Directory.CreateTempSubdirectory("broker-setup-");
        try
        {
            using var rsa = RSA.Create(2048);
            using var certificate = CreateCertificate(rsa, "localhost");
            var pfx = Path.Combine(dir.FullName, "localhost.pfx");
            var pem = Path.Combine(dir.FullName, "localhost.pem");
            var privateKey = Path.Combine(dir.FullName, "localhost.key");
            File.WriteAllBytes(pfx, certificate.Export(X509ContentType.Pkcs12, "fixture-password"));
            File.WriteAllText(pem, certificate.ExportCertificatePem());
            File.WriteAllText(privateKey, rsa.ExportPkcs8PrivateKeyPem());
            using var fromPfx = BrokerSetup.OpenFile(new("", pfx, "", "fixture-password"));
            using var fromPem = BrokerSetup.OpenFile(new("", pem, privateKey, ""));
            BrokerSetup.ValidateCertificate(fromPfx, true);
            BrokerSetup.ValidateCertificate(fromPem, true);
            Assert.Equal(certificate.GetCertHashString(HashAlgorithmName.SHA256), fromPfx.GetCertHashString(HashAlgorithmName.SHA256));
            Assert.Equal(certificate.GetCertHashString(HashAlgorithmName.SHA256), fromPem.GetCertHashString(HashAlgorithmName.SHA256));
            Assert.Throws<InvalidOperationException>(() => BrokerSetup.OpenFile(new("", pem, "", "")));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static X509Certificate2 CreateCertificate(RSA key, string dns)
    {
        var request = new CertificateRequest("CN=" + dns, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName(dns);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
    }

    [Theory]
    [InlineData("broker.dll", true)]
    [InlineData("Testumgebung.EntraBroker.exe", true)]
    [InlineData("Testumgebung.EntraBroker.runtimeconfig.json", true)]
    [InlineData("localhost.pfx", false)]
    [InlineData("broker.json", false)]
    [InlineData("client-secret.dpapi", false)]
    [InlineData("localhost.key", false)]
    public void Installation_copies_only_application_files(string name, bool expected) => Assert.Equal(expected, BrokerSetup.IsProgramFile(name));

    [Theory]
    [InlineData("machine-key", true)]
    [InlineData("../key", false)]
    [InlineData("..", false)]
    [InlineData("", false)]
    public void Key_container_names_cannot_escape_machine_store(string name, bool expected)
    {
        if (expected) Assert.Equal(name, BrokerSetup.CheckedName(name));
        else Assert.Throws<InvalidOperationException>(() => BrokerSetup.CheckedName(name));
    }
}
