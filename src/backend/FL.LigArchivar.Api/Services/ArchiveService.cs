using System.Buffers;
using System.ComponentModel;
using System.IO.Abstractions;
using System.Security.Cryptography;
using System.Text.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core;
using FL.LigArchivar.Core.Data;
using Microsoft.Data.Sqlite;

namespace FL.LigArchivar.Api.Services;

/// <summary>
/// Thin service that bridges the API layer with the Core domain model.
/// Reads the archive tree and serializes write operations.
/// </summary>
public sealed class ArchiveService : IDisposable
{
    private readonly string _archiveRoot;

    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ArchiveService> _logger;
    private readonly RenameAuditStore _audit;
    private readonly RawConversionStore _rawStore;

    // Write operations are serialized; if already locked, 409 is returned.
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _confirmationKey = RandomNumberGenerator.GetBytes(32);

    public ArchiveService(IFileSystem fileSystem, ILogger<ArchiveService> logger, IConfiguration configuration,
        RenameAuditStore audit, RawConversionStore rawStore)
    {
        _fileSystem = fileSystem;
        _logger = logger;
        _audit = audit;
        _rawStore = rawStore;
        _archiveRoot = configuration["ARCHIVE_ROOT"] ?? "/archive";
    }

    // ── Tree ──────────────────────────────────────────────────────────────────

    public TreeNodeDto[] GetTree(string? relativePath = null, bool includeContent = true,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Core.ArchiveRoot.TryCreate(_archiveRoot, _fileSystem, out var root) || root == null)
        {
            _logger.LogWarning("Archive root '{ArchiveRoot}' does not exist or could not be loaded.", _archiveRoot);
            return [];
        }

        IEnumerable<IFileSystemItem> items = root.Children;

        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            var node = root.GetChild(relativePath);
            if (node is IFileSystemItemWithChildren container)
                items = container.Children;
            else
                return [];
        }

        return items.Select(item => MapToTreeNode(item, relativePath, includeContent, cancellationToken)).ToArray();
    }

    // ── Event ─────────────────────────────────────────────────────────────────

    public EventDetailDto? GetEvent(string path)
    {
        if (!ValidatePath(path)) return null;

        if (!Core.ArchiveRoot.TryCreate(_archiveRoot, _fileSystem, out var root) || root == null)
            return null;

        var node = root.GetChild(path);
        if (node is not EventDirectory eventDir)
            return null;

        eventDir.LoadChildren();
        return MapToEventDetail(eventDir, path);
    }

    // ── Rename ────────────────────────────────────────────────────────────────

    public RenameOutcome Rename(string path, RenameRequestDto request, string account) =>
        Rename(path, request.StartNumber, request.FileOrder, request.ConfirmationToken, account);

    public RenameOutcome RenameByDateTime(string path, string? confirmationToken, string account) =>
        Rename(path, null, null, confirmationToken, account);

    public RenameOutcome RenameFolder(string path, string? newName, string account)
    {
        if (!ValidatePath(path))
            return new RenameFailure(StatusCodes.Status400BadRequest, "Ungültiger Veranstaltungspfad.");
        if (!TryAcquireWrite())
            return new RenameFailure(StatusCodes.Status409Conflict, "Eine Archivänderung läuft bereits.");

        try
        {
            if (GetCanonicalEvent(path) is not { Parent: ClubDirectory club } eventDir)
                return new RenameFailure(StatusCodes.Status404NotFound, "Die Veranstaltung wurde nicht gefunden.");
            if (newName is null || !EventDirectory.IsValidName(newName, club))
                return new RenameFailure(StatusCodes.Status422UnprocessableEntity,
                    "Der neue Ordnername ist ungültig. Er muss zum Verein und Jahr passen (V_JJJJ-MM-TT_Name).");
            if (newName == eventDir.Name)
                return new FolderRenameCompleted(path);
            if (!OperatingSystem.IsLinux() || _fileSystem is not FileSystem)
                return FolderRenameUnsupported();

            var destinationPath = $"{path[..(path.LastIndexOf('/') + 1)]}{newName}";
            using var parent = RawArchiveDirectory.Open(club.Directory.FullName, requestExclusive: false);
            using var source = parent.OpenDirectory(eventDir.Name);
            if (parent.GetTargetConflict(newName, except: eventDir.Name) is not null)
                return FolderRenameConflict();
            if (_rawStore.HasUnresolvedJob(path, destinationPath) || RawConversionJobs.HasStagedOriginal(source))
                return new RenameFailure(StatusCodes.Status409Conflict,
                    "Ein ungeklärter RAW-Auftrag oder ein gesichertes RAW-Original blockiert die Umbenennung.");

            if (parent.Find(eventDir.Name) != source.Identity)
                return new RenameFailure(StatusCodes.Status409Conflict,
                    "Der Veranstaltungsordner hat sich während der Prüfung geändert. Bitte das Archiv neu laden.");
            parent.RenameDirectory(eventDir.Name, newName);
            RecordFolderRename(path, destinationPath, account);
            return new FolderRenameCompleted(destinationPath);
        }
        catch (IOException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 17 }) // EEXIST
        {
            return FolderRenameConflict();
        }
        catch (IOException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 22 or 38 or 95 })
        {
            // EINVAL, ENOSYS, EOPNOTSUPP: the kernel or filesystem cannot rename without replacing.
            return FolderRenameUnsupported();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return FolderRenameUnsupported();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            _logger.LogWarning(ex, "Could not safely rename event folder '{Path}'.", path);
            return new RenameFailure(StatusCodes.Status422UnprocessableEntity,
                "Der Veranstaltungsordner konnte nicht sicher geprüft oder umbenannt werden. Es wurde nichts geändert.");
        }
        finally
        {
            ReleaseWrite();
        }
    }

    private static RenameFailure FolderRenameUnsupported() =>
        new(StatusCodes.Status422UnprocessableEntity,
            "Das Archiv-Dateisystem unterstützt kein sicheres Umbenennen ohne Überschreiben. Der Ordner bleibt unverändert.");

    private static RenameFailure FolderRenameConflict() =>
        new(StatusCodes.Status409Conflict, "Der Zielname ist bereits belegt. Der Ordner bleibt unverändert.");

    private void RecordFolderRename(string sourcePath, string destinationPath, string account)
    {
        var change = new AuditEntryDto(Guid.NewGuid(), DateTimeOffset.UtcNow, account, "folder", "rename",
            sourcePath, destinationPath);
        try
        {
            _audit.CheckWritable();
            _audit.Append(change);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex,
                "Audit entry not saved for successful folder rename {OperationId} by {Account}: '{SourcePath}' → '{DestinationPath}'.",
                change.OperationId, account, sourcePath, destinationPath);
        }
    }

    private RenameOutcome Rename(string path, int? startNumber, string[]? fileOrder, string? confirmationToken,
        string account)
    {
        if (!ValidatePath(path))
            return new RenameFailure(StatusCodes.Status400BadRequest, "Invalid path.");

        if (!TryAcquireWrite())
            return new RenameFailure(StatusCodes.Status409Conflict, "Eine Archivänderung läuft bereits.");

        try
        {
            if (!Core.ArchiveRoot.TryCreate(_archiveRoot, _fileSystem, out var root) || root == null)
                return new RenameFailure(StatusCodes.Status422UnprocessableEntity, "Das Archiv wurde nicht gefunden.");

            var node = root.GetChild(path);
            if (node is not EventDirectory eventDir)
                return new RenameFailure(StatusCodes.Status404NotFound, "Die Veranstaltung wurde nicht gefunden.");

            eventDir.LoadChildren();
            HashSet<string> protectedDngs = [];
            var needsProvenanceInitialization = false;
            IReadOnlySet<string> FindProtectedDngs(RenamePlan candidate)
            {
                protectedDngs = _rawStore.FindProtectedDngs(eventDir.Directory.FullName, candidate,
                    _fileSystem is FileSystem, allowInitialization: confirmationToken is null, out needsProvenanceInitialization);
                return protectedDngs;
            }

            var plan = startNumber is int number
                ? eventDir.PlanRename(number, fileOrder, FindProtectedDngs)
                : eventDir.PlanRenameByDateTime(FindProtectedDngs);
            if (needsProvenanceInitialization)
            {
                try
                {
                    _rawStore.Initialize();
                }
                catch (Exception ex) when (ex is not RawProvenanceUnavailable && ex is IOException or UnauthorizedAccessException)
                {
                    throw new RawProvenanceUnavailable(
                        "Der DNG-Herkunftsspeicher konnte nicht eingerichtet werden. Es wurde keine Datei geändert.", ex);
                }
            }

            var confirmed = false;
            if (plan.HasDeletions)
            {
                var expected = CreateConfirmationProof(eventDir.Directory.FullName, startNumber, fileOrder, plan);
                Span<byte> supplied = stackalloc byte[32];
                confirmed = confirmationToken?.Length == expected.Length * 2
                    && Convert.FromHexString(confirmationToken.AsSpan(), supplied, out _, out var written) == OperationStatus.Done
                    && written == expected.Length
                    && CryptographicOperations.FixedTimeEquals(expected, supplied);
                if (!confirmed)
                {
                    var names = plan.Entries.Where(entry => entry.DestinationPath is null)
                        .Select(entry => _fileSystem.Path.GetFileName(entry.SourcePath)).ToArray();
                    return new RenameNeedsConfirmation(new RenamePreviewDto(names, Convert.ToHexString(expected)));
                }
            }
            else if (confirmationToken is not null)
            {
                return new RenameFailure(StatusCodes.Status422UnprocessableEntity,
                    "Der Umbenennungsplan hat sich geändert. Bitte die Aktion neu starten.");
            }

            return ExecuteRename(eventDir, path, plan, protectedDngs, confirmed, account,
                startNumber.HasValue ? "sequential" : "date");
        }
        catch (RenameException ex)
        {
            _logger.LogWarning("Rename preflight failed for '{Path}': {Message}", path, ex.Message);
            return new RenameFailure(StatusCodes.Status422UnprocessableEntity, ex.Message);
        }
        catch (RawProvenanceUnavailable ex)
        {
            _logger.LogWarning(ex, "DNG provenance checks failed before rename for '{Path}'.", path);
            return new RenameFailure(StatusCodes.Status503ServiceUnavailable, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not prepare rename for '{Path}'.", path);
            return new RenameFailure(StatusCodes.Status500InternalServerError,
                $"Die Dateien für '{path}' konnten nicht geprüft werden. Es wurde nichts geändert.");
        }
        catch (SqliteException ex)
        {
            _logger.LogError(ex, "Could not read RAW provenance before rename for '{Path}'.", path);
            return new RenameFailure(StatusCodes.Status503ServiceUnavailable,
                "Der DNG-Herkunftsspeicher ist nicht verfügbar. Es wurde keine Datei geändert.");
        }
        finally
        {
            ReleaseWrite();
        }
    }

    private RenameOutcome ExecuteRename(EventDirectory eventDir, string path, RenamePlan plan,
        HashSet<string> protectedDngs, bool confirmed, string account, string mode)
    {
        if (!plan.Entries.Any(entry => entry.SourcePath != entry.DestinationPath))
            return new RenameCompleted(MapToEventDetail(eventDir, path) with { Rename = new(null, 0, 0, 0) });

        var operationId = Guid.NewGuid();
        try
        {
            _audit.CheckWritable();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The rename audit store is not writable.");
            return new RenameFailure(StatusCodes.Status503ServiceUnavailable,
                "Das Protokoll ist nicht beschreibbar. Es wurde keine Datei geändert.");
        }
        _rawStore.ProtectRenameDestinations(eventDir.Directory.FullName, plan, protectedDngs);

        var renamed = 0;
        var deleted = 0;
        var missingAuditEntries = 0;

        EventDetailDto? updated = null;
        string? failure = null;
        try
        {
            eventDir.ExecuteRename(plan, allowDngDeletion: confirmed, logger: _logger, onChanged: RecordChange);
            updated = MapToEventDetail(eventDir, path);
        }
        catch (RenameExecutionException ex)
        {
            _logger.LogError(ex, "Rename operation {OperationId} failed for '{Path}'.", operationId, path);
            failure = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not reload '{Path}' after rename operation {OperationId}.", path, operationId);
            failure = new RenameExecutionException(path, ex).Message;
        }

        var summary = new RenameSummaryDto(operationId, renamed, deleted, missingAuditEntries);
        if (failure is null && missingAuditEntries == 0)
            return new RenameCompleted(updated! with { Rename = summary });

        var message = $"{renamed} Dateien umbenannt, {deleted} DNG-Dateien gelöscht.";
        if (failure is not null)
            message = $"{failure} {message}";
        if (missingAuditEntries > 0)
        {
            var gap = missingAuditEntries == 1
                ? "Ein Protokolleintrag fehlt."
                : $"{missingAuditEntries} Protokolleinträge fehlen.";
            message += $" {gap} Vorgangs-ID: {operationId}.";
        }
        return new RenameFailure(StatusCodes.Status500InternalServerError, message, summary);

        void RecordChange(RenameEntry entry)
        {
            var change = new AuditEntryDto(operationId, DateTimeOffset.UtcNow, account, mode,
                entry.DestinationPath is null ? "delete" : "rename",
                ToArchivePath(entry.SourcePath),
                entry.DestinationPath is null ? null : ToArchivePath(entry.DestinationPath));

            if (change.DestinationPath is null)
                deleted++;
            else
                renamed++;

            try
            {
                _audit.Append(change);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                missingAuditEntries++;
                _logger.LogError(ex,
                    "Audit entry not saved for successful {Action} in operation {OperationId}: {TimestampUtc}, " +
                    "{Account}, {RenameMode}, '{SourcePath}' → '{DestinationPath}'.",
                    change.Action, change.OperationId, change.TimestampUtc, change.Account, change.RenameMode,
                    change.SourcePath, change.DestinationPath);
            }
        }
    }

    private string ToArchivePath(string path) =>
        _fileSystem.Path.GetRelativePath(_archiveRoot, path).Replace(_fileSystem.Path.DirectorySeparatorChar, '/');

    internal EventDirectory? GetCanonicalEvent(string path)
    {
        if (!ValidatePath(path) || !Core.ArchiveRoot.TryCreate(_archiveRoot, _fileSystem, out var root)
            || root!.GetChild(path) is not EventDirectory directory)
            return null;
        var canonical = ToArchivePath(directory.Directory.FullName);
        return canonical == path ? directory : null;
    }

    internal bool TryAcquireWrite() => _writeLock.Wait(0);

    internal void ReleaseWrite() => _writeLock.Release();

    private byte[] CreateConfirmationProof(string eventDirectory, int? startNumber, string[]? fileOrder, RenamePlan plan)
    {
        // The numbered variant has a start number; the date variant does not.
        // Recompute the proof under the write lock from the paths and current file metadata.
        var entries = plan.Entries.Select(entry =>
        {
            var file = _fileSystem.FileInfo.New(entry.SourcePath);
            return new { entry.SourcePath, entry.DestinationPath, file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc };
        }).ToArray();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { eventDirectory, startNumber, fileOrder, entries });
        return HMACSHA256.HashData(_confirmationKey, payload);
    }

    // ── Mapping ───────────────────────────────────────────────────────────────

    private TreeNodeDto MapToTreeNode(IFileSystemItem item, string? parentPath, bool includeContent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nodePath = string.IsNullOrEmpty(parentPath)
            ? item.Name
            : parentPath.TrimEnd('/') + "/" + item.Name;

        var nodeType = item switch
        {
            AssetDirectory => "asset",
            YearDirectory => "year",
            ClubDirectory => "club",
            EventDirectory => "event",
            IgnoredFileSystemItem => "ignored",
            InvalidFileSystemItem => "invalid",
            _ => "unknown"
        };

        if (item is EventDirectory eventDir)
        {
            if (!includeContent)
                return new TreeNodeDto(item.Name, nodePath, item.IsValid, nodeType, null, "pending");

            try
            {
                eventDir.LoadChildren();
                var summary = eventDir.GetContentSummary();
                return new TreeNodeDto(
                    item.Name,
                    nodePath,
                    item.IsValid,
                    nodeType,
                    null,
                    "checked",
                    summary.ProblemEntryCount,
                    0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not inspect content of event '{Path}'.", nodePath);
                return new TreeNodeDto(
                    item.Name,
                    nodePath,
                    item.IsValid,
                    nodeType,
                    null,
                    "unchecked",
                    0,
                    1);
            }
        }

        TreeNodeDto[]? children = null;
        var contentProblemCount = 0;
        var uncheckedEventCount = 0;
        var hasPendingContent = false;
        if (item is IFileSystemItemWithChildren container)
        {
            children = container.Children.Select(c => MapToTreeNode(c, nodePath, includeContent, cancellationToken)).ToArray();
            foreach (var child in children)
            {
                contentProblemCount += child.NodeType == "event"
                    ? (child.ContentProblemCount > 0 ? 1 : 0)
                    : child.ContentProblemCount;
                uncheckedEventCount += child.UncheckedEventCount;
                hasPendingContent |= child.ContentCheckStatus == "pending";
            }
        }

        var contentCheckStatus = hasPendingContent ? "pending" : uncheckedEventCount > 0 ? "unchecked" : "checked";
        return new TreeNodeDto(
            item.Name,
            nodePath,
            item.IsValid,
            nodeType,
            children,
            contentCheckStatus,
            contentProblemCount,
            uncheckedEventCount);
    }

    private static EventDetailDto MapToEventDetail(EventDirectory eventDir, string path)
    {
        var files = eventDir.Children
            .Where(f => !f.IsIgnored)
            .Select(f => new FileGroupDto(
                f.Name,
                f.Files.Select(fi => fi.Extension).ToArray(),
                f.Files.Select(fi => fi.Property).Where(p => !string.IsNullOrEmpty(p)).ToArray(),
                f.IsValid,
                f.IsDngDeletionCandidate,
                f.Files[0].LastWriteTimeUtc,
                f.Sidecars.Select(sidecar =>
                    new XmpSidecarDto(sidecar.File.NameWithExtension, sidecar.IsValid, sidecar.ReferenceKind)).ToArray(),
                ProblemReasons: [.. f.ProblemReasons]
            ))
            .Concat(eventDir.UnassignedSidecars.Select(sidecar => new FileGroupDto(
                sidecar.File.NameWithExtension,
                [sidecar.File.Extension],
                [],
                sidecar.IsValid,
                false,
                null,
                [],
                sidecar.Reason,
                [.. sidecar.ProblemReasons])))
            .ToArray();

        var summary = eventDir.GetContentSummary();
        return new EventDetailDto(
            eventDir.Name,
            path,
            eventDir.FilePrefix,
            eventDir.IsValid,
            eventDir.IsInPictures(),
            files,
            eventDir.IsValid ? eventDir.GetRenameStartRange() : null,
            ProblemSummary: new EventProblemSummaryDto(
                summary.TotalGroups,
                summary.ProblemEntryCount,
                summary.InvalidNameCount,
                summary.OrphanedDngCount,
                summary.UnassignedXmpCount));
    }

    // ── Path validation ───────────────────────────────────────────────────────

    public static bool ValidatePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        // Prevent directory traversal
        if (path.Split('/', System.IO.Path.DirectorySeparatorChar).Any(part => part is "." or "..")) return false;
        if (path.Contains('\0')) return false;

        // Must not be rooted
        if (System.IO.Path.IsPathRooted(path)) return false;

        return true;
    }

    public void Dispose()
    {
        _writeLock.Dispose();
    }
}

public abstract record RenameOutcome;
public sealed record RenameCompleted(EventDetailDto Event) : RenameOutcome;
public sealed record FolderRenameCompleted(string Path) : RenameOutcome;
public sealed record RenameNeedsConfirmation(RenamePreviewDto Preview) : RenameOutcome;
public sealed record RenameFailure(int StatusCode, string Message, RenameSummaryDto? Rename = null) : RenameOutcome;
