using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Net;
using System.Net.Http.Json;
using FL.LigArchivar.Api.Models;

namespace FL.LigArchivar.Api.Tests;

public class ContentProblemTests
{
    [Fact]
    public async Task GetTree_AggregatesContentProblemsSeparatelyFromInvalidFolderNames()
    {
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            // Clean event (with Thumbs.db + subfolder)
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-01_Sauber/A_2018-05-01_001.jpg"] = new("ok"),
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-01_Sauber/Thumbs.db"] = new("thumbs"),
            // Event with 3 content problems (invalid name + orphaned DNG + unassigned XMP)
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-02_Probleme/A_2018-05-02_001.jpg"] = new("ok"),
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-02_Probleme/falsch.jpg"] = new("invalid"),
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-02_Probleme/A_2018-05-02_002.dng"] = new("dng"),
            ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-02_Probleme/A_2018-05-02_999.jpg.xmp"] = new("xmp"),
            // Another club with 1 affected event folder containing 2 problem entries
            ["/archive/Digitalfoto/2018/M-Musikverein/M_2018-06-01_Konzert/bad1.jpg"] = new("b1"),
            ["/archive/Digitalfoto/2018/M-Musikverein/M_2018-06-01_Konzert/bad2.jpg"] = new("b2"),
        }, "/archive");
        fs.AddDirectory("/archive/Digitalfoto/2018/A-Albverein/A_2018-05-01_Sauber/Unterordner");
        // Empty invalid folder name: IsValid = false, but ContentProblemCount = 0
        fs.AddDirectory("/archive/Digitalfoto/2018/A-Albverein/Ordner ohne Datum");
        // Empty valid folder
        fs.AddDirectory("/archive/Digitalfoto/2018/A-Albverein/A_2018-05-03_Leer");
        // Clean year with only invalid folder name
        fs.AddDirectory("/archive/Digitalfoto/2019/A-Albverein/Nur Falscher Ordnername");

        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var tree = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree"))!;
        var digitalfoto = tree.Should().ContainSingle(n => n.Name == "Digitalfoto").Subject;
        digitalfoto.IsValid.Should().BeFalse();
        digitalfoto.ContentCheckStatus.Should().Be("checked");
        digitalfoto.ContentProblemCount.Should().Be(2);
        digitalfoto.UncheckedEventCount.Should().Be(0);

        var year2018 = digitalfoto.Children!.Single(n => n.Name == "2018");
        year2018.IsValid.Should().BeFalse();
        year2018.ContentProblemCount.Should().Be(2);

        var year2019 = digitalfoto.Children!.Single(n => n.Name == "2019");
        year2019.IsValid.Should().BeFalse();
        year2019.ContentProblemCount.Should().Be(0);

        var albverein = year2018.Children!.Single(n => n.Name == "A-Albverein");
        albverein.IsValid.Should().BeFalse();
        albverein.ContentProblemCount.Should().Be(1);

        var cleanEvent = albverein.Children!.Single(n => n.Name == "A_2018-05-01_Sauber");
        cleanEvent.IsValid.Should().BeTrue();
        cleanEvent.ContentProblemCount.Should().Be(0);

        var problemEvent = albverein.Children!.Single(n => n.Name == "A_2018-05-02_Probleme");
        problemEvent.IsValid.Should().BeTrue();
        problemEvent.ContentProblemCount.Should().Be(3);

        var invalidFolderOnly = albverein.Children!.Single(n => n.Name == "Ordner ohne Datum");
        invalidFolderOnly.IsValid.Should().BeFalse();
        invalidFolderOnly.ContentProblemCount.Should().Be(0);

        var musikverein = year2018.Children!.Single(n => n.Name == "M-Musikverein");
        musikverein.IsValid.Should().BeTrue();
        musikverein.ContentProblemCount.Should().Be(1);
        musikverein.Children!.Single().ContentProblemCount.Should().Be(2);
    }

    [Fact]
    public async Task GetTree_StructureSkipsFileListingAndClubCheckStaysInItsBranch()
    {
        const string clubPath = "Digitalfoto/2018/A-Albverein";
        const string unreadableEvent = "/archive/Digitalfoto/2018/M-Musikverein/M_2018-05-01_Unlesbar";
        var listedDirectories = new List<string>();
        var fs = new FailingEventReadFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archive/{clubPath}/A_2018-05-01_Probleme/falsch.jpg"] = new("bad"),
            [$"{unreadableEvent}/M_2018-05-01_001.jpg"] = new("locked"),
        }, unreadableEvent, () => new IOException("Unreadable event."), listedDirectories.Add);
        fs.AddDirectory($"/archive/{clubPath}/Ungültig");

        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var structure = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree?includeContent=false"))!;
        var asset = structure.Should().ContainSingle().Subject;
        asset.IsValid.Should().BeFalse();
        asset.ContentCheckStatus.Should().Be("pending");
        asset.ContentProblemCount.Should().Be(0);
        asset.UncheckedEventCount.Should().Be(0);
        var club = asset.Children!.Single().Children!.Single(node => node.Path == clubPath);
        var events = club.Children!.Where(node => node.NodeType == "event");
        events.Should().NotBeEmpty().And.OnlyContain(node => node.ContentCheckStatus == "pending");
        listedDirectories.Should().BeEmpty();

        var checkedClub = (await client.GetFromJsonAsync<TreeNodeDto[]>(
            $"/api/archive/tree?path={Uri.EscapeDataString(clubPath)}"))!;
        checkedClub.Should().ContainSingle(node => node.ContentProblemCount == 1)
            .Which.ContentCheckStatus.Should().Be("checked");
        listedDirectories.Should().OnlyContain(path => path.StartsWith($"/archive/{clubPath}/", StringComparison.Ordinal));
        var clubReads = listedDirectories.Count;
        clubReads.Should().BeGreaterThan(0);
        listedDirectories.Clear();

        var checkedArchive = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree"))!;
        checkedArchive.Single().UncheckedEventCount.Should().Be(1);
        listedDirectories.Should().HaveCount(clubReads + 1).And.Contain(unreadableEvent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetTree_MarksUnreadableEventAsUncheckedAndAggregatesUpwards(bool unauthorized)
    {
        var fs = new FailingEventReadFileSystem(
            new Dictionary<string, MockFileData>
            {
                ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-01_Unlesbar/A_2018-05-01_001.jpg"] = new("locked"),
                ["/archive/Digitalfoto/2018/A-Albverein/A_2018-05-02_Problem/bad.jpg"] = new("bad"),
            },
            "/archive/Digitalfoto/2018/A-Albverein/A_2018-05-01_Unlesbar",
            () => unauthorized ? new UnauthorizedAccessException("Denied") : new IOException("I/O error"));

        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var tree = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree"))!;
        var digitalfoto = tree.Should().ContainSingle().Subject;
        digitalfoto.ContentCheckStatus.Should().Be("unchecked");
        digitalfoto.UncheckedEventCount.Should().Be(1);
        digitalfoto.ContentProblemCount.Should().Be(1);

        var year = digitalfoto.Children!.Single();
        year.ContentCheckStatus.Should().Be("unchecked");
        year.UncheckedEventCount.Should().Be(1);
        year.ContentProblemCount.Should().Be(1);

        var club = year.Children!.Single();
        club.ContentCheckStatus.Should().Be("unchecked");
        club.UncheckedEventCount.Should().Be(1);
        club.ContentProblemCount.Should().Be(1);

        var unreadable = club.Children!.Single(n => n.Name == "A_2018-05-01_Unlesbar");
        unreadable.ContentCheckStatus.Should().Be("unchecked");
        unreadable.UncheckedEventCount.Should().Be(1);
        unreadable.ContentProblemCount.Should().Be(0);

        var checkedProblem = club.Children!.Single(n => n.Name == "A_2018-05-02_Problem");
        checkedProblem.ContentCheckStatus.Should().Be("checked");
        checkedProblem.UncheckedEventCount.Should().Be(0);
        checkedProblem.ContentProblemCount.Should().Be(1);
    }

    [Fact]
    public async Task GetEvent_ReturnsProblemSummaryAndProblemReasons_AndUpdatesAfterRename()
    {
        const string eventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archive/{eventPath}/A_2018-05-01_001.jpg"] = new("valid"),
            [$"/archive/{eventPath}/photo.jpg"] = new("invalid"),
            [$"/archive/{eventPath}/orphan.dng"] = new("orphan"),
            [$"/archive/{eventPath}/Thumbs.db"] = new("thumbs"),
        }, "/archive");

        await using var factory = new ArchiveApiFactory(fs);
        using var client = await factory.CreateAuthenticatedClientAsync();

        var initialTree = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree"))!;
        initialTree.Single().ContentProblemCount.Should().Be(1);

        var detail = (await client.GetFromJsonAsync<EventDetailDto>($"/api/events?path={Uri.EscapeDataString(eventPath)}"))!;
        detail.ProblemSummary.Should().Be(new EventProblemSummaryDto(
            TotalGroups: 3,
            ProblemEntryCount: 2,
            InvalidNameCount: 2,
            OrphanedDngCount: 1,
            UnassignedXmpCount: 0));
        detail.Files.Single(f => f.Name == "A_2018-05-01_001").ProblemReasons.Should().BeEmpty();
        detail.Files.Single(f => f.Name == "photo").ProblemReasons.Should().Equal("Ungültiges Namensschema");
        detail.Files.Single(f => f.Name == "orphan").ProblemReasons.Should().Equal(
            "Ungültiges Namensschema",
            "Verwaiste DNG-Datei");

        using var previewResponse = await client.PostAsJsonAsync(
            $"/api/events/rename?path={Uri.EscapeDataString(eventPath)}",
            new RenameRequestDto(1));
        previewResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var preview = (await previewResponse.Content.ReadFromJsonAsync<RenamePreviewDto>())!;

        using var confirmResponse = await client.PostAsJsonAsync(
            $"/api/events/rename?path={Uri.EscapeDataString(eventPath)}",
            new RenameRequestDto(1, ConfirmationToken: preview.ConfirmationToken));
        confirmResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var updatedDetail = (await confirmResponse.Content.ReadFromJsonAsync<EventDetailDto>())!;
        updatedDetail.ProblemSummary.Should().Be(new EventProblemSummaryDto(2, 0, 0, 0, 0));
        updatedDetail.Files.Should().OnlyContain(f => f.ProblemReasons != null && f.ProblemReasons.Length == 0);

        var updatedTree = (await client.GetFromJsonAsync<TreeNodeDto[]>("/api/archive/tree"))!;
        updatedTree.Single().ContentProblemCount.Should().Be(0);
    }

    private sealed class FailingEventReadFileSystem : MockFileSystem
    {
        private readonly IDirectoryInfoFactory _directoryInfoFactory;

        public FailingEventReadFileSystem(
            Dictionary<string, MockFileData> files,
            string failingDirectory,
            Func<Exception> createException,
            Action<string>? onGetFiles = null)
            : base(files, "/archive")
        {
            _directoryInfoFactory = new FailingDirectoryInfoFactory(
                this, base.DirectoryInfo, failingDirectory, createException, onGetFiles);
        }

        public override IDirectoryInfoFactory DirectoryInfo => _directoryInfoFactory;

        private sealed class FailingDirectoryInfoFactory(
            IFileSystem fileSystem,
            IDirectoryInfoFactory inner,
            string failingDirectory,
            Func<Exception> createException,
            Action<string>? onGetFiles) : IDirectoryInfoFactory
        {
            public IFileSystem FileSystem => fileSystem;

            public IDirectoryInfo New(string path) =>
                Wrap(inner.New(path));

            public IDirectoryInfo? Wrap(DirectoryInfo? directoryInfo) =>
                directoryInfo is null ? null : Wrap(inner.Wrap(directoryInfo)!);

            private IDirectoryInfo Wrap(IDirectoryInfo info) =>
                new FailingDirectoryInfo(info, failingDirectory, createException, onGetFiles);
        }

        private sealed class FailingDirectoryInfo(
            IDirectoryInfo inner,
            string failingDirectory,
            Func<Exception> createException,
            Action<string>? onGetFiles) : IDirectoryInfo
        {
            public IFileSystem FileSystem => inner.FileSystem;
            public FileAttributes Attributes { get => inner.Attributes; set => inner.Attributes = value; }
            public DateTime CreationTime { get => inner.CreationTime; set => inner.CreationTime = value; }
            public DateTime CreationTimeUtc { get => inner.CreationTimeUtc; set => inner.CreationTimeUtc = value; }
            public bool Exists => inner.Exists;
            public string Extension => inner.Extension;
            public string FullName => inner.FullName;
            public DateTime LastAccessTime { get => inner.LastAccessTime; set => inner.LastAccessTime = value; }
            public DateTime LastAccessTimeUtc { get => inner.LastAccessTimeUtc; set => inner.LastAccessTimeUtc = value; }
            public DateTime LastWriteTime { get => inner.LastWriteTime; set => inner.LastWriteTime = value; }
            public DateTime LastWriteTimeUtc { get => inner.LastWriteTimeUtc; set => inner.LastWriteTimeUtc = value; }
            public string? LinkTarget => inner.LinkTarget;
            public string Name => inner.Name;
            public IDirectoryInfo? Parent => inner.Parent;
            public IDirectoryInfo Root => inner.Root;
            [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1416:Validate platform compatibility")]
            public UnixFileMode UnixFileMode { get => inner.UnixFileMode; set => inner.UnixFileMode = value; }

            public void Create() => inner.Create();
            public IDirectoryInfo CreateSubdirectory(string path) => inner.CreateSubdirectory(path);
            public void Delete() => inner.Delete();
            public void Delete(bool recursive) => inner.Delete(recursive);
            public IEnumerable<IDirectoryInfo> EnumerateDirectories() => WrapDirs(inner.EnumerateDirectories());
            public IEnumerable<IDirectoryInfo> EnumerateDirectories(string searchPattern) => WrapDirs(inner.EnumerateDirectories(searchPattern));
            public IEnumerable<IDirectoryInfo> EnumerateDirectories(string searchPattern, SearchOption searchOption) => WrapDirs(inner.EnumerateDirectories(searchPattern, searchOption));
            public IEnumerable<IDirectoryInfo> EnumerateDirectories(string searchPattern, EnumerationOptions enumerationOptions) => WrapDirs(inner.EnumerateDirectories(searchPattern, enumerationOptions));
            public IEnumerable<IFileInfo> EnumerateFiles() => inner.EnumerateFiles();
            public IEnumerable<IFileInfo> EnumerateFiles(string searchPattern) => inner.EnumerateFiles(searchPattern);
            public IEnumerable<IFileInfo> EnumerateFiles(string searchPattern, SearchOption searchOption) => inner.EnumerateFiles(searchPattern, searchOption);
            public IEnumerable<IFileInfo> EnumerateFiles(string searchPattern, EnumerationOptions enumerationOptions) => inner.EnumerateFiles(searchPattern, enumerationOptions);
            public IEnumerable<IFileSystemInfo> EnumerateFileSystemInfos() => inner.EnumerateFileSystemInfos();
            public IEnumerable<IFileSystemInfo> EnumerateFileSystemInfos(string searchPattern) => inner.EnumerateFileSystemInfos(searchPattern);
            public IEnumerable<IFileSystemInfo> EnumerateFileSystemInfos(string searchPattern, SearchOption searchOption) => inner.EnumerateFileSystemInfos(searchPattern, searchOption);
            public IEnumerable<IFileSystemInfo> EnumerateFileSystemInfos(string searchPattern, EnumerationOptions enumerationOptions) => inner.EnumerateFileSystemInfos(searchPattern, enumerationOptions);
            public IDirectoryInfo[] GetDirectories() => WrapDirs(inner.GetDirectories()).ToArray();
            public IDirectoryInfo[] GetDirectories(string searchPattern) => WrapDirs(inner.GetDirectories(searchPattern)).ToArray();
            public IDirectoryInfo[] GetDirectories(string searchPattern, SearchOption searchOption) => WrapDirs(inner.GetDirectories(searchPattern, searchOption)).ToArray();
            public IDirectoryInfo[] GetDirectories(string searchPattern, EnumerationOptions enumerationOptions) => WrapDirs(inner.GetDirectories(searchPattern, enumerationOptions)).ToArray();

            public IFileInfo[] GetFiles()
            {
                onGetFiles?.Invoke(inner.FullName);
                if (string.Equals(inner.FullName, failingDirectory, StringComparison.Ordinal))
                    throw createException();
                return inner.GetFiles();
            }

            public IFileInfo[] GetFiles(string searchPattern) => inner.GetFiles(searchPattern);
            public IFileInfo[] GetFiles(string searchPattern, SearchOption searchOption) => inner.GetFiles(searchPattern, searchOption);
            public IFileInfo[] GetFiles(string searchPattern, EnumerationOptions enumerationOptions) => inner.GetFiles(searchPattern, enumerationOptions);
            public IFileSystemInfo[] GetFileSystemInfos() => inner.GetFileSystemInfos();
            public IFileSystemInfo[] GetFileSystemInfos(string searchPattern) => inner.GetFileSystemInfos(searchPattern);
            public IFileSystemInfo[] GetFileSystemInfos(string searchPattern, SearchOption searchOption) => inner.GetFileSystemInfos(searchPattern, searchOption);
            public IFileSystemInfo[] GetFileSystemInfos(string searchPattern, EnumerationOptions enumerationOptions) => inner.GetFileSystemInfos(searchPattern, enumerationOptions);
            public void CreateAsSymbolicLink(string pathToTarget) => inner.CreateAsSymbolicLink(pathToTarget);
            public void MoveTo(string destDirName) => inner.MoveTo(destDirName);
            public void Refresh() => inner.Refresh();
            public IFileSystemInfo? ResolveLinkTarget(bool returnFinalTarget) => inner.ResolveLinkTarget(returnFinalTarget);

            private IEnumerable<IDirectoryInfo> WrapDirs(IEnumerable<IDirectoryInfo> dirs) =>
                dirs.Select(dir => new FailingDirectoryInfo(dir, failingDirectory, createException, onGetFiles));
        }
    }
}
