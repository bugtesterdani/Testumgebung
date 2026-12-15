using System.Security.Cryptography;
using System.Text.Json;
using Testumgebung.Persistence.Programs;

namespace Testumgebung.Presentation.Releases;

/// <summary>Versioned, authenticated, password-protected transfer of exactly one local source profile.</summary>
public static class SourceCredentialTransfer
{
    private static ReadOnlySpan<byte> Magic => "TU-SOURCE-LOGIN-1"u8;
    private const int SaltSize = 32, NonceSize = 12, TagSize = 16, Iterations = 600_000;
    public const int MaximumFileBytes = 128 * 1024;
    private sealed record Payload(string Id, string Provider, string Repository, SourceLoginMode Mode, string Username, string Secret);

    public static byte[] Export(ProgramSource source, SourceCredentials credentials, string password)
    {
        ValidatePassword(password);
        ValidateCredentials(source, credentials);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new Payload(source.Id, source.Provider, source.Repository,
            credentials.Mode, credentials.Username, credentials.Secret));
        var headerLength = Magic.Length + SaltSize + NonceSize;
        try
        {
            if (plain.Length > MaximumFileBytes - headerLength - TagSize) throw new IOException("Zugangsprofil ist zu groß.");
            var result = new byte[headerLength + TagSize + plain.Length];
            Magic.CopyTo(result);
            var salt = result.AsSpan(Magic.Length, SaltSize);
            var nonce = result.AsSpan(Magic.Length + SaltSize, NonceSize);
            RandomNumberGenerator.Fill(salt);
            RandomNumberGenerator.Fill(nonce);
            var key = Derive(password, salt);
            try
            {
                using var aes = new AesGcm(key, TagSize);
                aes.Encrypt(nonce, plain, result.AsSpan(headerLength + TagSize), result.AsSpan(headerLength, TagSize),
                    result.AsSpan(0, headerLength));
                return result;
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public static SourceCredentials Import(ProgramSource source, ReadOnlySpan<byte> data, string password)
    {
        ValidatePassword(password);
        var headerLength = Magic.Length + SaltSize + NonceSize;
        if (data.Length <= headerLength + TagSize || data.Length > MaximumFileBytes || !data.StartsWith(Magic))
            throw new IOException("Unbekannte oder beschädigte Anmeldedaten-Exportdatei.");
        var plain = new byte[data.Length - headerLength - TagSize];
        var key = Derive(password, data.Slice(Magic.Length, SaltSize));
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(data.Slice(Magic.Length + SaltSize, NonceSize), data[(headerLength + TagSize)..],
                data.Slice(headerLength, TagSize), plain, data[..headerLength]);
            var entry = JsonSerializer.Deserialize<Payload>(plain);
            if (entry is null || entry.Username is null || entry.Secret is null)
                throw new IOException("Ungültiges Zugangsprofil.");
            if (entry.Id != source.Id || entry.Provider != source.Provider || entry.Repository != source.Repository)
                throw new IOException("Die Exportdatei gehört zu einer anderen Programmquelle (ID, Provider oder Repository).");
            var credentials = new SourceCredentials(entry.Mode, entry.Username, entry.Secret);
            ValidateCredentials(source, credentials);
            return credentials;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        { throw new IOException("Transportpasswort falsch oder Exportdatei beschädigt."); }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] Derive(string password, ReadOnlySpan<byte> salt)
        => Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);

    private static void ValidatePassword(string password)
    {
        if (password.Length is < 14 or > 1024 || string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Transportpasswort: mindestens 14, höchstens 1024 Zeichen.");
    }

    private static void ValidateCredentials(ProgramSource source, SourceCredentials credentials)
    {
        if (credentials.Mode is not (SourceLoginMode.GitAccessToken or SourceLoginMode.GitDeployToken or SourceLoginMode.SvnPassword))
            throw new ArgumentException("Nur ausdrücklich gespeicherte Token-/Passwort-Anmeldungen sind übertragbar.");
        credentials.Validate(source);
    }
}
