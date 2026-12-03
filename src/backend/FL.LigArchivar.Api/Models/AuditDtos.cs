namespace FL.LigArchivar.Api.Models;

public record AuditEntryDto(
    Guid OperationId, DateTimeOffset TimestampUtc, string Account, string RenameMode,
    string Action, string SourcePath, string? DestinationPath);

public record AuditOperationDto(
    Guid OperationId, DateTimeOffset StartedUtc, string Account, string RenameMode, long EntryCount);

public record AuditPageDto(AuditOperationDto[] Operations, long? NextBefore);
