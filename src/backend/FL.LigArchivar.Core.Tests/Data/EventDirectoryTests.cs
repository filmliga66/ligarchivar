using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public class EventDirectoryTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string EventFolder = "/archiv/" + EventPath;
    private static readonly DateTime TenUtc = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
    private readonly ArchiveRoot _root;

    [Theory]
    [InlineData("A_2018-05-01_011.jpg", false)]
    [InlineData("a_2018-05-01_011.JPG", false)]
    [InlineData("a_2018-05-01_011.JPG", true)]
    public void PlanRename_LateOccupiedTarget_LeavesAllPathsAndContentsUnchanged(string occupant, bool directory)
    {
        var sources = new Dictionary<string, string>
        {
            ["raw.dng"] = "raw",
            ["first.jpg"] = "first",
            ["second.jpg"] = "second",
        };
        if (!directory)
            sources.Add(occupant, "occupant");
        var (fs, eventDirectory) = CreateEvent(sources);
        if (directory)
            fs.AddDirectory($"{EventFolder}/{occupant}");

        var plan = () => eventDirectory.PlanRename(10, ["raw", "first", "second"]);

        var entryType = directory ? "Verzeichnis" : "Datei";
        plan.Should().Throw<RenameException>().WithMessage($"*second.jpg*A_2018-05-01_011.jpg*{entryType} '{occupant}'*");
        Snapshot(fs).Should().BeEquivalentTo(sources);
        fs.Directory.GetDirectories(EventFolder).Select(path => fs.Path.GetFileName(path))
            .Should().BeEquivalentTo(directory ? new[] { occupant } : []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Planning_LateDuplicateTargets_LeavesAllPathsAndContentsUnchanged(bool byDate)
    {
        if (OperatingSystem.IsWindows())
            return; // The mock filesystem follows the host's filename case sensitivity.

        var sources = new Dictionary<string, string>
        {
            ["raw.dng"] = "raw",
            ["first.jpg"] = "first",
            ["other_bearbeitet.jpg"] = "other",
            ["Other_BEARBEITET.jpg"] = "duplicate",
        };
        var (fs, eventDirectory) = CreateEvent(sources);
        var plan = () => byDate ? eventDirectory.PlanRenameByDateTime() : eventDirectory.PlanRename(10);

        plan.Should().Throw<RenameException>().WithMessage("*doppelt geplant*other_bearbeitet.jpg*Other_BEARBEITET.jpg*");
        Snapshot(fs).Should().BeEquivalentTo(sources);
    }

    [Fact]
    public void PlanRename_RejectsCaseOnlySelfTarget()
    {
        var sources = new Dictionary<string, string> { ["a_2018-05-01_010.jpg"] = "photo" };
        var (fs, eventDirectory) = CreateEvent(sources);

        var plan = () => eventDirectory.PlanRename(10);

        plan.Should().Throw<RenameException>().WithMessage("*a_2018-05-01_010.jpg*A_2018-05-01_010.jpg*belegt*");
        Snapshot(fs).Should().BeEquivalentTo(sources);
    }

    [Fact]
    public void PlanRename_ExactSelfTargetCannotShareItsDestination()
    {
        if (OperatingSystem.IsWindows())
            return;

        var sources = new Dictionary<string, string>
        {
            ["A_2018-05-01_010_bearbeitet.jpg"] = "already named",
            ["A_2018-05-01_010_BEARBEITET.jpg"] = "other source",
        };
        var (fs, eventDirectory) = CreateEvent(sources);

        var plan = () => eventDirectory.PlanRename(10);

        plan.Should().Throw<RenameException>().WithMessage("*doppelt geplant*010_bearbeitet.jpg*010_BEARBEITET.jpg*");
        Snapshot(fs).Should().BeEquivalentTo(sources);
    }

    [Fact]
    public void EmbeddedPropertyKeepsASeparateGroupAndDestination()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["other_bearbeitet.jpg"] = "edit",
            ["Other_BEARBEITET_extra.JPG"] = "separate file",
        });

        eventDirectory.Children.Select(group => group.Name).Should().BeEquivalentTo("other", "Other_BEARBEITET_extra");
        eventDirectory.ExecuteRename(eventDirectory.PlanRename(10, ["other", "Other_BEARBEITET_extra"]));

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["A_2018-05-01_010_bearbeitet.jpg"] = "edit",
            ["A_2018-05-01_011.JPG"] = "separate file",
        });
    }

    [Theory]
    [InlineData(false, "A_2018-05-01_010", "A_2018-05-01_011")]
    [InlineData(true, "A_2018-05-01_011", "A_2018-05-01_010")]
    public void Rename_GroupsAndPreservesPropertiesInNumberedTargets(bool explicitOrder, string interview, string music)
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["Interview.WAV"] = "interview",
            ["Interview_-6DB.WAV"] = "quiet",
            ["interview_-12db.wav"] = "quieter",
            ["INTERVIEW_BEARBEITET.wav"] = "edited",
            ["Music.wav"] = "music",
            ["music_Lied003-12DBautoBeArBeItEt.WAV"] = "music variant",
        });

        eventDirectory.Children.Should().HaveCount(2);
        eventDirectory.Children.Should().ContainSingle(group => group.Name == "Interview").Which.Files
            .Select(file => file.Property).Should().BeEquivalentTo("", "_-6dB", "_-12dB", "_bearbeitet");
        eventDirectory.Children.Should().ContainSingle(group => group.Name == "Music").Which.Files
            .Select(file => file.Property).Should().BeEquivalentTo("", "_Lied003-12dBautobearbeitet");

        eventDirectory.ExecuteRename(eventDirectory.PlanRename(10, explicitOrder ? ["music", "interview"] : null));

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{interview}.WAV"] = "interview",
            [$"{interview}_-6dB.WAV"] = "quiet",
            [$"{interview}_-12dB.wav"] = "quieter",
            [$"{interview}_bearbeitet.wav"] = "edited",
            [$"{music}.wav"] = "music",
            [$"{music}_Lied003-12dBautobearbeitet.WAV"] = "music variant",
        });
    }

    [Fact]
    public void Rename_DatePreservesPropertiesAndLeavesMatchingDateNamesUntouched()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["Interview.wav"] = "original",
            ["Interview_-6DB.wav"] = "quiet",
            ["Interview_-12DB.wav"] = "quieter",
            ["Interview_BEARBEITET.wav"] = "edited",
            ["Interview_Dat-12DBautoBeArBeItEt.WAV"] = "chain",
            ["2026-06-01_10-00-00_4.wav"] = "already named",
            ["2026-06-01_10-00-00_4_Lied3-6DBBEARBEITET.WAV"] = "already named variant",
        });

        eventDirectory.Children.Should().HaveCount(2);
        eventDirectory.Children.Should().ContainSingle(group => group.Name == "Interview").Which.Files
            .Should().HaveCount(5);
        eventDirectory.Children.Should().ContainSingle(group => group.Name == "2026-06-01_10-00-00_4").Which.Files
            .Should().HaveCount(2);
        eventDirectory.ExecuteRename(eventDirectory.PlanRenameByDateTime());

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["2026-06-01_10-00-00.wav"] = "original",
            ["2026-06-01_10-00-00_-6dB.wav"] = "quiet",
            ["2026-06-01_10-00-00_-12dB.wav"] = "quieter",
            ["2026-06-01_10-00-00_bearbeitet.wav"] = "edited",
            ["2026-06-01_10-00-00_Dat-12dBautobearbeitet.WAV"] = "chain",
            ["2026-06-01_10-00-00_4.wav"] = "already named",
            ["2026-06-01_10-00-00_4_Lied3-6DBBEARBEITET.WAV"] = "already named variant",
        });
    }

    [Fact]
    public void Rename_UsesFirstCaseInsensitiveFileOrderEntryAndOnlyDeletesPureDngGroups()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["Film.JPG"] = "jpeg",
            ["film.dng"] = "raw with jpeg",
            ["Scan.DNG"] = "raw with png",
            ["scan.png"] = "png",
            ["orphan.DNG"] = "pure raw",
            ["ORPHAN_bearbeitet.dng"] = "pure raw edit",
            ["A_2018-05-01_012.jpg"] = "already correctly numbered",
        });

        var plan = eventDirectory.PlanRename(10, ["orphan", "missing", "SCAN", "scan", "film"]);
        Snapshot(fs).Should().HaveCount(7);
        eventDirectory.ExecuteRename(plan, allowDngDeletion: true);

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["A_2018-05-01_010.DNG"] = "raw with png",
            ["A_2018-05-01_010.png"] = "png",
            ["A_2018-05-01_011.JPG"] = "jpeg",
            ["A_2018-05-01_011.dng"] = "raw with jpeg",
            ["A_2018-05-01_012.jpg"] = "already correctly numbered",
        });
    }

    [Fact]
    public void PlanRename_HasNoStartNumberWhenEvenOneWouldOverflow()
    {
        var sources = Enumerable.Range(1, 1000).ToDictionary(number => $"photo{number}.jpg", _ => "photo");
        var (_, eventDirectory) = CreateEvent(sources);

        eventDirectory.GetRenameStartRange().Should().Be(new RenameStartRange(1, 0));
        var plan = () => eventDirectory.PlanRename(1);
        plan.Should().Throw<RenameException>().WithMessage("*nur 999 fortlaufende Nummern*");
    }

    [Fact]
    public void Rename_DateUsesFirstFreeSuffixAndKeepsExistingNamesBeforeAssigningNewOnes()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["Scan.DNG"] = "raw with png",
            ["scan.png"] = "png",
            ["second.mp3"] = "mp3",
            ["2026-06-01_10-00-00_4.jpg"] = "already named",
            ["2026-06-01_10-00-00_4_BEARBEITET.JPG"] = "already named edit",
            ["2026-06-01_10-00-00.jpg"] = "will move away",
        });
        fs.AddDirectory($"{EventFolder}/2026-06-01_10-00-00_2.PNG");
        fs.File.SetLastWriteTimeUtc($"{EventFolder}/2026-06-01_10-00-00.jpg", TenUtc.AddHours(1));
        eventDirectory.LoadChildren();

        eventDirectory.ExecuteRename(eventDirectory.PlanRenameByDateTime());

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["2026-06-01_10-00-00_3.DNG"] = "raw with png",
            ["2026-06-01_10-00-00_3.png"] = "png",
            ["2026-06-01_10-00-00_2.mp3"] = "mp3",
            ["2026-06-01_10-00-00_4.jpg"] = "already named",
            ["2026-06-01_10-00-00_4_BEARBEITET.JPG"] = "already named edit",
            ["2026-06-01_11-00-00.jpg"] = "will move away",
        });
    }

    [Fact]
    public void Rename_DateKeepsLegacyTimestampPriorityWhenExtensionsAreUppercase()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["Film.JPG"] = "photo",
            ["film.mp3"] = "audio",
            ["FILM.dng"] = "raw",
        });
        fs.File.SetLastWriteTimeUtc($"{EventFolder}/film.mp3", TenUtc.AddHours(1));
        eventDirectory.LoadChildren();

        eventDirectory.ExecuteRename(eventDirectory.PlanRenameByDateTime());

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["2026-06-01_11-00-00.JPG"] = "photo",
            ["2026-06-01_11-00-00.mp3"] = "audio",
            ["2026-06-01_11-00-00.dng"] = "raw",
        });
    }

    [Fact]
    public void Rename_IncomingJpegDoesNotChangeTheDngDeletionDecision()
    {
        var (fs, eventDirectory) = CreateEvent(new Dictionary<string, string>
        {
            ["photo.jpg"] = "photo",
            ["A_2018-05-01_010.dng"] = "pure raw",
        });

        eventDirectory.ExecuteRename(eventDirectory.PlanRename(10), allowDngDeletion: true);

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string> { ["A_2018-05-01_010.jpg"] = "photo" });
    }

    private static (MockFileSystem FileSystem, EventDirectory Event) CreateEvent(Dictionary<string, string> sources)
    {
        var fs = new MockFileSystem(sources.ToDictionary(f => $"{EventFolder}/{f.Key}",
            f => new MockFileData(f.Value) { LastWriteTime = TenUtc }));
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDirectory = (EventDirectory)root!.GetChild(EventPath)!;
        eventDirectory.LoadChildren();
        return (fs, eventDirectory);
    }

    private static Dictionary<string, string> Snapshot(MockFileSystem fs) =>
        fs.Directory.GetFiles(EventFolder).ToDictionary(path => fs.Path.GetFileName(path)!, fs.File.ReadAllText);

    public EventDirectoryTests()
    {
        var fs = FileSystemForTesting.Create();
        var created = ArchiveRoot.TryCreate("/archiv", fs, out _root!);
        created.Should().BeTrue();
        _root.Should().NotBeNull();
    }


    [Fact]
    public void LoadChildren_ReturnsCorrectFileCount()
    {
        // Arrange
        var uut = _root.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung")
            as EventDirectory;
        uut.Should().NotBeNull();

        // Act
        uut!.LoadChildren();

        // Assert
        uut.Children.Should().HaveCount(5);
    }

    [Fact]
    public void Rename_RenumbersFilesFromGivenStart()
    {
        // Arrange
        var uut = _root.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung")
            as EventDirectory;
        uut.Should().NotBeNull();
        uut!.LoadChildren();

        // Act
        uut.ExecuteRename(uut.PlanRename(10));

        // Assert
        uut.Children.Should().HaveCount(5);
        uut.Children[0].Name.Should().Be("A_2018-05-01_010");
        uut.Children[4].Name.Should().Be("A_2018-05-01_014");
    }

    [Fact]
    public void Rename_WithSpecificFileOrder_RenumbersInCorrectOrder()
    {
        // Arrange
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_001.jpg", new MockFileData("") },
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_002.jpg", new MockFileData("") },
        }, "/archiv");
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung") as EventDirectory;
        uut!.LoadChildren();

        // Custom order: 002, 001. 
        // 002 should become 010, 001 should become 011
        var order = new[]
        {
            "A_2018-05-01_002",
            "A_2018-05-01_001",
        };

        // Act
        uut.ExecuteRename(uut.PlanRename(10, order));

        // Assert
        uut.Children.Should().HaveCount(2);
        
        // We can't easily verify which was which without more complex mocking, 
        // but we can verify they were renamed to the new numbers.
        uut.Children.Select(c => c.Name).Should().BeEquivalentTo(new[]
        {
            "A_2018-05-01_010",
            "A_2018-05-01_011",
        });
    }

    [Fact]
    public void Rename_RequiresExplicitPermissionToDeleteDngFiles()
    {
        // Arrange
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_001.dng", new MockFileData("") },
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_002.jpg", new MockFileData("") },
        }, "/archiv");
        fs.AddDirectory("/archiv"); // Ensure /archiv exists and is a directory
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung") as EventDirectory;
        uut!.LoadChildren();
        uut.Children.Should().HaveCount(2);

        // Act
        var plan = uut.PlanRename(10);
        var unconfirmed = () => uut.ExecuteRename(plan);
        unconfirmed.Should().Throw<RenameException>().WithMessage("*bestätigt*");
        uut.Children.Should().HaveCount(2);
        uut.ExecuteRename(plan, allowDngDeletion: true);

        // Assert
        uut.Children.Should().HaveCount(1);
        uut.Children[0].Name.Should().Be("A_2018-05-01_010");
        fs.FileExists("/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_001.dng").Should().BeFalse();
    }

    [Fact]
    public void RenameToFileDateTime_RenamesFilesBasedOnLastWriteTime()
    {
        // Arrange
        var time1 = new DateTime(2018, 05, 01, 10, 0, 0, DateTimeKind.Utc);
        var time2 = new DateTime(2018, 05, 01, 11, 0, 0, DateTimeKind.Utc);
        
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_001.jpg", new MockFileData("") { LastWriteTime = time1 } },
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_002.jpg", new MockFileData("") { LastWriteTime = time2 } },
        }, "/archiv");
        fs.AddDirectory("/archiv"); 
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung") as EventDirectory;
        uut!.LoadChildren();

        // Act
        uut.ExecuteRename(uut.PlanRenameByDateTime());

        // Assert
        uut.Children.Should().HaveCount(2);
        uut.Children.Any(c => c.Name == "2018-05-01_10-00-00").Should().BeTrue();
        uut.Children.Any(c => c.Name == "2018-05-01_11-00-00").Should().BeTrue();
    }

    [Fact]
    public void RenameToFileDateTime_SameTimestamp_AppendsCounter()
    {
        // Arrange: two files with identical LastWriteTimeUtc → would collide
        var sameTime = new DateTime(2018, 05, 01, 10, 0, 0, DateTimeKind.Utc);

        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_001.jpg", new MockFileData("") { LastWriteTime = sameTime } },
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_002.jpg", new MockFileData("") { LastWriteTime = sameTime } },
        }, "/archiv");
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung") as EventDirectory;
        uut!.LoadChildren();

        // Act — must not throw
        uut.ExecuteRename(uut.PlanRenameByDateTime());

        // Assert: one gets the raw name, the other gets the _2 suffix
        var names = uut.Children.Select(c => c.Name).ToArray();
        names.Should().Contain("2018-05-01_10-00-00");
        names.Should().Contain("2018-05-01_10-00-00_2");
    }

    [Fact]
    public void RenameToFileDateTime_ExistingDatetimeNamedFile_DoesNotCollide()
    {
        // Arrange: one file already has the datetime name on disk (prior rename),
        // a second file has the same timestamp → counter suffix avoids collision.
        var sameTime = new DateTime(2018, 05, 01, 10, 0, 0, DateTimeKind.Utc);

        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            // Already renamed in a prior run
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/2018-05-01_10-00-00.jpg", new MockFileData("") { LastWriteTime = sameTime } },
            // New file with same timestamp that still has the old archive name
            { "/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung/A_2018-05-01_002.jpg", new MockFileData("") { LastWriteTime = sameTime } },
        }, "/archiv");
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung") as EventDirectory;
        uut!.LoadChildren();

        // Act — must not throw
        uut.ExecuteRename(uut.PlanRenameByDateTime());

        // Assert: the old-format file is now renamed with _2 suffix
        var names = uut.Children.Select(c => c.Name).ToArray();
        names.Should().Contain("2018-05-01_10-00-00");
        names.Should().Contain("2018-05-01_10-00-00_2");
    }

    [Fact]
    public void TryCreate_ParsesEventDirectoryCorrectly()
    {
        // Arrange
        var fs = FileSystemForTesting.Create();
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var uut = root!.GetChild("Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung");

        // Assert
        var eventDir = uut.Should().BeOfType<EventDirectory>().Subject;
        eventDir.ClubChar.Should().Be("A");
        eventDir.Year.Should().Be("2018");
        eventDir.Month.Should().Be("05");
        eventDir.Day.Should().Be("01");
        eventDir.EventName.Should().Be("Maiwanderung");
    }

    [Theory]
    [InlineData("00")]
    [InlineData("01")]
    [InlineData("02")]
    [InlineData("03")]
    [InlineData("04")]
    [InlineData("05")]
    [InlineData("06")]
    [InlineData("07")]
    [InlineData("08")]
    [InlineData("09")]
    [InlineData("10")]
    [InlineData("11")]
    [InlineData("12")]
    public void TryCreate_AcceptsArchiveMonthsInEventAndFileNames(string month)
    {
        var day = month == "00" ? "00" : "01";
        var prefix = $"A_2018-{month}-{day}_";
        var eventPath = $"Digitalfoto/2018/A-Albverein/{prefix}Event";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archiv/{eventPath}/{prefix}001.jpg"] = new("photo"),
        }, "/archiv");

        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = root!.GetChild(eventPath).Should().BeOfType<EventDirectory>().Subject;
        eventDir.IsValid.Should().BeTrue();
        eventDir.Month.Should().Be(month);
        eventDir.FilePrefix.Should().Be(prefix);

        eventDir.LoadChildren();
        var file = eventDir.Children.Should().ContainSingle().Which;
        file.IsValid.Should().BeTrue();
        file.Name.Should().Be(prefix + "001");
    }

    [Theory]
    [InlineData("2020", "prefixA_2020-02-29_Event", false)]
    [InlineData("2020", "A_2020-02-29_Event Invalid", false)]
    [InlineData("2020", "A_2020-13-01_Event", false)]
    [InlineData("2020", "A_2020-04-31_Event", false)]
    [InlineData("2020", "A_2020-02-29_Event-Name_2", true)]
    [InlineData("2026", "A_2026-05-01_1.Mai_Wanderung", true)]
    [InlineData("2018", "A_2018-02-29_Event", false)]
    [InlineData("2020", "A_2020-00-31_Event", false)]
    [InlineData("2020", "A_2020-02-00_Event", true)]
    [InlineData("2020", "A_2020-00-00_Event", true)]
    [InlineData("2020", "M_2020-02-29_Event", false)]
    [InlineData("2021", "A_2020-02-29_Event", false)]
    public void LoadEvent_ChecksFullNameAndCalendarDate(string year, string folder, bool isValid)
    {
        var eventPath = $"Digitalfoto/{year}/A-Albverein/{folder}";
        var fs = new MockFileSystem();
        fs.AddDirectory("/archiv/" + eventPath);

        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = root!.GetChild(eventPath).Should().BeOfType<EventDirectory>().Subject;
        eventDir.IsValid.Should().Be(isValid);
    }

    [Theory]
    [InlineData("2020", "02-29", true)]
    [InlineData("2018", "02-29", false)]
    [InlineData("2020", "00-00", true)]
    [InlineData("2020", "00-15", false)]
    [InlineData("2020", "02-00", true)]
    public void LoadFiles_ChecksTheCalendarDateEvenWhenItMatchesTheEvent(string year, string date, bool isValid)
    {
        var prefix = $"A_{year}-{date}_";
        var eventPath = $"Digitalfoto/{year}/A-Albverein/{prefix}Event";
        var fs = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            [$"/archiv/{eventPath}/{prefix}001.jpg"] = new("photo"),
        });

        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var eventDir = root!.GetChild(eventPath).Should().BeOfType<EventDirectory>().Subject;
        eventDir.LoadChildren();
        eventDir.Children.Should().ContainSingle().Which.IsValid.Should().Be(isValid);
    }

    [Theory]
    [InlineData("A_2018-05-01_000.unlisted", true)]
    [InlineData("A_2018-05-01_999.wav", true)]
    [InlineData("A_2018-05-01_001_Lied003-12DBautoBeArBeItEt.WAV", true)]
    [InlineData("A_2018-05-01_001_beliebig-Zusatz_4.ext", true)]
    [InlineData("A_2018-05-01_001.JPG.XmP", true)]
    [InlineData("A_2018-05-01_001.xmp", true)]
    [InlineData("A_2018-05-01_Maiwanderung.TXT", true)]
    [InlineData("A_2018-05-01_Maiwanderung.mD", true)]
    [InlineData("A_2018-05-01_1000.jpg", false)]
    [InlineData("A_2018-05-01_001", false)]
    [InlineData("A_2018-05-01_001.", false)]
    [InlineData("A_2018-05-01_001_.jpg", false)]
    [InlineData("A_2018-05-01_001_bearbeitet Extra.jpg", false)]
    [InlineData("A_2018-05-01_001.extra.jpg", false)]
    [InlineData("A_2018-05-01_001.JPG.extra.xmp", false)]
    [InlineData("A_2018-05-01_001..xmp", false)]
    [InlineData("prefixA_2018-05-01_001.JPG.xmp", false)]
    [InlineData("M_2018-05-01_001.jpg", false)]
    [InlineData("A_2018-05-02_001.jpg", false)]
    [InlineData("A_2018-13-01_001.jpg", false)]
    [InlineData("A_2018-05-01_Maiwanderung.pdf", false)]
    [InlineData("A_2018-05-01_Andere.txt", false)]
    [InlineData("2018-05-01_10-00-00.jpg", false)]
    public void LoadFiles_ChecksFullPhysicalNameAgainstEvent(string name, bool isValid)
    {
        var (_, eventDir) = CreateEvent(new() { [name] = "file" });

        if (name.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase))
            eventDir.UnassignedSidecars.Should().ContainSingle().Which.IsValid.Should().Be(isValid);
        else
            eventDir.Children.Should().ContainSingle().Which.IsValid.Should().Be(isValid);
    }

    [Theory]
    [InlineData("A_2018-05-01_003.wav", "a_2018-05-01_003_-6DB.mp3")]
    [InlineData("a_2018-05-01_003_-6DB.mp3", "A_2018-05-01_003.wav")]
    public void LoadFiles_MarksGroupInvalidIfAnyPhysicalNameIsInvalid(string first, string second)
    {
        var (_, eventDir) = CreateEvent(new() { [first] = "first", [second] = "second" });

        var group = eventDir.Children.Should().ContainSingle().Which;
        group.Files.Should().HaveCount(2);
        group.IsValid.Should().BeFalse();
    }

    [Fact]
    public void TryCreate_SetsIsValidFalse_WhenClubCharOrYearMismatch()
    {
        // Arrange
        var fs = new MockFileSystem();
        fs.AddDirectory("/archiv");
        // Name says B_2019 but parent is A-Albverein (A) and 2018
        var dirInfo = fs.DirectoryInfo.New("/archiv/Digitalfoto/2018/A-Albverein/B_2019-05-01_Event");
        
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var parent = root!.GetChild("Digitalfoto/2018/A-Albverein");

        // Act
        var result = EventDirectory.TryCreate(dirInfo, parent, out var eventDir);

        // Assert
        result.Should().BeTrue();
        eventDir.Should().NotBeNull();
        eventDir.IsValid.Should().BeFalse();
        ((EventDirectory)eventDir).ClubChar.Should().Be("B");
        ((EventDirectory)eventDir).Year.Should().Be("2019");
    }
}
