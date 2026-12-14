using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Core.Data;

namespace FL.LigArchivar.Api.Tests;

public class RenameConfirmationTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string OtherEventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Andere";
    private const string DirectoryPath = "/archive/" + EventPath;

    [Theory]
    [InlineData(false, "A_2018-05-01_001")]
    [InlineData(true, "2026-06-01_10-00-00")]
    public async Task OnlyCurrentConfirmedPlanCanDeleteTheListedFiles(bool byDate, string newName)
    {
        var fs = CreateFileSystem();
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var original = Snapshot(fs);

        var preview = await ReadPreview(await Rename(client, byDate));
        preview.FilesToDelete.Should().BeEquivalentTo("Raw.DNG", "raw_bearbeitet.dng");
        var groups = (await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={EventPath}"))!.Files;
        groups.Should().Contain(group => group.Name == "Raw" && group.IsOrphaned);
        groups.Should().Contain(group => group.Name.Equals("film", StringComparison.OrdinalIgnoreCase) && !group.IsOrphaned);
        Snapshot(fs).Should().BeEquivalentTo(original);

        await ReadPreview(await Rename(client, byDate, new string('x', 64)));
        Snapshot(fs).Should().BeEquivalentTo(original);

        // The same proof cannot be used for a different action or event.
        await ReadPreview(await Rename(client, !byDate, preview.ConfirmationToken));
        var otherBefore = Snapshot(fs, OtherEventPath);
        await ReadPreview(await Rename(client, byDate, preview.ConfirmationToken, path: OtherEventPath));
        Snapshot(fs, OtherEventPath).Should().BeEquivalentTo(otherBefore);
        if (!byDate)
        {
            await ReadPreview(await Rename(client, false, preview.ConfirmationToken, startNumber: 2));
            await ReadPreview(await Rename(client, false, preview.ConfirmationToken, fileOrder: ["film", "raw"]));
        }
        Snapshot(fs).Should().BeEquivalentTo(original);

        fs.File.WriteAllText($"{DirectoryPath}/Raw.DNG", "replacement with the same name");
        var replaced = Snapshot(fs);
        var withReplacement = await ReadPreview(await Rename(client, byDate, preview.ConfirmationToken));
        withReplacement.ConfirmationToken.Should().NotBe(preview.ConfirmationToken);
        withReplacement.FilesToDelete.Should().BeEquivalentTo(preview.FilesToDelete);
        Snapshot(fs).Should().BeEquivalentTo(replaced);

        fs.AddFile($"{DirectoryPath}/extra.DNG", "extra raw");
        var changed = Snapshot(fs);
        var refreshed = await ReadPreview(await Rename(client, byDate, withReplacement.ConfirmationToken));
        refreshed.ConfirmationToken.Should().NotBe(withReplacement.ConfirmationToken);
        refreshed.FilesToDelete.Should().BeEquivalentTo("Raw.DNG", "raw_bearbeitet.dng", "extra.DNG");
        Snapshot(fs).Should().BeEquivalentTo(changed);

        using var confirmed = await Rename(client, byDate, refreshed.ConfirmationToken);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{newName}.jpg"] = "photo",
            [$"{newName}.dng"] = "matching raw",
        });
    }

    [Theory]
    [InlineData(false, "A_2018-05-01_001")]
    [InlineData(true, "2026-06-01_10-00-00")]
    public async Task DngPairIsKeptAndSidecarChangesInvalidateTheDeletionPreview(bool byDate, string target)
    {
        var mediaTime = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        const string sidecar = "a_2018-05-01_002.dng.XmP";
        const string dng = "A_2018-05-01_002.DNG";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"{DirectoryPath}/{sidecar}"] = new("metadata") { LastWriteTime = mediaTime.AddDays(-1) },
            [$"{DirectoryPath}/{dng}"] = new("paired DNG") { LastWriteTime = mediaTime },
            [$"{DirectoryPath}/loose.dng"] = new("delete after confirmation"),
            [$"{DirectoryPath}/missing.JPG.xmp"] = new("orphaned metadata"),
        });
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var detail = (await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={EventPath}"))!;
        var pair = detail.Files.Should().ContainSingle(file => file.Name == "A_2018-05-01_002").Which;
        pair.Sidecars.Should().Equal(new XmpSidecarDto(sidecar, false, XmpReferenceKind.FileName));
        pair.IsValid.Should().BeFalse();
        pair.IsOrphaned.Should().BeFalse();
        pair.Extensions.Should().Equal(".DNG");
        pair.Properties.Should().BeEmpty();
        pair.LastWriteTimeUtc.Should().Be(mediaTime);
        var unassigned = detail.Files.Should().ContainSingle(file => file.Name == "missing.JPG.xmp").Which;
        unassigned.LastWriteTimeUtc.Should().BeNull();
        unassigned.XmpUnassignedReason.Should().Be(XmpUnassignedReason.NoMatchingMedia);
        detail.RenameStartRange!.Max.Should().Be(999);

        var preview = await ReadPreview(await Rename(client, byDate));
        preview.FilesToDelete.Should().Equal("loose.dng");
        fs.File.WriteAllText($"{DirectoryPath}/{sidecar}", "updated metadata");
        var modified = Snapshot(fs);
        var refreshed = await ReadPreview(await Rename(client, byDate, preview.ConfirmationToken));
        refreshed.ConfirmationToken.Should().NotBe(preview.ConfirmationToken);
        refreshed.FilesToDelete.Should().Equal("loose.dng");
        Snapshot(fs).Should().BeEquivalentTo(modified);
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();

        using var confirmed = await Rename(client, byDate, refreshed.ConfirmationToken);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{target}.DNG"] = "paired DNG",
            [$"{target}.DNG.XmP"] = "updated metadata",
            ["missing.JPG.xmp"] = "orphaned metadata",
        });
        var result = (await confirmed.Content.ReadFromJsonAsync<EventDetailDto>())!;
        var operation = result.Rename!.OperationId;
        result.Rename.Should().Be(new RenameSummaryDto(operation, 2, 1, 0));
        var audit = (await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{operation}"))!;
        audit.Should().HaveCount(3).And.Contain(entry => entry.Action == "rename"
            && entry.SourcePath == $"{EventPath}/{sidecar}" && entry.DestinationPath == $"{EventPath}/{target}.DNG.XmP");
    }

    [Theory]
    [InlineData(false, "A_2018-05-01_001.JPG.XMP")]
    [InlineData(true, "2026-06-01_10-00-00.JPG.XMP")]
    public async Task NewUnassignedSidecarCausesConflictBeforeConfirmedRenameOrDeletion(bool byDate, string sidecar)
    {
        var fs = CreateFileSystem();
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var preview = await ReadPreview(await Rename(client, byDate));
        fs.AddFile($"{DirectoryPath}/{sidecar}", "unrelated metadata");
        var original = Snapshot(fs);

        using var conflict = await Rename(client, byDate, preview.ConfirmationToken);

        conflict.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await conflict.Content.ReadFromJsonAsync<Error>())!.Message.Should().Contain(sidecar).And.Contain("zugeordnet");
        Snapshot(fs).Should().BeEquivalentTo(original);
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleConfirmationCannotExecuteEvenIfNewPlanHasNoDeletions(bool byDate)
    {
        var fs = CreateFileSystem();
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var preview = await ReadPreview(await Rename(client, byDate));

        fs.AddFile($"{DirectoryPath}/raw.png", "new matching image");
        var changed = Snapshot(fs);
        using var stale = await Rename(client, byDate, preview.ConfirmationToken);
        stale.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Snapshot(fs).Should().BeEquivalentTo(changed);

        using var fresh = await Rename(client, byDate);
        fresh.StatusCode.Should().Be(HttpStatusCode.OK);
        Snapshot(fs).Values.Should().BeEquivalentTo(changed.Values);
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(int.MaxValue)]
    public async Task InvalidStartIsRejectedEvenWhenOnlyDngGroupsExist(int startNumber)
    {
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"{DirectoryPath}/raw.dng"] = new("raw"),
        });
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var detail = await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={EventPath}");

        detail!.RenameStartRange.Should().BeEquivalentTo(new { Min = 1, Max = 999 });
        using var response = await Rename(client, false, startNumber: startNumber);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<Error>())!.Message.Should().Contain("zwischen 1 und 999");
        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string> { ["raw.dng"] = "raw" });
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();
    }

    [Fact]
    public async Task NumberLimitIsRecheckedBeforeConfirmedRenamesOrDeletions()
    {
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"{DirectoryPath}/film.jpg"] = new("photo"),
            [$"{DirectoryPath}/film_bearbeitet.jpg"] = new("variant"),
            [$"{DirectoryPath}/raw.dng"] = new("raw"),
            [$"{DirectoryPath}/Thumbs.db"] = new("ignored"),
        });
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var preview = await ReadPreview(await Rename(client, false, startNumber: 999));
        preview.FilesToDelete.Should().Equal("raw.dng");

        fs.AddFile($"{DirectoryPath}/extra.mp4", "second group");
        var changed = Snapshot(fs);
        var detail = await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={EventPath}");
        detail!.RenameStartRange.Should().BeEquivalentTo(new { Min = 1, Max = 998 });

        using var overflow = await Rename(client, false, startNumber: 999);
        using var stale = await Rename(client, false, preview.ConfirmationToken, startNumber: 999);
        foreach (var response in new[] { overflow, stale })
        {
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await response.Content.ReadFromJsonAsync<Error>())!.Message.Should().Contain("letzte Dateinummer 999");
        }
        Snapshot(fs).Should().BeEquivalentTo(changed);
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();

        fs.RemoveFile($"{DirectoryPath}/extra.mp4");
        preview = await ReadPreview(await Rename(client, false, startNumber: 999));
        using var confirmed = await Rename(client, false, preview.ConfirmationToken, startNumber: 999);
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["A_2018-05-01_999.jpg"] = "photo",
            ["A_2018-05-01_999_bearbeitet.jpg"] = "variant",
            ["Thumbs.db"] = "ignored",
        });
    }

    [Theory]
    [InlineData("Ordner.. ohne Datum")]
    [InlineData("M_2018-05-01_FalscherVerein")]
    public async Task InvalidEventIsBrowsableButBothRenameEndpointsRejectIt(string name)
    {
        var clubPath = "Digitalfoto/2018/A-Albverein";
        var path = $"{clubPath}/{name}";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archive/{path}/photo.jpg"] = new("photo"),
            [$"/archive/{path}/raw.dng"] = new("raw"),
        });
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var original = Snapshot(fs, path);

        var events = await client.GetFromJsonAsync<TreeNodeDto[]>($"/api/archive/tree?path={clubPath}");
        events.Should().ContainSingle().Which.Should().Be(new TreeNodeDto(name, path, false, "event", null, "checked", 2, 0));
        var detail = await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={Uri.EscapeDataString(path)}");
        detail!.IsValid.Should().BeFalse();
        detail.RenameStartRange.Should().BeNull();
        detail.Files.Select(file => file.Name).Should().BeEquivalentTo("photo", "raw");

        foreach (var byDate in new[] { false, true })
        {
            using var response = await Rename(client, byDate, path: path);
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await response.Content.ReadFromJsonAsync<Error>())!.Message.Should().Contain("ungültigen Namen");
        }
        Snapshot(fs, path).Should().BeEquivalentTo(original);
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnresolvableConflictReturns422WithoutWrites(bool byDate)
    {
        if (OperatingSystem.IsWindows())
            return; // The mock filesystem follows the host's filename case sensitivity.

        var fs = CreateFileSystem();
        fs.AddFile($"{DirectoryPath}/same_bearbeitet.jpg", "late conflict");
        fs.AddFile($"{DirectoryPath}/SAME_BEARBEITET.jpg", "duplicate destination");
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();
        var original = Snapshot(fs);

        using var response = await Rename(client, byDate);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var error = await response.Content.ReadFromJsonAsync<Error>();
        error!.Message.Should().Contain("doppelt geplant").And.Contain("same_bearbeitet.jpg").And.Contain("SAME_BEARBEITET.jpg");
        Snapshot(fs).Should().BeEquivalentTo(original);
    }

    [Fact]
    public async Task MoveFailureDoesNotOverwriteOrContinueAndReloadFailureDoesNotMaskIt()
    {
        var fs = new CollisionFileSystem();
        fs.AddFile($"{DirectoryPath}/first.jpg", "first");
        fs.AddFile($"{DirectoryPath}/second.jpg", "second");
        fs.AddFile($"{DirectoryPath}/third.jpg", "third");
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await Rename(client, false, fileOrder: ["first", "second", "third"]);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var error = await response.Content.ReadFromJsonAsync<Error>();
        error!.Message.Should().Contain("second.jpg").And.Contain("A_2018-05-01_002.jpg")
            .And.Contain("Teiländerungen").And.Contain("neu laden");
        error.Rename.Should().Be(new RenameSummaryDto(error.Rename!.OperationId, 1, 0, 0));
        var entries = await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{error.Rename.OperationId}");
        entries.Should().ContainSingle().Which.SourcePath.Should().Be($"{EventPath}/first.jpg");
        fs.ReloadFailed.Should().BeTrue();
        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["A_2018-05-01_001.jpg"] = "first",
            ["A_2018-05-01_002.jpg"] = "external write",
            ["second.jpg"] = "second",
            ["third.jpg"] = "third",
        });
    }

    private static MockFileSystem CreateFileSystem() => new(new Dictionary<string, MockFileData>
    {
        [$"{DirectoryPath}/Raw.DNG"] = new("original raw"),
        [$"{DirectoryPath}/raw_bearbeitet.dng"] = new("edited raw"),
        [$"{DirectoryPath}/film.dng"] = new("matching raw"),
        [$"{DirectoryPath}/Film.jpg"] = new("photo") { LastWriteTime = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc) },
        [$"/archive/{OtherEventPath}/Raw.DNG"] = new("other raw"),
    });

    private static Dictionary<string, string> Snapshot(MockFileSystem fs, string eventPath = EventPath) =>
        fs.Directory.GetFiles($"/archive/{eventPath}").ToDictionary(path => fs.Path.GetFileName(path)!, fs.File.ReadAllText);

    private static Task<HttpResponseMessage> Rename(HttpClient client, bool byDate, string? token = null,
        int startNumber = 1, string?[]? fileOrder = null, string path = EventPath) => byDate
        ? client.PostAsJsonAsync($"/api/events/rename-by-datetime?path={Uri.EscapeDataString(path)}", new { confirmationToken = token })
        : client.PostAsJsonAsync($"/api/events/rename?path={Uri.EscapeDataString(path)}", new { startNumber, fileOrder, confirmationToken = token });

    private static async Task<Preview> ReadPreview(HttpResponseMessage response)
    {
        using (response)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            var preview = await response.Content.ReadFromJsonAsync<Preview>();
            preview!.ConfirmationToken.Should().NotBeNullOrEmpty();
            return preview;
        }
    }

    private sealed record Preview(string[] FilesToDelete, string ConfirmationToken);
    private sealed record Error(string Message, RenameSummaryDto? Rename);

    private sealed class CollisionFileSystem : MockFileSystem
    {
        private readonly IFile _file;
        private readonly IDirectory _directory;
        private bool _failNextListing;

        public CollisionFileSystem()
        {
            _file = new CollisionFile(this);
            _directory = new FaultingDirectory(this);
        }

        public override IFile File => _file ?? base.File;
        public override IDirectory Directory => _directory ?? base.Directory;
        public bool ReloadFailed { get; private set; }

        private sealed class CollisionFile(CollisionFileSystem fs) : MockFile(fs)
        {
            public override void Move(string sourceFileName, string destFileName, bool overwrite)
            {
                if (sourceFileName == $"{DirectoryPath}/second.jpg")
                {
                    fs.AddFile(destFileName, "external write");
                    fs._failNextListing = true;
                }
                base.Move(sourceFileName, destFileName, overwrite);
            }
        }

        private sealed class FaultingDirectory(CollisionFileSystem fs) : MockDirectory(fs, "/")
        {
            public override string[] GetFiles(string path)
            {
                if (path == DirectoryPath && fs._failNextListing)
                {
                    fs._failNextListing = false;
                    fs.ReloadFailed = true;
                    throw new UnauthorizedAccessException("simulated reload failure");
                }
                return base.GetFiles(path);
            }
        }
    }
}
