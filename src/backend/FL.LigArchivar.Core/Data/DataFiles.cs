using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using FL.LigArchivar.Core.Utilities;

namespace FL.LigArchivar.Core.Data;

public partial class DataFiles
{
    private IImmutableList<DataFile> _files;

    public DataFiles(DataFile dataFile, EventDirectory parent)
    {
        Name = dataFile.Name;
        Parent = parent;
        IsValid = IsValidFileName(dataFile, parent);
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

    public void AddFile(DataFile file)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(file.Name, Name))
            throw new InvalidOperationException(
                $"Cannot add a file with name '{file.Name}' to the DataFiles with name '{Name}'.");

        var isValid = IsValidFileName(file, Parent);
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

    internal static bool IsValidFileName(DataFile file, EventDirectory parent)
    {
        if ((file.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
             || file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
            && file.NameWithExtension == parent.Name + file.Extension)
            return true;

        var match = NumberedFilePattern().Match(file.NameWithExtension);
        return match.Success && parent.FilePrefix.Length > 0
            && file.NameWithExtension.StartsWith(parent.FilePrefix, StringComparison.Ordinal)
            && Patterns.IsValidDate(match);
    }

    [GeneratedRegex(Patterns.DataFile)]
    private static partial Regex NumberedFilePattern();
}
