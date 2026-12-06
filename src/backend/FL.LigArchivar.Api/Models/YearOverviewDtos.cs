namespace FL.LigArchivar.Api.Models;

public sealed record YearOverviewDto<TRow>(TRow[] Rows, int InvalidEvents);

public sealed record PhotoOverviewRowDto(string Club, DateOnly Date, string Event, int ImageCount);

public sealed record VideoOverviewRowDto(string Club, DateOnly Date, string Event,
    long? DurationSeconds, int VideoCount, int MissingDurations);

public sealed record StartVideoOverviewDto(string Year, Guid JobId);

public sealed record VideoOverviewStatusDto(string State, int CheckedFiles = 0, int TotalFiles = 0,
    YearOverviewDto<VideoOverviewRowDto>? Overview = null, string? Message = null, string? Detail = null);
