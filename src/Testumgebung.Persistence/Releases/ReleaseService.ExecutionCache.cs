using System.Text;

namespace Testumgebung.Persistence.Releases;

public sealed partial class ReleaseService
{
    /// <summary>Lokale, verifizierte Kopien von DB-Freigaben; kein Ersatz für die zentrale Freigabezuordnung.</summary>
    public string ExecutionCacheDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Testumgebung", "ReleasePackageCache");

    /// <summary>Nur für die Ausführung einer ausgewählten Freigabe; Entwicklungsprüfung und Audit lesen weiterhin die Ablage.</summary>
    public async Task<OpenedPackage> OpenForExecutionAsync(ReleaseInfo info, CancellationToken ct = default)
    {
        if (info.State is not (ReleaseState.Released or ReleaseState.Archived))
            throw new ReleasePackageException("Das gewählte Paket ist nicht freigegeben.");
        if (!Store.CacheExecutionPackages) return await OpenAsync(info, ct).ConfigureAwait(false);

        // Neither the version string, timestamp nor the file size is a cache validity criterion.
        // Derive the local name from the store identity and expected hash, never a DB-supplied path.
        var cacheFile = Path.Combine(ExecutionCacheDirectory,
            ReleasePackage.Sha256(Encoding.UTF8.GetBytes(Store.Name + "\n" + info.PackageSha256)) + ".tpkg");
        if (await ReadExecutionCacheAsync(cacheFile, info.PackageSha256, ct).ConfigureAwait(false) is { } cached)
            return await OpenBytesAsync(info, cached, ct, hashAlreadyVerified: true).ConfigureAwait(false);

        var bytes = await PackageBytesAsync(info, ct).ConfigureAwait(false);
        var opened = await OpenBytesAsync(info, bytes, ct).ConfigureAwait(false);
        if (opened.IsIntact) await WriteExecutionCacheAsync(cacheFile, bytes, ct).ConfigureAwait(false);
        return opened;
    }

    private static async Task<byte[]?> ReadExecutionCacheAsync(string file, string expectedHash, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
            return ReleasePackage.Sha256(bytes) == expectedHash ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static async Task WriteExecutionCacheAsync(string file, byte[] bytes, CancellationToken ct)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A non-writable cache must not prevent starting a verified online package.
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
