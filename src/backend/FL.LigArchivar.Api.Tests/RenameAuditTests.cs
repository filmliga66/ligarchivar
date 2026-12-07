using System.Collections.Concurrent;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;
using FL.LigArchivar.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FL.LigArchivar.Api.Tests;

public class RenameAuditTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string DirectoryPath = $"/archive/{EventPath}";

    [Theory]
    [InlineData(false, "sequential", "A_2018-05-01_001")]
    [InlineData(true, "date", "2018-05-01_10-00-00")]
    public async Task RecordsEachChangedFileIncludingCompanionsAndConfirmedDeletion(
        bool byDate, string mode, string destination)
    {
        var fs = new MockFileSystem();
        var timestamp = new DateTime(2018, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        fs.AddFile($"{DirectoryPath}/Film.jpg", new MockFileData("jpeg") { LastWriteTime = timestamp });
        fs.AddFile($"{DirectoryPath}/film.dng", new MockFileData("companion") { LastWriteTime = timestamp });
        fs.AddFile($"{DirectoryPath}/Raw.dng", "confirmed deletion");
        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        using var previewResponse = await Rename(client, byDate);
        previewResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var preview = await previewResponse.Content.ReadFromJsonAsync<RenamePreviewDto>();
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();

        var started = DateTimeOffset.UtcNow;
        using var response = await Rename(client, byDate, token: preview!.ConfirmationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = (await response.Content.ReadFromJsonAsync<EventDetailDto>())!.Rename!;
        summary.OperationId.Should().NotBeNull();
        summary.Should().Be(new RenameSummaryDto(summary.OperationId, 2, 1, 0));

        var operations = (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations;
        operations.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            summary.OperationId,
            Account = "test-user",
            RenameMode = mode,
            EntryCount = 3L,
        });
        var entries = (await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{summary.OperationId}"))!;
        entries.Should().AllSatisfy(entry =>
        {
            entry.OperationId.Should().Be(summary.OperationId!.Value);
            entry.Account.Should().Be("test-user");
            entry.RenameMode.Should().Be(mode);
            entry.TimestampUtc.Offset.Should().Be(TimeSpan.Zero);
            entry.TimestampUtc.Should().BeOnOrAfter(started).And.BeOnOrBefore(DateTimeOffset.UtcNow);
        });
        entries.Select(entry => (entry.Action, entry.SourcePath, entry.DestinationPath)).Should().BeEquivalentTo(
            new (string, string, string?)[]
            {
                ("rename", $"{EventPath}/Film.jpg", $"{EventPath}/{destination}.jpg"),
                ("rename", $"{EventPath}/film.dng", $"{EventPath}/{destination}.dng"),
                ("delete", $"{EventPath}/Raw.dng", null),
            });

        using var unchanged = await Rename(client, byDate);
        unchanged.StatusCode.Should().Be(HttpStatusCode.OK);
        (await unchanged.Content.ReadFromJsonAsync<EventDetailDto>())!.Rename.Should()
            .Be(new RenameSummaryDto(null, 0, 0, 0));
        (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().HaveCount(1);
    }

    [Fact]
    public async Task UnwritableStoreBlocksChangesBeforeExecution()
    {
        var path = Path.GetTempFileName(); // An existing file cannot be used as the database directory.
        try
        {
            var fs = CreateFiles();
            await using var factory = new ArchiveApiFactory(fs, auditDirectory: path);
            using var client = await factory.CreateAuthenticatedClientAsync();
            using var response = await Rename(client);

            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var error = await response.Content.ReadFromJsonAsync<RenameError>();
            error!.Message.Should().Contain("keine Datei geändert");
            fs.AllFiles.Should().BeEquivalentTo(new[]
            {
                $"{DirectoryPath}/first.jpg", $"{DirectoryPath}/second.jpg", $"{DirectoryPath}/third.jpg",
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, "020", "021")]
    [InlineData(true, "021", "020")]
    public async Task AuditWriteFailureContinuesAndLogsTheSuccessfulFileChange(
        bool failFirstEntry, string firstSavedNumber, string missingNumber)
    {
        var directory = Directory.CreateTempSubdirectory("ligarchivar-audit-");
        try
        {
            var fs = CreateFiles();
            using var log = new AuditLogProvider();
            await using var factory = new ArchiveApiFactory(fs, auditDirectory: directory.FullName);
            await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
                logging.AddProvider(log)));
            using var client = host.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login",
                new { username = "test-user", password = "test-password" });
            login.EnsureSuccessStatusCode();

            // Create the database, then reject just one real entry (and let the probe and other writes succeed).
            using var first = await Rename(client, startNumber: 10);
            first.EnsureSuccessStatusCode();
            using (var connection = new SqliteConnection($"Data Source={directory.FullName}/rename-audit.sqlite;Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER reject_second_file BEFORE INSERT ON audit_entries
                    WHEN NEW.source_path LIKE '%/A_2018-05-01_011.jpg'
                    BEGIN
                        SELECT RAISE(FAIL, 'simulated audit write failure');
                    END;
                    """;
                command.ExecuteNonQuery();
            }

            using var response = await Rename(client, startNumber: 20,
                fileOrder: failFirstEntry
                    ? ["A_2018-05-01_011", "A_2018-05-01_010", "A_2018-05-01_012"]
                    : ["A_2018-05-01_010", "A_2018-05-01_011", "A_2018-05-01_012"]);
            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
            var error = (await response.Content.ReadFromJsonAsync<RenameError>())!;
            var operationId = error.Rename!.OperationId!.Value;
            error.Rename.Should().Be(new RenameSummaryDto(operationId, 3, 0, 1));
            error.Message.Should().Contain("3 Dateien umbenannt").And.Contain("Ein Protokolleintrag fehlt")
                .And.Contain(operationId.ToString());
            fs.AllFiles.Should().BeEquivalentTo(new[]
            {
                $"{DirectoryPath}/A_2018-05-01_020.jpg",
                $"{DirectoryPath}/A_2018-05-01_021.jpg",
                $"{DirectoryPath}/A_2018-05-01_022.jpg",
            });
            var entries = (await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{operationId}"))!;
            entries.Select(entry => entry.DestinationPath).Should().Equal(
                $"{EventPath}/A_2018-05-01_{firstSavedNumber}.jpg", $"{EventPath}/A_2018-05-01_022.jpg");
            var page = (await client.GetFromJsonAsync<AuditPageDto>("/api/audit?limit=1"))!;
            var listed = page.Operations.Should().ContainSingle().Which;
            listed.OperationId.Should().Be(operationId);
            listed.EntryCount.Should().Be(2);
            var fallback = log.Errors.Should().ContainSingle().Subject;
            fallback["OperationId"].Should().Be(operationId);
            fallback["TimestampUtc"].Should().BeOfType<DateTimeOffset>().Which.Offset.Should().Be(TimeSpan.Zero);
            fallback["Account"].Should().Be("test-user");
            fallback["RenameMode"].Should().Be("sequential");
            fallback["Action"].Should().Be("rename");
            fallback["SourcePath"].Should().Be($"{EventPath}/A_2018-05-01_011.jpg");
            fallback["DestinationPath"].Should().Be($"{EventPath}/A_2018-05-01_{missingNumber}.jpg");
            fallback["{OriginalFormat}"].Should().BeOfType<string>().Which.Should().Contain("successful");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task FolderRenameSucceedsAndLogsIfTheAuditEntryCannotBeWritten()
    {
        if (!OperatingSystem.IsLinux())
            return;
        const string destinationName = "A_2018-05-01_Wanderung";
        const string destinationPath = "Digitalfoto/2018/A-Albverein/" + destinationName;
        var root = Directory.CreateTempSubdirectory("ligarchivar-folder-audit-");
        try
        {
            var archive = Directory.CreateDirectory(Path.Combine(root.FullName, "archive"));
            Directory.CreateDirectory(Path.Combine(archive.FullName, EventPath));
            var audit = Path.Combine(root.FullName, "audit");
            using var log = new AuditLogProvider();
            await using var factory = new ArchiveApiFactory(new FileSystem(), new Dictionary<string, string?>
            {
                ["ARCHIVE_ROOT"] = archive.FullName,
                ["AUTH_USERNAME"] = "test-user",
                ["AUTH_PASSWORD"] = "test-password",
            }, audit);
            await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
                logging.AddProvider(log)));
            using var client = host.CreateClient();
            using var login = await client.PostAsJsonAsync("/api/auth/login",
                new { username = "test-user", password = "test-password" });
            login.EnsureSuccessStatusCode();
            host.Services.GetRequiredService<RenameAuditStore>().CheckWritable();
            using (var connection = new SqliteConnection($"Data Source={audit}/rename-audit.sqlite;Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER reject_folder BEFORE INSERT ON audit_entries WHEN NEW.rename_mode = 'folder'
                    BEGIN
                        SELECT RAISE(FAIL, 'simulated audit write failure');
                    END;
                    """;
                command.ExecuteNonQuery();
            }

            using var response = await client.PostAsJsonAsync($"/api/events/rename-folder?path={EventPath}",
                new RenameFolderRequestDto(destinationName));

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            Directory.Exists(Path.Combine(archive.FullName, destinationPath)).Should().BeTrue();
            Directory.Exists(Path.Combine(archive.FullName, EventPath)).Should().BeFalse();
            (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().BeEmpty();
            var fallback = log.Errors.Should().ContainSingle().Subject;
            fallback["Account"].Should().Be("test-user");
            fallback["SourcePath"].Should().Be(EventPath);
            fallback["DestinationPath"].Should().Be(destinationPath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InterruptionAfterMoveLeavesEarlierEntriesAndDoesNotInventTheLastEntry()
    {
        var fs = new InterruptedFileSystem();
        AddFiles(fs);
        await using var factory = new ArchiveApiFactory(fs);
        await using var production = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = production.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username = "test-user", password = "test-password" });
        login.EnsureSuccessStatusCode();

        // TestServer propagates an unhandled request exception to the in-process client.
        await Assert.ThrowsAsync<SimulatedInterruptionException>(async () =>
        {
            using var response = await Rename(client, fileOrder: ["first", "second", "third"]);
        });

        fs.File.Exists($"{DirectoryPath}/A_2018-05-01_002.jpg").Should().BeTrue();
        fs.File.Exists($"{DirectoryPath}/third.jpg").Should().BeTrue();
        var operation = (await client.GetFromJsonAsync<AuditPageDto>("/api/audit"))!.Operations.Should().ContainSingle().Which;
        var entries = await client.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{operation.OperationId}");
        entries.Should().ContainSingle().Which.SourcePath.Should().Be($"{EventPath}/first.jpg");
    }

    [Fact]
    public async Task HistorySurvivesFreshHostAndSupportsAuthenticatedPagingAndLookup()
    {
        var directory = Directory.CreateTempSubdirectory("ligarchivar-audit-");
        try
        {
            Guid firstId;
            Guid secondId;
            await using (var writer = new ArchiveApiFactory(CreateFiles(), auditDirectory: directory.FullName))
            {
                using var client = await writer.CreateAuthenticatedClientAsync();
                using var first = await Rename(client, startNumber: 10);
                first.EnsureSuccessStatusCode();
                firstId = (await first.Content.ReadFromJsonAsync<EventDetailDto>())!.Rename!.OperationId!.Value;
                using var second = await Rename(client, startNumber: 20);
                second.EnsureSuccessStatusCode();
                secondId = (await second.Content.ReadFromJsonAsync<EventDetailDto>())!.Rename!.OperationId!.Value;
            }

            await using var replacement = new ArchiveApiFactory(new MockFileSystem(), auditDirectory: directory.FullName);
            using var anonymous = replacement.CreateClient();
            using var anonymousList = await anonymous.GetAsync("/api/audit");
            using var anonymousDetails = await anonymous.GetAsync($"/api/audit/{firstId}");
            anonymousList.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            anonymousDetails.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var authenticated = await replacement.CreateAuthenticatedClientAsync();
            var page = (await authenticated.GetFromJsonAsync<AuditPageDto>("/api/audit?limit=1"))!;
            page.Operations.Should().ContainSingle().Which.OperationId.Should().Be(secondId);
            page.NextBefore.Should().NotBeNull();
            var older = (await authenticated.GetFromJsonAsync<AuditPageDto>($"/api/audit?limit=1&before={page.NextBefore}"))!;
            older.Operations.Should().ContainSingle().Which.OperationId.Should().Be(firstId);
            older.NextBefore.Should().BeNull();
            var entries = await authenticated.GetFromJsonAsync<AuditEntryDto[]>($"/api/audit/{firstId}");
            entries.Should().HaveCount(3);
            using var missing = await authenticated.GetAsync($"/api/audit/{Guid.NewGuid()}");
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Task<HttpResponseMessage> Rename(HttpClient client, bool byDate = false, int startNumber = 1,
        string? token = null, string[]? fileOrder = null) =>
        byDate
            ? client.PostAsJsonAsync($"/api/events/rename-by-datetime?path={Uri.EscapeDataString(EventPath)}",
                new RenameByDateTimeRequestDto(token))
            : client.PostAsJsonAsync($"/api/events/rename?path={Uri.EscapeDataString(EventPath)}",
                new RenameRequestDto(startNumber, fileOrder, token));

    private static MockFileSystem CreateFiles()
    {
        var fs = new MockFileSystem();
        AddFiles(fs);
        return fs;
    }

    private static void AddFiles(MockFileSystem fs)
    {
        fs.AddFile($"{DirectoryPath}/first.jpg", "first");
        fs.AddFile($"{DirectoryPath}/second.jpg", "second");
        fs.AddFile($"{DirectoryPath}/third.jpg", "third");
    }

    private sealed record RenameError(string Message, RenameSummaryDto? Rename);

    private sealed class InterruptedFileSystem : MockFileSystem
    {
        private readonly IFile _file;

        public InterruptedFileSystem() => _file = new InterruptedFile(this);

        public override IFile File => _file ?? base.File;

        private sealed class InterruptedFile(MockFileSystem fs) : MockFile(fs)
        {
            public override void Move(string sourceFileName, string destFileName, bool overwrite)
            {
                base.Move(sourceFileName, destFileName, overwrite);
                if (sourceFileName == $"{DirectoryPath}/second.jpg")
                    throw new SimulatedInterruptionException();
            }
        }
    }

    private sealed class SimulatedInterruptionException : Exception;

    private sealed class AuditLogProvider : ILoggerProvider
    {
        public ConcurrentQueue<Dictionary<string, object?>> Errors { get; } = new();

        public ILogger CreateLogger(string categoryName) => new AuditLogger(this, categoryName);

        public void Dispose() { }

        private sealed class AuditLogger(AuditLogProvider provider, string category) : ILogger
        {
            public bool IsEnabled(LogLevel logLevel) =>
                logLevel == LogLevel.Error && category.EndsWith(".ArchiveService", StringComparison.Ordinal);

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel) && state is IEnumerable<KeyValuePair<string, object?>> values)
                    provider.Errors.Enqueue(values.ToDictionary());
            }
        }
    }
}
