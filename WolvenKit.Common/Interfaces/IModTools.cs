using System.IO;
using System.Threading.Tasks;
using WolvenKit.Common.Model;
using WolvenKit.Common.Model.Arguments;
using WolvenKit.RED4.Archive;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;

namespace WolvenKit.Common.Interfaces
{
    public interface IModTools
    {
        public bool Build(DirectoryInfo inPath);
        public bool Pack(DirectoryInfo infolder, DirectoryInfo outpath, string? modname = null);
        public bool InstallFiles(DirectoryInfo packedDirectory, DirectoryInfo gameDirectory, bool installToHot = false);

        public Task<bool> Import(RedRelativePath rawRelative, GlobalImportArgs args, DirectoryInfo? outDir = null,
            bool showVerboseLogOutput = false);
        public Task<bool> ImportFolder(DirectoryInfo inDir, GlobalImportArgs args, DirectoryInfo? outDir = null);


        public bool Export(FileInfo cr2wfile, GlobalExportArgs args, DirectoryInfo basedir,
            DirectoryInfo? rawoutdir = null, ECookedFileFormat[]? forcebuffers = null);

        bool RebuildBuffer(RedRelativePath rawRelativePath, DirectoryInfo outDir);

        void ExtractAll(ICyberGameArchive ar, DirectoryInfo outDir, string? pattern = null, string? regex = null, bool decompressBuffers = false);
        Task ExtractAllAsync(ICyberGameArchive ar, DirectoryInfo outDir, string? pattern = null, string? regex = null, bool decompressBuffers = false);

        public bool UncookSingle(
            ICyberGameArchive archive,
            ulong hash,
            DirectoryInfo outDir,
            GlobalExportArgs args,
            DirectoryInfo? rawOutDir = null,
            ECookedFileFormat[]? forceBuffers = null,
            bool serialize = false);

        public Task<bool> UncookSingleAsync(
            ICyberGameArchive archive,
            ulong hash,
            DirectoryInfo outDir,
            GlobalExportArgs args,
            DirectoryInfo? rawOutDir = null,
            ECookedFileFormat[]? forceBuffers = null,
            bool serialize = false);

        void UncookAll(
            ICyberGameArchive ar,
            DirectoryInfo outDir,
            GlobalExportArgs args,
            bool unbundle = false,
            string? pattern = null,
            string? regex = null,
            DirectoryInfo? rawOutDir = null,
            ECookedFileFormat[]? forceBuffers = null,
            bool serialize = false);


        public Task<string> ConvertToJsonAsync(string infile, bool skipHeader = false);
        public Task ConvertToJsonAsync(Stream stream, string infile, bool skipHeader = false);
        public Task<bool> ConvertToJsonAndWriteAsync(string infile, DirectoryInfo outputDirInfo);

        public bool ConvertFromJsonAndWrite(string absoluteFilePath, string absoluteDestFolder,
            string? destFileName = null);

        public bool ConvertFromJsonAndWrite(FileInfo fileInfo, DirectoryInfo outputDirInfo,
            string? destFileName = null);

        public Task<bool> ConvertFromJsonAndWriteAsync(string absoluteFilePath, string absoluteDestFolder,
            string? destFileName = null);

        public Task<bool> ConvertFromJsonAndWriteAsync(FileInfo fileInfo, DirectoryInfo outputDirInfo,
            string? destFileName = null);

        public bool ExportEntity(CR2WFile entFile, CName appearance, FileInfo outfile);
        public bool ExportMaterials(CR2WFile cr2w, FileInfo outfile, MeshExportArgs meshExportArgs);

        /// <summary>
        /// Decodes the animations of an .anims file into <paramref name="gltfModel"/> (with the rig as the skin
        /// "Armature" when <paramref name="includeRig"/> is set), as the glTF export does. Messages go to
        /// <paramref name="logger"/> when given, else to the app's log.
        /// </summary>
        public bool GetAnimation(CR2WFile animsFile, CR2WFile rigFile, string animsFileName, ref SharpGLTF.Schema2.ModelRoot gltfModel,
            bool includeRig = true, bool additiveAddRelative = true, bool incRootMotion = true,
            WolvenKit.Core.Interfaces.ILoggerService? logger = null);

        public void ClearFileLookup();
    }

}
