using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public class ContentDiagnosticsTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string EventFolder = "/archiv/" + EventPath;

    [Theory]
    [InlineData("A_2018-05-01_001.jpg", true, new string[0])]
    [InlineData("A_2018-05-01_Maiwanderung.TXT", true, new string[0])]
    [InlineData("A_2018-05-01_Maiwanderung.md", true, new string[0])]
    [InlineData("photo.jpg", false, new[] { "Ungültiges Namensschema" })]
    [InlineData("A_2018-05-01_1000.jpg", false, new[] { "Ungültiges Namensschema" })]
    [InlineData("A_2018-05-01_Andere.txt", false, new[] { "Ungültiges Namensschema" })]
    [InlineData("M_2018-05-01_001.jpg", false, new[] { "Verein/Datum passt nicht zum Eventordner" })]
    [InlineData("A_2018-05-02_001.jpg", false, new[] { "Verein/Datum passt nicht zum Eventordner" })]
    [InlineData("A_2018-13-01_001.jpg", false, new[] { "Verein/Datum passt nicht zum Eventordner", "Ungültiges Kalenderdatum" })]
    [InlineData("A_2018-02-29_001.jpg", false, new[] { "Verein/Datum passt nicht zum Eventordner", "Ungültiges Kalenderdatum" })]
    public void IsValidFileName_ReportsRuleBasedReasons(string fileName, bool expectedValid, string[] expectedReasons)
    {
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"{EventFolder}/{fileName}"] = new("data"),
        });
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = (EventDirectory)root!.GetChild(EventPath)!;
        var dataFile = new DataFile(fs.FileInfo.New($"{EventFolder}/{fileName}"));

        var isValid = DataFiles.IsValidFileName(dataFile, eventDir, out var reasons);

        isValid.Should().Be(expectedValid);
        reasons.Should().Equal(expectedReasons);
    }

    [Fact]
    public void IsValidFileName_ReportsInvalidCalendarDateWithoutPrefixMismatchWhenMatchingEventDate()
    {
        const string invalidLeapEvent = "Digitalfoto/2018/A-Albverein/A_2018-02-29_Schaltjahr";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archiv/{invalidLeapEvent}/A_2018-02-29_001.jpg"] = new("data"),
        });
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = (EventDirectory)root!.GetChild(invalidLeapEvent)!;
        var dataFile = new DataFile(fs.FileInfo.New($"/archiv/{invalidLeapEvent}/A_2018-02-29_001.jpg"));

        var isValid = DataFiles.IsValidFileName(dataFile, eventDir, out var reasons);

        isValid.Should().BeFalse();
        reasons.Should().Equal("Ungültiges Kalenderdatum");
    }

    [Fact]
    public void IsValidFileName_ReportsPrefixMismatchWhenEventFolderHasNoPrefix()
    {
        const string invalidEvent = "Digitalfoto/2018/A-Albverein/Ordner ohne Datum";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archiv/{invalidEvent}/A_2018-05-01_001.jpg"] = new("data"),
        });
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = (EventDirectory)root!.GetChild(invalidEvent)!;
        var dataFile = new DataFile(fs.FileInfo.New($"/archiv/{invalidEvent}/A_2018-05-01_001.jpg"));

        var isValid = DataFiles.IsValidFileName(dataFile, eventDir, out var reasons);

        isValid.Should().BeFalse();
        reasons.Should().Equal("Verein/Datum passt nicht zum Eventordner");
    }

    [Fact]
    public void DataFiles_ProblemReasons_IncludeInvalidAssignedSidecarAndDeduplicateSharedFileErrors()
    {
        var eventDir = LoadEvent(
            "A_2018-05-01_001.jpg",
            "a_2018-05-01_001.jpg.xmp",
            "A_2018-05-01_003.wav",
            "a_2018-05-01_003_-6DB.mp3",
            "foo.jpg",
            "foo.dng");

        var photo = eventDir.Children.Single(g => g.Name == "A_2018-05-01_001");
        photo.IsValid.Should().BeFalse();
        photo.ProblemReasons.Should().Equal(
            "Zugeordnete XMP-Datei mit ungültigem Namen: a_2018-05-01_001.jpg.xmp (Ungültiges Namensschema)");

        var audio = eventDir.Children.Single(g => g.Name == "A_2018-05-01_003");
        audio.IsValid.Should().BeFalse();
        audio.ProblemReasons.Should().Equal("Ungültiges Namensschema (a_2018-05-01_003_-6DB.mp3)");

        var foo = eventDir.Children.Single(g => g.Name == "foo");
        foo.IsValid.Should().BeFalse();
        foo.IsDngDeletionCandidate.Should().BeFalse();
        foo.ProblemReasons.Should().Equal("Ungültiges Namensschema");
    }

    [Fact]
    public void GetContentSummary_CountsMultipleFindingsOnSingleGroupOnceInProblemEntryCount()
    {
        var eventDir = LoadEvent(
            "A_2018-05-01_001.jpg",
            "orphan.dng",
            "A_2018-05-01_002.dng",
            "A_2018-05-01_003.dng",
            "A_2018-05-01_003.dng.xmp",
            "A_2018-05-01_999.jpg.xmp",
            "missing.xmp",
            "Thumbs.db");

        var orphan = eventDir.Children.Single(g => g.Name == "orphan");
        orphan.ProblemReasons.Should().Equal("Ungültiges Namensschema", "Verwaiste DNG-Datei");

        var pairedDng = eventDir.Children.Single(g => g.Name == "A_2018-05-01_003");
        pairedDng.IsDngDeletionCandidate.Should().BeFalse();
        pairedDng.ProblemReasons.Should().BeEmpty();

        var validUnassigned = eventDir.UnassignedSidecars.Single(s => s.File.NameWithExtension == "A_2018-05-01_999.jpg.xmp");
        validUnassigned.ProblemReasons.Should().Equal("Nicht zugeordnet: Kein passendes Medium");

        var invalidUnassigned = eventDir.UnassignedSidecars.Single(s => s.File.NameWithExtension == "missing.xmp");
        invalidUnassigned.ProblemReasons.Should().Equal(
            "Nicht zugeordnet: Kein passendes Medium",
            "Ungültiges Namensschema");

        var summary = eventDir.GetContentSummary();
        summary.Should().Be(new EventContentSummary(
            TotalGroups: 4,
            ProblemEntryCount: 4,
            InvalidNameCount: 2,
            OrphanedDngCount: 2,
            UnassignedXmpCount: 2));
        summary.HasProblems.Should().BeTrue();
    }

    [Fact]
    public void GetContentSummary_TreatsEmptyFoldersThumbsDbOnlyAndSubdirectoriesAsProblemFree()
    {
        var fs = new MockFileSystem();
        fs.AddDirectory("/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Leer");
        fs.AddFile("/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-02_NurThumbs/Thumbs.db", new("thumbs"));
        fs.AddDirectory("/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-03_Unterordner/Subfolder");
        fs.AddFile("/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-03_Unterordner/Subfolder/ignored.jpg", new("sub"));

        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();

        foreach (var name in new[] { "A_2018-05-01_Leer", "A_2018-05-02_NurThumbs", "A_2018-05-03_Unterordner" })
        {
            var eventDir = (EventDirectory)root!.GetChild($"Digitalfoto/2018/A-Albverein/{name}")!;
            eventDir.LoadChildren();
            var summary = eventDir.GetContentSummary();
            summary.Should().Be(new EventContentSummary(0, 0, 0, 0, 0));
            summary.HasProblems.Should().BeFalse();
        }
    }

    [Fact]
    public void UnassignedSidecar_AmbiguousReason_IsIncludedInProblemReasons()
    {
        var eventDir = LoadEvent("pic_bearbeitet.jpg", "pic_bearbeitet_-6dB.png", "pic_bearbeitet.xmp");

        var ambiguous = eventDir.UnassignedSidecars.Should().ContainSingle().Which;
        ambiguous.ProblemReasons.Should().Equal("Nicht zugeordnet: Mehrdeutiger Treffer", "Ungültiges Namensschema");
    }

    private static EventDirectory LoadEvent(params string[] fileNames)
    {
        var fs = new MockFileSystem(fileNames.ToDictionary(
            name => $"{EventFolder}/{name}",
            name => new MockFileData(name)));
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = (EventDirectory)root!.GetChild(EventPath)!;
        eventDir.LoadChildren();
        return eventDir;
    }
}
