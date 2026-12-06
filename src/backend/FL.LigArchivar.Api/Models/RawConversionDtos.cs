namespace FL.LigArchivar.Api.Models;

public sealed record RawConversionCandidateDto(string SourceName, string TargetName, string? ExclusionReason,
    bool RemoveOriginal);

public sealed record RawConversionPreviewDto(string EventPath, string ConfirmationToken,
    RawConversionCandidateDto[] Candidates);

public sealed record StartRawConversionDto(string ConfirmationToken);

public sealed record RawConversionFileDto(string SourceName, string TargetName, string State, string SourceStatus,
    string? Reason = null, string? VerifiedSha256 = null, DateTimeOffset? TimestampUtc = null,
    string? SourceFileId = null, string? SourceSha256 = null, string? Verification = null);

public sealed record RawConversionJobDto(Guid Id, string EventPath, string ConverterVersion, string State,
    RawConversionFileDto[] Files, string? Message = null);

// Keep the existing strings in the API and in persisted raw_results JSON.
internal static class RawConversionFileState
{
    public const string Pending = "pending";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public const string Verified = "verified";
    public const string Created = "created";
    public const string Interrupted = "interrupted";
}

internal static class RawConversionSourceStatus
{
    public const string Unknown = "unknown";
    public const string Retained = "retained";
    public const string Removing = "removing";
    public const string Removed = "removed";
}
