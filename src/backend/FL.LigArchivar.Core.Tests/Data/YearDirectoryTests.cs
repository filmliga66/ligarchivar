using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public class YearDirectoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryCreate_StopsEnumeratingDirectoriesWhenCancelled(bool cancelInsideClub)
    {
        const string yearPath = "/archive/Video/2022";
        const string clubPath = yearPath + "/A-Albverein";
        const string eventPath = clubPath + "/A_2022-05-01_Fest";
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory(eventPath);
        using var cancellation = new CancellationTokenSource();

        var club = new ListingDirectory(fileSystem, clubPath, () => CancelDuringListing(eventPath));
        var year = new ListingDirectory(fileSystem, yearPath,
            () => cancelInsideClub ? [club] : CancelDuringListing(clubPath));

        var error = Assert.Throws<OperationCanceledException>(() =>
            YearDirectory.TryCreate(year, null, out _, cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);

        IEnumerable<IDirectoryInfo> CancelDuringListing(string first)
        {
            yield return fileSystem.DirectoryInfo.New(first);
            cancellation.Cancel();
            yield return fileSystem.DirectoryInfo.New(first + "_next");
            throw new InvalidOperationException("Enumeration continued after cancellation.");
        }
    }

    [Theory]
    [InlineData("1700", true)]
    [InlineData("3000", true)]
    [InlineData("02019", false)]
    [InlineData("+2019", false)]
    [InlineData(" 2019", false)]
    [InlineData("1699", false)]
    [InlineData("3001", false)]
    public void TryCreate_RequiresFourDigitYearInRange(string yearName, bool expected)
    {
        var fs = new MockFileSystem();
        var path = $"/archive/Digitalfoto/{yearName}";
        fs.AddDirectory(path);

        var actual = YearDirectory.TryCreate(fs.DirectoryInfo.New(path), null, out _);

        actual.Should().Be(expected);
    }

    private sealed class ListingDirectory(MockFileSystem fileSystem, string path,
        Func<IEnumerable<IDirectoryInfo>> entries) : MockDirectoryInfo(fileSystem, path)
    {
        public override IEnumerable<IDirectoryInfo> EnumerateDirectories() => entries();

        public override IDirectoryInfo[] GetDirectories() => entries().ToArray();
    }
}
