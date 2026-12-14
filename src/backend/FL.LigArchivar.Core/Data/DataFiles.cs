using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using FL.LigArchivar.Core.Utilities;

namespace FL.LigArchivar.Core.Data;

public partial class DataFiles
{
    private IImmutableList<DataFile> _files;
    private readonly List<(DataFile File, ImmutableArray<string> Reasons)> _fileErrors = [];

    public DataFiles(DataFile dataFile, EventDirectory parent)
    {
        Name = dataFile.Name;
        Parent = parent;
        IsValid = IsValidFileName(dataFile, parent, out var reasons);
        if (!reasons.IsEmpty)
            _fileErrors.Add((dataFile, reasons));
        _files = ImmutableList.Create(dataFile);
    }

    public string Name { get; }

    public bool IsIgnored => _files.All(f => f.NameWithExtension == "Thumbs.db");

    public bool IsValid { get; private set; }

    public bool IsDngOnly => _files.All(f => f.Extension.Equals(".dng", StringComparison.OrdinalIgnoreCase));

    public bool IsDngDeletionCandidate => IsDngOnly && Sidecars.Count == 0;

    public EventDirectory Parent { get; }

    public IImmutableList<DataFile> Files => _files;
    public IImmutableList<XmpSidecar> Sidecars { get; private set; } = ImmutableList<XmpSidecar>.Empty;

    public ImmutableArray<string> ProblemReasons
    {
        get
        {
            if (IsValid && !IsDngDeletionCandidate)
                return [];

            var builder = ImmutableArray.CreateBuilder<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var multipleFiles = _files.Count > 1;
            var allFilesShareSameErrors = _fileErrors.Count == _files.Count && _files.Count > 1
                && _fileErrors.All(entry => entry.Reasons.SequenceEqual(_fileErrors[0].Reasons));

            foreach (var (file, reasons) in _fileErrors)
            {
                foreach (var reason in reasons)
                {
                    var message = multipleFiles && !allFilesShareSameErrors
                        ? $"{reason} ({file.NameWithExtension})"
                        : reason;
                    if (seen.Add(message))
                        builder.Add(message);
                }
            }

            foreach (var sidecar in Sidecars)
            {
                if (sidecar.IsValid)
                    continue;

                var detail = sidecar.InvalidReasons.IsEmpty
                    ? "Ungültiger Dateiname"
                    : string.Join(", ", sidecar.InvalidReasons);
                var message = $"Zugeordnete XMP-Datei mit ungültigem Namen: {sidecar.File.NameWithExtension} ({detail})";
                if (seen.Add(message))
                    builder.Add(message);
            }

            if (IsDngDeletionCandidate)
            {
                const string orphanedReason = "Verwaiste DNG-Datei";
                if (seen.Add(orphanedReason))
                    builder.Add(orphanedReason);
            }

            return builder.ToImmutable();
        }
    }

    public void AddFile(DataFile file)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(file.Name, Name))
            throw new InvalidOperationException(
                $"Cannot add a file with name '{file.Name}' to the DataFiles with name '{Name}'.");

        var isValid = IsValidFileName(file, Parent, out var reasons);
        if (!reasons.IsEmpty)
            _fileErrors.Add((file, reasons));
        _files = _files.Add(file);
        IsValid &= isValid;
    }

    internal void AddSidecar(XmpSidecar sidecar)
    {
        Sidecars = Sidecars.Add(sidecar);
        IsValid &= sidecar.IsValid;
    }

    internal ImmutableArray<RenameEntry> PlanDestinations(string? baseName)
    {
        if (baseName is null)
            return _files.Select(file => new RenameEntry(file.FullName, null)).ToImmutableArray();

        var directory = Parent.Directory;
        var path = directory.FileSystem.Path;
        var entries = ImmutableArray.CreateBuilder<RenameEntry>(_files.Count + Sidecars.Count);
        foreach (var file in _files)
            entries.Add(new(file.FullName, path.Combine(directory.FullName, baseName + file.Property + file.Extension)));

        if (Sidecars.Count > 0)
        {
            var targets = entries.ToDictionary(entry => entry.SourcePath, entry => entry.DestinationPath!);
            foreach (var sidecar in Sidecars)
            {
                var reference = sidecar.ReferenceKind switch
                {
                    XmpReferenceKind.FileName => path.GetFileName(targets[sidecar.TargetFiles[0].FullName]),
                    XmpReferenceKind.VariantStem => path.GetFileNameWithoutExtension(targets[sidecar.TargetFiles[0].FullName]),
                    _ => baseName,
                };
                var file = sidecar.File;
                var destination = StringComparer.OrdinalIgnoreCase.Equals(file.Stem, reference)
                    ? file.FullName
                    : path.Combine(directory.FullName, reference + file.Extension);
                entries.Add(new(file.FullName, destination));
            }
        }

        return entries.MoveToImmutable();
    }

    internal IEnumerable<DataFile> AllFiles() => Files.Concat(Sidecars.Select(sidecar => sidecar.File));

    internal string GetDateBaseName()
    {
        // Preserve the legacy, case-sensitive timestamp priority independently of grouping.
        var file = _files.FirstOrDefault(f => f.Extension == ".jpg")
            ?? _files.FirstOrDefault(f => f.Extension == ".mp3")
            ?? _files.FirstOrDefault(f => f.Extension == ".mts")
            ?? _files[0];
        return file.LastWriteTimeUtc.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
    }

    public static bool IsValidFileName(DataFile file, EventDirectory parent) =>
        IsValidFileName(file, parent, out _);

    public static bool IsValidFileName(DataFile file, EventDirectory parent, out ImmutableArray<string> reasons)
    {
        if ((file.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
             || file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
            && file.NameWithExtension == parent.Name + file.Extension)
        {
            reasons = [];
            return true;
        }

        var match = NumberedFilePattern().Match(file.NameWithExtension);
        if (!match.Success)
        {
            var looseMatch = LooseDateFilePattern().Match(file.NameWithExtension);
            if (looseMatch.Success)
            {
                var looseErrors = ImmutableArray.CreateBuilder<string>();
                if (parent.FilePrefix.Length == 0 || !file.NameWithExtension.StartsWith(parent.FilePrefix, StringComparison.Ordinal))
                    looseErrors.Add("Verein/Datum passt nicht zum Eventordner");
                looseErrors.Add("Ungültiges Kalenderdatum");
                reasons = looseErrors.ToImmutable();
                return false;
            }

            reasons = ["Ungültiges Namensschema"];
            return false;
        }

        var errors = ImmutableArray.CreateBuilder<string>();
        if (parent.FilePrefix.Length == 0 || !file.NameWithExtension.StartsWith(parent.FilePrefix, StringComparison.Ordinal))
            errors.Add("Verein/Datum passt nicht zum Eventordner");
        if (!Patterns.IsValidDate(match))
            errors.Add("Ungültiges Kalenderdatum");

        reasons = errors.ToImmutable();
        return reasons.IsEmpty;
    }

    [GeneratedRegex(Patterns.DataFile)]
    private static partial Regex NumberedFilePattern();

    [GeneratedRegex(Patterns.DataFileLooseDate)]
    private static partial Regex LooseDateFilePattern();
}
