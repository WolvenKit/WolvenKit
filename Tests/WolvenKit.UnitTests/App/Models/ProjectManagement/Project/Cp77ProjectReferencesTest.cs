using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.Types;
using Xunit;

namespace Wolvenkit.Test.App.Models.ProjectManagement.Project;

public sealed class Cp77ProjectReferencesTest : IDisposable
{
    private const string s_femaleWem = @"my_mod\localization\en-us\vo\line_f.wem";
    private const string s_maleWem = @"my_mod\localization\en-us\vo\line_m.wem";
    private const string s_voMap = @"my_mod\localization\en-us\voiceovermap.json";

    private readonly string _root = Directory.CreateTempSubdirectory("wkit_refs_").FullName;
    private readonly Cp77Project _project;
    private readonly Mock<ILoggerService> _logger = new();

    public Cp77ProjectReferencesTest() =>
        _project = new Cp77Project(Path.Join(_root, "Test.cpmodproj"), "Test", "Test");

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task VoiceoverMapReferencesWemFiles()
    {
        WriteVoiceoverMap();
        WriteModFile(s_femaleWem, "RIFF");
        WriteModFile(s_maleWem, "RIFF");

        var references = await GetReferencesAsync();

        Assert.Equal(new[] { s_femaleWem, s_maleWem }, references[s_voMap].Order());
        _logger.Verify(l => l.Warning(It.IsAny<string>()), Times.Never);
        _logger.Verify(l => l.Error(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(@"my_mod\localization\en-us\voiceovermap.json")]
    [InlineData("my_mod/localization/en-us/voiceovermap.json")]
    [InlineData(@"my-mod\\localization\\en-us\\voiceovermap.json")]
    public async Task ResourceFileReferencesPathsWithHyphens(string writtenPath)
    {
        File.WriteAllText(
            Path.Join(_project.ResourcesDirectory, "Test.archive.xl"),
            $"localization:\n  vomaps:\n    en-us: {writtenPath}\n");

        var references = await GetReferencesAsync();

        var expected = writtenPath.Replace(@"\\", @"\").Replace('/', '\\');
        Assert.Equal(new[] { expected }, references["Test.archive.xl"]);
    }

    private Task<Dictionary<string, List<string>>> GetReferencesAsync() =>
        _project.GetAllReferencesAsync(Mock.Of<IProgressService<double>>(), _logger.Object);

    private void WriteModFile(string relativePath, string content)
    {
        var path = Path.Join(_project.ModDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void WriteVoiceoverMap()
    {
        var voiceoverMap = new locVoiceoverMap
        {
            Entries = new CArray<locVoLineEntry>
            {
                new()
                {
                    FemaleResPath = new CResourceAsyncReference<locVoResource>(s_femaleWem, InternalEnums.EImportFlags.Soft),
                    MaleResPath = new CResourceAsyncReference<locVoResource>(s_maleWem, InternalEnums.EImportFlags.Soft)
                }
            }
        };

        var cr2W = new CR2WFile
        {
            RootChunk = new JsonResource { Root = new CHandle<ISerializable>(voiceoverMap) }
        };

        var path = Path.Join(_project.ModDirectory, s_voMap);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var stream = File.Create(path);
        using var writer = new CR2WWriter(stream);
        writer.WriteFile(cr2W);
    }
}
