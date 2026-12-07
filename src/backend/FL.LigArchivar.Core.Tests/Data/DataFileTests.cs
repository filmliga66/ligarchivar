using System.IO.Abstractions.TestingHelpers;
using FL.LigArchivar.Core.Data;
using Xunit;

namespace FL.LigArchivar.Core.Tests.Data;

public class DataFileTests
{
    [Theory]
    [InlineData("Interview_-6DB.wav", "Interview", "_-6dB")]
    [InlineData("Interview_-12DB.WAV", "Interview", "_-12dB")]
    [InlineData("Interview_BeArBeItEt.wav", "Interview", "_bearbeitet")]
    [InlineData("Interview_-12DBautoBeArBeItEt.wav", "Interview", "_-12dBautobearbeitet")]
    [InlineData("Interview_Lied003-6DB-6dB-12dB.wav", "Interview", "_Lied003-6dB-6dB-12dB")]
    [InlineData("Interview_DaTtonBandmCLinEAUTOliED3-6DB.wav", "Interview", "_DaTtonBandmCLinEAUTOliED3-6dB")]
    [InlineData("Interview_-6DBLied3.wav", "Interview", "_-6dBLied3")]
    [InlineData("Interview_-6dB_final.wav", "Interview_-6dB_final", "")]
    [InlineData("Interview_-6dB_final_-6DB.wav", "Interview_-6dB_final", "_-6dB")]
    [InlineData("Interview_-6dB_bearbeitet.wav", "Interview_-6dB", "_bearbeitet")]
    [InlineData("Interview_-6dBAUTOxyz.wav", "Interview_-6dBAUTOxyz", "")]
    [InlineData("Interview_-6dBLied.wav", "Interview_-6dBLied", "")]
    [InlineData("Interview_Lied٣-6dB.wav", "Interview_Lied٣-6dB", "")]
    [InlineData("Interview_AUTO.wav", "Interview_AUTO", "")]
    [InlineData("Interview_Lied003DAT.wav", "Interview_Lied003DAT", "")]
    [InlineData("Interview_-6dB.wav.bak", "Interview_-6dB.wav", "")]
    public void ReadsOnlyCompleteSupportedPropertyBlocks(string fileName, string name, string property)
    {
        var fs = new MockFileSystem();
        var file = new DataFile(fs.FileInfo.New("/archive/" + fileName));

        file.Name.Should().Be(name);
        file.Property.Should().Be(property);
        file.Extension.Should().Be(fs.Path.GetExtension(fileName));
    }
}
