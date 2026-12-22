using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using Microsoft.Win32;
using Testumgebung.OperatorLicensing;

namespace Testumgebung.Desktop.Licensing;

internal sealed class OperatorRdpLicense(string storePath, Func<short?> protocol, Func<string?> machineGuid,
    Func<Stream?> openCertificate, TimeProvider clock)
{
    internal static OperatorRdpLicense Current { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Testumgebung.OperatorLicensing"),
        ClientProtocol, ReadMachineGuid, OpenEmbeddedCertificate, TimeProvider.System);

    private const string CertificateResource = "Testumgebung.OperatorLicenseCertificate";
    private static readonly Type[] ExpectedFailures =
    [
        typeof(IOException), typeof(InvalidDataException), typeof(UnauthorizedAccessException),
        typeof(SecurityException), typeof(CryptographicException), typeof(ArgumentException), typeof(Win32Exception)
    ];

    private static Stream? OpenEmbeddedCertificate()
        => typeof(OperatorRdpLicense).Assembly.GetManifestResourceStream(CertificateResource);

    internal string? Refusal(string station)
    {
        var currentProtocol = protocol();
        if (currentProtocol == 0) return null;
        if (currentProtocol != 2) return "Der Windows-Sitzungstyp konnte nicht eindeutig bestimmt werden. HTML-Werkeransicht nicht gestartet.";

        try
        {
            using var verifier = CreateVerifier();
            var request = Request(station);
            var file = LicensePath(request);
            if (!File.Exists(file))
                return "Für diesen Prüfplatz fehlt die Freischaltung „HTML-Werkeransicht über RDP“.";
            if (!Directory.Exists(storePath) || IsReparsePoint(storePath) || IsReparsePoint(file))
                return "Der Lizenzspeicher ist nicht ordnungsgemäß eingerichtet.";
            OperatorLicenseCodec.ValidateRdpEntitlement(OperatorLicenseCodec.Verify(ReadBounded(file), verifier), request, clock.GetUtcNow());
        }
        catch (Exception error) when (IsExpected(error))
        {
            return error is InvalidDataException ? error.Message
                : "Die RDP-HTML-Lizenz oder das Prüfzertifikat konnte nicht verifiziert werden.";
        }

        return null;
    }

    internal static string? GraphicsRefusal()
        => GraphicsRefusal(ClientProtocol(), () => RenderCapability.Tier);

    internal static string? GraphicsRefusal(short? clientProtocol, Func<int> renderTier)
        => clientProtocol == 2 && renderTier() == 0
            ? "RDP-HTML ist freigeschaltet, aber für diese Sitzung ist keine Direct3D-Grafikbeschleunigung verfügbar."
            : null;

    private static string? ReadMachineGuid()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        return key?.GetValue("MachineGuid") as string;
    }

    internal LicenseRequest Request(string station)
    {
        if (!Guid.TryParse(machineGuid(), out var guid) || guid == Guid.Empty)
            throw new InvalidDataException("Die Windows-Installations-ID ist nicht verfügbar.");
        var stationId = station.Normalize().Trim().ToUpperInvariant();
        if (stationId.Length == 0) throw new InvalidDataException("Der Prüfplatz hat keinen gültigen Namen.");
        return new LicenseRequest(OperatorLicenseCodec.SchemaVersion,
            Hash($"Testumgebung/operator-rdp/v1/{guid:N}"), stationId);
    }

    internal void Import(string path, string station)
    {
        if (!Directory.Exists(storePath) || IsReparsePoint(storePath))
            throw new InvalidDataException("Der geschützte Lizenzordner wurde noch nicht eingerichtet.");

        using var verifier = CreateVerifier();
        var request = Request(station);
        var data = ReadBounded(path);
        OperatorLicenseCodec.ValidateRdpEntitlement(OperatorLicenseCodec.Verify(data, verifier), request, clock.GetUtcNow());
        var target = LicensePath(request);
        if (File.Exists(target) && IsReparsePoint(target))
            throw new InvalidDataException("Ein Lizenzpfad darf keine Verknüpfung sein.");
        var temp = Path.Combine(storePath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(data);
            File.Move(temp, target, overwrite: true);
        }
        catch (UnauthorizedAccessException error)
        {
            throw new UnauthorizedAccessException("Dieses Windows-Konto hat keine Schreibrechte im Lizenzspeicher. Die Windows-Lizenzverwaltung muss den Zugriff einrichten.", error);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private RSA CreateVerifier()
    {
        using var cert = openCertificate()
            ?? throw new InvalidDataException("Dieser Build enthält kein öffentliches Prüfzertifikat für RDP-HTML-Lizenzen.");
        if (cert.Length is <= 0 or > 8192)
            throw new InvalidDataException("Das eingebaute Prüfzertifikat hat eine ungültige Größe.");
        var data = new byte[(int)cert.Length];
        cert.ReadExactly(data);
        return OperatorLicenseCodec.ReadVerificationCertificate(data);
    }

    private static byte[] ReadBounded(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > OperatorLicenseCodec.MaxFileBytes)
            throw new InvalidDataException("Die Lizenzdatei hat eine ungültige Größe.");
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    private string LicensePath(LicenseRequest request) => Path.Combine(storePath, Hash(request.StationId) + ".tulic");
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    internal static bool IsExpected(Exception error) => ExpectedFailures.Any(type => type.IsInstanceOfType(error));

    internal static bool IsConsoleSession() => ClientProtocol() == 0;

    private static short? ClientProtocol()
        => ReadClientProtocol(QueryClientProtocol, WTSFreeMemory);

    internal delegate bool SessionProtocolQuery(out IntPtr buffer, out int size);

    private static bool QueryClientProtocol(out IntPtr buffer, out int size)
        // WTSClientProtocolType, WTS_CURRENT_SESSION.
        => WTSQuerySessionInformationW(IntPtr.Zero, -1, 16, out buffer, out size);

    // Keep ownership and validation at the native boundary testable even on a
    // CI runner without an interactive RDP session.
    internal static short? ReadClientProtocol(SessionProtocolQuery query, Action<IntPtr> free)
    {
        // A WTS failure is not proof of a local session.
        var ok = query(out var buffer, out var size);
        try { return ok && buffer != IntPtr.Zero && size >= sizeof(short) ? Marshal.ReadInt16(buffer) : null; }
        finally { if (buffer != IntPtr.Zero) free(buffer); }
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr buffer);
}
