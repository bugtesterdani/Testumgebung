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

internal static class OperatorRdpLicense
{
    internal static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Testumgebung.OperatorLicensing");
    private const string CertificateResource = "Testumgebung.OperatorLicenseCertificate";

    internal static string? Refusal(string station)
    {
        var protocol = ClientProtocol();
        if (protocol == 0) return null;
        if (protocol != 2) return "Der Windows-Sitzungstyp konnte nicht eindeutig bestimmt werden. HTML-Werkeransicht nicht gestartet.";

        try
        {
            using var verifier = CreateVerifier();
            var request = Request(station);
            var file = LicensePath(request);
            if (!File.Exists(file))
                return "Für diesen Prüfplatz fehlt die Freischaltung „HTML-Werkeransicht über RDP“.";
            if (!Directory.Exists(StorePath) || IsReparsePoint(StorePath) || IsReparsePoint(file))
                return "Der Lizenzspeicher ist nicht ordnungsgemäß eingerichtet.";
            OperatorLicenseCodec.ValidateRdpEntitlement(OperatorLicenseCodec.Verify(ReadBounded(file), verifier), request, DateTimeOffset.UtcNow);
        }
        catch (Exception error) when (IsExpected(error))
        {
            return error is InvalidDataException ? error.Message
                : "Die RDP-HTML-Lizenz oder das Prüfzertifikat konnte nicht verifiziert werden.";
        }

        return null;
    }

    internal static string? GraphicsRefusal()
        => ClientProtocol() == 2 && RenderCapability.Tier == 0
            ? "RDP-HTML ist freigeschaltet, aber für diese Sitzung ist keine Direct3D-Grafikbeschleunigung verfügbar."
            : null;

    internal static LicenseRequest Request(string station)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cert = typeof(OperatorRdpLicense).Assembly.GetManifestResourceStream(CertificateResource)
            ?? throw new InvalidDataException("Dieser Build enthält kein öffentliches Prüfzertifikat für RDP-HTML-Lizenzen.");
        if (cert.Length is <= 0 or > 8192)
            throw new InvalidDataException("Das eingebaute Prüfzertifikat hat eine ungültige Größe.");
        var data = new byte[(int)cert.Length];
        cert.ReadExactly(data);
        return OperatorLicenseCodec.ReadVerificationCertificate(data);
    }

    internal static void Import(string path, string station)
    {
        if (!Directory.Exists(StorePath) || IsReparsePoint(StorePath))
            throw new InvalidDataException("Der geschützte Lizenzordner wurde noch nicht eingerichtet.");

        using var verifier = CreateVerifier();
        var request = Request(station);
        var data = ReadBounded(path);
        OperatorLicenseCodec.ValidateRdpEntitlement(OperatorLicenseCodec.Verify(data, verifier), request, DateTimeOffset.UtcNow);
        var target = LicensePath(request);
        if (File.Exists(target) && IsReparsePoint(target))
            throw new InvalidDataException("Ein Lizenzpfad darf keine Verknüpfung sein.");
        var temp = Path.Combine(StorePath, Guid.NewGuid().ToString("N") + ".tmp");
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

    private static RSA CreateVerifier()
    {
        using var key = typeof(OperatorRdpLicense).Assembly.GetManifestResourceStream(CertificateResource)
            ?? throw new InvalidDataException("Dieser Build enthält keinen öffentlichen Prüfschlüssel für RDP-HTML-Lizenzen.");
        using var reader = new StreamReader(key);
        var pem = reader.ReadToEnd().Trim();
        if (!pem.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal)
            || !pem.EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal))
            throw new InvalidDataException("Der eingebaute Prüfschlüssel ist kein öffentlicher PEM-Schlüssel.");
        var rsa = RSA.Create();
        try { rsa.ImportFromPem(pem); return rsa; }
        catch { rsa.Dispose(); throw; }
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

    private static string LicensePath(LicenseRequest request) => Path.Combine(StorePath, Hash(request.StationId) + ".tulic");
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    internal static bool IsExpected(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or SecurityException or CryptographicException or ArgumentException or Win32Exception;

    internal static bool IsConsoleSession() => ClientProtocol() == 0;

    private static short? ClientProtocol()
    {
        // WTSClientProtocolType, WTS_CURRENT_SESSION. A WTS failure is not proof of a local session.
        var ok = WTSQuerySessionInformationW(IntPtr.Zero, -1, 16, out var buffer, out var size);
        try { return ok && buffer != IntPtr.Zero && size >= 2 ? Marshal.ReadInt16(buffer) : null; }
        finally { if (buffer != IntPtr.Zero) WTSFreeMemory(buffer); }
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr buffer);
}
