using System.IO.Abstractions;
using System.Text;

namespace FL.LigArchivar.Core.Data;

public class DataFile
{
    private static readonly (string Token, bool IsSupported)[] PropertyTokens =
    [
        ("-6dB", true),
        ("-12dB", true),
        ("bearbeitet", true),
        ("DAT", false),
        ("Tonband", false),
        ("MC", false),
        ("LINE", false),
        ("AUTO", false),
        ("Lied", false),
    ];

    private readonly IFileInfo _inner;

    public DataFile(IFileInfo file)
    {
        _inner = file;

        Extension = _inner.Extension;
        Stem = file.FileSystem.Path.GetFileNameWithoutExtension(file.FullName);
        var separator = Stem.LastIndexOf('_');
        Property = separator < 0 ? string.Empty : ReadProperty(Stem.AsSpan(separator + 1));
        Name = Property.Length == 0 ? Stem : Stem[..separator];
    }

    public string Name { get; }
    public string Property { get; }
    public string Extension { get; }
    internal string Stem { get; }

    public string NameWithExtension => _inner.Name;
    public string FullName => _inner.FullName;
    public IDirectoryInfo Directory => _inner.Directory!;
    public DateTime LastWriteTimeUtc => _inner.LastWriteTimeUtc;
    internal bool IsLink => (_inner.Attributes & FileAttributes.ReparsePoint) != 0;

    private static string ReadProperty(ReadOnlySpan<char> block)
    {
        StringBuilder? property = null;
        var hasSupportedToken = false;
        while (!block.IsEmpty)
        {
            var (token, isSupported) = MatchPropertyToken(block);
            if (token is null)
                return string.Empty;

            var length = token.Length;
            if (token == "Lied")
            {
                while (length < block.Length && char.IsAsciiDigit(block[length]))
                    length++;
                if (length == token.Length)
                    return string.Empty;
            }

            property ??= new StringBuilder("_");
            property.Append(isSupported ? token.AsSpan() : block[..length]);
            hasSupportedToken |= isSupported;
            block = block[length..];
        }

        return hasSupportedToken ? property!.ToString() : string.Empty;
    }

    private static (string? Token, bool IsSupported) MatchPropertyToken(ReadOnlySpan<char> block)
    {
        foreach (var (token, isSupported) in PropertyTokens)
        {
            if (block.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                return (token, isSupported);
        }

        return default;
    }
}
