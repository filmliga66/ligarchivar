using System.Globalization;
using System.IO.Abstractions;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core.Data;

namespace FL.LigArchivar.Api.Services;

public sealed class YearOverviewService(IFileSystem fileSystem, IConfiguration configuration, VideoDurationProbe probe)
{
    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mts", ".m2ts", ".ts", ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".mpg", ".mpeg", ".vob", ".mxf", ".wmv",
    };
    private static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.GetCultureInfo("de"), false);
    private readonly string _archiveRoot = configuration["ARCHIVE_ROOT"] ?? "/archive";

    public static bool IsYearName(string? year) =>
        year is not null && !year.Contains('\0')
        && int.TryParse(year, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
        && number is >= 1700 and <= 3000;

    public YearOverviewDto<PhotoOverviewRowDto>? GetPhotos(string year, CancellationToken cancellationToken)
    {
        var (events, invalidEvents) = Scan("Digitalfoto", year, PhotoExtensions, cancellationToken);
        return events is null ? null : new(events.Select(entry =>
            new PhotoOverviewRowDto(entry.Club, entry.Date, entry.Name, entry.Files.Length)).ToArray(), invalidEvents);
    }

    public async Task<YearOverviewDto<VideoOverviewRowDto>?> GetVideosAsync(string year, Action<int> reportTotal,
        Action reportChecked, CancellationToken cancellationToken)
    {
        var (events, invalidEvents) = Scan("Video", year, VideoExtensions, cancellationToken);
        if (events is null)
            return null;

        reportTotal(events.Sum(entry => entry.Files.Length));
        var durations = events.Select(entry => new decimal?[entry.Files.Length]).ToArray();
        var files = events.SelectMany((entry, row) => entry.Files.Select((file, column) => (file, row, column)));
        await Parallel.ForEachAsync(files, new ParallelOptions
        {
            MaxDegreeOfParallelism = probe.Parallelism,
            CancellationToken = cancellationToken,
        }, async (entry, token) =>
        {
            durations[entry.row][entry.column] = await probe.GetSecondsAsync(entry.file, token);
            reportChecked();
        });

        var rows = events.Select((entry, index) =>
        {
            var measured = durations[index];
            var missing = measured.Count(duration => duration is null);
            long? seconds = missing == 0 ? (long)Math.Round(measured.Sum().GetValueOrDefault(), MidpointRounding.AwayFromZero) : null;
            return new VideoOverviewRowDto(entry.Club, entry.Date, entry.Name, seconds, measured.Length, missing);
        }).ToArray();
        return new(rows, invalidEvents);
    }

    private (OverviewEvent[]? Events, int InvalidEvents) Scan(string asset, string year, HashSet<string> extensions,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsYearName(year))
            return (null, 0);

        // Only load the requested year. Reuse the tree's club and event naming rules.
        var directory = fileSystem.DirectoryInfo.New(fileSystem.Path.Combine(_archiveRoot, asset, year));
        if (!DirectoryExistsForScan(directory.FullName)
            || !YearDirectory.TryCreate(directory, null, out var item, cancellationToken))
            return (null, 0);

        var events = new List<OverviewEvent>();
        var invalidEvents = 0;
        foreach (var club in ((YearDirectory)item).Children.OfType<ClubDirectory>())
        {
            foreach (var child in club.Children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (child is not EventDirectory { IsValid: true } entry
                    || entry.Name != entry.FilePrefix + entry.EventName
                    || !TryGetOverviewDate(entry, out var date))
                {
                    invalidEvents++;
                    continue;
                }

                var files = new List<string>();
                foreach (var file in entry.Directory.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (extensions.Contains(file.Extension))
                        files.Add(file.FullName);
                }
                events.Add(new(club.Name, date, entry.EventName, files.ToArray()));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (events.OrderBy(entry => entry.Club, NameOrder).ThenBy(entry => entry.Date, StringComparer.Ordinal)
            .ThenBy(entry => entry.Name, NameOrder).ToArray(), invalidEvents);
    }

    private static bool TryGetOverviewDate(EventDirectory entry, out string date)
    {
        date = $"{entry.Year}-{entry.Month}-{entry.Day}";
        return entry.Month == "00" || DateOnly.TryParseExact(date, "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    private bool DirectoryExistsForScan(string path)
    {
        for (string? candidate = path; candidate is not null; candidate = fileSystem.Path.GetDirectoryName(candidate))
        {
            try
            {
                var attributes = fileSystem.File.GetAttributes(candidate);
                if ((attributes & FileAttributes.Directory) == 0)
                    throw new IOException($"Der Archivpfad '{candidate}' ist kein Verzeichnis.");
                return candidate == path;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A file in a parent component can also appear as a missing path.
            }
        }

        return false;
    }

    private sealed record OverviewEvent(string Club, string Date, string Name, string[] Files);
}
