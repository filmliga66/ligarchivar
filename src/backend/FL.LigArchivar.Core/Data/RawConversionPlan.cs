namespace FL.LigArchivar.Core.Data;

public sealed record RawConversionEntry(string SourceName, string TargetName, string? ExclusionReason);

public static class RawConversionPlan
{
    // Candidate extensions only: camera and sensor support are decided by the converter.
    private static readonly HashSet<string> RawExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3fr", ".ari", ".arw", ".cr2", ".cr3", ".crm", ".crw", ".dcr", ".dcs", ".erf",
        ".fff", ".iiq", ".kdc", ".mef", ".mos", ".mrw", ".nef", ".nrw", ".orf", ".ori",
        ".pef", ".qtk", ".raf", ".raw", ".rw2", ".rwl", ".sr2", ".srf", ".srw", ".x3f",
    };

    internal static bool IsRawCandidate(string extension) => RawExtensions.Contains(extension);

    public static RawConversionEntry[] Create(EventDirectory eventDirectory)
    {
        var directory = eventDirectory.Directory;
        var path = directory.FileSystem.Path;
        var occupied = directory.EnumerateFileSystemInfos()
            .Select(info => info.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = eventDirectory.Children.SelectMany(group => group.Files)
            .Where(file => IsRawCandidate(file.Extension))
            .Select(file => new
            {
                Source = file,
                TargetName = path.ChangeExtension(file.NameWithExtension, ".dng"),
            })
            .ToArray();
        var claims = candidates.ToLookup(candidate => candidate.TargetName, StringComparer.OrdinalIgnoreCase);
        return candidates.OrderBy(candidate => candidate.Source.NameWithExtension, StringComparer.Ordinal)
            .Select(candidate =>
            {
                var name = candidate.Source.NameWithExtension;
                var target = candidate.TargetName;
                if (candidate.Source.IsLink)
                    return new RawConversionEntry(name, target, "Dateiverknüpfungen werden nicht verarbeitet.");
                if (occupied.Contains(target))
                    return new RawConversionEntry(name, target, "Eine Datei oder ein Verzeichnis belegt das Ziel bereits.");
                if (claims[target].Count() > 1)
                    return new RawConversionEntry(name, target, "Mehrere RAW-Dateien beanspruchen dieses Ziel.");
                return new RawConversionEntry(name, target, null);
            })
            .ToArray();
    }
}
