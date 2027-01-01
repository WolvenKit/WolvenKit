using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.Common;
using WolvenKit.Common.Services;
using WolvenKit.Core.Interfaces;
using WolvenKit.IntegrationTests.Helpers;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.CR2W;
using WolvenKit.RED4.Types;
using Xunit;

namespace WolvenKit.IntegrationTests.App.Helpers;

/// <summary>
/// Moves .wem files with "Update references" enabled, and checks the voiceover maps that point to them.
/// Uses real files in a temporary project, but needs no game install.
/// </summary>
public sealed class UpdateWemReferencesIntegrationTests : IDisposable
{
    private const string OldFolder = @"my_mod\localization\en-us\vo";
    private const string NewFolder = @"my_mod\audio\dialogue";
    private const string MapPath = @"my_mod\localization\en-us\voiceovermap.json";

    private readonly string _tempRoot;
    private readonly Cp77Project _project;
    private readonly Cr2WTools _cr2WTools;
    private readonly ProjectResourceTools _tools;
    private readonly Mock<ILoggerService> _logger = new();

    public UpdateWemReferencesIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "WolvenKit_WemMoveTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);

        _project = new Cp77Project(Path.Combine(_tempRoot, "TestMod.cpmodproj"), "TestMod", "TestMod");
        _project.CreateDefaultDirectories();

        var hash = new Mock<IHashService>().Object;
        var hook = new Mock<IHookService>().Object;

        var projectManager = new Mock<IProjectManager>();
        projectManager.Setup(m => m.ActiveProject).Returns(_project);

        _cr2WTools = new Cr2WTools(_logger.Object, hash, new Red4ParserService(hash, _logger.Object, hook));
        _tools = new ProjectResourceTools(
            projectManager.Object,
            new Mock<IArchiveManager>().Object,
            _logger.Object,
            new Mock<ISettingsManager>().Object,
            _cr2WTools,
            new Mock<IProjectEvents>().Object);
    }

    /// <summary>
    /// Moves a single file. Asserts that both genders are updated, that other lines stay as they are,
    /// and that the .wem files themselves cause no errors.
    /// </summary>
    [Fact]
    public async Task MovingAWem_UpdatesVoiceoverMap()
    {
        AddWem($@"{OldFolder}\line_1.wem");
        AddWem($@"{OldFolder}\line_10.wem");
        WriteVoiceoverMap(
            ($@"{OldFolder}\line_1.wem", $@"{OldFolder}\line_1.wem"),
            ($@"{OldFolder}\line_10.wem", @"base\localization\en-us\vo\vanilla.wem"));

        await Move($@"{OldFolder}\line_1.wem", $@"{NewFolder}\renamed.wem", true);

        Assert.Equal(
            [
                ($@"{NewFolder}\renamed.wem", $@"{NewFolder}\renamed.wem"),
                ($@"{OldFolder}\line_10.wem", @"base\localization\en-us\vo\vanilla.wem")
            ],
            ReadVoiceoverMap());
        _logger.Verify(l => l.Error(It.IsAny<string>()), Times.Never);
        _logger.Verify(l => l.Error(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task MovingAFolder_UpdatesAllLines()
    {
        string[] names = ["line_1.wem", "line_2.wem", "line_3.wem"];
        foreach (var name in names)
        {
            AddWem($@"{OldFolder}\{name}");
        }

        WriteVoiceoverMap(names.Select(name => ($@"{OldFolder}\{name}", $@"{OldFolder}\{name}")).ToArray());

        await Move(OldFolder, NewFolder, true);

        Assert.Equal(names.Select(name => ($@"{NewFolder}\{name}", $@"{NewFolder}\{name}")), ReadVoiceoverMap());
    }

    [Fact]
    public async Task MovingAWem_WithoutUpdateReferences_KeepsVoiceoverMap()
    {
        AddWem($@"{OldFolder}\line_1.wem");
        WriteVoiceoverMap(($@"{OldFolder}\line_1.wem", $@"{OldFolder}\line_1.wem"));

        await Move($@"{OldFolder}\line_1.wem", $@"{NewFolder}\line_1.wem", false);

        Assert.Equal([($@"{OldFolder}\line_1.wem", $@"{OldFolder}\line_1.wem")], ReadVoiceoverMap());
    }

    /// <summary>
    /// Voiceover maps that were converted to json are text files in the raw folder
    /// </summary>
    [Fact]
    public async Task MovingAWem_UpdatesConvertedJsonInRawFolder()
    {
        AddWem($@"{OldFolder}\line_1.wem");
        var jsonPath = Path.Combine(_project.RawDirectory, $"{MapPath}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
        await File.WriteAllTextAsync(jsonPath, $"\"$value\": \"{$@"{OldFolder}\line_1.wem".Replace(@"\", @"\\")}\"");

        await Move($@"{OldFolder}\line_1.wem", $@"{NewFolder}\line_1.wem", true);

        Assert.Equal($"\"$value\": \"{$@"{NewFolder}\line_1.wem".Replace(@"\", @"\\")}\"",
            (await File.ReadAllTextAsync(jsonPath)).Trim());
    }

    /// <summary>
    /// The reference is a direct property of the json's root object, instead of an entry in a list
    /// </summary>
    [Fact]
    public async Task MovingAFile_UpdatesReferenceInJsonRoot()
    {
        var jsonAbsPath = Path.Combine(_project.ModDirectory, @"my_mod\direct_reference.json");
        var root = new gsmMainQuest
        {
            QuestFile = new CResourceAsyncReference<questQuestResource>($@"{OldFolder}\line_1.wem")
        };
        AddWem($@"{OldFolder}\line_1.wem");
        Assert.True(_cr2WTools.WriteCr2W(
            new CR2WFile { RootChunk = new JsonResource { Root = new CHandle<ISerializable>(root) } }, jsonAbsPath));

        await Move($@"{OldFolder}\line_1.wem", $@"{NewFolder}\line_1.wem", true);

        var json = Assert.IsType<JsonResource>(_cr2WTools.ReadCr2W(jsonAbsPath).RootChunk);
        Assert.Equal($@"{NewFolder}\line_1.wem",
            Assert.IsType<gsmMainQuest>(json.Root.Chunk).QuestFile.DepotPath.GetResolvedText());
    }

    private Task Move(string from, string to, bool updateReferences) =>
        _tools.MoveAndRefactorAsync(from, to, _project.ModDirectory, updateReferences);

    private void AddWem(string relativePath)
    {
        var absolutePath = Path.Combine(_project.ModDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        File.WriteAllText(absolutePath, "RIFF dummy");
    }

    private void WriteVoiceoverMap(params (string Female, string Male)[] lines)
    {
        var map = new locVoiceoverMap();
        foreach (var (female, male) in lines)
        {
            map.Entries.Add(new locVoLineEntry
            {
                StringId = (ulong)(map.Entries.Count + 1),
                FemaleResPath = new CResourceAsyncReference<locVoResource>(female),
                MaleResPath = new CResourceAsyncReference<locVoResource>(male)
            });
        }

        var file = new CR2WFile { RootChunk = new JsonResource { Root = new CHandle<ISerializable>(map) } };
        Assert.True(_cr2WTools.WriteCr2W(file, Path.Combine(_project.ModDirectory, MapPath)));
    }

    private (string?, string?)[] ReadVoiceoverMap()
    {
        var file = _cr2WTools.ReadCr2W(Path.Combine(_project.ModDirectory, MapPath));
        var json = Assert.IsType<JsonResource>(file.RootChunk);
        return Assert.IsType<locVoiceoverMap>(json.Root.Chunk).Entries
            .Select(e => (e.FemaleResPath.DepotPath.GetResolvedText(), e.MaleResPath.DepotPath.GetResolvedText()))
            .ToArray();
    }

    public void Dispose()
    {
        try
        {
            RecentProjectsTestCleanup.RemoveProjectsUnder(_tempRoot);
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch { /* best effort */ }
    }
}
