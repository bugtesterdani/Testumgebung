using System.IO;
using System.Security.Cryptography;

namespace Testumgebung.LicenseSigner;

internal static class SigningKey
{
    private const string Name = "Testumgebung.OperatorLicensing.Rsa3072.v1";
    private static readonly CngProvider Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider;

    public static RSACng OpenOrCreate()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var key = OpenKey();
        if (key.IsMachineKey || key.AlgorithmGroup != CngAlgorithmGroup.Rsa ||
            key.KeySize != 3072 || key.KeyUsage != CngKeyUsages.Signing ||
            key.ExportPolicy != CngExportPolicies.None)
            throw new InvalidDataException("Der vorhandene Windows-Schlüssel entspricht nicht der Signiererrichtlinie.");
        return new RSACng(key);
    }

    private static CngKey OpenKey()
    {
        if (CngKey.Exists(Name, Provider)) return CngKey.Open(Name, Provider);
        var parameters = new CngKeyCreationParameters
        {
            Provider = Provider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None));
        try { return CngKey.Create(CngAlgorithm.Rsa, Name, parameters); }
        catch (CryptographicException) when (CngKey.Exists(Name, Provider))
        {
            // Another signer instance may have created the key. Never replace it.
            return CngKey.Open(Name, Provider);
        }
    }
}
