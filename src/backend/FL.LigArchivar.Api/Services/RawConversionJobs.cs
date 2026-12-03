using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core.Data;
using Microsoft.Data.Sqlite;

namespace FL.LigArchivar.Api.Services;

public sealed class RawConversionJobs(ArchiveService archive, RawConversionStore store, DngLabConverter converter,
    IConfiguration configuration, ILogger<RawConversionJobs> logger) : BackgroundService
{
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

            var job = new RawConversionJobDto(id, path, DngLabConverter.Version, "running",
                plan.Files.Select(file => new RawConversionFileDto(file.Candidate.SourceName, file.Candidate.TargetName,
                    "pending", file.Snapshot is null ? "unknown" : "retained", file.Candidate.ExclusionReason,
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
        var resolved = archive.GetRawEvent(path);
        if (resolved is null)
            return null;
        var eventDirectory = resolved.Value.Directory;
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
            if (file.Candidate.ExclusionReason is { } reason)
                Record(work, index, result with { State = "skipped", Reason = reason }, "raw-skipped");
            else if (cancelled || stoppingToken.IsCancellationRequested)
                Record(work, index, result with { State = "skipped", Reason = "Der Lauf wurde abgebrochen." }, "raw-skipped");
            else if (converterError is not null)
                Record(work, index, result with { State = "failed", Reason = converterError }, "raw-failed");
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
        var workspaceName = $".ligarchivar-raw-{Guid.NewGuid():N}";
        var sourceCopy = "source" + Path.GetExtension(result.SourceName);
        const string output = "converted.dng";
        RawArchiveDirectory? workspace = null;
        bool published = false;
        bool removed = false;
        try
        {
            if (directory.GetTargetConflict(result.TargetName) is { } conflict)
            {
                Record(work, index, result with { State = "skipped", Reason = $"Das Ziel ist belegt: {conflict}." },
                    "raw-skipped");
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
                Record(work, index, result with { State = "skipped", Reason = $"Das Ziel ist belegt: {occupied}." },
                    "raw-skipped");
                return;
            }

            var fullLayout = verification == DngVerification.FullLayout;
            result = result with
            {
                State = "verified",
                VerifiedSha256 = verified.Sha256,
                Verification = fullLayout ? "complete" : "samples",
            };
            Record(work, index, result, fullLayout ? "raw-verified" : "raw-samples-verified", verified);
            current.Publish(workspace, output, result.TargetName);
            published = true;
            result = result with { State = "created" };
            Record(work, index, result, "raw-created");

            if (!fullLayout || !file.Candidate.RemoveOriginal || !current.CanRemove(file.Snapshot.Identity))
            {
                Record(work, index, result with
                {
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
            // The durable intent precedes unlink, and a restart never retries it.
            using var removalDirectory = OpenPreparedDirectory(work.Plan);
            if (!removalDirectory.CanRemove(file.Snapshot.Identity)
                || removalDirectory.Find(result.TargetName) != publishedOutput.Identity
                || removalDirectory.Find(result.SourceName) != file.Snapshot.Identity)
                throw new IOException("Quelle, Ziel oder Schreibzugriff konnten vor dem Entfernen nicht abgesichert werden.");
            Record(work, index, result with { SourceStatus = "removing" }, "raw-removal-pending");
            removalDirectory.RemoveFile(result.SourceName);
            removed = true;
            removalDirectory.Flush();
            Record(work, index, result with { SourceStatus = "removed" }, "raw-removed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "RAW conversion {JobId}: {File}", work.Job.Id, result.SourceName);
            // renameat2 may have succeeded before a subsequent directory sync failed.
            // Reconcile publication rather than promising that no DNG was written.
            if (!published && result.VerifiedSha256 is not null && workspace?.Find(output) is null)
            {
                Record(work, index, result with { State = "interrupted", Reason = ex.Message }, "raw-interrupted");
                return;
            }
            Record(work, index, result with
            {
                State = published ? "created" : "failed",
                SourceStatus = !removed && directory.Find(result.SourceName) == file.Snapshot?.Identity ? "retained" : "unknown",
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
            var resolved = archive.GetRawEvent(job.EventPath);
            RawArchiveDirectory? directory = null;
            try
            {
                if (resolved is not null && OperatingSystem.IsLinux())
                    directory = RawArchiveDirectory.Open(resolved.Value.Directory.Directory.FullName, false);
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
                    if (file.State is not ("pending" or "verified") && !(file.State == "created"
                        && (file.SourceStatus == "removing" || file.SourceStatus == "retained" && file.Reason is null)))
                        continue;
                    var sourceStatus = "unknown";
                    var state = "interrupted";
                    if (directory is not null)
                    {
                        try
                        {
                            if (SourceMatches(directory, file))
                                sourceStatus = "retained";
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
                                    state = "created";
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

    private static bool SourceMatches(RawArchiveDirectory directory, RawConversionFileDto file)
    {
        if (file.SourceFileId is null || file.SourceSha256 is null)
            return false;
        using var source = directory.OpenRegularFile(file.SourceName, out var observed);
        return file.SourceFileId == observed.FileId
            && file.SourceSha256 == Convert.ToHexString(SHA256.HashData(source))
            && observed == directory.Find(file.SourceName);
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
