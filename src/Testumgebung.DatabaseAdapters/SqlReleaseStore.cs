/**
 * @file
 * @brief Speichert Release-Pakete, Zustandswechsel und Audit-Einträge in der Prüfdatenbank.
 */

using System.Data.Common;
using System.Globalization;
using Testumgebung.Persistence.Releases;

namespace Testumgebung.DatabaseAdapters;

/// <summary>
/// Release-Pakete und Audit-Log in der Prüfdatenbank (<c>tu_releases</c>, <c>tu_audit_log</c>, Schema v2).
/// Pakete werden nur eingefügt, nie geändert; Zustandswechsel sind bedingte Updates (nur aus dem erwarteten Zustand).
/// Audit-Einträge werden fortlaufend nummeriert und verkettet; parallele Schreiber wiederholen bei Schlüsselkonflikt.
/// </summary>
public sealed class SqlReleaseStore(SqlRunDatabase database) : IReleaseStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Hash, Testumgebung.Persistence.Programs.SourceVersion? Source)> _sources = new();
    private const string Columns = "release_id, project_name, version, state, package_sha256, package_size, created_by, created_utc, " +
                                   "reviewed_by, reviewed_utc, released_by, released_utc, archived_utc, review_report";

    public string Name => database.Name;
    public bool StoreSourceReferences => true;
    public bool CacheExecutionPackages => true;

    private async Task<List<ReleaseInfo>> ReadRowsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new SqlRunDatabase.Writer(connection, null, cancellationToken).Command($"SELECT {Columns} FROM tu_releases");
        var list = new List<ReleaseInfo>();
        await using var dbDataReader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await dbDataReader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ReleaseInfo(
                Str(dbDataReader, 0)!, Str(dbDataReader, 1)!, Str(dbDataReader, 2)!, ReleaseStateText.Parse(Str(dbDataReader, 3)!), Str(dbDataReader, 4)!, Lng(dbDataReader, 5) ?? 0,
                Str(dbDataReader, 6)!, Time(Lng(dbDataReader, 7))!.Value, Str(dbDataReader, 8), Time(Lng(dbDataReader, 9)), Str(dbDataReader, 10), Time(Lng(dbDataReader, 11)), Time(Lng(dbDataReader, 12)), Str(dbDataReader, 13)));
        }
        return list.OrderByDescending(release => release.CreatedAt).ToList();
    }

    public async Task<IReadOnlyList<ReleaseInfo>> ListMetadataAsync(CancellationToken cancellationToken = default)
        => await ReadRowsAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<ReleaseInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        var list = await ReadRowsAsync(cancellationToken).ConfigureAwait(false);
        for (var index = 0; index < list.Count; index++)
        {
            var info = list[index];
            if (!_sources.TryGetValue(info.ReleaseId, out var cached) || cached.Hash != info.PackageSha256)
            {
                var bytes = await GetPackageAsync(info.ReleaseId, cancellationToken).ConfigureAwait(false);
                cached = (info.PackageSha256, ReleasePackage.ReadSource(bytes)); _sources[info.ReleaseId] = cached;
            }
            list[index] = info with { Source = cached.Source };
        }
        return list;
    }

    public async Task<byte[]> GetPackageAsync(string releaseId, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenMigratedAsync(cancellationToken).ConfigureAwait(false);
        var value = await new SqlRunDatabase.Writer(connection, null, cancellationToken)
            .ValueAsync("SELECT package FROM tu_releases WHERE release_id = @id", ("id", releaseId)).ConfigureAwait(false);
        return value as byte[] ?? throw new ReleasePackageException($"Paket {releaseId} nicht gefunden.");
    }

    public Task CreateAsync(ReleaseInfo info, byte[] package, AuditDraft audit, CancellationToken cancellationToken = default)
    {
        ReleasePackage.ValidateForSqlStorage(info, package);
        return InTransaction(async writer =>
        {
            if (await writer.ScalarAsync("SELECT COUNT(*) FROM tu_releases WHERE project_name = @p AND version = @v",
                    ("p", info.ProjectName), ("v", info.Version)).ConfigureAwait(false) > 0)
                throw new InvalidOperationException($"Version {info.Version} von '{info.ProjectName}' existiert bereits.");
            await writer.ExecAsync(
                """
                INSERT INTO tu_releases (release_id, project_name, version, state, package, package_sha256, package_size, created_by, created_utc)
                VALUES (@id, @project, @version, @state, @package, @sha, @size, @by, @at)
                """,
                ("id", info.ReleaseId), ("project", info.ProjectName), ("version", info.Version), ("state", ReleaseStateText.Code(info.State)),
                ("package", package), ("sha", info.PackageSha256), ("size", (long)package.Length), ("by", info.CreatedBy),
                ("at", info.CreatedAt.UtcTicks)).ConfigureAwait(false);
            await AppendAsync(writer, audit).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }

    public Task<bool> TransitionAsync(ReleaseTransition t, AuditDraft audit, CancellationToken cancellationToken = default)
        => InTransaction(async writer =>
        {
            var project = await writer.ValueAsync("SELECT project_name FROM tu_releases WHERE release_id = @id", ("id", t.ReleaseId)).ConfigureAwait(false) as string;
            if (project is null) return false;
            if (t.ArchiveOtherReleased)
                await writer.ExecAsync("UPDATE tu_releases SET state = @archived, archived_utc = @t WHERE project_name = @p AND state = @released AND release_id <> @id",
                    ("archived", ReleaseStateText.Code(ReleaseState.Archived)), ("t", t.Time.UtcTicks), ("p", project),
                    ("released", ReleaseStateText.Code(ReleaseState.Released)), ("id", t.ReleaseId)).ConfigureAwait(false);
            var (setBy, setAt) = t.To switch
            {
                ReleaseState.Review => ("reviewed_by", "reviewed_utc"),
                ReleaseState.Released => ("released_by", "released_utc"),
                _ => ((string?)null, "archived_utc"),
            };
            var sql = $"UPDATE tu_releases SET state = @to, {setAt} = @t" + (setBy is null ? "" : $", {setBy} = @user") +
                      (t.ReviewReport is null ? "" : ", review_report = @report") + " WHERE release_id = @id AND state = @from";
            var args = new List<(string, object?)>
            {
                ("to", ReleaseStateText.Code(t.To)), ("t", t.Time.UtcTicks), ("id", t.ReleaseId), ("from", ReleaseStateText.Code(t.From)),
            };
            if (setBy is not null) args.Add(("user", t.User));
            if (t.ReviewReport is not null) args.Add(("report", t.ReviewReport));
            if (await writer.ExecCountAsync(sql, args.ToArray()).ConfigureAwait(false) != 1) throw new StaleReleaseException();
            await AppendAsync(writer, audit).ConfigureAwait(false);
            return true;
        }, cancellationToken, staleIsFalse: true);

    public Task AppendAuditAsync(AuditDraft audit, CancellationToken cancellationToken = default)
        => InTransaction(async writer =>
        {
            await AppendAsync(writer, audit).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    public async Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new SqlRunDatabase.Writer(connection, null, cancellationToken)
            .Command("SELECT seq, time_utc, user_name, action, details, release_id, prev_hash, entry_hash FROM tu_audit_log ORDER BY seq");
        var list = new List<AuditEntry>();
        await using var dbDataReader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await dbDataReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(new AuditEntry(Lng(dbDataReader, 0)!.Value, Time(Lng(dbDataReader, 1))!.Value, Str(dbDataReader, 2) ?? "", Str(dbDataReader, 3) ?? "", Str(dbDataReader, 4) ?? "", Str(dbDataReader, 5), Str(dbDataReader, 6) ?? "", Str(dbDataReader, 7) ?? ""));
        return list;
    }

    private static async Task AppendAsync(SqlRunDatabase.Writer writer, AuditDraft auditDraft)
    {
        var last = await writer.ScalarAsync("SELECT COALESCE(MAX(seq), 0) FROM tu_audit_log").ConfigureAwait(false);
        var previous = last == 0
            ? AuditChain.Genesis
            : await writer.ValueAsync("SELECT entry_hash FROM tu_audit_log WHERE seq = @s", ("s", last)).ConfigureAwait(false) as string ?? AuditChain.Genesis;
        var auditEntry = AuditChain.Create(last + 1, auditDraft.Time, auditDraft.User, auditDraft.Action, auditDraft.Details, auditDraft.ReleaseId, previous);
        await writer.ExecAsync(
            """
            INSERT INTO tu_audit_log (seq, time_utc, time_text, user_name, action, details, release_id, prev_hash, entry_hash)
            VALUES (@seq, @t, @text, @user, @action, @details, @release, @prev, @hash)
            """,
            ("seq", auditEntry.Sequence), ("t", auditEntry.Time.UtcTicks), ("text", auditEntry.Time.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture)),
            ("user", auditEntry.User), ("action", auditEntry.Action), ("details", auditEntry.Details), ("release", auditEntry.ReleaseId), ("prev", auditEntry.PreviousHash), ("hash", auditEntry.Hash)).ConfigureAwait(false);
    }

    private sealed class StaleReleaseException : Exception;

    /// <summary>Transaktion mit Wiederholung bei Schlüsselkonflikt (zwei Prüfplätze schreiben gleichzeitig ins Audit-Log).</summary>
    private async Task<bool> InTransaction(Func<SqlRunDatabase.Writer, Task<bool>> work, CancellationToken ct, bool staleIsFalse = false)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await database.OpenMigratedAsync(ct).ConfigureAwait(false);
            // Zustandswechsel und Audit-Nachweis dürfen nicht unabhängig voneinander dauerhaft werden.
            await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                var result = await work(new SqlRunDatabase.Writer(connection, tx, ct)).ConfigureAwait(false);
                if (result) await tx.CommitAsync(ct).ConfigureAwait(false);
                else await tx.RollbackAsync(ct).ConfigureAwait(false);
                return result;
            }
            catch (StaleReleaseException) when (staleIsFalse)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return false;
            }
            catch (DbException) when (attempt < 3)
            {
                try { await tx.RollbackAsync(ct).ConfigureAwait(false); }
                catch (DbException) { }
                await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    private static string? Str(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static long? Lng(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(long? ticks) => ticks is { } typeCode ? new DateTimeOffset(typeCode, TimeSpan.Zero).ToLocalTime() : null;
}
