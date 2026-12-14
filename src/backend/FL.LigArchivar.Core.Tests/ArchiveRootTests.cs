using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests;

public class ArchiveRootTests
{
    [Fact]
    public void TryCreate_ReturnsTrue_WhenPathExists()
    {
        // Arrange
        var fs = new MockFileSystem();
        fs.AddDirectory("/archiv");

        // Act
        var result = ArchiveRoot.TryCreate("/archiv", fs, out var archivar);

        // Assert
        result.Should().BeTrue();
        archivar.Should().NotBeNull();
    }

    [Fact]
    public void TryCreate_ReturnsFalse_WhenPathDoesNotExist()
    {
        // Arrange
        var fs = new MockFileSystem();

        // Act
        var result = ArchiveRoot.TryCreate("/nonexistent", fs, out var archivar);

        // Assert
        result.Should().BeFalse();
        archivar.Should().BeNull();
    }

    [Fact]
    public void TryCreate_ReturnsFalse_WhenPathIsAFile()
    {
        // Arrange
        var fs = new MockFileSystem();
        fs.AddFile("/archiv", new MockFileData(""));

        // Act
        var result = ArchiveRoot.TryCreate("/archiv", fs, out var archivar);

        // Assert
        result.Should().BeFalse();
        archivar.Should().BeNull();
    }

    [Theory]
    [InlineData("Ordnerstruktur")]
    [InlineData("Dia")]
    [InlineData("Negativ")]
    public void TryCreate_IgnoresReservedAndUndefinedTopLevelFolders(string folderName)
    {
        var fs = new MockFileSystem();
        fs.AddDirectory($"/archiv/{folderName}/Unterordner");

        ArchiveRoot.TryCreate("/archiv", fs, out var archivar).Should().BeTrue();
        archivar!.Children.Should().ContainSingle()
            .Which.Should().BeOfType<IgnoredFileSystemItem>();
    }

    [Theory]
    [InlineData("Digitalfoto")]
    [InlineData("Video")]
    public void TryCreate_IgnoresOrdnerstrukturInsideAsset(string assetName)
    {
        var fs = new MockFileSystem();
        fs.AddDirectory($"/archiv/{assetName}/Ordnerstruktur");

        ArchiveRoot.TryCreate("/archiv", fs, out var archivar).Should().BeTrue();
        var asset = archivar!.Children.Should().ContainSingle()
            .Which.Should().BeOfType<AssetDirectory>().Subject;
        asset.Children.Should().ContainSingle()
            .Which.Should().BeOfType<IgnoredFileSystemItem>();
    }
}
