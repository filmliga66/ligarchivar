using System.Collections.Immutable;
using System.IO.Abstractions;
using FL.LigArchivar.Core.Data;
using FL.LigArchivar.Core.Utilities;

namespace FL.LigArchivar.Core;

public class ArchiveRoot : IFileSystemItemWithChildren
{
    private static readonly ImmutableHashSet<string> IgnoredTopLevelFolders = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Ordnerstruktur",
        "Dia",
        "Negativ");

    private readonly IDirectoryInfo _directoryInfo;

    private ArchiveRoot(string archiveRootDirectoryPath, IFileSystem fileSystem)
    {
        _directoryInfo = fileSystem.DirectoryInfo.New(archiveRootDirectoryPath);
        Children = _directoryInfo.GetChildrenFileSystemItems(null, TryCreateChild);
    }

    public IImmutableList<IFileSystemItem> Children { get; }

    public static bool TryCreate(string archiveRootDirectoryPath, IFileSystem fileSystem, out ArchiveRoot? archivar)
    {
        archivar = null;

        if (!DirectoryEx.Exists(fileSystem, archiveRootDirectoryPath))
            return false;

        archivar = new ArchiveRoot(archiveRootDirectoryPath, fileSystem);
        return true;
    }

    private static bool TryCreateChild(IDirectoryInfo directory, IFileSystemItem? parent, out IFileSystemItem item)
    {
        if (AssetDirectory.TryCreate(directory, parent, out item))
            return true;

        if (DirectoryEx.Exists(directory.FileSystem, directory.FullName) && IgnoredTopLevelFolders.Contains(directory.Name))
        {
            item = new IgnoredFileSystemItem(directory, parent);
            return true;
        }

        item = null!;
        return false;
    }
}
