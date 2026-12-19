using System.IO.Abstractions;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FL.LigArchivar.Api.Tests;

public sealed class FolderRenameTests : IDisposable
{
    private const string Club = "Digitalfoto/2024/G-Gemeinde";
    private const string OldName = "G_2024-09_05-Bundeswehr Gelöbnis";
    private const string NewName = "G_2024-09-05_Bundeswehr_Geloebnis";
    private const string OldPath = $"{Club}/{OldName}";
    private const string NewPath = $"{Club}/{NewName}";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ligarchivar-folder-rename-");

    [Theory]
    [InlineData(NewName)]
    [InlineData("G_2024-09-05_1.Mai_Wanderung")]
    public async Task RenamesInvalidFolderAndRefreshesItsStatusWithoutChangingFiles(string newName)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var newPath = $"{Club}/{newName}";
        var source = CreateEvent(OldPath);
        const string fileName = "G_2024-09-06_001.JPG";
        File.WriteAllText(Path.Combine(source, fileName), "picture");
        File.WriteAllText(Path.Combine(source, "notes.txt"), "notes");
        await using var factory = CreateFactory();
        using var anonymous = factory.CreateClient();
        using var unauthorized = await Rename(anonymous, OldPath, newName);
        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var client = await factory.CreateAuthenticatedClientAsync();
        (await GetClubTree(client)).Should().ContainSingle().Which.IsValid.Should().BeFalse();

        using var response = await Rename(client, OldPath, newName);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<FolderResult>())!.Path.Should().Be(newPath);
        Directory.Exists(source).Should().BeFalse();
        var destination = Path.Combine(_root.FullName, newPath);
        Directory.GetFiles(destination).Select(Path.GetFileName).Should().BeEquivalentTo(fileName, "notes.txt");
        File.ReadAllText(Path.Combine(destination, fileName)).Should().Be("picture");
        File.ReadAllText(Path.Combine(destination, "notes.txt")).Should().Be("notes");
        using var oldEvent = await client.GetAsync($"/api/events?path={Uri.EscapeDataString(OldPath)}");
        oldEvent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetClubTree(client)).Should().ContainSingle().Which.Should().Be(new TreeNodeDto(
            newName, newPath, true, "event", null, "checked", 2, 0));
        var detail = (await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={newPath}"))!;
        detail.Name.Should().Be(newName);
        detail.Files.Should().Contain(file => file.Name == Path.GetFileNameWithoutExtension(fileName) && !file.IsValid);

        var operation = (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().ContainSingle().Which;
        operation.RenameMode.Should().Be("folder");
        var entry = (await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{operation.OperationId}"))!
            .Should().ContainSingle().Which;
        entry.Account.Should().Be("test-user");
        entry.SourcePath.Should().Be(OldPath);
        entry.DestinationPath.Should().Be(newPath);
    }

    [Theory]
    [InlineData("G_2024-02-30_Bundeswehr")]
    [InlineData("G_2023-09-05_Bundeswehr")]
    [InlineData("A_2024-09-05_Bundeswehr")]
    [InlineData("G_2024-09-05_Fest/Teil")]
    [InlineData("G_2024-09-05_Fest\n")]
    [InlineData(null)]
    public async Task RejectsInvalidTargetWithoutChangingTheFolder(string? newName)
    {
        var source = CreateEvent(OldPath);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await Rename(client, OldPath, newName);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<ErrorResult>())!.Message.Should().Contain("ungültig");
        Directory.Exists(source).Should().BeTrue();
        (await GetClubTree(client)).Should().ContainSingle().Which.Path.Should().Be(OldPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsAnOccupiedTargetWithoutChangingEitherEntry(bool targetIsDirectory)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = CreateEvent(OldPath);
        var destination = Path.Combine(_root.FullName, NewPath);
        if (targetIsDirectory)
            Directory.CreateDirectory(destination);
        else
            File.WriteAllText(destination, "occupied");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        using var response = await Rename(client, OldPath, NewName);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<ErrorResult>())!.Message.Should().Contain("belegt");
        Directory.Exists(source).Should().BeTrue();
        if (targetIsDirectory)
            Directory.Exists(destination).Should().BeTrue();
        else
            File.ReadAllText(destination).Should().Be("occupied");
    }

    [Theory]
    [InlineData(OldPath, "completed")]
    [InlineData(NewPath, "completed")]
    [InlineData(OldPath, "interrupted")]
    public async Task BlocksRunningJobsAtEitherPathAndLeavesResolvedHistoryAtItsRecordedPath(string jobPath, string state)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = CreateEvent(OldPath);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        var store = factory.Services.GetRequiredService<RawConversionStore>();
        store.Initialize();
        var result = state == "interrupted"
            ? new RawConversionFileDto("source.CR2", "source.dng", "interrupted", "retained")
            : new RawConversionFileDto("source.CR2", "source.dng", "created", "removed");
        var job = new RawConversionJobDto(Guid.NewGuid(), jobPath, "test", "running", [result]);
        store.Start(job, "test-user");

        using var blocked = await Rename(client, OldPath, NewName);
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.Content.ReadFromJsonAsync<ErrorResult>())!.Message.Should().Contain("ungeklärter RAW-Auftrag");
        Directory.Exists(source).Should().BeTrue();
        Directory.Exists(Path.Combine(_root.FullName, NewPath)).Should().BeFalse();

        store.Finish(job.Id, state, null);
        using var renamed = await Rename(client, OldPath, NewName);
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);
        store.Get(jobPath, "test-user", job.Id)!.EventPath.Should().Be(jobPath);
        store.Get(jobPath == OldPath ? NewPath : OldPath, "test-user", job.Id).Should().BeNull();
    }

    [Theory]
    [InlineData(OldPath)]
    [InlineData(NewPath)]
    public async Task AnOriginalThatCouldNotBeReconciledOnRestartBlocksRenameAtEitherPath(string jobPath)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var auditDirectory = Path.Combine(_root.FullName, "audit");
        var job = new RawConversionJobDto(Guid.NewGuid(), jobPath, "test", "running",
            [new("source.CR2", "source.dng", "verified", "removing")]);
        await using (var initial = CreateFactory(auditDirectory))
        {
            var store = initial.Services.GetRequiredService<RawConversionStore>();
            store.Initialize();
            store.Start(job, "test-user");
        }

        // The archive path is missing during startup, so the persisted job ends without proving what happened to the RAW.
        await using var restarted = CreateFactory(auditDirectory);
        using var client = await restarted.CreateAuthenticatedClientAsync();
        var recovered = await client.GetFromJsonAsync<RawConversionJobDto>(
            $"/api/events/raw?path={Uri.EscapeDataString(jobPath)}&id={job.Id}");
        recovered!.State.Should().Be("interrupted");
        recovered.Files.Should().ContainSingle().Which.SourceStatus.Should().Be("unknown");
        var source = CreateEvent(OldPath);

        using var response = await Rename(client, OldPath, NewName);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<ErrorResult>())!.Message.Should().Contain("ungeklärter RAW-Auftrag");
        Directory.Exists(source).Should().BeTrue();
        Directory.Exists(Path.Combine(_root.FullName, NewPath)).Should().BeFalse();
    }

    [Fact]
    public async Task ResolvedSkipsWithUnknownOriginalDoNotBlockAFolderRename()
    {
        if (!OperatingSystem.IsLinux())
            return;
        CreateEvent(OldPath);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        var store = factory.Services.GetRequiredService<RawConversionStore>();
        store.Initialize();
        var job = new RawConversionJobDto(Guid.NewGuid(), OldPath, "test", "completed",
            [new("source.CR2", "source.dng", "skipped", "unknown", "Keine reguläre Datei")]);
        store.Start(job, "test-user");

        using var response = await Rename(client, OldPath, NewName);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        store.Get(OldPath, "test-user", job.Id)!.EventPath.Should().Be(OldPath);
    }

    [Theory]
    [InlineData(OldPath, "completed")]
    [InlineData(NewPath, "completed")]
    [InlineData(OldPath, "cancelled")]
    [InlineData(NewPath, "cancelled")]
    public async Task UncertainDngPublicationInFinishedJobBlocksRenameAtEitherPath(string jobPath, string state)
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = CreateEvent(OldPath);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        var store = factory.Services.GetRequiredService<RawConversionStore>();
        store.Initialize();
        // This is the persisted result when publication moved the verified DNG but could not sync the directory.
        var job = new RawConversionJobDto(Guid.NewGuid(), jobPath, "test", state,
            [new("source.CR2", "source.dng", "interrupted", "retained",
                "Das Verzeichnis konnte nicht dauerhaft gespeichert werden.", VerifiedSha256: new string('A', 64))]);
        store.Start(job, "test-user");

        using var response = await Rename(client, OldPath, NewName);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<ErrorResult>())!.Message.Should().Contain("ungeklärter RAW-Auftrag");
        Directory.Exists(source).Should().BeTrue();
        Directory.Exists(Path.Combine(_root.FullName, NewPath)).Should().BeFalse();
    }

    [Fact]
    public async Task AStagedRawOriginalBlocksRenameEvenWithoutAJobRecord()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var source = CreateEvent(OldPath);
        var workspace = Path.Combine(source, $".ligarchivar-raw-{Guid.NewGuid():N}-0");
        Directory.CreateDirectory(workspace, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var original = Path.Combine(workspace, "original.raw");
        File.WriteAllText(original, "original");
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var response = await Rename(client, OldPath, NewName);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        File.ReadAllText(original).Should().Be("original");
        Directory.Exists(Path.Combine(_root.FullName, NewPath)).Should().BeFalse();
    }

    [Fact]
    public async Task ManuallyCorrectsAFormallyValidTypo()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var typoPath = $"{Club}/G_2024-09-05_Bundeswerh_Geloebnis";
        CreateEvent(typoPath);
        await using var factory = CreateFactory();
        using var client = await factory.CreateAuthenticatedClientAsync();
        (await GetClubTree(client)).Should().ContainSingle().Which.IsValid.Should().BeTrue();

        using var response = await Rename(client, typoPath, NewName);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await GetClubTree(client)).Should().ContainSingle().Which.Path.Should().Be(NewPath);
    }

    private string CreateEvent(string path) => Directory.CreateDirectory(Path.Combine(_root.FullName, path)).FullName;

    private ArchiveApiFactory CreateFactory(string? auditDirectory = null) => new(new FileSystem(), new Dictionary<string, string?>
    {
        ["ARCHIVE_ROOT"] = _root.FullName,
        ["AUTH_USERNAME"] = "test-user",
        ["AUTH_PASSWORD"] = "test-password",
    }, auditDirectory);

    private static Task<HttpResponseMessage> Rename(HttpClient client, string path, string? newName) =>
        client.PostAsJsonAsync($"/api/events/rename-folder?path={Uri.EscapeDataString(path)}",
            new RenameFolderRequestDto(newName));

    private static async Task<TreeNodeDto[]> GetClubTree(HttpClient client) =>
        (await client.GetFromJsonAsync<TreeNodeDto[]>($"/api/archive/tree?path={Club}"))!;

    private sealed record ErrorResult(string Message);
    private sealed record FolderResult(string Path);

    public void Dispose() => _root.Delete(recursive: true);
}
