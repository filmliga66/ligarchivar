using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public sealed class RawConversionPlanTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string DirectoryPath = "/archiv/" + EventPath;

    [Fact]
    public void PlanUsesPhysicalNamesAndIncludesOnlyDirectRawCandidates()
    {
        var (directory, _) = OpenEvent(
            "UPPER.CR2", "lower.cr2", "Mixed_bearbeitet.Cr2", "A_2018-05-01_001_-6dB.CR2",
            "existing.dng", "companion.jpg", "companion.xmp", "nested/not-direct.cr2", "Sony.Sr2");

        RawConversionPlan.Create(directory).Should().BeEquivalentTo(new[]
        {
            new RawConversionEntry("UPPER.CR2", "UPPER.dng", null),
            new RawConversionEntry("lower.cr2", "lower.dng", null),
            new RawConversionEntry("Mixed_bearbeitet.Cr2", "Mixed_bearbeitet.dng", null),
            new RawConversionEntry("A_2018-05-01_001_-6dB.CR2", "A_2018-05-01_001_-6dB.dng", null),
            new RawConversionEntry("Sony.Sr2", "Sony.dng", null),
        });
    }

    [Fact]
    public void PlanExcludesBothClaimsAndCaseInsensitiveFileAndDirectoryConflicts()
    {
        var (directory, fs) = OpenEvent("same.CR2", "SAME.NEF", "directory.cr2", "file.cr2", "FILE.DNG");
        fs.AddDirectory($"{DirectoryPath}/DIRECTORY.DNG");

        var plan = RawConversionPlan.Create(directory);

        plan.Should().HaveCount(4).And.OnlyContain(entry => entry.ExclusionReason != null);
        plan.Where(entry => entry.TargetName.Equals("same.dng", StringComparison.OrdinalIgnoreCase))
            .Should().HaveCount(2).And.OnlyContain(entry => entry.ExclusionReason!.Contains("Mehrere"));
    }

    private static (EventDirectory Directory, MockFileSystem FileSystem) OpenEvent(params string[] files)
    {
        var fileSystem = new MockFileSystem(files.ToDictionary(
            file => $"{DirectoryPath}/{file}", _ => new MockFileData("")));
        ArchiveRoot.TryCreate("/archiv", fileSystem, out var archive).Should().BeTrue();
        var directory = (EventDirectory)archive!.GetChild(EventPath)!;
        directory.LoadChildren();
        return (directory, fileSystem);
    }
}
