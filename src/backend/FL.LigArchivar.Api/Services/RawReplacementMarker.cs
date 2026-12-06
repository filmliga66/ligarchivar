namespace FL.LigArchivar.Api.Services;

internal static class RawReplacementMarker
{
    // TIFF follows directory offsets. This identifier occupies unreferenced bytes at
    // the end of the file, so an ordinary content-preserving copy keeps the protection.
    private static ReadOnlySpan<byte> Marker => "\0LigArchivar:VerifiedRawReplacement:1\0"u8;

    internal static void Append(string path)
    {
        using var output = new FileStream(path, FileMode.Open, FileAccess.Write);
        output.Seek(0, SeekOrigin.End);
        output.Write(Marker);
    }

    internal static bool IsPresent(FileStream file)
    {
        if (file.Length < Marker.Length)
            return false;
        Span<byte> actual = stackalloc byte[Marker.Length];
        file.Seek(-Marker.Length, SeekOrigin.End);
        try
        {
            file.ReadExactly(actual);
            return actual.SequenceEqual(Marker);
        }
        finally
        {
            file.Seek(0, SeekOrigin.Begin);
        }
    }
}
