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
        IsValid = IsValidFileName(dataFile);
        _files = ImmutableList.Create(dataFile);
    }

    public string Name { get; }

    public bool IsIgnored => _files.All(f => f.NameWithExtension == "Thumbs.db");

    public bool IsValid { get; private set; }

    public bool IsDngOnly => _files.All(f => f.Extension.Equals(".dng", StringComparison.OrdinalIgnoreCase));

    public EventDirectory Parent { get; }

    public IImmutableList<DataFile> Files => _files;

    public void AddFile(DataFile file)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(file.Name, Name))
            throw new InvalidOperationException(
                $"Cannot add a file with name '{file.Name}' to the DataFiles with name '{Name}'.");

        var isValid = IsValidFileName(file);
        _files = _files.Add(file);
        IsValid &= isValid;
    }

    internal IEnumerable<RenameEntry> PlanDestinations(string? baseName) => _files.Select(file =>
        new RenameEntry(file.FullName, baseName is null ? null : file.Directory.FileSystem.Path.Combine(
            file.Directory.FullName, baseName + file.Property + file.Extension)));

    internal string GetDateBaseName()
    {
        // Preserve the legacy, case-sensitive timestamp priority independently of grouping.
        var file = _files.FirstOrDefault(f => f.Extension == ".jpg")
            ?? _files.FirstOrDefault(f => f.Extension == ".mp3")
            ?? _files.FirstOrDefault(f => f.Extension == ".mts")
            ?? _files[0];
        return file.LastWriteTimeUtc.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
    }

    private bool IsValidFileName(DataFile file)
    {
        if ((file.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase)
             || file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
            && file.NameWithExtension == Parent.Name + file.Extension)
            return true;

        var match = NumberedFilePattern().Match(file.NameWithExtension);
        return match.Success && Parent.FilePrefix.Length > 0
            && file.NameWithExtension.StartsWith(Parent.FilePrefix, StringComparison.Ordinal)
            && Patterns.IsValidDate(match);
    }

    [GeneratedRegex(Patterns.DataFile)]
    private static partial Regex NumberedFilePattern();
}
