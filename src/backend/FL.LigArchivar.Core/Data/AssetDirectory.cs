using System.Collections.Immutable;
using System.IO.Abstractions;
using FL.LigArchivar.Core.Utilities;

namespace FL.LigArchivar.Core.Data;

public class AssetDirectory : FileSystemItemBase
{
    private static readonly ImmutableList<string> AllowedNames = ImmutableList.Create(
        "Digitalfoto",
        "Ton",
        "Video");

    private AssetDirectory(IDirectoryInfo assetDirectory, IFileSystemItem? parent)
        : base(assetDirectory, assetDirectory.Name, parent, true, YearDirectory.TryCreate)
    {
        IsPicturesDirectory = assetDirectory.Name == "Digitalfoto";
    }

    public bool IsPicturesDirectory { get; }

    public static bool TryCreate(IDirectoryInfo assetDirectory, IFileSystemItem? parent, out IFileSystemItem directory)
    {
        directory = null!;

        if (!DirectoryEx.Exists(assetDirectory.FileSystem, assetDirectory.FullName))
            return false;

        var name = assetDirectory.Name;

        if (AllowedNames.All(item => item != name))
            return false;

        directory = new AssetDirectory(assetDirectory, parent);
        return true;
    }
}
