namespace FL.LigArchivar.Core.Data;

public static class VideoFileFormats
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mts", ".m2ts", ".ts", ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".mpg", ".mpeg", ".vob", ".mxf", ".wmv",
    };

    public static bool IsVideo(string extension) => Extensions.Contains(extension);
}
