using System.Text.Json.Serialization;
using FL.LigArchivar.Core.Data;

namespace FL.LigArchivar.Api.Models;

public record TreeNodeDto(
    string Name,
    string Path,
    bool IsValid,
    string NodeType,
    TreeNodeDto[]? Children,
    string ContentCheckStatus = "checked",
    int ContentProblemCount = 0,
    int UncheckedEventCount = 0
);

public record EventProblemSummaryDto(
    int TotalGroups,
    int ProblemEntryCount,
    int InvalidNameCount,
    int OrphanedDngCount,
    int UnassignedXmpCount
);

public record EventDetailDto(
    string Name,
    string Path,
    string FilePrefix,
    bool IsValid,
    bool IsInPictures,
    FileGroupDto[] Files,
    RenameStartRange? RenameStartRange,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RenameSummaryDto? Rename = null,
    EventProblemSummaryDto? ProblemSummary = null
);

public record FileGroupDto(
    string Name,
    string[] Extensions,
    string[] Properties,
    bool IsValid,
    bool IsOrphaned,
    DateTime? LastWriteTimeUtc,
    XmpSidecarDto[] Sidecars,
    [property: JsonConverter(typeof(JsonStringEnumConverter<XmpUnassignedReason>))]
    XmpUnassignedReason? XmpUnassignedReason = null,
    string[]? ProblemReasons = null
);

public record XmpSidecarDto(
    string Name,
    bool IsValid,
    [property: JsonConverter(typeof(JsonStringEnumConverter<XmpReferenceKind>))]
    XmpReferenceKind ReferenceKind
);

public record RenameRequestDto(int StartNumber, string[]? FileOrder = null, string? ConfirmationToken = null);

public record RenameByDateTimeRequestDto(string? ConfirmationToken = null);

public record RenameFolderRequestDto(string? NewName);

public record RenamePreviewDto(string[] FilesToDelete, string ConfirmationToken);

public record RenameSummaryDto(Guid? OperationId, int Renamed, int Deleted, int MissingAuditEntries);

public record LoginRequestDto(string Username, string Password);

public record AuthStatusDto(bool Authenticated);
