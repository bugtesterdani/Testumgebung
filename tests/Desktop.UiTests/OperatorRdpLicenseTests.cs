using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Testumgebung.Desktop.Licensing;
using Testumgebung.Desktop.Views;
using Testumgebung.OperatorLicensing;

namespace Testumgebung.Desktop.UiTests;

public sealed class OperatorRdpLicenseTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("operator-rdp-test-").FullName;
    private readonly RSA _key = RSA.Create(3072);
    private readonly byte[] _certificate;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private const string Machine = "e400dda2-ead2-4c87-934b-68631d4b8cb4";
    private const string Station = "Prüfplatz 1";

    public OperatorRdpLicenseTests()
    {
        var request = new CertificateRequest("CN=Ephemeral unit-test issuer", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        _certificate = certificate.Export(X509ContentType.Cert);
    }

    private OperatorRdpLicense Service(short? protocol = 2, string? machine = Machine)
        => new(Path.Combine(_root, "store"), () => protocol, () => machine,
            () => new MemoryStream(_certificate), new FixedClock());

    private sealed class FixedClock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    private string GrantFile(LicenseRequest request, DateTimeOffset? expires = null, RSA? signer = null)
    {
        var grant = new LicenseGrant(OperatorLicenseCodec.SchemaVersion, "unit-test",
            request.InstallationId, request.StationId, [OperatorLicenseCodec.RdpHtmlFeature], expires);
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".tulic");
        File.WriteAllBytes(path, OperatorLicenseCodec.Sign(grant, signer ?? _key));
        return path;
    }

    [Fact]
    public void Local_and_unknown_sessions_do_not_read_licences()
    {
        OperatorRdpLicense WithProtocol(short? protocol) => new(_root, () => protocol,
            () => throw new InvalidOperationException("machine lookup should not run"),
            () => throw new InvalidOperationException("certificate lookup should not run"), new FixedClock());
        Assert.Null(WithProtocol(0).Refusal(Station));
        Assert.Contains("Sitzungstyp", WithProtocol(null).Refusal(Station));
        Assert.Contains("Sitzungstyp", WithProtocol(1).Refusal(Station));
    }

    [Theory]
    [InlineData(true, true, 2, 0, 0)]
    [InlineData(true, true, 2, 1, 1)]
    [InlineData(true, true, 2, 2, 2)]
    [InlineData(true, true, 4, 7, 7)]
    [InlineData(false, true, 2, 0, null)]
    [InlineData(false, false, 0, 0, null)]
    [InlineData(true, false, 2, 0, null)]
    [InlineData(true, true, 1, 0, null)]
    public void Session_protocol_validates_native_results_and_releases_owned_buffers(
        bool querySucceeded, bool hasBuffer, int size, int protocol, int? expected)
    {
        var buffer = hasBuffer ? Marshal.AllocHGlobal(Math.Max(sizeof(short), size)) : IntPtr.Zero;
        var released = new List<IntPtr>();
        try
        {
            if (hasBuffer)
                Marshal.WriteInt16(buffer, (short)protocol);

            bool Query(out IntPtr data, out int bytes)
            {
                data = buffer;
                bytes = size;
                return querySucceeded;
            }

            var actual = OperatorRdpLicense.ReadClientProtocol(Query, released.Add);
            Assert.Equal(expected, (int?)actual);
            if (hasBuffer)
                Assert.Equal(buffer, Assert.Single(released));
            else
                Assert.Empty(released);
        }
        finally
        {
            if (hasBuffer)
                Marshal.FreeHGlobal(buffer);
        }
    }

    [Theory]
    [InlineData(null, 0, false)]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, false)]
    [InlineData(7, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(2, 0x10000, false)]
    [InlineData(2, 0x20000, false)]
    public void Graphics_refusal_only_applies_to_rdp_without_hardware_acceleration(
        int? protocol, int renderTier, bool expectedRefusal)
    {
        var tierReads = 0;
        var refusal = OperatorRdpLicense.GraphicsRefusal((short?)protocol, () =>
        {
            tierReads++;
            return renderTier;
        });
        Assert.Equal(protocol == 2 ? 1 : 0, tierReads);
        if (expectedRefusal)
            Assert.Contains("Direct3D", refusal);
        else
            Assert.Null(refusal);
    }

    [Fact]
    public void Machine_and_station_identity_are_stable_but_validated()
    {
        var service = Service();
        Assert.Equal(service.Request(Station), service.Request(" Pru\u0308fplatz 1 "));
        Assert.NotEqual(service.Request(Station).StationId, service.Request("Prüfplatz 2").StationId);
        Assert.Throws<InvalidDataException>(() => service.Request(" "));
        foreach (var bad in new[] { null, "not-a-guid", Guid.Empty.ToString() })
            Assert.Throws<InvalidDataException>(() => Service(machine: bad).Request(Station));
    }

    [Fact]
    public void Rdp_admits_only_a_persisted_grant_for_this_slot_and_machine()
    {
        var service = Service();
        var grant = GrantFile(service.Request(Station), Now.AddMinutes(1));
        Assert.Contains("fehlt", service.Refusal(Station));
        Assert.Throws<InvalidDataException>(() => service.Import(grant, Station));
        var store = Directory.CreateDirectory(Path.Combine(_root, "store"));
        service.Import(grant, Station);
        Assert.Null(service.Refusal(Station));
        Assert.Contains("fehlt", service.Refusal("Prüfplatz 2"));
        Assert.Contains("gehört nicht", Service(machine: Guid.NewGuid().ToString()).Refusal(Station));
        Assert.Throws<InvalidDataException>(() => service.Import(GrantFile(service.Request(Station), Now), Station));
        Assert.Throws<InvalidDataException>(() => service.Import(grant, "Prüfplatz 2"));
        Assert.Null(service.Refusal(Station));

        var installed = Assert.Single(store.GetFiles());
        using var mistakenIssuer = RSA.Create(3072);
        var wrong = GrantFile(service.Request(Station), signer: mistakenIssuer);
        Assert.Throws<CryptographicException>(() => service.Import(wrong, Station));
        File.Copy(wrong, installed.FullName, overwrite: true);
        Assert.Contains("nicht verifiziert", service.Refusal(Station));
        File.Copy(GrantFile(service.Request(Station), Now), installed.FullName, overwrite: true);
        Assert.Contains("abgelaufen", service.Refusal(Station));
        service.Import(grant, Station);
        Assert.Null(service.Refusal(Station));
    }

    [Fact]
    public void Certificate_and_license_files_are_bounded_and_fail_closed()
    {
        OperatorRdpLicense WithCertificate(byte[]? certificate)
            => new(_root, () => 2, () => Machine,
                () => certificate is null ? null : new MemoryStream(certificate), new FixedClock());
        Assert.Contains("kein öffentliches", WithCertificate(null).Refusal(Station));
        Assert.Contains("Größe", WithCertificate([]).Refusal(Station));
        Assert.Contains("Größe", WithCertificate(new byte[8193]).Refusal(Station));
        var service = Service();
        Directory.CreateDirectory(Path.Combine(_root, "store"));
        var path = Path.Combine(_root, "large.tulic");
        File.WriteAllBytes(path, new byte[OperatorLicenseCodec.MaxFileBytes + 1]);
        Assert.Throws<InvalidDataException>(() => service.Import(path, Station));
        Assert.Throws<FileNotFoundException>(() => service.Import(path + ".missing", Station));
        File.WriteAllBytes(path, []);
        Assert.Throws<InvalidDataException>(() => service.Import(path, Station));
    }

    [Fact]
    public void License_dialog_flow_checks_permissions_cancellation_and_user_visible_errors()
    {
        List<string> operations = [];
        List<Exception> errors = [];
        void Record(string path, string station) => operations.Add(path + ":" + station);
        SystemView.RunLicenseFileAction(null, () => throw new InvalidOperationException("not authorized"), Record, errors.Add);
        SystemView.RunLicenseFileAction(Station, () => null, Record, errors.Add);
        Assert.Empty(operations);
        SystemView.RunLicenseFileAction(Station, () => "data.tureq", Record, errors.Add);
        Assert.Equal("data.tureq:" + Station, Assert.Single(operations));
        var error = new IOException("Speichern fehlgeschlagen.");
        SystemView.RunLicenseFileAction(Station, () => "data.tulic", (_, _) => throw error, errors.Add);
        Assert.Same(error, Assert.Single(errors));
        Assert.Throws<InvalidOperationException>(() =>
            SystemView.RunLicenseFileAction(Station, () => "data.tulic", (_, _) => throw new InvalidOperationException(), errors.Add));
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
