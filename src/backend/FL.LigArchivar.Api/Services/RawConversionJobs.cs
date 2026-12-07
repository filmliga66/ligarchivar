using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core.Data;
using Microsoft.Data.Sqlite;
using FileState = FL.LigArchivar.Api.Models.RawConversionFileState;
using SourceStatus = FL.LigArchivar.Api.Models.RawConversionSourceStatus;

namespace FL.LigArchivar.Api.Services;

public sealed class RawConversionJobs(ArchiveService archive, RawConversionStore store, AdobeDngConverter converter,
    IConfiguration configuration, ILogger<RawConversionJobs> logger) : BackgroundService
{
    private const string WorkspacePrefix = ".ligarchivar-raw-";
    private const string StagedOriginal = "original.raw";
    private readonly byte[] _confirmationKey = RandomNumberGenerator.GetBytes(32);
    private readonly bool _exclusiveArchive = configuration.GetValue("RAW_EXCLUSIVE_ARCHIVE", false);
    private readonly Channel<Work> _queue = Channel.CreateUnbounded<Work>(new UnboundedChannelOptions { SingleReader = true });
    private readonly object _gate = new();
    private Work? _active;
    private RawConversionJobDto? _lastUnrecordedFailure;
    private string? _lastUnrecordedAccount;
    private bool _accepting;

    public async Task<RawConversionPreviewDto?> PreviewAsync(string path, string account, CancellationToken token)
    {
        var plan = await PrepareAsync(path, token);
        if (plan is null)
            return null;
        var id = Guid.NewGuid();
        return new RawConversionPreviewDto(path, $"{id:N}.{Proof(plan, id, account)}",
            plan.Files.Select(file => file.Candidate).ToArray());
    }

    public async Task<RawConversionJobDto?> StartAsync(string path, string account, string confirmation,
        CancellationToken token)
    {
        if (!archive.TryAcquireWrite())
            throw new RawConversionConflict("Eine Archivänderung läuft bereits.");
        var enqueued = false;
        try
        {
            if (!TryParseProof(confirmation, out var id, out var supplied))
                throw new RawConversionConflict("Die Vorschau ist ungültig. Bitte neu erstellen.");
            var plan = await PrepareAsync(path, token);
            if (plan is null)
                return null;
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Proof(plan, id, account)), supplied))
                throw new RawConversionConflict("Die Veranstaltung hat sich seit der Vorschau geändert. Bitte neu prüfen.");
            if (!plan.Files.Any(file => file.Candidate.ExclusionReason is null))
                throw new RawConversionConflict("Es gibt keine konvertierbaren Kandidaten.");

            var job = new RawConversionJobDto(id, path, converter.Version, "running",
                plan.Files.Select(file => new RawConversionFileDto(file.Candidate.SourceName, file.Candidate.TargetName,
                    FileState.Pending, file.Snapshot is null ? SourceStatus.Unknown : SourceStatus.Retained,
                    file.Candidate.ExclusionReason,
                    SourceFileId: file.Snapshot?.Identity.FileId, SourceSha256: file.Snapshot?.Sha256)).ToArray());
            lock (_gate)
            {
                if (!_accepting)
                    throw new RawConversionConflict("Die RAW-Konvertierung ist vorübergehend nicht verfügbar.");
                if (store.Get(path, account, id) is not null)
                    throw new RawConversionConflict("Diese Vorschau wurde bereits gestartet.");
                store.Initialize();
                store.Start(job, account);
                var work = new Work(job, account, plan);
                _active = work;
                enqueued = _queue.Writer.TryWrite(work);
            }
            if (!enqueued)
                throw new IOException("Der Konvertierungslauf konnte nicht gestartet werden.");
            return job;
        }
        finally
        {
            if (!enqueued)
                archive.ReleaseWrite();
        }
    }

    public RawConversionJobDto? Get(string path, string account, Guid? id)
    {
        var job = store.Get(path, account, id);
        lock (_gate)
        {
            if (job?.Id == _lastUnrecordedFailure?.Id && _lastUnrecordedAccount == account)
                return _lastUnrecordedFailure;
        }
        return job;
    }

    public bool Cancel(string path, string account, Guid id)
    {
        lock (_gate)
        {
            if (_active is { } work && work.Job.Id == id && work.Job.EventPath == path && work.Account == account)
            {
                work.Cancelled = true;
                return true;
            }
        }
        return store.Get(path, account, id) is not null;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            RecoverInterrupted();
            _accepting = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException)
        {
            logger.LogError(ex, "Could not recover interrupted RAW conversion jobs.");
        }
        return base.StartAsync(cancellationToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _accepting = false;
            _queue.Writer.TryComplete();
        }
        return base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in _queue.Reader.ReadAllAsync())
        {
            try
            {
                await ProcessAsync(work, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "RAW conversion {JobId} stopped.", work.Job.Id);
                const string message = "Der Konvertierungslauf wurde unterbrochen. Weitere RAW-Dateien wurden nicht entfernt.";
                lock (_gate)
                {
                    _lastUnrecordedFailure = work.Job with { State = "interrupted", Message = message };
                    _lastUnrecordedAccount = work.Account;
                    _accepting = false;
                }
                // Leave the durable running state for restart reconciliation. A failed
                // audit or directory sync can make a more definite status incorrect.
            }
            finally
            {
                lock (_gate)
                    _active = null;
                archive.ReleaseWrite();
            }
        }
    }

    private async Task<PreparedPlan?> PrepareAsync(string path, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux())
            throw new IOException("Die RAW-Konvertierung ist nur unter Linux verfügbar.");
        var eventDirectory = archive.GetCanonicalEvent(path);
        if (eventDirectory is null || eventDirectory.FilePrefix.Length == 0)
            return null;
        using var directory = RawArchiveDirectory.Open(eventDirectory.Directory.FullName, _exclusiveArchive);
        eventDirectory.LoadChildren();
        var entries = RawConversionPlan.Create(eventDirectory);
        var occupants = Directory.EnumerateFileSystemEntries(directory.OpenPath)
            .Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        var candidates = new List<PreparedFile>(entries.Length);
        foreach (var entry in entries)
        {
            RawFileIdentity? identity = null;
            var reason = entry.ExclusionReason;
            RawFileSnapshot? snapshot = null;
            try
            {
                identity = directory.Find(entry.SourceName);
                if (identity is not { IsRegular: true })
                    reason ??= "Die Quelle ist keine reguläre Datei.";
                else if (reason is null)
                    snapshot = await directory.SnapshotAsync(entry.SourceName, token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not read RAW candidate {Name} in {Event}.", entry.SourceName, path);
                reason ??= "Die Quelle ist nicht lesbar oder hat sich während der Prüfung geändert.";
            }
            candidates.Add(new PreparedFile(new RawConversionCandidateDto(entry.SourceName, entry.TargetName, reason,
                snapshot is not null && directory.CanRemove(snapshot.Identity)), identity, snapshot));
        }
        var directoryIdentity = directory.Identity;
        return new PreparedPlan(eventDirectory.Directory.FullName, directoryIdentity.FileId, directoryIdentity.Mount,
            occupants, candidates.ToArray());
    }

    private string Proof(PreparedPlan plan, Guid id, string account) => Convert.ToHexString(
        HMACSHA256.HashData(_confirmationKey, JsonSerializer.SerializeToUtf8Bytes(new { plan, id, account })));

    private static bool TryParseProof(string? proof, out Guid id, out byte[] mac)
    {
        id = default;
        mac = new byte[32];
        return proof is { Length: 97 } && proof[32] == '.'
            && Guid.TryParseExact(proof.AsSpan(0, 32), "N", out id)
            && Convert.FromHexString(proof.AsSpan(33), mac, out _, out var written) == System.Buffers.OperationStatus.Done
            && written == mac.Length;
    }

    private async Task ProcessAsync(Work work, CancellationToken stoppingToken)
    {
        using var directory = OpenPreparedDirectory(work.Plan);
        string? converterError = null;
        try { await converter.CheckVersionAsync(stoppingToken); }
        catch (IOException ex) { converterError = ex.Message; }

        for (var index = 0; index < work.Plan.Files.Length; index++)
        {
            var file = work.Plan.Files[index];
            var result = work.Job.Files[index];
            bool cancelled;
            lock (_gate)
                cancelled = work.Cancelled;
            var skipReason = file.Candidate.ExclusionReason;
            if (cancelled || stoppingToken.IsCancellationRequested)
                skipReason ??= "Der Lauf wurde abgebrochen.";
            if (skipReason is not null)
                Record(work, index, result with
                {
                    State = FileState.Skipped,
                    SourceStatus = ObserveSource(directory, file),
                    Reason = skipReason,
                }, "raw-skipped");
            else if (converterError is not null)
                Record(work, index, result with
                {
                    State = FileState.Failed,
                    SourceStatus = ObserveSource(directory, file),
                    Reason = converterError,
                }, "raw-failed");
            else
                await ConvertFileAsync(work, index, directory, stoppingToken);
        }
        lock (_gate)
        {
            var state = work.Cancelled || stoppingToken.IsCancellationRequested ? "cancelled" : "completed";
            store.Finish(work.Job.Id, state, null);
        }
    }

    private async Task ConvertFileAsync(Work work, int index, RawArchiveDirectory directory, CancellationToken token)
    {
        var file = work.Plan.Files[index];
        var result = work.Job.Files[index];
        var workspaceName = WorkspaceName(work.Job.Id, index);
        var sourceCopy = "source" + Path.GetExtension(result.SourceName);
        const string output = "converted.dng";
        RawArchiveDirectory? workspace = null;
        bool published = false;
        bool restoredSource = false;
        try
        {
            if (directory.GetTargetConflict(result.TargetName) is { } conflict)
            {
                Record(work, index, result with
                {
                    State = FileState.Skipped,
                    SourceStatus = ObserveSource(directory, file),
                    Reason = $"Das Ziel ist belegt: {conflict}.",
                }, "raw-skipped");
                return;
            }
            workspace = directory.CreateWorkspace(workspaceName);
            var temporarySource = Path.Combine(workspace.OpenPath, sourceCopy);
            var temporaryTarget = Path.Combine(workspace.OpenPath, output);
            await using (var copy = new FileStream(temporarySource, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (await directory.SnapshotAsync(result.SourceName, token, copy) != file.Snapshot)
                    throw new IOException("Die RAW-Datei stimmt nicht mehr mit der Vorschau überein.");
            }
            var verification = await converter.VerifyConversionAsync(temporarySource, temporaryTarget, token);

            var verified = await workspace.SnapshotAsync(output, token);
            using (var target = workspace.OpenRegularFile(output, out var identity))
            {
                if (verified.Identity != identity)
                    throw new IOException("Das geprüfte DNG wurde vor dem Speichern ausgetauscht.");
                RawArchiveDirectory.SetModifiedTime(target, file.Snapshot!.Identity);
                RawArchiveDirectory.SyncFile(target);
            }
            if (await directory.SnapshotAsync(result.SourceName, token) != file.Snapshot)
                throw new IOException("Die RAW-Datei hat sich während der Konvertierung geändert.");
            using var current = OpenPreparedDirectory(work.Plan);
            if (current.GetTargetConflict(result.TargetName) is { } occupied)
            {
                Record(work, index, result with
                {
                    State = FileState.Skipped,
                    SourceStatus = ObserveSource(current, file),
                    Reason = $"Das Ziel ist belegt: {occupied}.",
                }, "raw-skipped");
                return;
            }

            var fullLayout = verification == DngVerification.FullLayout;
            result = result with
            {
                State = FileState.Verified,
                VerifiedSha256 = verified.Sha256,
                Verification = fullLayout ? "complete" : "samples",
            };
            Record(work, index, result, fullLayout ? "raw-verified" : "raw-samples-verified", verified);
            store.ProtectDngPath(current, result.TargetName);
            current.Publish(workspace, output, result.TargetName);
            published = true;
            result = result with { State = FileState.Created };
            Record(work, index, result, "raw-created");

            if (!fullLayout || !file.Candidate.RemoveOriginal || !current.CanRemove(file.Snapshot.Identity))
            {
                Record(work, index, result with
                {
                    SourceStatus = ObserveSource(current, file),
                    Reason = fullLayout ? "Das Archiv erlaubt keine sichere Entfernung des RAW-Originals."
                        : "Bildwerte und Aufnahmedaten stimmen überein. Das Sensorlayout dieser Variante ist nicht zur Entfernung freigegeben.",
                }, "raw-retained");
                return;
            }

            var publishedOutput = await current.SnapshotAsync(result.TargetName, token);
            if (publishedOutput.Identity.FileId != verified.Identity.FileId || publishedOutput.Sha256 != verified.Sha256)
                throw new IOException("Das veröffentlichte DNG stimmt nicht mit der geprüften Datei überein.");
            if (current.CountTargetOccupants(result.TargetName) != 1)
                throw new IOException("Ein weiteres Ziel mit abweichender Schreibung ist hinzugekommen.");
            if (await current.SnapshotAsync(result.SourceName, token) != file.Snapshot)
                throw new IOException("Die RAW-Datei hat sich seit der Prüfung geändert.");

            // Only a dedicated, sole writer on a supported local filesystem reaches this point.
            // Until the removal is logged, keep the same inode in the private workspace
            // so that it can be restored without overwriting anything at the original path.
            using var removalDirectory = OpenPreparedDirectory(work.Plan);
            using var original = removalDirectory.OpenRegularFile(result.SourceName, out var sourceIdentity);
            if (!removalDirectory.CanRemove(file.Snapshot.Identity)
                || removalDirectory.Find(result.TargetName) != publishedOutput.Identity
                || sourceIdentity != file.Snapshot.Identity
                || removalDirectory.Find(result.SourceName) != file.Snapshot.Identity)
                throw new IOException("Quelle, Ziel oder Schreibzugriff konnten vor dem Entfernen nicht abgesichert werden.");
            RawArchiveDirectory.SyncFile(original);
            Record(work, index, result with { SourceStatus = SourceStatus.Removing }, "raw-removal-pending");
            removalDirectory.MoveFileTo(result.SourceName, workspace, StagedOriginal);
            try
            {
                workspace.Flush();
                removalDirectory.Flush();
                Record(work, index, result with { SourceStatus = SourceStatus.Removed }, "raw-removed");
            }
            catch
            {
                try
                {
                    RestoreSource(workspace, removalDirectory, result.SourceName);
                    restoredSource = true;
                    work.Job.Files[index] = result with { SourceStatus = SourceStatus.Retained };
                }
                catch (IOException ex)
                {
                    var message = $"Die RAW-Quelle konnte nicht zurückgelegt werden. Sicherungsverzeichnis: {workspaceName}.";
                    work.Job.Files[index] = result with { SourceStatus = SourceStatus.Unknown, Reason = message };
                    throw new InvalidOperationException(message, ex);
                }
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "RAW conversion {JobId}: {File}", work.Job.Id, result.SourceName);
            // renameat2 may have succeeded before a subsequent directory sync failed.
            // Reconcile publication rather than promising that no DNG was written.
            if (!published && result.VerifiedSha256 is not null && workspace?.Find(output) is null)
            {
                Record(work, index, result with
                {
                    State = FileState.Interrupted,
                    SourceStatus = ObserveSource(directory, file),
                    Reason = ex.Message,
                }, "raw-interrupted");
                return;
            }
            Record(work, index, result with
            {
                State = published ? FileState.Created : FileState.Failed,
                SourceStatus = restoredSource ? SourceStatus.Retained : ObserveSource(directory, file),
                Reason = ex.Message,
            }, published ? "raw-retained" : "raw-failed");
        }
        finally
        {
            if (workspace is not null)
            {
                try
                {
                    foreach (var name in new[] { sourceCopy, output })
                    {
                        if (workspace.Find(name) is not null)
                            workspace.RemoveFile(name);
                    }
                    if (work.Job.Files[index].SourceStatus == SourceStatus.Removed)
                        workspace.RemoveFile(StagedOriginal);
                    if (workspace.Find(StagedOriginal) is null)
                        directory.RemoveWorkspace(workspaceName, workspace);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Could not clean RAW conversion workspace {Workspace}.", workspaceName);
                }
                finally { workspace.Dispose(); }
            }
        }
    }

    private static string WorkspaceName(Guid jobId, int index) => $"{WorkspacePrefix}{jobId:N}-{index}";

    internal static bool HasStagedOriginal(RawArchiveDirectory directory)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(directory.OpenPath, $"{WorkspacePrefix}*-*"))
        {
            var name = Path.GetFileName(path);
            var suffix = name.AsSpan(WorkspacePrefix.Length);
            if (suffix.Length <= 33 || suffix[32] != '-' || !Guid.TryParseExact(suffix[..32], "N", out _)
                || !int.TryParse(suffix[33..], out var index) || index < 0)
                continue;
            using var workspace = directory.OpenWorkspace(name);
            if (workspace.Find(StagedOriginal) is not null)
                return true;
        }
        return false;
    }

    private static void RestoreSource(RawArchiveDirectory workspace, RawArchiveDirectory directory, string sourceName)
    {
        workspace.MoveFileTo(StagedOriginal, directory, sourceName);
        directory.Flush();
        workspace.Flush();
    }

    private string ObserveSource(RawArchiveDirectory directory, PreparedFile file)
    {
        if (file.Snapshot is null)
            return SourceStatus.Unknown;
        try
        {
            return directory.Find(file.Candidate.SourceName) == file.Snapshot.Identity
                ? SourceStatus.Retained : SourceStatus.Unknown;
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not check RAW source {File}.", file.Candidate.SourceName);
            return SourceStatus.Unknown;
        }
    }

    private RawArchiveDirectory OpenPreparedDirectory(PreparedPlan plan)
    {
        var directory = RawArchiveDirectory.Open(plan.FullPath, _exclusiveArchive);
        var identity = directory.Identity;
        if (identity.FileId == plan.EventId && identity.Mount == plan.Mount)
            return directory;
        directory.Dispose();
        throw new IOException("Das Veranstaltungsverzeichnis wurde ausgetauscht.");
    }

    private void Record(Work work, int index, RawConversionFileDto result, string action, RawFileSnapshot? protect = null)
    {
        try
        {
            store.Record(work.Job, work.Account, index, result, action, protect);
            work.Job.Files[index] = result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Escape the per-file I/O failure handler: an audit failure stops the entire run.
            throw new InvalidOperationException("Das Konvertierungsprotokoll ist nicht beschreibbar.", ex);
        }
    }

    private void RecoverInterrupted()
    {
        foreach (var (job, account) in store.InterruptedJobs())
        {
            var resolved = archive.GetCanonicalEvent(job.EventPath);
            RawArchiveDirectory? directory = null;
            try
            {
                if (resolved is not null && OperatingSystem.IsLinux())
                    directory = RawArchiveDirectory.Open(resolved.Directory.FullName, _exclusiveArchive);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not open event {Path} to reconcile RAW conversion.", job.EventPath);
            }
            using (directory)
            {
                for (var index = 0; index < job.Files.Length; index++)
                {
                    var file = job.Files[index];
                    if (IsReconciled(file))
                        continue;
                    var sourceStatus = SourceStatus.Unknown;
                    var state = FileState.Interrupted;
                    if (directory is not null)
                    {
                        try
                        {
                            if (file.SourceStatus == SourceStatus.Removing)
                                RecoverStagedSource(directory, job.Id, index, file);
                            if (SourceMatches(directory, file.SourceName, file))
                                sourceStatus = SourceStatus.Retained;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            logger.LogWarning(ex, "Could not reconcile RAW source {File} for {Id}.", file.SourceName, job.Id);
                        }
                        try
                        {
                            if (file.VerifiedSha256 is not null && directory.Find(file.TargetName) is { IsRegular: true })
                            {
                                using var output = directory.OpenRegularFile(file.TargetName, out _);
                                if (RawReplacementMarker.IsPresent(output)
                                    && Convert.ToHexString(SHA256.HashData(output)) == file.VerifiedSha256)
                                    state = FileState.Created;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            logger.LogWarning(ex, "Could not reconcile DNG target {File} for {Id}.", file.TargetName, job.Id);
                        }
                    }
                    store.Record(job, account, index, file with { State = state, SourceStatus = sourceStatus,
                        Reason = "Der Lauf wurde durch einen Neustart unterbrochen. Es wurde keine Löschung erneut versucht.",
                    }, "raw-interrupted");
                }
            }
            store.Finish(job.Id, "interrupted", "Der Lauf wurde durch einen Neustart unterbrochen.");
        }
    }

    private static bool IsReconciled(RawConversionFileDto file) =>
        file.State switch
        {
            FileState.Failed or FileState.Skipped or FileState.Interrupted =>
                file.SourceStatus is SourceStatus.Retained or SourceStatus.Unknown,
            FileState.Created => file.SourceStatus == SourceStatus.Removed
                || ((file.SourceStatus is SourceStatus.Retained or SourceStatus.Unknown) && file.Reason is not null),
            _ => false,
        };

    private void RecoverStagedSource(RawArchiveDirectory directory, Guid jobId, int index, RawConversionFileDto file)
    {
        var workspaceName = WorkspaceName(jobId, index);
        if (directory.Find(workspaceName) is null)
            return;
        using var workspace = directory.OpenWorkspace(workspaceName);
        if (workspace.Find(StagedOriginal) is not { } identity)
            return;
        if (!directory.CanRemove(identity) || directory.Find(file.SourceName) is not null
            || !SourceMatches(workspace, StagedOriginal, file))
        {
            logger.LogWarning("Cannot restore RAW {File} automatically; preserved in {Workspace}.",
                file.SourceName, workspaceName);
            return;
        }
        RestoreSource(workspace, directory, file.SourceName);
        // Restart only restores the staged original; it never completes a pending deletion.
    }

    private static bool SourceMatches(RawArchiveDirectory directory, string name, RawConversionFileDto file)
    {
        if (file.SourceFileId is null || file.SourceSha256 is null)
            return false;
        if (directory.Find(name) is not { IsRegular: true })
            return false;
        using var source = directory.OpenRegularFile(name, out var observed);
        return file.SourceFileId == observed.FileId
            && file.SourceSha256 == Convert.ToHexString(SHA256.HashData(source))
            && observed == directory.Find(name);
    }

    private sealed record PreparedFile(RawConversionCandidateDto Candidate, RawFileIdentity? Identity, RawFileSnapshot? Snapshot);
    private sealed record PreparedPlan(string FullPath, string EventId, ulong Mount, string?[] Occupants, PreparedFile[] Files);

    private sealed class Work(RawConversionJobDto job, string account, PreparedPlan plan)
    {
        public RawConversionJobDto Job { get; } = job;
        public string Account { get; } = account;
        public PreparedPlan Plan { get; } = plan;
        public bool Cancelled { get; set; }
    }
}

public sealed class RawConversionConflict(string message) : Exception(message);
