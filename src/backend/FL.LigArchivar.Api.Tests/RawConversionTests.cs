using System.IO.Abstractions;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using FL.LigArchivar.Core.Data;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveJobRejectsDuplicateStartAndRenameThenCancelsBetweenFiles(bool removeSkippedSource)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var location = CreateEvent();
        File.WriteAllText(Path.Combine(location, "a.CR2"), "a");
        var skippedSource = Path.Combine(location, "b.NEF");
        File.WriteAllText(skippedSource, "b");
        var probe = Path.Combine(_root.FullName, "blocking-dng-converter");
        File.WriteAllText(probe, """
            #!/bin/sh
            if [ "$1" = --version ]; then
              echo 'ligarchivar-dng 1; Adobe DNG SDK 1.7.1 (2802); LibRaw test'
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
            using var folderRename = await client.PostAsJsonAsync("/api/events/rename-folder?path=" + EventPath,
                new RenameFolderRequestDto("A_2022-01-02_Neu"));
            folderRename.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await client.DeleteAsync($"{Url}&id={job.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            if (removeSkippedSource)
                File.Delete(skippedSource);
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
        state.Files[0].Reason.Should().Contain("nicht konvertiert");
        state.Files[1].State.Should().Be("skipped");
        state.Files[0].SourceStatus.Should().Be("retained");
        state.Files[1].SourceStatus.Should().Be(removeSkippedSource ? "unknown" : "retained");
        (await StartAsync(client, proposal)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        File.Exists(Path.Combine(location, "a.CR2")).Should().BeTrue();
        File.Exists(skippedSource).Should().Be(!removeSkippedSource);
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
    public async Task RenameReportsUncheckableDngProvenanceBeforeChangingFiles()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var directory = CreateEvent();
        var ordinary = Path.Combine(directory, "camera.jpg");
        var linked = Path.Combine(directory, "link.DNG");
        var outside = Path.Combine(_root.FullName, "outside.dng");
        File.WriteAllText(ordinary, "image");
        File.WriteAllText(outside, "outside");
        File.CreateSymbolicLink(linked, outside);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await client.PostAsJsonAsync("/api/events/rename?path=" + EventPath, new { startNumber = 1 });
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Herkunft").And.Contain("link.DNG");
        File.Exists(linked).Should().BeTrue();
        File.Exists(ordinary).Should().BeTrue();
        File.ReadAllText(outside).Should().Be("outside");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameCanConfirmOrdinaryDngDeletionWithoutAnyPreviousRawJob(bool hasRenameAudit)
    {
        var directory = CreateEvent();
        var dng = Path.Combine(directory, "ordinary.dng");
        File.WriteAllText(dng, "ordinary DNG");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        if (hasRenameAudit)
            factory.Services.GetRequiredService<RenameAuditStore>().CheckWritable();
        var url = "/api/events/rename?path=" + EventPath;
        using var previewResponse = await client.PostAsJsonAsync(url, new { startNumber = 1 });
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<RenamePreviewDto>())!;
        preview.FilesToDelete.Should().Equal("ordinary.dng");
        File.Exists(dng).Should().BeTrue();

        using var confirmed = await client.PostAsJsonAsync(url, new { startNumber = 1, preview.ConfirmationToken });
        confirmed.EnsureSuccessStatusCode();
        File.Exists(dng).Should().BeFalse();
    }

    [Theory]
    [InlineData(false, "A_2022-01-02_001.jpg", "A_2022-01-02_002.jpg")]
    [InlineData(true, "2026-06-01_10-00-00.jpg", "2026-06-01_11-00-00.jpg")]
    public async Task RenamePreviewsOnlyTheUnprotectedDngInNewlySeparateGroups(bool byDate, string scanName, string captureName)
    {
        var directory = CreateEvent();
        var scanDng = Path.Combine(directory, "Scan.dng");
        var scanJpg = Path.Combine(directory, "Scan_bearbeitet_v2.jpg");
        var captureDng = Path.Combine(directory, "Capture.dng");
        var captureJpg = Path.Combine(directory, "Capture_bearbeitet_v2.jpg");
        var time = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        // A content-preserving copy of a verified RAW replacement retains this marker.
        var replacement = "replacement DNG\0LigArchivar:VerifiedRawReplacement:1\0"u8.ToArray();
        File.WriteAllText(scanDng, "ordinary DNG");
        File.WriteAllText(scanJpg, "scan image");
        File.WriteAllBytes(captureDng, replacement);
        File.WriteAllText(captureJpg, "capture image");
        File.SetLastWriteTimeUtc(scanJpg, time);
        File.SetLastWriteTimeUtc(captureJpg, time.AddHours(1));
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        var url = $"/api/events/{(byDate ? "rename-by-datetime" : "rename")}?path={EventPath}";
        string[] fileOrder = ["Scan_bearbeitet_v2", "Capture_bearbeitet_v2"];

        using var previewResponse = await client.PostAsJsonAsync(url, new { startNumber = 1, fileOrder });

        previewResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var preview = (await previewResponse.Content.ReadFromJsonAsync<RenamePreviewDto>())!;
        preview.FilesToDelete.Should().Equal("Scan.dng");
        preview.ConfirmationToken.Should().NotBeNullOrEmpty();
        Directory.GetFiles(directory).Should().BeEquivalentTo(scanDng, scanJpg, captureDng, captureJpg);
        File.ReadAllText(scanDng).Should().Be("ordinary DNG");
        File.ReadAllText(scanJpg).Should().Be("scan image");
        File.ReadAllBytes(captureDng).Should().Equal(replacement);
        File.ReadAllText(captureJpg).Should().Be("capture image");

        using var confirmed = await client.PostAsJsonAsync(url, new { startNumber = 1, fileOrder, preview.ConfirmationToken });

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        var renamedScan = Path.Combine(directory, scanName);
        var renamedCapture = Path.Combine(directory, captureName);
        Directory.GetFiles(directory).Should().BeEquivalentTo(renamedScan, renamedCapture, captureDng);
        File.ReadAllText(renamedScan).Should().Be("scan image");
        File.ReadAllText(renamedCapture).Should().Be("capture image");
        File.ReadAllBytes(captureDng).Should().Equal(replacement);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameRejectsAssociationWithDngPreservedByProvenanceBeforeAnyWrites(bool byDate)
    {
        var directory = CreateEvent();
        var protectedDng = Path.Combine(directory, "capture_bearbeitet_-6dB.DNG");
        var jpg = Path.Combine(directory, "capture_bearbeitet.jpg");
        var xmp = Path.Combine(directory, "capture_bearbeitet.xmp");
        var otherDng = Path.Combine(directory, "ordinary.dng");
        var replacement = "replacement DNG\0LigArchivar:VerifiedRawReplacement:1\0"u8.ToArray();
        File.WriteAllBytes(protectedDng, replacement);
        File.WriteAllText(jpg, "photo");
        File.WriteAllText(xmp, "ambiguous metadata");
        File.WriteAllText(otherDng, "ordinary DNG");
        var auditDirectory = Path.Combine(_root.FullName, "audit");
        await using var factory = CreateFactory(auditDirectory: auditDirectory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var url = $"/api/events/{(byDate ? "rename-by-datetime" : "rename")}?path={EventPath}";

        var detail = (await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={EventPath}"))!;
        detail.Files.Should().ContainSingle(file => file.Name == "capture_bearbeitet.xmp").Which
            .XmpUnassignedReason.Should().Be(XmpUnassignedReason.Ambiguous);
        using var conflict = await client.PostAsJsonAsync(url, new { startNumber = 1 });

        conflict.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await conflict.Content.ReadAsStringAsync()).Should().Contain("capture_bearbeitet.xmp").And.Contain("zugeordnet");
        Directory.GetFiles(directory).Should().BeEquivalentTo(protectedDng, jpg, xmp, otherDng);
        File.ReadAllBytes(protectedDng).Should().Equal(replacement);
        File.ReadAllText(jpg).Should().Be("photo");
        File.ReadAllText(xmp).Should().Be("ambiguous metadata");
        File.ReadAllText(otherDng).Should().Be("ordinary DNG");
        File.Exists(Path.Combine(auditDirectory, "rename-audit.sqlite")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RenameRejectsConfirmedDngDeletionAfterProvenanceIsLost(bool recreateRenameAudit)
    {
        var directory = CreateEvent();
        var photo = Path.Combine(directory, "camera.jpg");
        var dng = Path.Combine(directory, "rewritten.dng");
        File.WriteAllText(photo, "image");
        File.WriteAllText(dng, "unmarked DNG");
        var auditDirectory = Path.Combine(_root.FullName, "audit");
        await using var factory = CreateFactory(auditDirectory: auditDirectory);
        using var client = await factory.CreateAuthenticatedClientAsync();
        factory.Services.GetRequiredService<RawConversionStore>().Initialize();
        var url = "/api/events/rename?path=" + EventPath;
        using var previewResponse = await client.PostAsJsonAsync(url, new { startNumber = 1 });
        previewResponse.EnsureSuccessStatusCode();
        var preview = (await previewResponse.Content.ReadFromJsonAsync<RenamePreviewDto>())!;
        preview.FilesToDelete.Should().Equal("rewritten.dng");

        File.Delete(Path.Combine(auditDirectory, "rename-audit.sqlite"));
        if (recreateRenameAudit)
            factory.Services.GetRequiredService<RenameAuditStore>().CheckWritable();

        using var response = await client.PostAsJsonAsync(url, new { startNumber = 1, preview.ConfirmationToken });
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Herkunft").And.Contain("rewritten.dng");
        Directory.GetFiles(directory).Should().BeEquivalentTo(photo, dng);
        File.ReadAllText(photo).Should().Be("image");
        File.ReadAllText(dng).Should().Be("unmarked DNG");
    }

    [Theory]
    [InlineData(false, "removing", "retained")]
    [InlineData(true, "removing", "unknown")]
    [InlineData(false, "unrecognized", "retained")]
    public async Task RecoveryDoesNotDeleteOrMistakeAReplacementForTheOriginal(bool replace, string storedStatus,
        string expectedStatus)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var directory = CreateEvent();
        var source = Path.Combine(directory, "capture.CR2");
        File.WriteAllText(source, "original");
        var audit = Path.Combine(_root.FullName, "audit");
        var id = Guid.NewGuid();
        await using (var beforeCrash = CreateFactory(converter: Path.Combine(_root.FullName, "missing-dng-converter"), auditDirectory: audit))
        {
            using var beforeClient = await beforeCrash.CreateAuthenticatedClientAsync();
            var preview = (await beforeClient.GetFromJsonAsync<RawConversionPreviewDto>(PreviewUrl))!;
            var captured = await CaptureSourceAsync(beforeClient, preview);
            var store = beforeCrash.Services.GetRequiredService<RawConversionStore>();
            store.Start(new RawConversionJobDto(id, EventPath, "0.8.0", "running", [
                 captured with { State = "created", SourceStatus = storedStatus, VerifiedSha256 = "wrong" },
            ]), "test-user");
        }
        File.WriteAllText(Path.Combine(directory, "capture.dng"), "unrelated");
        if (replace)
        {
            File.Move(source, Path.Combine(directory, "original.CR2"));
            File.WriteAllText(source, "original");
        }

        await using var next = CreateFactory(auditDirectory: audit);
        using var client = await next.CreateAuthenticatedClientAsync();
        var job = (await client.GetFromJsonAsync<RawConversionJobDto>(Url + $"&id={id}"))!;
        job.State.Should().Be("interrupted");
        job.Files.Should().ContainSingle().Which.SourceStatus.Should().Be(expectedStatus);
        File.ReadAllText(source).Should().Be("original");
        File.ReadAllText(Path.Combine(directory, "capture.dng")).Should().Be("unrelated");
    }

    private static async Task<RawConversionFileDto> CaptureSourceAsync(HttpClient client, RawConversionPreviewDto preview)
    {
        using var started = await StartAsync(client, preview);
        started.EnsureSuccessStatusCode();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var state = (await client.GetFromJsonAsync<RawConversionJobDto>(Url, timeout.Token))!;
            if (state.State != "running")
                return state.Files.Single();
            await Task.Delay(25, timeout.Token);
        }
    }

    private string CreateEvent() => Directory.CreateDirectory(Path.Combine(_root.FullName, EventPath)).FullName;

    private ArchiveApiFactory CreateFactory(string? converter = null, string? auditDirectory = null) =>
        new(new FileSystem(), new Dictionary<string, string?>
        {
            ["ARCHIVE_ROOT"] = _root.FullName,
            ["AUTH_USERNAME"] = "test-user",
            ["AUTH_PASSWORD"] = "test-password",
            ["RAW_DNG_CONVERTER_PATH"] = converter ?? "ligarchivar-dng",
        }, auditDirectory);

    private static Task<HttpResponseMessage> StartAsync(HttpClient client, RawConversionPreviewDto proposal) =>
        client.PostAsJsonAsync(Url, new StartRawConversionDto(proposal.ConfirmationToken));

    public void Dispose() => _root.Delete(recursive: true);
}
