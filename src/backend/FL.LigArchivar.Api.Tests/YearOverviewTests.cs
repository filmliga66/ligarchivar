using System.Diagnostics;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using FL.LigArchivar.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FL.LigArchivar.Api.Tests;

public sealed class YearOverviewTests : IDisposable
{
    private const string OverviewUrl = "/api/archive/year-overview";
    private const string PhotoUrl = OverviewUrl + "/photos?year=2022";
    private const string VideoUrl = OverviewUrl + "/video";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ligarchivar-overview-");

    [Fact]
    public async Task PhotosCountOnlyDirectJpegsAndReevaluateTheYearOnEachRequest()
    {
        var paired = CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-01-02_Paired", "first.JPG", "first.DNG");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-01-02_RawOnly", "raw.dng");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-02-01_Edited", "original.jpg", "original_edit.JPEG", "sidecar.xmp");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-02-01_Edited/subfolder", "nested.jpg");
        CreateEvent("Digitalfoto/2022/M-Musikverein/M_2022-01-01_Empty");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-02-29_Impossible", "ignored.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/M_2022-01-01_WrongClub", "ignored.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2021-01-01_WrongYear", "ignored.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/WithoutPrefix", "ignored.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-05-01_1.Mai_Wanderung", "hike.jpg");
        CreateEvent("Digitalfoto/2023/A-Albverein/A_2023-01-01_OtherYear", "ignored.jpg");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        var result = await client.GetFromJsonAsync<YearOverviewDto<PhotoOverviewRowDto>>(PhotoUrl);
        result!.InvalidEvents.Should().Be(4);
        result.Rows.Should().Equal(
            new PhotoOverviewRowDto("A-Albverein", "2022-01-02", "Paired", 1),
            new PhotoOverviewRowDto("A-Albverein", "2022-01-02", "RawOnly", 0),
            new PhotoOverviewRowDto("A-Albverein", "2022-02-01", "Edited", 2),
            new PhotoOverviewRowDto("A-Albverein", "2022-05-01", "1.Mai_Wanderung", 1),
            new PhotoOverviewRowDto("M-Musikverein", "2022-01-01", "Empty", 0));

        File.Delete(Path.Combine(paired, "first.JPG"));
        File.WriteAllText(Path.Combine(paired, "replacement.jpeg"), "");
        File.WriteAllText(Path.Combine(paired, "second.jpeg"), "");
        var updated = await client.GetFromJsonAsync<YearOverviewDto<PhotoOverviewRowDto>>(PhotoUrl);
        updated!.Rows[0].ImageCount.Should().Be(2);
    }

    [Fact]
    public async Task PhotosIncludeUnknownMonthsAndDaysAndKeepTheArchiveDate()
    {
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-01-01_KnownDate");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-01-00_KnownMonth", "photo.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-00-15_KnownDay", "photo.jpg");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-00-00_YearOnly", "photo.jpeg");
        CreateEvent("Digitalfoto/2022/A-Albverein/A_2022-13-01_InvalidMonth", "ignored.jpg");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        var result = await client.GetFromJsonAsync<YearOverviewDto<PhotoOverviewRowDto>>(PhotoUrl);
        result!.InvalidEvents.Should().Be(2);
        result.Rows.Should().Equal(
            new PhotoOverviewRowDto("A-Albverein", "2022-00-00", "YearOnly", 1),
            new PhotoOverviewRowDto("A-Albverein", "2022-01-00", "KnownMonth", 1),
            new PhotoOverviewRowDto("A-Albverein", "2022-01-01", "KnownDate", 0));
    }

    [Fact]
    public async Task VideosSumBeforeRoundingAndMarkMissingDurationsWithoutPartialTotals()
    {
        var complete = CreateEvent("Video/2022/A-Albverein/A_2022-01-01_Complete", "companion.xmp");
        var incomplete = CreateEvent("Video/2022/A-Albverein/A_2022-01-02_Incomplete", "broken.MOV", "raw.dng");
        CreateEvent("Video/2022/A-Albverein/A_2022-00-00_Empty");
        CreateEvent("Video/2022/A-Albverein/A_2022-04-31_Invalid", "ignored.mp4");
        CreateEvent("Video/2022/A-Albverein/A_2022-01-01_Complete/nested", "ignored.mp4");
        await CreateVideoAsync(Path.Combine(complete, "first.MP4"), "0.6");
        File.Copy(Path.Combine(complete, "first.MP4"), Path.Combine(complete, "copy.M4V"));
        File.Copy(Path.Combine(complete, "first.MP4"), Path.Combine(incomplete, "known.mp4"));
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        var id = await StartAsync(client, "2022");
        var result = await WaitForStatusAsync(client, id, status => status.State is "completed" or "failed");
        result.State.Should().Be("completed", result.Message);
        result.CheckedFiles.Should().Be(4);
        result.TotalFiles.Should().Be(4);
        result.Overview!.InvalidEvents.Should().Be(1);
        result.Overview.Rows.Should().Equal(
            new VideoOverviewRowDto("A-Albverein", "2022-00-00", "Empty", 0, 0, 0),
            new VideoOverviewRowDto("A-Albverein", "2022-01-01", "Complete", 1, 2, 0),
            new VideoOverviewRowDto("A-Albverein", "2022-01-02", "Incomplete", null, 2, 1));

        await CreateVideoAsync(Path.Combine(complete, "first.MP4"), "2.0");
        File.Delete(Path.Combine(incomplete, "broken.MOV"));
        var freshId = await StartAsync(client, "2022");
        var fresh = await WaitForStatusAsync(client, freshId, status => status.State is "completed" or "failed");
        fresh.State.Should().Be("completed", fresh.Message);
        fresh.Overview!.Rows.Select(row => row.DurationSeconds).Should().Equal(0L, 3L, 1L);
    }

    [Fact]
    public async Task AllJobsShareTwoProcessSlotsAndCancellationStopsRunningAndQueuedProbes()
    {
        if (!OperatingSystem.IsLinux())
            return; // The blocking probe fixture uses /bin/sh and /proc.

        var firstYear = CreateEvent("Video/2022/A-Albverein/A_2022-01-01_First", "a.mp4", "b.mp4", "c.mp4", "d.mp4");
        var secondYear = CreateEvent("Video/2023/A-Albverein/A_2023-01-01_Second", "one.mts", "two.wmv");
        await using var factory = CreateFactory(InstallBlockingProbe());
        using var client = await factory.CreateAuthenticatedClientAsync();

        var firstId = await StartAsync(client, "2022");
        var first = await WaitForStatusAsync(client, firstId,
            status => status.State == "probing" && StartedProcesses(firstYear).Length == 2);
        first.TotalFiles.Should().Be(4);
        first.CheckedFiles.Should().Be(0);
        var firstProcesses = StartedProcesses(firstYear);
        firstProcesses.Should().OnlyContain(pid => Directory.Exists($"/proc/{pid}"));

        var secondId = await StartAsync(client, "2023");
        await WaitForStatusAsync(client, secondId, status => status.State == "probing");
        // Give the second job a chance to start if the semaphore is accidentally job-local.
        await Task.Delay(250);
        StartedProcesses(secondYear).Should().BeEmpty();

        (await client.DeleteAsync($"{VideoUrl}/{firstId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await WaitForStatusAsync(client, firstId, status => status.State == "cancelled");
        await WaitForStatusAsync(client, secondId,
            status => status.State == "probing" && StartedProcesses(secondYear).Length == 2);
        StartedProcesses(firstYear).Should().Equal(firstProcesses);
        firstProcesses.Should().OnlyContain(pid => !Directory.Exists($"/proc/{pid}"));

        var secondProcesses = StartedProcesses(secondYear);
        (await client.DeleteAsync($"{VideoUrl}/{secondId}")).EnsureSuccessStatusCode();
        await WaitForStatusAsync(client, secondId, status => status.State == "cancelled"
            && secondProcesses.All(pid => !Directory.Exists($"/proc/{pid}")));
    }

    [Fact]
    public async Task AProbeTimeoutCountsTheFileAsCheckedWithMissingDuration()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var path = CreateEvent("Video/2022/A-Albverein/A_2022-01-01_Slow", "slow.mp4");
        await using var factory = CreateFactory(InstallBlockingProbe(), timeout: "1");
        using var client = await factory.CreateAuthenticatedClientAsync();

        var id = await StartAsync(client, "2022");
        var result = await WaitForStatusAsync(client, id, status => status.State is "completed" or "failed");
        result.State.Should().Be("completed", result.Message);
        result.CheckedFiles.Should().Be(1);
        result.Overview!.Rows.Should().ContainSingle()
            .Which.Should().Be(new VideoOverviewRowDto("A-Albverein", "2022-01-01", "Slow", null, 1, 1));
        StartedProcesses(path).Should().ContainSingle().Which.Should().Match(pid => !Directory.Exists($"/proc/{pid}"));
    }

    [Fact]
    public async Task MissingYearRetainsTheNotFoundMessage()
    {
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await client.GetAsync(PhotoUrl);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var error = await response.Content.ReadFromJsonAsync<OverviewError>();
        error!.Message.Should().Be("Das Archivjahr wurde nicht gefunden.");

        var id = await StartAsync(client, "2022");
        var status = await WaitForStatusAsync(client, id, result => result.State == "failed");
        status.Message.Should().Be("Das Archivjahr wurde nicht gefunden.");
        status.Detail.Should().BeNull();
    }

    [Theory]
    [InlineData(true, "Access to the archive year is denied.")]
    [InlineData(false, "I/O error while checking the archive year.")]
    public async Task FailedYearLookupReportsTheCauseInBothOverviews(bool accessDenied, string detail)
    {
        var failure = accessDenied ? (Exception)new UnauthorizedAccessException(detail) : new IOException(detail);
        await using var factory = new ArchiveApiFactory(new FaultingYearFileSystem(failure));
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await client.GetAsync(PhotoUrl);
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var error = await response.Content.ReadFromJsonAsync<OverviewError>();
        error.Should().Be(new OverviewError("Die Fotoübersicht konnte nicht erstellt werden.", detail));

        var id = await StartAsync(client, "2022");
        var status = await WaitForStatusAsync(client, id, result => result.State == "failed");
        status.Message.Should().Be("Die Videoübersicht konnte nicht erstellt werden.");
        status.Detail.Should().Be(detail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FileBlockingTheYearPathReportsTheCauseInBothOverviews(bool fileAtYearPath)
    {
        var yearSegment = fileAtYearPath ? "2022" : "";
        var photoPath = Path.Combine(_root.FullName, "Digitalfoto", yearSegment);
        var videoPath = Path.Combine(_root.FullName, "Video", yearSegment);
        Directory.CreateDirectory(Path.GetDirectoryName(photoPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(videoPath)!);
        File.WriteAllText(photoPath, "");
        File.WriteAllText(videoPath, "");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await client.GetAsync(PhotoUrl);
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var error = await response.Content.ReadFromJsonAsync<OverviewError>();
        error.Should().Be(new OverviewError("Die Fotoübersicht konnte nicht erstellt werden.",
            $"Der Archivpfad '{photoPath}' ist kein Verzeichnis."));

        var id = await StartAsync(client, "2022");
        var status = await WaitForStatusAsync(client, id, result => result.State == "failed");
        status.Message.Should().Be("Die Videoübersicht konnte nicht erstellt werden.");
        status.Detail.Should().Be($"Der Archivpfad '{videoPath}' ist kein Verzeichnis.");
    }

    [Fact]
    public async Task FailedVideoJobIncludesTheProbeError()
    {
        CreateEvent("Video/2022/A-Albverein/A_2022-01-01_Fest", "video.mp4");
        var missingProbe = Path.Combine(_root.FullName, "missing-ffprobe");
        await using var factory = CreateFactory(missingProbe);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var id = await StartAsync(client, "2022");
        var status = await WaitForStatusAsync(client, id, result => result.State == "failed");

        status.Message.Should().Be("Die Videoübersicht konnte nicht erstellt werden.");
        status.Detail.Should().Contain(missingProbe);
    }

    [Fact]
    public async Task VideoJobStatusResultAndCancellationArePrivateToTheRequestingAccount()
    {
        CreateEvent("Video/2022/A-Albverein/A_2022-01-01_Empty");
        await using var factory = CreateFactory();
        using var anonymous = factory.CreateClient();
        using var owner = await factory.CreateAuthenticatedClientAsync();
        using var otherAccount = CreateClientWithAccount(factory, "other-account");

        (await anonymous.GetAsync(PhotoUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync(VideoUrl, new StartVideoOverviewDto("2022", Guid.NewGuid())))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await owner.GetAsync(OverviewUrl + "/photos?year=..%2F2022")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var id = await StartAsync(owner, "2022");
        var url = $"{VideoUrl}/{id}";
        await WaitForStatusAsync(owner, id, status => status.State == "completed");
        (await anonymous.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await otherAccount.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherAccount.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);

        var early = Guid.NewGuid();
        (await owner.DeleteAsync($"{VideoUrl}/{early}")).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync(VideoUrl, new StartVideoOverviewDto("2022", early)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private ArchiveApiFactory CreateFactory(string? probe = null, string timeout = "30") =>
        new(new FileSystem(), new Dictionary<string, string?>
        {
            ["ARCHIVE_ROOT"] = _root.FullName,
            ["AUTH_USERNAME"] = "test-user",
            ["AUTH_PASSWORD"] = "test-password",
            ["FFPROBE_PATH"] = probe ?? "ffprobe",
            ["VIDEO_PROBE_TIMEOUT_SECONDS"] = timeout,
        });

    private string CreateEvent(string relativePath, params string[] files)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root.FullName, relativePath));
        foreach (var file in files)
            File.WriteAllText(Path.Combine(directory.FullName, file), "");
        return directory.FullName;
    }

    private static async Task CreateVideoAsync(string path, string duration)
    {
        var startInfo = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        string[] arguments =
        [
            "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=16x16:r=10",
            "-t", duration, "-c:v", "mpeg4", "-y", path,
        ];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        process.ExitCode.Should().Be(0);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private string InstallBlockingProbe()
    {
        var path = Path.Combine(_root.FullName, "slow-ffprobe");
        File.WriteAllText(path, """
            #!/bin/sh
            for file in "$@"; do :; done
            echo "$$" > "${file%/*}/.started-${file##*/}"
            exec sleep 60
            """.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static int[] StartedProcesses(string directory) => Directory.EnumerateFiles(directory, ".started-*")
        .Select(path => int.TryParse(File.ReadAllText(path), out var pid) ? pid : 0)
        .Where(pid => pid != 0).Order().ToArray();

    private static HttpClient CreateClientWithAccount(ArchiveApiFactory factory, string account)
    {
        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, account)], scheme));
        var ticket = options.TicketDataFormat.Protect(new AuthenticationTicket(principal, scheme));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{options.Cookie.Name}={ticket}");
        return client;
    }

    private static async Task<Guid> StartAsync(HttpClient client, string year)
    {
        var id = Guid.NewGuid();
        using var response = await client.PostAsJsonAsync(VideoUrl, new StartVideoOverviewDto(year, id));
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        response.Headers.Location!.ToString().Should().EndWith($"{VideoUrl}/{id}");
        return id;
    }

    private static async Task<VideoOverviewStatusDto> WaitForStatusAsync(HttpClient client, Guid id,
        Func<VideoOverviewStatusDto, bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var status = (await client.GetFromJsonAsync<VideoOverviewStatusDto>($"{VideoUrl}/{id}", timeout.Token))!;
            if (predicate(status))
                return status;
            await Task.Delay(40, timeout.Token);
        }
    }

    public void Dispose() => _root.Delete(recursive: true);

    private sealed record OverviewError(string Message, string? Detail);

    private sealed class FaultingYearFileSystem(Exception failure) : MockFileSystem
    {
        public override IFile File => new FaultingYearFile(this, failure);

        private sealed class FaultingYearFile(MockFileSystem fileSystem, Exception failure) : MockFile(fileSystem)
        {
            public override FileAttributes GetAttributes(string path) =>
                fileSystem.Path.GetFileName(path) == "2022" ? throw failure : base.GetAttributes(path);
        }
    }
}
