using System.IO.Abstractions;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FL.LigArchivar.Api.Tests;

public sealed class RawConversionTests : IDisposable
{
    private const string EventPath = "Digitalfoto/2022/A-Albverein/A_2022-01-02_Raw";
    private const string Url = "/api/events/raw?path=" + EventPath;
    private const string PreviewUrl = "/api/events/raw/preview?path=" + EventPath;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ligarchivar-raw-");

    [Fact]
    public async Task ChangesToContentWithUnchangedLengthAndTimestampInvalidateConfirmation()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = Path.Combine(CreateEvent(), "IMG_bearbeitet.Cr2");
        File.WriteAllText(source, "first");
        File.SetLastWriteTimeUtc(source, new DateTime(2020, 3, 5, 6, 8, 0, DateTimeKind.Utc));
        var timestamp = File.GetLastWriteTimeUtc(source);
        await using var factory = CreateFactory();
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync(PreviewUrl)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var proposal = (await client.GetFromJsonAsync<RawConversionPreviewDto>(PreviewUrl))!;
        proposal.Candidates.Should().Equal(new RawConversionCandidateDto("IMG_bearbeitet.Cr2", "IMG_bearbeitet.dng", null, false));

        File.WriteAllText(source, "other");
        File.SetLastWriteTimeUtc(source, timestamp);
        (await StartAsync(client, proposal)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        File.ReadAllText(source).Should().Be("other");
        File.Exists(Path.ChangeExtension(source, "dng")).Should().BeFalse();
    }

    [Fact]
    public async Task PreviewExcludesSymlinkFilesAndRejectsAnEventSymlink()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var location = CreateEvent();
        var outside = Path.Combine(_root.FullName, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "capture.CR2"), "outside the event");
        File.CreateSymbolicLink(Path.Combine(location, "link.CR2"), Path.Combine(outside, "capture.CR2"));
        Directory.CreateSymbolicLink(location + "Link", outside);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        var preview = (await client.GetFromJsonAsync<RawConversionPreviewDto>(PreviewUrl))!;
        preview.Candidates.Should().ContainSingle()
            .Which.ExclusionReason.Should().Contain("verarbeitet");
        (await client.GetAsync(PreviewUrl + "Link")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task ActiveJobRejectsDuplicateStartAndRenameThenCancelsBetweenFiles()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var location = CreateEvent();
        File.WriteAllText(Path.Combine(location, "a.CR2"), "a");
        File.WriteAllText(Path.Combine(location, "b.NEF"), "b");
        var probe = Path.Combine(_root.FullName, "blocking-dnglab");
        File.WriteAllText(probe, """
            #!/bin/sh
            if [ "$1" = --version ]; then
              echo 'dnglab 0.8.0'
              exit 0
            fi
            touch "$0.started"
            while [ ! -f "$0.release" ]; do sleep 0.05; done
            exit 1
            """.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(probe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var factory = CreateFactory(probe);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var proposal = (await client.GetFromJsonAsync<RawConversionPreviewDto>(PreviewUrl))!;
        using var accepted = await StartAsync(client, proposal);
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var job = (await accepted.Content.ReadFromJsonAsync<RawConversionJobDto>())!;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (!File.Exists(probe + ".started"))
                await Task.Delay(25, timeout.Token);
            (await StartAsync(client, proposal)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await client.PostAsJsonAsync("/api/events/rename?path=" + EventPath, new { startNumber = 1 }))
                .StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await client.DeleteAsync($"{Url}&id={job.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        finally
        {
            File.WriteAllText(probe + ".release", "");
        }

        RawConversionJobDto state;
        do
        {
            state = (await client.GetFromJsonAsync<RawConversionJobDto>(Url, timeout.Token))!;
            if (state.State == "running")
                await Task.Delay(25, timeout.Token);
        } while (state.State == "running");
        state.State.Should().Be("cancelled");
        state.Files.Should().HaveCount(2);
        state.Files[0].State.Should().Be("failed");
        state.Files[0].Reason.Should().Contain("nicht konvertieren");
        state.Files[1].State.Should().Be("skipped");
        state.Files.Should().OnlyContain(file => file.SourceStatus == "retained");
        (await StartAsync(client, proposal)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        File.Exists(Path.Combine(location, "a.CR2")).Should().BeTrue();
        File.Exists(Path.Combine(location, "b.NEF")).Should().BeTrue();
        Directory.EnumerateDirectories(location).Should().BeEmpty();
    }

    [Fact]
    public async Task UnavailableAuditStorePreventsStartingAConfirmedJob()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = Path.Combine(CreateEvent(), "capture.CR2");
        File.WriteAllText(source, "original");
        var audit = Path.Combine(_root.FullName, "not-a-directory");
        File.WriteAllText(audit, "");
        await using var factory = CreateFactory(auditDirectory: audit);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var proposal = (await client.GetFromJsonAsync<RawConversionPreviewDto>(PreviewUrl))!;

        (await StartAsync(client, proposal)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        File.ReadAllText(source).Should().Be("original");
        Directory.GetFiles(Path.GetDirectoryName(source)!).Should().ContainSingle();
    }

    [Fact]
    public async Task RecoveryNeverRetriesRemovalEvenWhenAFileOccupiesTheTarget()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var directory = CreateEvent();
        var source = Path.Combine(directory, "capture.CR2");
        File.WriteAllText(source, "original");
        File.WriteAllText(Path.Combine(directory, "capture.dng"), "unrelated");
        var audit = Path.Combine(_root.FullName, "audit");
        var id = Guid.NewGuid();
        await using (var beforeCrash = CreateFactory(auditDirectory: audit))
        {
            var store = beforeCrash.Services.GetRequiredService<RawConversionStore>();
            store.Initialize();
            store.Start(new RawConversionJobDto(id, EventPath, "0.8.0", "running", [
                new RawConversionFileDto("capture.CR2", "capture.dng", "created", "removing", VerifiedSha256: "wrong"),
            ]), "test-user");
        }

        await using var next = CreateFactory(auditDirectory: audit);
        using var client = await next.CreateAuthenticatedClientAsync();
        var job = (await client.GetFromJsonAsync<RawConversionJobDto>(Url + $"&id={id}"))!;
        job.State.Should().Be("interrupted");
        job.Files.Should().ContainSingle().Which.SourceStatus.Should().Be("retained");
        File.ReadAllText(source).Should().Be("original");
        File.ReadAllText(Path.Combine(directory, "capture.dng")).Should().Be("unrelated");
    }

    private string CreateEvent() => Directory.CreateDirectory(Path.Combine(_root.FullName, EventPath)).FullName;

    private ArchiveApiFactory CreateFactory(string? converter = null, string? auditDirectory = null) =>
        new(new FileSystem(), new Dictionary<string, string?>
        {
            ["ARCHIVE_ROOT"] = _root.FullName,
            ["AUTH_USERNAME"] = "test-user",
            ["AUTH_PASSWORD"] = "test-password",
            ["DNGLAB_PATH"] = converter ?? "dnglab",
        }, auditDirectory);

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, RawConversionPreviewDto proposal) =>
        client.PostAsJsonAsync(Url, new StartRawConversionDto(proposal.ConfirmationToken));

    public void Dispose() => _root.Delete(recursive: true);
}
