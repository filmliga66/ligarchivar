using System.Globalization;
using System.IO.Abstractions;

namespace FL.LigArchivar.Core.Data;

public class YearDirectory : FileSystemItemBase
{
    private YearDirectory(IDirectoryInfo yearDirectory, IFileSystemItem? parent, CancellationToken cancellationToken)
        : base(yearDirectory, yearDirectory.Name, parent, true,
            (directory, owner, out child) => ClubDirectory.TryCreate(directory, owner, out child, cancellationToken),
            cancellationToken)
    {
    }

    public static bool TryCreate(IDirectoryInfo yearDirectory, IFileSystemItem? parent, out IFileSystemItem directory) =>
        TryCreate(yearDirectory, parent, out directory, CancellationToken.None);

    public static bool TryCreate(IDirectoryInfo yearDirectory, IFileSystemItem? parent, out IFileSystemItem directory,
        CancellationToken cancellationToken)
    {
        directory = null!;
        var name = yearDirectory.Name;

        if (name.Length != 4
            || !int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
            return false;

        if (year < 1700 || year > 3000)
            return false;

        directory = new YearDirectory(yearDirectory, parent, cancellationToken);
        return true;
    }
}
