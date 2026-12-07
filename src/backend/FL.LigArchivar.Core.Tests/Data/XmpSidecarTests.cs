using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public class XmpSidecarTests
{
    private const string EventPath = "Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung";
    private const string EventFolder = "/archiv/" + EventPath;
    private const string Numbered = "A_2018-05-01_001";
    private const string Dated = "2026-06-01_10-00-00";
    private static readonly DateTime MediaTime = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void AssociatesFullNamesGroupsAndVariantStemsWithoutChangingMediaOrder()
    {
        var (_, directory) = CreateEvent($"{Numbered}.jpg.XmP", $"{Numbered}_BEARBEITET.xmp", $"{Numbered}.XMP",
            $"{Numbered}.JPG", $"{Numbered}_bearbeitet.DNG", "clip.MP4.xmp", "clip.MP4");

        directory.Children.Select(group => group.Name).Should().Equal(Numbered, "clip");
        var photo = directory.Children[0];
        photo.IsValid.Should().BeTrue();
        photo.Files.Select(file => file.NameWithExtension).Should().Equal($"{Numbered}.JPG", $"{Numbered}_bearbeitet.DNG");
        photo.Sidecars.Select(sidecar => sidecar.ReferenceKind).Should()
            .Equal(XmpReferenceKind.FileName, XmpReferenceKind.VariantStem, XmpReferenceKind.GroupName);
        photo.Sidecars[0].TargetFiles.Should().Equal(photo.Files[0]);
        photo.Sidecars[1].TargetFiles.Should().Equal(photo.Files[1]);
        photo.Sidecars[2].TargetFiles.Should().Equal(photo.Files);
        directory.Children[1].Sidecars.Should().ContainSingle().Which.File.NameWithExtension.Should().Be("clip.MP4.xmp");
        directory.UnassignedSidecars.Should().BeEmpty();
    }

    [Fact]
    public void InvalidSidecarNameMakesAnOtherwiseValidMediaGroupInvalid()
    {
        var (_, directory) = CreateEvent($"{Numbered}.JPG", "a_2018-05-01_001.JpG.xmp");

        var group = directory.Children.Should().ContainSingle().Which;
        group.IsValid.Should().BeFalse();
        group.Sidecars.Should().ContainSingle().Which.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(".NEF")]
    [InlineData(".m2ts")]
    [InlineData(".webm")]
    [InlineData(".heif")]
    [InlineData(".AVIF")]
    public void ShortNamesRecognizeArchiveRawVideoAndImageFormats(string extension)
    {
        var (_, directory) = CreateEvent($"media{extension}", "MEDIA.xmp");

        directory.Children.Should().ContainSingle().Which.Sidecars.Should().ContainSingle();
        directory.UnassignedSidecars.Should().BeEmpty();
    }

    [Theory]
    [InlineData("media.custom", "media.custom.xmp", true)]
    [InlineData("media.alt.jpg", "media.alt.JPG.XMP", true)]
    [InlineData("media.custom", "media.xmp", false)]
    [InlineData("media", "media.xmp", false)]
    [InlineData("media.WAV", "media.wav.xmp", false)]
    [InlineData("media.mp3", "media.xmp", false)]
    [InlineData("media.amr", "media.AMR.xmp", false)]
    [InlineData("media.APE", "media.ape.xmp", false)]
    [InlineData("media.caf", "media.caf.xmp", false)]
    [InlineData("media.mka", "media.mka.xmp", false)]
    [InlineData("media.TXT", "media.txt.xmp", false)]
    [InlineData("media.md", "media.md.xmp", false)]
    [InlineData("media.pdf", "media.PDF.xmp", false)]
    [InlineData("media.json", "media.json.xmp", false)]
    [InlineData("media.xmp", "media.xmp.xmp", false)]
    [InlineData("Thumbs.db", "thumbs.DB.xmp", false)]
    [InlineData("media.jpg", "media.tiff.xmp", false)]
    [InlineData("media.tiff.jpg", "media.tiff.xmp", false)]
    public void FullNamesRequireTheExactPhysicalNameAndDoNotFallBackToAStem(
        string media, string xmp, bool assigned)
    {
        var (_, directory) = CreateEvent(media, xmp);

        var sidecar = directory.Children.SelectMany(group => group.Sidecars)
            .SingleOrDefault(item => item.File.NameWithExtension == xmp);
        if (assigned)
            sidecar!.TargetFiles.Should().ContainSingle().Which.NameWithExtension.Should().Be(media);
        else
            directory.UnassignedSidecars.Should().Contain(item =>
                item.File.NameWithExtension == xmp && item.Reason == XmpUnassignedReason.NoMatchingMedia);
    }

    [Fact]
    public void ShortNameIsAmbiguousBetweenTheNameOfOneGroupAndAVariantOfAnother()
    {
        var (_, directory) = CreateEvent("pic_bearbeitet.jpg", "pic_bearbeitet_-6dB.png", "pic_bearbeitet.xmp");

        directory.Children.Should().HaveCount(2).And.OnlyContain(group => group.Sidecars.Count == 0);
        directory.UnassignedSidecars.Should().ContainSingle().Which.Reason.Should().Be(XmpUnassignedReason.Ambiguous);
    }

    [Fact]
    public void DoesNotAssociateWithMediaFromAnotherEvent()
    {
        var (fs, directory) = CreateEvent("pic.JPG.xmp");
        fs.AddFile($"/archiv/Digitalfoto/2018/A-Albverein/A_2018-05-01_AnderesEvent/pic.JPG", "different event");
        directory.LoadChildren();

        directory.Children.Should().BeEmpty();
        directory.UnassignedSidecars.Should().ContainSingle().Which.Reason.Should().Be(XmpUnassignedReason.NoMatchingMedia);
    }

    [Fact]
    public void ExactCasingDoesNotResolveAmbiguousPhysicalFiles()
    {
        if (OperatingSystem.IsWindows())
            return; // The mock filesystem follows the host's filename case sensitivity.

        var (_, directory) = CreateEvent("pic.JPG", "PIC.jpg", "pic.JPG.xmp", "PIC.xmp");

        var group = directory.Children.Should().ContainSingle().Which;
        group.Sidecars.Should().ContainSingle().Which.ReferenceKind.Should().Be(XmpReferenceKind.GroupName);
        directory.UnassignedSidecars.Should().ContainSingle().Which.Reason.Should().Be(XmpUnassignedReason.Ambiguous);
    }

    [Theory]
    [InlineData(false, Numbered)]
    [InlineData(true, Dated)]
    public void BothModesRenameEachReferenceWithItsMediaAndLeaveUnassignedSidecars(bool byDate, string target)
    {
        var (fs, directory) = CreateEvent("draft.XmP", "draft.JPG", "DRAFT_BEARBEITET.png",
            "draft_bearbeitet.xmp", "draft.jpg.XMP", "missing.xmp");

        directory.ExecuteRename(byDate ? directory.PlanRenameByDateTime() : directory.PlanRename(1));

        Snapshot(fs).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [$"{target}.JPG"] = "draft.JPG",
            [$"{target}_bearbeitet.png"] = "DRAFT_BEARBEITET.png",
            [$"{target}.XmP"] = "draft.XmP",
            [$"{target}_bearbeitet.xmp"] = "draft_bearbeitet.xmp",
            [$"{target}.JPG.XMP"] = "draft.jpg.XMP",
            ["missing.xmp"] = "missing.xmp",
        });
        directory.Children.Should().ContainSingle().Which.Sidecars.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(false, Numbered)]
    [InlineData(true, Dated + "_2")]
    public void KeepsTheExactSidecarNameWhenTheReferencedNameStaysTheSame(bool byDate, string name)
    {
        var (_, directory) = CreateEvent($"{name}_bearbeitet.JPG", $"{name}_BEARBEITET.jpg.XmP",
            $"{name}_BEARBEITET.XMP", $"{name.ToLowerInvariant()}.xmp");

        var plan = byDate ? directory.PlanRenameByDateTime() : directory.PlanRename(1);

        plan.Entries.Should().HaveCount(4).And.OnlyContain(entry => entry.SourcePath == entry.DestinationPath);
    }

    [Fact]
    public void DngAndSidecarUseOneNumberAt999WhileLoneDngAndUnassignedXmpUseNone()
    {
        var (fs, directory) = CreateEvent("free.xmp", "single.dng", "paired.DNG", "paired.dng.xmp");

        directory.GetRenameStartRange().Max.Should().Be(999);
        var plan = directory.PlanRename(999, ["free.xmp", "single", "paired"]);
        plan.Entries.Where(entry => entry.DestinationPath == null).Select(entry => fs.Path.GetFileName(entry.SourcePath))
            .Should().Equal("single.dng");
        directory.ExecuteRename(plan, allowDngDeletion: true);
        Snapshot(fs).Keys.Should().BeEquivalentTo("free.xmp", "A_2018-05-01_999.DNG", "A_2018-05-01_999.DNG.xmp");

        fs.AddFile($"{EventFolder}/other.mp4", "second media group");
        directory.LoadChildren();
        directory.GetRenameStartRange().Max.Should().Be(998);
        var overflow = () => directory.PlanRename(999);
        overflow.Should().Throw<RenameException>().WithMessage("*letzte Dateinummer 999*");
    }

    [Fact]
    public void OccupiedSidecarTargetUsesNextDateSuffixButRejectsTheNumberedPlan()
    {
        var (fs, directory) = CreateEvent("pic.jpg", "pic.jpg.xmp");
        fs.AddDirectory($"{EventFolder}/{Numbered}.jpg.xmp");
        fs.AddDirectory($"{EventFolder}/{Dated}.jpg.xmp");
        var original = Snapshot(fs);

        var number = () => directory.PlanRename(1);
        number.Should().Throw<RenameException>().WithMessage($"*pic.jpg.xmp*{Numbered}.jpg.xmp*belegt*");
        Snapshot(fs).Should().BeEquivalentTo(original);

        directory.ExecuteRename(directory.PlanRenameByDateTime());
        Snapshot(fs).Keys.Should().BeEquivalentTo($"{Dated}_2.jpg", $"{Dated}_2.jpg.xmp");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsDuplicateSidecarDestinations(bool byDate)
    {
        if (OperatingSystem.IsWindows())
            return;

        var (fs, directory) = CreateEvent("pic.jpg", "pic.jpg.xmp", "PIC.JPG.XMP");
        var original = Snapshot(fs);

        var rename = () => byDate ? directory.PlanRenameByDateTime() : directory.PlanRename(1);
        rename.Should().Throw<RenameException>().WithMessage("*doppelt geplant*pic.jpg.xmp*PIC.JPG.XMP*");
        Snapshot(fs).Should().BeEquivalentTo(original);
    }

    [Theory]
    [InlineData(false, Numbered + ".xmp")]
    [InlineData(false, Numbered + ".JPG.xmp")]
    [InlineData(true, Dated + ".xmp")]
    [InlineData(true, Dated + ".JPG.xmp")]
    public void RejectsAccidentalAssociationInsteadOfSearchingForAnotherName(bool byDate, string orphan)
    {
        var (fs, directory) = CreateEvent("pic.jpg", orphan);
        var original = Snapshot(fs);

        var rename = () => byDate ? directory.PlanRenameByDateTime() : directory.PlanRename(1);
        rename.Should().Throw<RenameException>().WithMessage($"*'{orphan}' würde einem Medium zugeordnet*");
        Snapshot(fs).Should().BeEquivalentTo(original);
    }

    [Fact]
    public void RejectsChangingAnExistingGroupReferenceWhenDngProvenancePreservesAnotherMediaFile()
    {
        var (fs, directory) = CreateEvent("pic.jpg", "pic.xmp", $"{Numbered}.dng");
        var original = Snapshot(fs);

        directory.PlanRename(1).HasDeletions.Should().BeTrue();
        var rename = () => directory.PlanRename(1, findProtectedDngs: _ => new HashSet<string>
        {
            $"{EventFolder}/{Numbered}.dng",
        });
        rename.Should().Throw<RenameException>().WithMessage("*XMP-Zuordnung für 'pic.xmp'*sich ändern*");
        Snapshot(fs).Should().BeEquivalentTo(original);
    }

    private static (MockFileSystem FileSystem, EventDirectory Directory) CreateEvent(params string[] names)
    {
        var fs = new MockFileSystem(names.ToDictionary(name => $"{EventFolder}/{name}", name => new MockFileData(name)
        {
            LastWriteTime = name.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase) ? MediaTime.AddDays(-1) : MediaTime,
        }));
        ArchiveRoot.TryCreate("/archiv", fs, out var root).Should().BeTrue();
        var directory = (EventDirectory)root!.GetChild(EventPath)!;
        directory.LoadChildren();
        return (fs, directory);
    }

    private static Dictionary<string, string> Snapshot(MockFileSystem fs) =>
        fs.Directory.GetFiles(EventFolder).ToDictionary(path => fs.Path.GetFileName(path), fs.File.ReadAllText);
}
