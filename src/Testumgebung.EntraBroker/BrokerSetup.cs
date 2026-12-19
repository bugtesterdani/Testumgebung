using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Testumgebung.Identity;

namespace Testumgebung.EntraBroker;

internal sealed record CertificateChoice(string Fingerprint, string File, string KeyFile, string Password)
{
    public bool FromStore => !string.IsNullOrWhiteSpace(Fingerprint);
}
internal sealed record SetupRequest(string TenantId, string ClientId, string Callback,
    CertificateChoice Tls, CertificateChoice? App, string Secret, bool TrustLocalhost,
    bool AsService, bool StartAutomatically, string Account, bool Packaged = false);

internal static class BrokerSetup
{
    internal const string ServiceName = "TestumgebungEntra";
    internal static string ConfigDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ServiceName);
    internal static string ProgramDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ServiceName);
    internal static string ExePath => Path.Combine(ProgramDirectory, "Testumgebung.EntraBroker.exe");
    private static readonly SecurityIdentifier Admin = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);

    internal static void RequireAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Die Einrichtung muss als Administrator ausgeführt werden.");
    }

    internal static void ValidateRequest(SetupRequest request)
    {
        if (!Guid.TryParse(request.TenantId, out _) || !Guid.TryParse(request.ClientId, out _))
            throw new ArgumentException("Mandanten-ID und Anwendungs-ID müssen GUIDs sein.");
        if (!EntraBrokerProtocol.IsCallback(request.Callback))
            throw new ArgumentException("Die Rückrufadresse muss die registrierte HTTPS-Adresse localhost:5001 sein.");
        if (request.Packaged && request.AsService)
            throw new ArgumentException("Für die Dienstregistrierung bitte das separate Broker-ZIP verwenden.");
        if (!request.AsService && string.IsNullOrWhiteSpace(request.Account))
            throw new ArgumentException("Für den Betrieb ohne Dienst ein separates Windows-Standardkonto angeben.");
    }

    internal static void ValidateCertificate(X509Certificate2 certificate, bool tls)
    {
        if (!certificate.HasPrivateKey || DateTime.Now < certificate.NotBefore || DateTime.Now >= certificate.NotAfter)
            throw new InvalidOperationException("Das Zertifikat ist zeitlich ungültig oder enthält keinen privaten Schlüssel.");
        if (!tls)
        {
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is null) throw new InvalidOperationException("Das App-Zertifikat benötigt einen privaten RSA-Schlüssel.");
            return;
        }

        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san is null || !san.EnumerateDnsNames().Any(name => name.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Das TLS-Zertifikat benötigt localhost als DNS-Namen im Subject Alternative Name.");
        var eku = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        if (eku is not null && !eku.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
            throw new InvalidOperationException("Das TLS-Zertifikat ist nicht für Serverauthentifizierung vorgesehen.");
    }

    internal static string WriteConfiguration(SetupRequest request, string tls, string? app)
        => JsonSerializer.Serialize(new
        {
            EntraBroker = new { TenantId = Guid.Parse(request.TenantId).ToString(), ClientId = Guid.Parse(request.ClientId).ToString(),
                request.Callback, TlsCertificateSha256 = tls, AppCertificateSha256 = app }
        }, new JsonSerializerOptions { WriteIndented = true });

    internal static string Apply(SetupRequest request)
    {
        RequireAdministrator();
        ValidateRequest(request);
        EnsureStopped();
        using var tls = OpenAndValidate(request.Tls, true);
        using var app = request.App is null ? null : OpenAndValidate(request.App, false);
        if (app is null && string.IsNullOrEmpty(request.Secret) && !File.Exists(Path.Combine(ConfigDirectory, "client-secret.dpapi")))
            throw new InvalidOperationException("Client-Secret eingeben oder ein App-Zertifikat auswählen.");
        var existingService = ServiceExists();
        if (!request.AsService && existingService)
            throw new InvalidOperationException("Ein Dienst ist bereits registriert. Vor dem Wechsel in den Standalone-Modus die IT den Dienst entfernen lassen.");

        // Validate existing service and certificate trust before changing the protected files.
        if (existingService) ValidateServicePath();
        var standaloneReader = request.AsService ? null : ResolveAccount(request.Account);
        EnsureTrust(tls, request.TrustLocalhost);
        using var installedTls = InstallCertificate(request.Tls, tls);
        using var installedApp = request.App is null ? null : InstallCertificate(request.App, app!);
        var reader = standaloneReader ?? EnsureService();
        GrantKeyRead(installedTls, reader);
        if (installedApp is not null) GrantKeyRead(installedApp, reader);
        if (!request.Packaged) InstallProgram(reader);
        ProtectDirectory(ConfigDirectory, reader);
        WriteSecret(request, reader, installedApp is null);
        var fingerprint = installedTls.GetCertHashString(HashAlgorithmName.SHA256);
        WriteProtected("broker.json", Encoding.UTF8.GetBytes(WriteConfiguration(request, fingerprint,
            installedApp?.GetCertHashString(HashAlgorithmName.SHA256))), reader);
        if (request.AsService) Sc("config", ServiceName, "obj=", @"NT SERVICE\" + ServiceName, "start=", request.StartAutomatically ? "auto" : "demand");
        return fingerprint;
    }

    private static X509Certificate2 OpenAndValidate(CertificateChoice choice, bool tls)
    {
        var certificate = choice.FromStore ? BrokerCredentials.LoadCertificate(choice.Fingerprint) : OpenFile(choice);
        try { ValidateCertificate(certificate, tls); return certificate; }
        catch { certificate.Dispose(); throw; }
    }

    internal static X509Certificate2 OpenFile(CertificateChoice choice)
    {
        if (choice.File.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || choice.File.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
            return X509CertificateLoader.LoadPkcs12FromFile(choice.File, choice.Password, X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
        if (string.IsNullOrWhiteSpace(choice.KeyFile))
            throw new InvalidOperationException("Für ein PEM-Zertifikat die passende Private-Key-Datei auswählen.");
        return string.IsNullOrEmpty(choice.Password)
            ? X509Certificate2.CreateFromPemFile(choice.File, choice.KeyFile)
            : X509Certificate2.CreateFromEncryptedPemFile(choice.File, choice.Password, choice.KeyFile);
    }

    private static X509Certificate2 InstallCertificate(CertificateChoice choice, X509Certificate2 validated)
    {
        if (choice.FromStore) return new X509Certificate2(validated);
        var fingerprint = validated.GetCertHashString(HashAlgorithmName.SHA256);
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        using var existing = store.Certificates.OfType<X509Certificate2>().FirstOrDefault(c =>
            c.HasPrivateKey && c.GetCertHashString(HashAlgorithmName.SHA256).Equals(fingerprint, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return new X509Certificate2(existing);

        // Only a transient in-memory PKCS#12 is used to transfer PEM/PFX into the Windows machine store.
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var bytes = validated.Export(X509ContentType.Pkcs12, password);
        try
        {
            var installed = X509CertificateLoader.LoadPkcs12(bytes, password, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
            try { store.Add(installed); return installed; }
            catch { installed.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void EnsureTrust(X509Certificate2 tls, bool trustLocalhost)
    {
        using var chain = new X509Chain(useMachineContext: true);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // install-time chain check; actual HTTPS validation is unchanged
        if (chain.Build(tls)) return;
        if (!trustLocalhost || !tls.SubjectName.RawData.AsSpan().SequenceEqual(tls.IssuerName.RawData) ||
            tls.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            throw new InvalidOperationException("Die TLS-Zertifikatskette ist nicht vertrauenswürdig. Vertrauenskette installieren oder ein selbstsigniertes localhost-Zertifikat ausdrücklich freigeben.");
        using var validation = new X509Chain(useMachineContext: true);
        validation.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        validation.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        validation.ChainPolicy.CustomTrustStore.Add(tls);
        if (!validation.Build(tls)) throw new InvalidOperationException("Das selbstsignierte localhost-Zertifikat ist ungültig.");
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        using var publicOnly = X509CertificateLoader.LoadCertificate(tls.RawData);
        store.Add(publicOnly);
        if (!chain.Build(tls)) throw new InvalidOperationException("Die TLS-Zertifikatskette bleibt ungültig.");
    }

    private static void GrantKeyRead(X509Certificate2 certificate, SecurityIdentifier reader)
    {
        using var rsa = certificate.GetRSAPrivateKey();
        using var ec = certificate.GetECDsaPrivateKey();
        var machine = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var key = rsa switch
        {
            RSACng cng when cng.Key.IsMachineKey => Path.Combine(machine, "Microsoft", "Crypto", "Keys", CheckedName(cng.Key.UniqueName)),
            RSACryptoServiceProvider csp when csp.CspKeyContainerInfo.MachineKeyStore => Path.Combine(machine, "Microsoft", "Crypto", "RSA", "MachineKeys", CheckedName(csp.CspKeyContainerInfo.UniqueKeyContainerName)),
            _ when ec is ECDsaCng cng && cng.Key.IsMachineKey => Path.Combine(machine, "Microsoft", "Crypto", "Keys", CheckedName(cng.Key.UniqueName)),
            _ => throw new InvalidOperationException("Der private Schlüssel liegt nicht in einem unterstützten Maschinen-Schlüsselspeicher. Schlüsselrechte manuell durch die IT setzen.")
        };
        var file = new FileInfo(key);
        RejectLink(file);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.Read, AccessControlType.Allow));
        file.SetAccessControl(acl);
    }

    internal static string CheckedName(string? name)
        => !string.IsNullOrWhiteSpace(name) && Path.GetFileName(name) == name && name is not ("." or "..")
            ? name : throw new InvalidOperationException("Ungültiger Schlüsselcontainername.");

    private static void RejectLink(FileSystemInfo entry)
    {
        try
        {
            if (File.GetAttributes(entry.FullName).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Verknüpfungen sind im Broker-Speicher nicht zulässig: " + entry.FullName);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static void ProtectDirectory(string path, SecurityIdentifier reader)
    {
        var directory = new DirectoryInfo(path);
        RejectLink(directory);
        directory.Create();
        var acl = new DirectorySecurity();
        acl.SetOwner(Admin);
        acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { Admin, SystemSid })
            acl.AddAccessRule(new(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (reader != Admin && reader != SystemSid)
            acl.AddAccessRule(new(reader, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    private static void ProtectFile(string path, SecurityIdentifier reader)
    {
        var file = new FileInfo(path);
        RejectLink(file);
        var acl = new FileSecurity();
        acl.SetOwner(Admin);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(Admin, FileSystemRights.FullControl, AccessControlType.Allow));
        acl.AddAccessRule(new(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        if (reader != Admin && reader != SystemSid)
            acl.AddAccessRule(new(reader, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        file.SetAccessControl(acl);
    }

    private static void WriteProtected(string name, byte[] bytes, SecurityIdentifier reader)
    {
        var destination = Path.Combine(ConfigDirectory, name);
        RejectLink(new FileInfo(destination));
        var temp = Path.Combine(ConfigDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            ProtectFile(temp, reader);
            File.Move(temp, destination, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void WriteSecret(SetupRequest request, SecurityIdentifier reader, bool useSecret)
    {
        if (!useSecret)
        {
            var previous = Path.Combine(ConfigDirectory, "client-secret.dpapi");
            if (File.Exists(previous)) ProtectFile(previous, reader);
            return;
        }
        if (string.IsNullOrEmpty(request.Secret))
        {
            ProtectFile(Path.Combine(ConfigDirectory, "client-secret.dpapi"), reader);
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(request.Secret);
        try { WriteProtected("client-secret.dpapi", ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine), reader); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static SecurityIdentifier ResolveAccount(string account)
    {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        using var current = WindowsIdentity.GetCurrent();
        if (sid == Admin || sid == SystemSid || sid == current.User)
            throw new InvalidOperationException("Ein separates Standardkonto ist erforderlich, nicht das administrierende Konto.");
        return sid;
    }

    internal static bool ServiceExists()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName);
        return key is not null;
    }

    private static void EnsureStopped()
    {
        var own = Environment.ProcessId;
        if (Process.GetProcessesByName("Testumgebung.EntraBroker").Any(process => process.Id != own))
            throw new InvalidOperationException("Der Anmelde-Broker läuft bereits. Dienst bzw. Standalone-Prozess vor der Einrichtung beenden.");
    }

    private static void InstallProgram(SecurityIdentifier reader)
    {
        ProtectDirectory(ProgramDirectory, reader);
        var source = Path.GetFullPath(AppContext.BaseDirectory);
        if (string.Equals(Path.TrimEndingDirectorySeparator(source), Path.TrimEndingDirectorySeparator(ProgramDirectory), StringComparison.OrdinalIgnoreCase))
        {
            foreach (var installed in new DirectoryInfo(ProgramDirectory).EnumerateFiles().Where(file => IsProgramFile(file.Name))) ProtectFile(installed.FullName, reader);
            return;
        }
        foreach (var file in new DirectoryInfo(source).EnumerateFiles())
        {
            if (!IsProgramFile(file.Name)) continue;
            RejectLink(file);
            var target = Path.Combine(ProgramDirectory, file.Name);
            var existing = new FileInfo(target);
            RejectLink(existing);
            if (existing.Exists) ProtectFile(target, reader);
            File.Copy(file.FullName, target, overwrite: true);
            ProtectFile(target, reader);
        }
        if (!File.Exists(ExePath)) throw new InvalidOperationException("Broker-EXE fehlt. Bitte das veröffentlichte Broker-ZIP verwenden.");
    }

    internal static bool IsProgramFile(string name)
        => name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Testumgebung.EntraBroker.exe", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Testumgebung.EntraBroker.deps.json", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("Testumgebung.EntraBroker.runtimeconfig.json", StringComparison.OrdinalIgnoreCase);

    private static SecurityIdentifier EnsureService()
    {
        if (!ServiceExists()) Sc("create", ServiceName, "binPath=", "\"" + ExePath + "\"", "start=", "disabled", "DisplayName=", "Testumgebung Entra-Anmeldung");
        ValidateServicePath();
        return (SecurityIdentifier)new NTAccount("NT SERVICE", ServiceName).Translate(typeof(SecurityIdentifier));
    }

    private static void ValidateServicePath()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceName)
            ?? throw new InvalidOperationException("Dienst konnte nicht gefunden werden.");
        var executable = (key.GetValue("ImagePath") as string)?.Trim().Trim('"');
        if (!string.Equals(executable, ExePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Der vorhandene Dienst verwendet einen anderen Pfad. Die IT muss ihn vor einer Migration prüfen.");
    }

    internal static void StartService() { RequireAdministrator(); Sc("start", ServiceName); }

    private static void Sc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Dienstverwaltung konnte nicht gestartet werden.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) throw new InvalidOperationException("Zeitlimit bei der Dienstverwaltung.");
        if (process.ExitCode != 0) throw new InvalidOperationException("Dienstverwaltung: " + output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }
}
