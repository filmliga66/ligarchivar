using FL.LigArchivar.Api.Models;
using Microsoft.Data.Sqlite;

namespace FL.LigArchivar.Api.Services;

public sealed class RenameAuditStore(IConfiguration configuration)
{
    private readonly string _directory = configuration["AUDIT_DIRECTORY"] ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "LigArchivar", "audit");

    public void CheckWritable()
    {
        Directory.CreateDirectory(_directory);
        using var connection = Open(SqliteOpenMode.ReadWriteCreate);
        using var schema = connection.CreateCommand();
        schema.CommandText = """
            CREATE TABLE IF NOT EXISTS audit_entries (
                id INTEGER PRIMARY KEY,
                operation_id TEXT NOT NULL,
                timestamp_utc TEXT NOT NULL,
                account TEXT NOT NULL,
                rename_mode TEXT NOT NULL,
                action TEXT NOT NULL,
                source_path TEXT NOT NULL,
                destination_path TEXT
            );
            CREATE INDEX IF NOT EXISTS audit_entries_operation ON audit_entries(operation_id, id);
            """;
        schema.ExecuteNonQuery();

        using var transaction = connection.BeginTransaction();
        Insert(connection, transaction, new AuditEntryDto(
            Guid.Empty, DateTimeOffset.UtcNow, "", "sequential", "rename", "", ""));
        using var removeProbe = connection.CreateCommand();
        removeProbe.Transaction = transaction;
        removeProbe.CommandText = "DELETE FROM audit_entries WHERE id = last_insert_rowid()";
        removeProbe.ExecuteNonQuery();
        // Commit to exercise the actual disk write; the probe row never becomes visible.
        transaction.Commit();
    }

    public void Append(AuditEntryDto entry)
    {
        using var connection = Open(SqliteOpenMode.ReadWrite);
        Insert(connection, null, entry);
    }

    public AuditPageDto List(long? before, int pageSize)
    {
        using var connection = OpenReader();
        if (connection is null)
            return new AuditPageDto([], null);

        using var command = connection.CreateCommand();
        // The first row ID is stable, even if an active operation logs more rows between pages.
        command.CommandText = """
            SELECT first.id, first.operation_id, first.timestamp_utc, first.account, first.rename_mode, (
                SELECT COUNT(*) FROM audit_entries AS changes WHERE changes.operation_id = first.operation_id
            )
            FROM (
                SELECT id, operation_id, timestamp_utc, account, rename_mode
                FROM audit_entries AS entry
                WHERE id <= $lastEligibleId
                  AND NOT EXISTS (
                      SELECT 1 FROM audit_entries AS earlier
                      WHERE earlier.operation_id = entry.operation_id AND earlier.id < entry.id
                  )
                ORDER BY id DESC
                LIMIT $limit
            ) first
            ORDER BY first.id DESC
            """;
        command.Parameters.AddWithValue("$lastEligibleId", before is long cursor ? cursor - 1 : long.MaxValue);
        command.Parameters.AddWithValue("$limit", pageSize + 1);
        using var reader = command.ExecuteReader();
        var operations = new List<AuditOperationDto>();
        long? lastId = null;
        while (reader.Read())
        {
            if (operations.Count == pageSize)
                return new AuditPageDto(operations.ToArray(), lastId);

            lastId = reader.GetInt64(0);
            operations.Add(new AuditOperationDto(reader.GetGuid(1), reader.GetDateTimeOffset(2),
                reader.GetString(3), reader.GetString(4), reader.GetInt64(5)));
        }

        return new AuditPageDto(operations.ToArray(), null);
    }

    public AuditEntryDto[] GetOperation(Guid operationId)
    {
        using var connection = OpenReader();
        if (connection is null)
            return [];

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT timestamp_utc, account, rename_mode, action, source_path, destination_path
            FROM audit_entries
            WHERE operation_id = $id
            ORDER BY id
            """;
        command.Parameters.AddWithValue("$id", operationId.ToString());
        using var reader = command.ExecuteReader();
        var entries = new List<AuditEntryDto>();
        while (reader.Read())
        {
            entries.Add(new AuditEntryDto(operationId, reader.GetDateTimeOffset(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return entries.ToArray();
    }

    private string DatabasePath => Path.Combine(_directory, "rename-audit.sqlite");

    private SqliteConnection? OpenReader()
    {
        try
        {
            File.GetAttributes(DatabasePath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return Open(SqliteOpenMode.ReadOnly);
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString());

        try
        {
            connection.Open();
            if (mode != SqliteOpenMode.ReadOnly)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA synchronous = FULL";
                command.ExecuteNonQuery();
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction? transaction, AuditEntryDto entry)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO audit_entries (operation_id, timestamp_utc, account, rename_mode, action, source_path, destination_path)
            VALUES ($id, $timestamp, $account, $mode, $action, $source, $destination)
            """;
        command.Parameters.AddWithValue("$id", entry.OperationId.ToString());
        command.Parameters.AddWithValue("$timestamp", entry.TimestampUtc);
        command.Parameters.AddWithValue("$account", entry.Account);
        command.Parameters.AddWithValue("$mode", entry.RenameMode);
        command.Parameters.AddWithValue("$action", entry.Action);
        command.Parameters.AddWithValue("$source", entry.SourcePath);
        command.Parameters.AddWithValue("$destination", (object?)entry.DestinationPath ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
