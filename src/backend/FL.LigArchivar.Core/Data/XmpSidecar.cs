using System.Collections.Immutable;

namespace FL.LigArchivar.Core.Data;

public enum XmpReferenceKind { FileName, GroupName, VariantStem }

public enum XmpUnassignedReason { NoMatchingMedia, Ambiguous }

public sealed record XmpSidecar(
    DataFile File,
    bool IsValid,
    XmpReferenceKind ReferenceKind,
    ImmutableArray<DataFile> TargetFiles,
    ImmutableArray<string> InvalidReasons = default)
{
    public ImmutableArray<string> InvalidReasons { get; init; } = InvalidReasons.IsDefault ? [] : InvalidReasons;
}

public sealed record UnassignedXmpSidecar(
    DataFile File,
    bool IsValid,
    XmpUnassignedReason Reason,
    ImmutableArray<string> InvalidReasons = default)
{
    public ImmutableArray<string> InvalidReasons { get; init; } = InvalidReasons.IsDefault ? [] : InvalidReasons;

    public ImmutableArray<string> ProblemReasons
    {
        get
        {
            var reasonText = Reason switch
            {
                XmpUnassignedReason.Ambiguous => "Nicht zugeordnet: Mehrdeutiger Treffer",
                _ => "Nicht zugeordnet: Kein passendes Medium",
            };
            return InvalidReasons.IsEmpty ? [reasonText] : [reasonText, .. InvalidReasons];
        }
    }
}

internal sealed class XmpAssociation(IEnumerable<DataFiles> groups)
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> OtherMediaExtensions = new(Comparer)
    {
        ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".dng", ".gif", ".bmp",
        ".heic", ".heif", ".webp", ".avif", ".webm",
    };
    private static readonly HashSet<string> NonMediaExtensions = new(Comparer)
    {
        "", ".", ".xmp",
        ".wav", ".wave", ".bwf", ".w64", ".rf64", ".aif", ".aiff", ".aifc", ".au", ".snd", ".caf", ".pcm",
        ".mp3", ".mp2", ".mpa", ".mpga", ".aac", ".adts", ".ac3", ".eac3", ".dts", ".m4a", ".m4b", ".wma",
        ".flac", ".alac", ".ape", ".wv", ".tta", ".dsf", ".dff",
        ".ogg", ".oga", ".opus", ".spx", ".mka", ".weba", ".ra", ".ram", ".amr", ".awb", ".gsm",
        ".mid", ".midi", ".kar", ".s3m", ".xm",
        ".txt", ".text", ".md", ".rtf", ".log", ".srt", ".vtt",
        ".pdf", ".doc", ".docx", ".odt", ".xls", ".xlsx", ".ods", ".ppt", ".pptx", ".odp", ".html", ".htm",
        ".json", ".xml", ".csv", ".tsv", ".yaml", ".yml", ".ini", ".toml", ".db", ".sqlite", ".sqlite3", ".sql", ".bin",
        ".zip", ".7z", ".rar",
    };

    private readonly ILookup<string, (DataFiles Group, DataFile File)> _byFileName = groups
        .SelectMany(group => group.Files.Where(file => !NonMediaExtensions.Contains(file.Extension))
            .Select(file => (Group: group, File: file)))
        .ToLookup(candidate => candidate.File.NameWithExtension, Comparer);

    private readonly ILookup<string, (DataFiles Group, DataFile File)> _byStem = groups
        .SelectMany(group => group.Files.Where(IsShortNameTarget).Select(file => (Group: group, File: file)))
        .ToLookup(candidate => candidate.File.Stem, Comparer);

    private readonly Dictionary<string, (DataFiles Group, ImmutableArray<DataFile> Files)> _byGroupName = groups
        .Select(group => (Group: group, Files: group.Files.Where(IsShortNameTarget).ToImmutableArray()))
        .Where(candidate => !candidate.Files.IsEmpty)
        .ToDictionary(candidate => candidate.Group.Name, Comparer);

    internal static bool IsSidecar(DataFile file) => Comparer.Equals(file.Extension, ".xmp");

    private static bool IsShortNameTarget(DataFile file) => OtherMediaExtensions.Contains(file.Extension)
        || RawConversionPlan.IsRawCandidate(file.Extension) || VideoFileFormats.IsVideo(file.Extension);

    internal XmpUnassignedReason? Attach(DataFile sidecar, bool isValid, ImmutableArray<string> invalidReasons)
    {
        var reference = sidecar.Stem;
        if (reference.Length == 0)
            return XmpUnassignedReason.NoMatchingMedia;

        if (reference.Contains('.'))
        {
            var matches = _byFileName[reference].Take(2).ToArray();
            if (matches.Length == 0)
                return XmpUnassignedReason.NoMatchingMedia;
            if (matches.Length > 1)
                return XmpUnassignedReason.Ambiguous;

            var (group, file) = matches[0];
            group.AddSidecar(new(sidecar, isValid, XmpReferenceKind.FileName, [file], invalidReasons));
            return null;
        }

        var variants = _byStem[reference];
        if (_byGroupName.TryGetValue(reference, out var namedGroup))
        {
            if (variants.Any(candidate => candidate.Group != namedGroup.Group))
                return XmpUnassignedReason.Ambiguous;

            namedGroup.Group.AddSidecar(new(sidecar, isValid, XmpReferenceKind.GroupName, namedGroup.Files, invalidReasons));
            return null;
        }

        var variantGroups = variants.Select(candidate => candidate.Group).Distinct().Take(2).ToArray();
        if (variantGroups.Length == 0)
            return XmpUnassignedReason.NoMatchingMedia;
        if (variantGroups.Length > 1)
            return XmpUnassignedReason.Ambiguous;

        variantGroups[0].AddSidecar(new(sidecar, isValid, XmpReferenceKind.VariantStem,
            variants.Select(candidate => candidate.File).ToImmutableArray(), invalidReasons));
        return null;
    }
}
