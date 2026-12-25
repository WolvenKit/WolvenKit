using System;
using System.IO;
using System.Threading.Tasks;
using CP77Tools.Tasks;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using WolvenKit.Common;
using WolvenKit.Common.Model.Arguments;
using WolvenKit.Common.Services;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.Modkit.RED4;
using WolvenKit.RED4.CR2W;

namespace WolvenKit.UnitTests
{
    [TestClass]
    public class ImportTaskTests
    {
        // a font is wrapped as it is, so any content can be imported
        private const string s_importableFile = "font.ttf";

        // fbx is a known raw format, but ModTools can't import it
        private const string s_failingFile = "model.fbx";

        private DirectoryInfo _directory = null!;
        private ModTools _modTools = null!;
        private ConsoleFunctions _consoleFunctions = null!;

        [TestInitialize]
        public void Setup()
        {
            _directory = Directory.CreateDirectory(
                Path.Combine(Path.GetTempPath(), "wk-importtask-tests", Guid.NewGuid().ToString("N")));

            var logger = Mock.Of<ILoggerService>();
            var progress = Mock.Of<IProgressService<double>>();
            var hashService = Mock.Of<IHashService>();
            var archiveManager = Mock.Of<IArchiveManager>();
            var hookService = Mock.Of<IHookService>();
            var parserService = new Red4ParserService(hashService, logger, hookService);

            _modTools = new ModTools(logger, progress, hashService, parserService, archiveManager, hookService);
            _consoleFunctions = new ConsoleFunctions(
                logger,
                hashService,
                progress,
                parserService,
                _modTools,
                archiveManager,
                Options.Create(new CommonImportArgs()),
                Options.Create(new XbmImportArgs()),
                Options.Create(new GltfImportArgs()),
                Options.Create(new XbmExportArgs()),
                Options.Create(new MeshExportArgs()),
                Options.Create(new MorphTargetExportArgs()),
                Options.Create(new MlmaskExportArgs()),
                Options.Create(new WemExportArgs()),
                Options.Create(new AnimationExportArgs()));
        }

        [TestCleanup]
        public void Cleanup() => _directory.Delete(true);

        private void CreateFiles(params string[] names)
        {
            foreach (var name in names)
            {
                File.WriteAllText(Path.Combine(_directory.FullName, name), "content");
            }
        }

        private static GlobalImportArgs KeepArgs()
        {
            var args = new GlobalImportArgs();
            args.Get<CommonImportArgs>().Keep = true;
            return args;
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsTrueWhenEveryFileWasImported()
        {
            CreateFiles(s_importableFile);

            Assert.IsTrue(await _modTools.ImportFolder(_directory, new GlobalImportArgs()));
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsFalseWhenAFileFailed()
        {
            CreateFiles(s_importableFile, s_failingFile);

            Assert.IsFalse(await _modTools.ImportFolder(_directory, new GlobalImportArgs()));
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsFalseWhenABufferCouldNotBeRebuilt()
        {
            // there is no model.mesh the buffer could be written to
            CreateFiles(s_importableFile, "model.mesh.0.buffer");

            Assert.IsFalse(await _modTools.ImportFolder(_directory, KeepArgs()));
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsFalseWhenBuffersWereSkippedBecauseOutputIsInput()
        {
            CreateFiles("model.mesh", "model.mesh.0.buffer");

            // a second object for the same folder, as with import <folder> -o <folder> --keep
            var outDir = new DirectoryInfo(_directory.FullName);

            Assert.IsFalse(await _modTools.ImportFolder(_directory, KeepArgs(), outDir));
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsFalseWhenABufferBelowABaseFolderHasNoTargetFile()
        {
            var inDir = _directory.CreateSubdirectory(Path.Combine("base", "characters"));
            var outDir = _directory.CreateSubdirectory("out");
            CreateFiles(Path.Combine("base", "characters", "model.mesh.0.buffer"));

            Assert.IsFalse(await _modTools.ImportFolder(inDir, KeepArgs(), outDir));
        }

        [TestMethod]
        public async Task ImportFolder_ReturnsTrueWhenEveryBufferWasRebuilt()
        {
            // the imported font.fnt is a redengine file with one buffer
            CreateFiles(s_importableFile);
            await _modTools.ImportFolder(_directory, new GlobalImportArgs());
            CreateFiles("font.fnt.0.buffer");

            Assert.IsTrue(await _modTools.ImportFolder(_directory, KeepArgs()));
        }

        [TestMethod]
        public async Task ImportTask_ReturnsZeroWhenEveryFileInAFolderWasImported()
        {
            CreateFiles(s_importableFile);

            var exitCode = await _consoleFunctions.ImportTask([_directory], _directory, false);

            Assert.AreEqual(0, exitCode);
        }

        [TestMethod]
        public async Task ImportTask_ReturnsAnErrorWhenAFileInAFolderFailed()
        {
            CreateFiles(s_importableFile, s_failingFile);

            var exitCode = await _consoleFunctions.ImportTask([_directory], _directory, false);

            Assert.AreEqual(ConsoleFunctions.ERROR_COMPLETED_WITH_ERRORS, exitCode);
        }
    }
}
