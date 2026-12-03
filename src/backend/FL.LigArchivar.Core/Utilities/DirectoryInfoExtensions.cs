using System.Collections.Immutable;
using System.IO.Abstractions;
using FL.LigArchivar.Core.Data;

namespace FL.LigArchivar.Core.Utilities;

public delegate bool TryCreateFileSystemItem(IDirectoryInfo directory, IFileSystemItem? parent, out IFileSystemItem item);

public static class DirectoryInfoExtensions
{
    public static IImmutableList<IFileSystemItem> GetChildrenFileSystemItems(
        this IDirectoryInfo self,
        IFileSystemItem? parent,
        TryCreateFileSystemItem tryCreateChild) =>
        self.GetChildrenFileSystemItems(parent, tryCreateChild, CancellationToken.None);

    public static IImmutableList<IFileSystemItem> GetChildrenFileSystemItems(
        this IDirectoryInfo self,
        IFileSystemItem? parent,
        TryCreateFileSystemItem tryCreateChild,
        CancellationToken cancellationToken)
    {
        var items = new List<IFileSystemItem>();
        cancellationToken.ThrowIfCancellationRequested();
        using var subDirectories = self.EnumerateDirectories().GetEnumerator();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasNextDirectory = subDirectories.MoveNext();
            cancellationToken.ThrowIfCancellationRequested();
            if (!hasNextDirectory)
                break;

            var subDirectory = subDirectories.Current;
            var created = tryCreateChild(subDirectory, parent, out var item);
            if (created)
            {
                items.Add(item);
            }
            else
            {
                var invalidItem = new InvalidFileSystemItem(subDirectory, parent);
                items.Add(invalidItem);
            }
        }

        return items.ToImmutableList();
    }
}
