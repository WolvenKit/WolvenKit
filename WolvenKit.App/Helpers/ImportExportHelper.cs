using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using WolvenKit.App.Services;
using WolvenKit.Common;
using WolvenKit.Common.Extensions;
using WolvenKit.Common.Interfaces;
using WolvenKit.Common.Model;
using WolvenKit.Common.Model.Arguments;
using WolvenKit.Common.Services;
using WolvenKit.Core.Extensions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Helpers;
using WolvenKit.Modkit.RED4;
using WolvenKit.RED4.Archive;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.CR2W;
using WolvenKit.RED4.Types;
using EFileReadErrorCodes = WolvenKit.RED4.Archive.IO.EFileReadErrorCodes;

namespace WolvenKit.App.Helpers;

public partial class ImportExportHelper
{
    private readonly ILoggerService _loggerService;
    private readonly IProjectManager _projectManager;
    private readonly ISettingsManager _settingsManager;
    private readonly IPluginService _pluginService;
    private readonly IModTools _modTools;
    private readonly IHookService _hookService;

    public ImportExportHelper(
        ILoggerService loggerService,
        IProjectManager projectManager,
        ISettingsManager settingsManager,
        IPluginService pluginService,
        IModTools modTools,
        IHookService hookService)
    {
        _loggerService = loggerService;
        _projectManager = projectManager;
        _settingsManager = settingsManager;
        _pluginService = pluginService;
        _modTools = modTools;
        _hookService = hookService;
    }

    #region FinalizeArgs

    public bool Finalize(GlobalExportArgs args) =>
        Finalize(args.Get<GeneralExportArgs>()) &&
        Finalize(args.Get<MeshExportArgs>());

    public bool Finalize(GeneralExportArgs args)
    {
        args.MaterialRepositoryPath = _settingsManager.MaterialRepositoryPath;

        return true;
    }

    public bool Finalize(MeshExportArgs args)
    {
        args.MaterialRepo = _settingsManager.MaterialRepositoryPath;

        return true;
    }

    public bool Finalize(ImportArgs mainArgs, GlobalImportArgs args) =>
        mainArgs is not ReImportArgs || Finalize(args.Get<ReImportArgs>());

    public bool Finalize(ReImportArgs args)
    {
        if (_projectManager.ActiveProject is not { } proj)
        {
            _loggerService.Error("No project loaded");
            return false;
        }

        if (!_pluginService.IsInstalled(EPlugin.redmod))
        {
            _loggerService.Error("Redmod plugin needs to be installed to import animations");
            return false;
        }

        args.Depot = proj.ModDirectory;
        args.RedMod = Path.Combine(_settingsManager.GetRED4GameRootDir(), "tools", "redmod", "bin", "redMod.exe");

        return true;
    }

    #endregion FinalizeArgs

    #region RedMod

    /// <summary>
    ///  Exports a file from the depot to the outDir with REDmod
    /// </summary>
    /// <param name="depot"></param>
    /// <param name="inputFile"></param>
    /// <param name="outDirectory"></param>
    /// <returns></returns>
    public async Task<bool> Export(DirectoryInfo depot, FileInfo inputFile, DirectoryInfo outDirectory, MeshExportArgs meshExportArgs)
    {
        var redModPath = Path.Combine(_settingsManager.GetRED4GameRootDir(), "tools", "redmod", "bin", "redMod.exe");
        if (!File.Exists(redModPath))
        {
            _loggerService.Error("redMod.exe not found");
            return false;
        }

        var redRelative = new RedRelativePath(depot, inputFile.GetRelativePath(depot));
        var outputPath = new RedRelativePath(outDirectory, inputFile.GetRelativePath(depot)).ChangeExtension(EConvertableOutput.fbx.ToString());
        var xmlPath = new RedRelativePath(outDirectory, inputFile.GetRelativePath(depot)).ChangeExtension("xml");

        var outDir = new FileInfo(outputPath.FullPath).Directory;
        Directory.CreateDirectory(outDir.NotNull().FullName);
        await File.WriteAllTextAsync(xmlPath.FullPath, "");

        var args = RedMod.GetExportArgs(depot, redRelative.RelativePath, new FileInfo(outputPath.FullPath));
        var result = await ExecuteAsync(redModPath, args);

        if (result && meshExportArgs.withMaterials)
        {
            await using var fs = File.Open(inputFile.FullName, FileMode.Open);
            using var cr = new CR2WReader(fs);

            if (cr.ReadFile(out var cr2w) != EFileReadErrorCodes.NoError)
            {
                throw new Exception();
            }
            _modTools.ExportMaterials(cr2w!, outputPath.ToFileInfo(), meshExportArgs);
        }

        return result;
    }

    /// <summary>
    /// Imports a file to the depot
    /// </summary>
    /// <param name="depot"></param>
    /// <param name="inputRelative"></param>
    /// <returns></returns>
    public async Task<bool> Import(DirectoryInfo depot, RedRelativePath inputRelative)
    {
        var redModPath = Path.Combine(_settingsManager.GetRED4GameRootDir(), "tools", "redmod", "bin", "redMod.exe");
        if (!File.Exists(redModPath))
        {
            _loggerService.Error("redMod.exe not found");
            return false;
        }

        var inputPath = new FileInfo(inputRelative.FullPath);
        var outputPath = inputRelative.ChangeBaseDir(depot).ChangeExtension(ERedExtension.mesh.ToString());

        var outDir = new FileInfo(outputPath.FullPath).Directory;
        Directory.CreateDirectory(outDir.NotNull().FullName);

        var args = RedMod.GetImportArgs(depot, inputPath, outputPath.RelativePath);
        return await ExecuteAsync(redModPath, args);
    }

    private async Task<bool> ExecuteAsync(string redModPath, string args)
    {
        var workingDir = Path.GetDirectoryName(redModPath);

        _loggerService.Info($"WorkDir: {workingDir}");
        _loggerService.Info($"Running commandlet: {args}");
        return await ProcessUtil.RunProcessAsync(redModPath, args, workingDir);
    }

    #endregion RedMod

    /// <summary>
    /// Clears the lookup table for already exported file.
    /// </summary>
    public void ClearFileLookup() => _modTools.ClearFileLookup();

    public async Task<bool> Export(FileInfo cr2wFile, GlobalExportArgs args, DirectoryInfo basedir, DirectoryInfo? rawoutdir = null, ECookedFileFormat[]? forcebuffers = null) =>
        await Task.Run(async () =>
        {
            _hookService.OnExport(ref cr2wFile, ref args);
            if (args.Get<MeshExportArgs>().MeshExporter == MeshExporterType.REDmod)
            {
                return await Export(basedir, cr2wFile, rawoutdir!, args.Get<MeshExportArgs>());
            }

            return _modTools.Export(cr2wFile, args, basedir, rawoutdir, forcebuffers);
        });

    public async Task<bool> Import(RedRelativePath rawRelative, GlobalImportArgs args, DirectoryInfo? outDir = null)
    {
        _hookService.OnPreImport(ref rawRelative, ref args, ref outDir);
        if (rawRelative.Extension == ERawFileFormat.fbx.ToString())
        {
            return await Import(outDir!, rawRelative);
        }

        return await _modTools.Import(rawRelative, args, outDir, _settingsManager.ShowVerboseLogOutput);
        //_hookService.OnPostImport(ref cr2wFile, ref args);
    }

    /// <summary>
    /// Imports the textures that <see cref="InkatlasImageGenerator.GenerateAtlas"/> writes, with the settings for UI
    /// textures. Overwrites existing .xbm files.
    /// </summary>
    /// <returns>True if all textures were imported</returns>
    public bool ImportInkatlasTextures(string relativeSourcePath, string atlasFileName)
    {
        if (_projectManager.ActiveProject is not { } project)
        {
            _loggerService.Error("No project loaded");
            return false;
        }

        var success = true;
        foreach (var pngPath in InkatlasImageGenerator.GetRelativePngPaths(relativeSourcePath, atlasFileName))
        {
            var xbmArgs = CommonFunctions.TextureSetupFromTextureGroup(Enums.GpuWrapApieTextureGroup.TEXG_Generic_UI);
            xbmArgs.PremultiplyAlpha = true;

            try
            {
                // Texture imports complete synchronously
                success &= Import(
                    new RedRelativePath(new DirectoryInfo(project.RawDirectory), pngPath),
                    new GlobalImportArgs().Register(xbmArgs),
                    new DirectoryInfo(project.ModDirectory)
                ).GetAwaiter().GetResult();
            }
            catch (Exception e)
            {
                _loggerService.Error($"Could not import {pngPath}");
                _loggerService.Error(e);
                success = false;
            }
        }

        return success;
    }

    public static bool CanExportFilepath(string filePath) => Enum.TryParse<ECookedFileFormat>(Path.GetExtension(filePath).TrimStart('.'), out var _);

    public static bool CanImportFilepath(string filePath)
    {
        var fileExtension = Path.GetExtension(filePath).TrimStart('.');
        if (!RawFileFormatParser.TryParse(fileExtension, out var format))
        {
            return false;
        }

        switch (format)
        {
            // masklist items
            case ERawFileFormat.png:
                var masklistPath  = (Path.GetDirectoryName(filePath)?? "").Replace("_layers", ".masklist");
                return !File.Exists(masklistPath) && !filePath.Contains($".inkatlas{Path.DirectorySeparatorChar}");
            // morphtarget texturesF
            case ERawFileFormat.dds:
                var parentDirName = new DirectoryInfo(Path.GetDirectoryName(filePath) ?? string.Empty).Name;
                var morphtargetFolderName = NumberedDdsFileRegex().Replace(Path.GetFileName(filePath), "textures");
                return parentDirName != morphtargetFolderName;
            default:
                return true;
        }
    }

    // for checking if a dds file is part of a morphtarget
    [GeneratedRegex("\\d+\\.dds$")]
    private static partial Regex NumberedDdsFileRegex();
}
