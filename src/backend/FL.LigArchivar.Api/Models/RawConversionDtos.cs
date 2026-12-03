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
