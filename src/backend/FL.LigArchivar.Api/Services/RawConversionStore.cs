using System.Security.Cryptography;
using System.Text.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core.Data;
using Microsoft.Data.Sqlite;
using FileState = FL.LigArchivar.Api.Models.RawConversionFileState;
using SourceStatus = FL.LigArchivar.Api.Models.RawConversionSourceStatus;

namespace FL.LigArchivar.Api.Services;

public sealed class RawConversionStore(RenameAuditStore audit, IConfiguration configuration)
{
    public void Initialize()
    {
        using var existing = OpenRead();
        CheckProvenanceHistory(existing);
        audit.CheckWritable();
        using var connection = audit.Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS raw_jobs (
                id TEXT PRIMARY KEY NOT NULL,
                event_path TEXT NOT NULL,
                account TEXT NOT NULL,
                version TEXT NOT NULL,
                state TEXT NOT NULL,
                message TEXT
            );
            CREATE INDEX IF NOT EXISTS raw_jobs_event ON raw_jobs(event_path, account);
            CREATE TABLE IF NOT EXISTS raw_results (
                job_id TEXT NOT NULL,
                ordinal INTEGER NOT NULL,
                result TEXT NOT NULL,
                PRIMARY KEY (job_id, ordinal)
            );
            CREATE TABLE IF NOT EXISTS raw_protected (
                file_id TEXT NOT NULL,
                sha256 TEXT NOT NULL,
                PRIMARY KEY (file_id, sha256)
            );
            CREATE INDEX IF NOT EXISTS raw_protected_hash ON raw_protected(sha256);
            CREATE TABLE IF NOT EXISTS raw_path_receipts (
                id TEXT PRIMARY KEY NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    public void Start(RawConversionJobDto job, string account)
    {
        using var connection = audit.Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO raw_jobs(id, event_path, account, version, state)
            VALUES($id, $path, $account, $version, $state)
            """;
        command.Parameters.AddWithValue("$id", job.Id.ToString());
        command.Parameters.AddWithValue("$path", job.EventPath);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$version", job.ConverterVersion);
        command.Parameters.AddWithValue("$state", job.State);
        command.ExecuteNonQuery();
        for (var index = 0; index < job.Files.Length; index++)
            WriteFile(connection, transaction, job.Id, index, job.Files[index]);
        transaction.Commit();
    }

    public void Finish(Guid id, string state, string? message)
    {
        using var connection = audit.Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE raw_jobs SET state = $state, message = $message WHERE id = $id";
        command.Parameters.AddWithValue("$state", state);
        command.Parameters.AddWithValue("$message", (object?)message ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", id.ToString());
        command.ExecuteNonQuery();
    }

    internal void Record(RawConversionJobDto job, string account, int index, RawConversionFileDto result,
        string auditAction, RawFileSnapshot? protect = null)
    {
        var timestamp = DateTimeOffset.UtcNow;
        using var connection = audit.Open(SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        WriteFile(connection, transaction, job.Id, index, result with { TimestampUtc = timestamp });
        if (protect is not null)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO raw_protected(file_id, sha256) VALUES ($identity, $hash)";
            command.Parameters.AddWithValue("$identity", protect.Identity.FileId);
            command.Parameters.AddWithValue("$hash", protect.Sha256);
            command.ExecuteNonQuery();
        }
        RenameAuditStore.Insert(connection, transaction, new AuditEntryDto(job.Id, timestamp, account, "raw", auditAction,
            $"{job.EventPath}/{result.SourceName}", $"{job.EventPath}/{result.TargetName}"));
        transaction.Commit();
    }

    public (RawConversionJobDto Job, string Account)[] InterruptedJobs()
    {
        using var connection = OpenRead();
        if (connection is null)
            return [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, event_path, account, version, state, message FROM raw_jobs WHERE state = 'running'";
        using var rows = command.ExecuteReader();
        var jobs = new List<(RawConversionJobDto, string)>();
        while (rows.Read())
            jobs.Add((ReadJob(connection, rows), rows.GetString(2)));
        return jobs.ToArray();
    }

    internal bool HasUnresolvedJob(string source, string destination)
    {
        using var connection = OpenRead();
        if (connection is null)
            return false;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, event_path, account, version, state, message FROM raw_jobs
            WHERE event_path IN ($source, $destination)
            """;
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$destination", destination);
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            if (rows.GetString(4) is not ("completed" or "cancelled" or "interrupted")
                || ReadJob(connection, rows).Files.Any(HasUnresolvedResult))
                return true;
        }
        return false;
    }

    // A job can finish with an unknown original or an uncertain DNG publication.
    private static bool HasUnresolvedResult(RawConversionFileDto file) => file.State switch
    {
        FileState.Failed or FileState.Skipped => file.SourceStatus is not (SourceStatus.Retained or SourceStatus.Unknown),
        FileState.Created => file.SourceStatus != SourceStatus.Removed
            && (file.SourceStatus != SourceStatus.Retained || file.Reason is null),
        FileState.Interrupted => file.SourceStatus != SourceStatus.Retained || file.VerifiedSha256 is not null,
        _ => true,
    };

    public RawConversionJobDto? Get(string eventPath, string account, Guid? id = null)
    {
        using var connection = OpenRead();
        if (connection is null)
            return null;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, event_path, account, version, state, message FROM raw_jobs
            WHERE event_path = $path AND account = $account AND ($id IS NULL OR id = $id)
            ORDER BY rowid DESC LIMIT 1
            """;
        command.Parameters.AddWithValue("$path", eventPath);
        command.Parameters.AddWithValue("$account", account);
        command.Parameters.AddWithValue("$id", (object?)id?.ToString() ?? DBNull.Value);
        using var rows = command.ExecuteReader();
        return rows.Read() ? ReadJob(connection, rows) : null;
    }

    internal HashSet<string> FindProtectedDngs(string directoryPath, RenamePlan plan, bool physicalFiles,
        bool allowInitialization, out bool needsInitialization)
    {
        needsInitialization = false;
        var protectedPaths = new HashSet<string>(StringComparer.Ordinal);
        if (!physicalFiles)
            return protectedPaths;
        var entries = plan.Entries.Where(entry => entry.SourcePath != entry.DestinationPath
            && Path.GetExtension(entry.SourcePath).Equals(".dng", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length == 0)
            return protectedPaths;
        using var connection = OpenRead();
        using var directory = OperatingSystem.IsLinux()
            ? RawArchiveDirectory.Open(directoryPath, requestExclusive: false)
            : null;
        using var command = connection?.CreateCommand();
        if (command is not null)
            command.CommandText = "SELECT EXISTS(SELECT 1 FROM raw_protected WHERE file_id = $id OR sha256 = $hash)";
        var identity = command?.Parameters.Add("$id", SqliteType.Text);
        var hash = command?.Parameters.Add("$hash", SqliteType.Text);
        var checkedHistory = false;
        foreach (var entry in entries)
        {
            var path = entry.SourcePath;
            try
            {
                var name = Path.GetFileName(path);
                RawFileIdentity? original = null;
                if (directory is null && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Die DNG-Datei ist eine Verknüpfung.");
                using var file = directory is null
                    ? File.OpenRead(path)
                    : directory.OpenRegularFile(name, out original);
                var registered = directory?.HasDngPathProtection(name) == true || RawReplacementMarker.IsPresent(file);
                if (!registered && command is not null)
                {
                    identity!.Value = (object?)original?.FileId ?? DBNull.Value;
                    hash!.Value = Convert.ToHexString(SHA256.HashData(file));
                    registered = (long)command.ExecuteScalar()! != 0;
                }
                if (!registered && entry.DestinationPath is null && !checkedHistory)
                {
                    if (connection is null && !allowInitialization)
                        throw new IOException("Der DNG-Herkunftsspeicher ist nicht verfügbar.");

                    CheckProvenanceHistory(connection);
                    // The caller can initialize the store once the entire rename plan has passed preflight.
                    needsInitialization = connection is null;
                    checkedHistory = true;
                }
                if (directory is not null && original != directory.Find(name))
                    throw new IOException("Die DNG-Datei hat sich während der Prüfung geändert.");
                if (registered)
                    protectedPaths.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var message = $"Die Herkunft von '{Path.GetFileName(path)}' konnte nicht geprüft werden. Es wurde keine Datei geändert.";
                if (ex is RawProvenanceUnavailable)
                    message += $" {ex.Message}";
                throw new RawProvenanceUnavailable(message, ex);
            }
        }
        return protectedPaths;
    }

    internal void ProtectRenameDestinations(string directoryPath, RenamePlan plan, HashSet<string> protectedPaths)
    {
        if (!OperatingSystem.IsLinux() || protectedPaths.Count == 0)
            return;
        var destinations = plan.Entries.Where(entry => entry.DestinationPath is not null
            && entry.SourcePath != entry.DestinationPath && protectedPaths.Contains(entry.SourcePath)).ToArray();
        if (destinations.Length == 0)
            return;
        using var connection = OpenRead();
        if (connection is null)
            throw MissingProvenanceHistory();
        CheckProvenanceHistory(connection);
        using var directory = RawArchiveDirectory.Open(directoryPath, requestExclusive: false);
        // Keep the source receipt too: a crash can leave the file under either name.
        foreach (var entry in destinations)
            ProtectDngPath(directory, Path.GetFileName(entry.DestinationPath!));
    }

    internal void ProtectDngPath(RawArchiveDirectory directory, string name) =>
        directory.ProtectDngPath(name, RegisterPathReceipt);

    private void RegisterPathReceipt(string receipt)
    {
        using var connection = audit.Open(SqliteOpenMode.ReadWrite);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO raw_path_receipts(id) VALUES ($id)";
        command.Parameters.AddWithValue("$id", receipt);
        command.ExecuteNonQuery();
    }

    private void CheckProvenanceHistory(SqliteConnection? connection)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        };
        var archiveRoot = configuration["ARCHIVE_ROOT"] ?? "/archive";
        using var check = connection?.CreateCommand();
        var id = check?.Parameters.Add("$id", SqliteType.Text);
        if (check is not null)
            check.CommandText = "SELECT EXISTS(SELECT 1 FROM raw_path_receipts WHERE id = $id)";
        foreach (var path in Directory.EnumerateDirectories(archiveRoot, RawArchiveDirectory.ProvenanceDirectory, options))
        {
            if (check is null)
                throw MissingProvenanceHistory();
            foreach (var receipt in Directory.EnumerateFileSystemEntries(path))
            {
                var extension = Path.GetExtension(receipt);
                if (!extension.StartsWith('.') || !Guid.TryParseExact(extension.AsSpan(1), "N", out _))
                    throw MissingProvenanceHistory();
                id!.Value = Path.GetFileName(receipt);
                if ((long)check.ExecuteScalar()! == 0)
                    throw MissingProvenanceHistory();
            }
        }
    }

    private static RawProvenanceUnavailable MissingProvenanceHistory() =>
        new("Der DNG-Herkunftsspeicher passt nicht zum Archiv. Bitte das zugehörige Audit-Volume wiederherstellen.");

    private SqliteConnection? OpenRead()
    {
        var connection = audit.OpenReader();
        try
        {
            if (connection is null)
                return null;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('raw_jobs', 'raw_results', 'raw_protected')";
            return (long)command.ExecuteScalar()! switch
            {
                3 => connection,
                0 => DisposeLegacyConnection(connection),
                _ => throw new IOException("Der Herkunftsspeicher für DNG-Dateien ist unvollständig."),
            };
        }
        catch
        {
            connection?.Dispose();
            throw;
        }
    }

    private static SqliteConnection? DisposeLegacyConnection(SqliteConnection connection)
    {
        connection.Dispose();
        return null;
    }

    private static RawConversionJobDto ReadJob(SqliteConnection connection, SqliteDataReader row)
    {
        var id = row.GetGuid(0);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT result FROM raw_results WHERE job_id = $id ORDER BY ordinal";
        command.Parameters.AddWithValue("$id", id.ToString());
        using var results = command.ExecuteReader();
        var files = new List<RawConversionFileDto>();
        while (results.Read())
            files.Add(JsonSerializer.Deserialize<RawConversionFileDto>(results.GetString(0))
                ?? throw new IOException("Ein Konvertierungsprotokoll ist unvollständig."));
        return new RawConversionJobDto(id, row.GetString(1), row.GetString(3), row.GetString(4),
            files.ToArray(), row.IsDBNull(5) ? null : row.GetString(5));
    }

    private static void WriteFile(SqliteConnection connection, SqliteTransaction transaction, Guid id, int index,
        RawConversionFileDto result)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO raw_results(job_id, ordinal, result) VALUES ($id, $index, $result)
            ON CONFLICT(job_id, ordinal) DO UPDATE SET result = excluded.result
            """;
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$index", index);
        command.Parameters.AddWithValue("$result", JsonSerializer.Serialize(result));
        command.ExecuteNonQuery();
    }
}

internal sealed class RawProvenanceUnavailable(string message, Exception? cause = null) : IOException(message, cause);
