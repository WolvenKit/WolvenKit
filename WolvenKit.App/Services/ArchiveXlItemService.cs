using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.Common.Services;
using WolvenKit.Core;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Interfaces.Extensions;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;
using YamlDotNet.RepresentationModel;
using ArchiveXlHelper = WolvenKit.Modkit.Resources.ArchiveXlHelper;

namespace WolvenKit.App.Services;

/// <summary>
/// Created by <see cref="WolvenKit.App.ViewModels.Dialogs.AddArchiveXlFilesDialogViewModel"/>
/// </summary>
public class ArchiveXlClothingItem
{
    public string ItemName { get; init; } = string.Empty;
    public EquipmentItemSlot Slot { get; init; } = EquipmentItemSlot.None;
    public EquipmentItemSubSlot SubSlot { get; init; } = EquipmentItemSubSlot.None;
    public EquipmentExSlot EqExSlot { get; init; } = EquipmentExSlot.None;
    public bool TagsHideInFpp { get; init; }
    public bool TagsForceHair { get; init; }

    /// <summary>
    /// Size tag (<see cref="GarmentSupportTag"/>)
    /// </summary>
    public GarmentSupportTags GarmentSupportTag { get; init; }

    public List<ArchiveXlHidingTags> HidingTags { get; init; } = [];

    public string ItemFileName => ItemName.ToArchiveFileName();

    /// <summary>
    /// modderName/equipment/slot/projectName
    /// </summary>
    /// <example><code>
    /// tutorial/equipment/head/paper_bag
    /// </code></example>
    public string FilesRelPath { get; set; } = string.Empty;

    /// <summary>
    /// Re-uses the path of the first .csv in project. Otherwise, will write to modderName/projectName
    /// </summary>
    /// <example><code>
    /// tutorial/paper_bag
    /// </code></example>
    public string ControlFilesRelPath { get; set; } = string.Empty;

    public string TranslationFileRelPath { get; set; } = string.Empty;

    public string RootEntityPath { get; set; } = string.Empty;
    public string MeshEntityPath { get; set; } = string.Empty;
    public string AppFilePath { get; set; } = string.Empty;
    public string FactoryFilePath { get; set; } = string.Empty;
    public string XlFilePath { get; set; } = string.Empty;
    public string YamlFilePath { get; set; } = string.Empty;
    public string InkatlasPath { get; set; } = string.Empty;

    /// <summary>
    /// Variants for dynamic appearances, e.g. [black, white, red]
    /// </summary>
    public List<string> Variants { get; init; } = [];


    /// <summary>
    /// Secondary variants for dynamic appearances, e.g. [samurai, witcher, galaxy]
    /// </summary>
    public List<string> SecondaryVariants { get; init; } = [];

    /// <summary>
    /// Toggles for dynamic appearances (to generate entries in .app and .ent)
    /// </summary>
    public List<string> Toggles { get; init; } = [];
    public List<string> MeshesFromProject { get; set; } = [];

    public string? PrimaryAppearanceMesh { get; set; } = string.Empty;
    public string? SecondaryAppearanceMesh { get; set; } = string.Empty;


    public static readonly YamlSequenceNode StatModifiers = new(
        new YamlScalarNode("!append Quality.IconicItem"),
        new YamlScalarNode("!append Character.ScaleToPlayerLevel")
    );

    // Build statModifierGroups sequence
    public static readonly YamlSequenceNode StatModifierGroups = new(
        new YamlScalarNode("!append-once Items.IconicQualityRandomization")
    );

    public string[] GetAllVariants()
    {
        if (SecondaryVariants.Count == 0)
        {
            return [.. Variants];
        }

        return
        [
            .. Variants.SelectMany(variant =>
                SecondaryVariants.Select(secondary => $"{variant}_{secondary}"))
        ];
    }

    private string _appearanceName = "";

    public string GetAppearanceName()
    {
        if (!string.IsNullOrEmpty(_appearanceName))
        {
            return _appearanceName;
        }

        var itemNameBase = Toggles.Aggregate($"{ItemFileName}",
            (current, toggle) => $"{current}_{toggle}_$({toggle})") ?? "FAILED_GENERATING_ITEM_NAME";

        var itemNameAppearance = "$(base_color)";
        if (SecondaryVariants.Count > 0)
        {
            itemNameAppearance = "$(base_color)+$(secondary)";
        }

        _appearanceName = $"{itemNameBase}_!{itemNameAppearance}";
        return _appearanceName;
    }

    private static IEnumerable<string> GenerateAppearanceNames(
        string template,
        IEnumerable<string> toggleNames)
    {
        var toggleList = toggleNames?.Where(name => !string.IsNullOrEmpty(name)).ToList() ?? new List<string>();

        // If no toggles, just return the template as-is.
        if (!toggleList.Any())
        {
            yield return template;
            yield break;
        }

        // Start with one empty combination (a dictionary of chosen values)
        IEnumerable<Dictionary<string, string>> combinations = new[] { new Dictionary<string, string>() };

        // For each toggle, cross‑join with the two possible values ("on", "off")
        combinations = toggleList.Aggregate(combinations, (current, toggle) => current.SelectMany(existing =>
            new[] { "on", "off" }.Select(value =>
            {
                var newCombo = new Dictionary<string, string>(existing) { [toggle] = value };
                return newCombo;
            })));

        // For each combination, replace placeholders in the template
        foreach (var combo in combinations)
        {
            var result = combo.Aggregate(template, (current, kvp) => current.Replace($"$({kvp.Key})", kvp.Value));

            yield return result;
        }
    }


    private List<CName> _appearanceNames = [];

    public List<CName> GetAppearanceNames()
    {
        if (_appearanceNames.Count > 0)
        {
            return _appearanceNames;
        }

        _appearanceNames = GenerateAppearanceNames(GetAppearanceName().Split("!").First(), Toggles)
            .Select(s => (CName)s).ToList();

        return _appearanceNames;
    }
}

public partial class ArchiveXlItemService
{
    private readonly ISettingsManager _settingsManager;
    private readonly IProjectManager _projectManager;
    private readonly IAppArchiveManager _archiveManager;
    private readonly ProjectResourceTools _projectResourceTools;
    private readonly ILoggerService _logger;
    private readonly INotificationService _notificationService;
    private readonly Cr2WTools _cr2WTools;
    private readonly ImportExportHelper _importExportHelper;

    public ArchiveXlItemService(
        ISettingsManager settingsManager,
        IProjectManager projectManager,
        Cr2WTools cr2WTools,
        IAppArchiveManager archiveManager,
        ProjectResourceTools projectResourceTools,
        ILoggerService logger,
        INotificationService notificationService,
        ImportExportHelper importExportHelper
    )
    {
        _settingsManager = settingsManager;
        _projectManager = projectManager;
        _cr2WTools = cr2WTools;
        _logger = logger;
        _archiveManager = archiveManager;
        _projectResourceTools = projectResourceTools;
        _notificationService = notificationService;
        _importExportHelper = importExportHelper;
    }

    /// gets modder name from project or settings
    private string GetModderName()
    {
        if (!string.IsNullOrEmpty(_projectManager.ActiveProject?.Author?.ToArchiveFileName()))
        {
            return _projectManager.ActiveProject.Author.ToArchiveFileName();
        }

        var modderName = _settingsManager.ModderName?.ToArchiveFileName();


        if (string.IsNullOrEmpty(modderName))
        {
            return "wolvenkit_user";
        }


        return modderName;
    }

    public void CreateEquipmentItem(ArchiveXlClothingItem clothingItemData)
    {
        if (_projectManager.ActiveProject is not { } activeProject)
        {
            throw new WolvenKitException(0x4003,
                "You need a Wolvenkit project to use this feature");
        }

        var projectFiles = activeProject.ModFiles.ToList();

        SetPathsAndCreateDirectories(clothingItemData, activeProject);

        EnsureVariantValidity(clothingItemData, activeProject);

        AddRootEntity(clothingItemData, activeProject);

        RegisterInFactory(clothingItemData, activeProject);

        RegisterInXlFile(clothingItemData, activeProject);

        CreatePlaceholderIcons(clothingItemData, activeProject);

        AddMeshEntity(clothingItemData, activeProject);

        AddAppFile(clothingItemData, activeProject);

        CreateYamlEntry(clothingItemData, activeProject);

        RegisterInTranslationFile(clothingItemData, activeProject);

        var newFiles = activeProject.ModFiles.Where(f => !projectFiles.Contains(f)).ToList();
        if (newFiles.Count == 0)
        {
            _notificationService.Success(
                $"Your ArchiveXL item {clothingItemData.ItemFileName} has been updated.");
            _logger.Success($"Your ArchiveXL item {clothingItemData.ItemFileName} has been updated.");
            return;
        }

        _notificationService.Success(
            $"Your ArchiveXL item for {clothingItemData.Slot} has been created. See the log for detail.");
        _logger.Success($"Your ArchiveXL item for {clothingItemData.Slot} has been created.");
        _logger.Success($"The following files were added:\n\t{string.Join("\n\t", newFiles)}");
        _logger.Success($"You can learn more about this process here:\n\t{WikiLinks.AddingNewItems}");

    }

    /// <summary>
    /// Sets default paths in itemData and creates folders if necessary.
    /// </summary>
    private void SetPathsAndCreateDirectories(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {

        // Items go into moddername/equipment/itemdataslot/projectname
        clothingItemData.FilesRelPath = Path.Join(
            GetModderName(),
            "equipment",
            clothingItemData.Slot.ToString().Replace("outer_", "").Replace("inner_", ""),
            clothingItemData.ItemFileName
        ).ToArchiveFilePath();

        // Control files go into the folder of any existing csv file in the project, or the default path
        clothingItemData.ControlFilesRelPath =
            activeProject.ModFiles.Where(f => f.HasFileExtension("csv")).Select(Path.GetDirectoryName).FirstOrDefault()
            ?? Path.Join(
                GetModderName(),
                activeProject.ModName,
                clothingItemData.ItemFileName
            ).ToArchiveFilePath();


        // Now write paths into the item data
        clothingItemData.RootEntityPath = Path.Combine(clothingItemData.ControlFilesRelPath,
            $"_root_entity.ent").ToArchiveFilePath();
        if (activeProject.ModFiles.FirstOrDefault(f => f.EndsWith("_root_entity.ent")) is string existingRoot)
        {
            clothingItemData.RootEntityPath = existingRoot;
        }

        clothingItemData.AppFilePath = Path.Combine(clothingItemData.ControlFilesRelPath,
            $"_application.app").ToArchiveFilePath();
        if (activeProject.ModFiles.FirstOrDefault(f => f.EndsWith("_application.app")) is string existingApp)
        {
            clothingItemData.AppFilePath = existingApp;
        }

        clothingItemData.MeshEntityPath = Path.Combine(clothingItemData.ControlFilesRelPath,
            $"_{clothingItemData.ItemFileName}_mesh_entity.ent").ToArchiveFilePath();

        clothingItemData.InkatlasPath = Path.Combine(clothingItemData.ControlFilesRelPath,
            $"{clothingItemData.ItemFileName}_icons.inkatlas").ToArchiveFilePath();

        // If we have more than one .yaml file under resources, create a new one, otherwise append
        var yamlFiles = activeProject.ResourceFiles.Where(f => f.HasFileExtension("yaml")).ToList();
        if (yamlFiles.Count == 1)
        {
            clothingItemData.YamlFilePath = yamlFiles.First();
        }
        else
        {
            clothingItemData.YamlFilePath = Path.Join(
                activeProject.GetRelativeResourceTweakDirectory(),
                GetModderName(),
                $"{activeProject.ModName}.yaml"
            ).ToOsFilePath();
        }

        if (activeProject.ModFiles.Where(p => p.HasFileExtension(".json")).ToList() is { Count: 1 } list)
        {
            clothingItemData.TranslationFileRelPath = list.First();
        }
        else
        {
            clothingItemData.TranslationFileRelPath =
                Path.Combine(clothingItemData.ControlFilesRelPath, "i18n", "en_us.json");
        }

        var xlFiles = activeProject.ResourceFiles.Where(f => f.HasFileExtension("xl")).ToList();
        clothingItemData.XlFilePath =
            xlFiles.Count == 1 ? xlFiles.First() : $"{activeProject.ModName.ToArchiveFileName()}.archive.xl";

        var relativeFactoryPath = Path.Combine(clothingItemData.ControlFilesRelPath, "factory.csv");
        if (activeProject.ModFiles.Where(f => f.HasFileExtension("csv")).ToList() is { Count: 1 } l)
        {
            relativeFactoryPath = l.First();
        }

        clothingItemData.FactoryFilePath = relativeFactoryPath;


        Directory.CreateDirectory(Path.Combine(activeProject.ModDirectory, clothingItemData.FilesRelPath));
        Directory.CreateDirectory(Path.Combine(activeProject.ModDirectory, clothingItemData.ControlFilesRelPath));

        if (Path.GetDirectoryName(clothingItemData.YamlFilePath) is string parentPath)
        {
            Directory.CreateDirectory(Path.Combine(activeProject.ResourcesDirectory, parentPath));
        }
    }

    /// <summary>
    /// If necessary, adds .csv and .json file to the generated .xl file.
    /// </summary>
    private void RegisterInXlFile(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var xlFileAbsPath = Path.Join(activeProject.ResourcesDirectory, clothingItemData.XlFilePath);
        var xlFileContent = YamlHelper.ReadYamlAsNodes(xlFileAbsPath) ?? new YamlMappingNode();

        /*
         * Make sure the factory exists
         */

        if (xlFileContent.Children.TryGetValue("factories", out var facNode) && facNode is YamlSequenceNode factoryNode)
        {
            if (!factoryNode.Children.Contains(clothingItemData.FactoryFilePath))
            {
                factoryNode.Children.Add(clothingItemData.FactoryFilePath);
            }
        }
        else
        {
            xlFileContent.Children.Add("factories", new YamlSequenceNode() { clothingItemData.FactoryFilePath });
        }

        var onscreensNode = YamlHelper.EnsureNestedMapping(xlFileContent, "localization", "onscreens");
        YamlHelper.AddToScalarOrSequence(onscreensNode, "en-us", clothingItemData.TranslationFileRelPath,
            StringComparison.OrdinalIgnoreCase);

        YamlHelper.WriteYaml(xlFileAbsPath, xlFileContent);
    }

    /// <summary>
    /// Creates .csv factory file if it doesn't exist, or re-uses existing one (if exactly one file exists).
    /// Will add factory entry mapping (entityName => rootFilePath) if it doesn't exist yet.
    /// </summary>
    private void RegisterInFactory(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var absoluteFactoryPath = Path.Combine(activeProject.ModDirectory, clothingItemData.FactoryFilePath);

        // check if factory file exists in project folder, create if not
        var cr2W = _cr2WTools.ReadCr2WNoException(absoluteFactoryPath) ??
                   new CR2WFile()
                   {
                       RootChunk = new C2dArray()
                       {
                           Headers = ["name", "path", "preload"], CompiledHeaders = ["name", "path", "preload"]
                       }
                   };

        var itemName = $"{clothingItemData.ItemFileName}_factory_name";

        if (cr2W.RootChunk is not C2dArray factory)
        {
            _notificationService.Error("Couldn't add factory entries. See the log for detail.");
            _logger.Error(string.Join(",\n\t", [
                $"Failed when adding to factory {clothingItemData.FactoryFilePath}. Add an entry to CompiledData by hand:",
                $"[0] = {itemName}",
                $"[1] = {clothingItemData.RootEntityPath}",
                $"[2] = true"
            ]));
            return;
        }

        if (factory.CompiledData.Any(item => item.Count > 0 && item[0].GetString() == itemName))
        {
            _logger.Info($"Factory entry for {itemName} already exists.");
            return;
        }

        factory.CompiledData.Add(new CArray<CString>([
            itemName, // name
            clothingItemData.RootEntityPath, // path
            "true" // preload
        ]));

        // write factory back
        _cr2WTools.WriteCr2W(cr2W, absoluteFactoryPath);

    }

    /// <summary>
    /// If IsCollectMeshAppearances was checked in the dialog, read appearance name from mesh(es).
    /// If it was not set, PrimaryAppearanceMesh will be empty.
    /// </summary>
    private void EnsureVariantValidity(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        if (!string.IsNullOrEmpty(clothingItemData.PrimaryAppearanceMesh) &&
            activeProject.ModFiles.Contains(clothingItemData.PrimaryAppearanceMesh!))
        {
            var appearanceNames = _projectResourceTools.GetAppearanceNames(clothingItemData.PrimaryAppearanceMesh);
            if (appearanceNames.Count > 0)
            {
                clothingItemData.Variants.Clear();
                clothingItemData.Variants.AddRange(appearanceNames.Select(s => s.ToArchiveFileName()));
            }
        }

        // make sure we always have at least one appearance
        if (clothingItemData.Variants.Count == 0)
        {
            clothingItemData.Variants.Add("default");
        }

        if (string.IsNullOrEmpty(clothingItemData.SecondaryAppearanceMesh) ||
            !activeProject.ModFiles.Contains(clothingItemData.SecondaryAppearanceMesh!))
        {
            return;
        }

        var secondaryAppearances =
            _projectResourceTools.GetAppearanceNames(clothingItemData.SecondaryAppearanceMesh);

        if (secondaryAppearances.Count > 0)
        {
            clothingItemData.SecondaryVariants.Clear();
            clothingItemData.SecondaryVariants.AddRange(secondaryAppearances.Select(s => s.ToArchiveFileName()));
        }

        if (clothingItemData.SecondaryVariants.Count == 0)
        {
            clothingItemData.SecondaryVariants.Add("default");
        }
    }

    /// <summary>
    /// Creates translation file entries generated from description, display name and variants.
    /// Will re-use existing i18n file if it exists - entries will be appended, but not overwritten.
    /// </summary>
    private void RegisterInTranslationFile(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var absPath = Path.Combine(activeProject.ModDirectory, clothingItemData.TranslationFileRelPath);

        var cr2W = new CR2WFile()
        {
            RootChunk = new JsonResource()
            {
                Root = new CHandle<ISerializable>() { Chunk = new localizationPersistenceOnScreenEntries() }
            }
        };

        if (File.Exists(absPath) && _cr2WTools.ReadCr2W(absPath) is CR2WFile f)
        {
            cr2W = f;
        }

        if (cr2W.RootChunk is not JsonResource json ||
            json.Root.Chunk is not localizationPersistenceOnScreenEntries locEntries)
        {
            _logger.Error($"Failed to open or create translation file {clothingItemData.TranslationFileRelPath}");
            _notificationService.Error(
                $"Failed to open or create translation file {clothingItemData.TranslationFileRelPath}");
            return;
        }

        var nameSuffix = "$(base_color)";
        if (clothingItemData.SecondaryVariants.Count > 0)
        {
            nameSuffix = $"{nameSuffix}_$(secondary)";
        }

        var displayName = $"{clothingItemData.ItemFileName}_i18n_{nameSuffix}";
        var description = $"{clothingItemData.ItemFileName}_i18n_desc";

        var entryList = locEntries.Entries.ToList();

        if (entryList.All(e => e.SecondaryKey != description))
        {
            entryList.Add(new localizationPersistenceOnScreenEntry()
            {
                SecondaryKey = description,
                FemaleVariant = $"{clothingItemData.ItemName} description".ToHumanFriendlyString(),
            });
        }

        foreach (var variant in clothingItemData.Variants)
        {
            var translationString = displayName.Replace("$(base_color)", variant);
            if (clothingItemData.SecondaryVariants.Count > 0)
            {
                foreach (var secondary in clothingItemData.SecondaryVariants)
                {
                    var translationString2 = translationString.Replace("$(secondary)", secondary);
                    if (entryList.All(e => e.SecondaryKey != translationString2))
                    {
                        entryList.Add(new localizationPersistenceOnScreenEntry()
                        {
                            SecondaryKey = translationString2,
                            FemaleVariant = $"{clothingItemData.ItemName} ({variant} {secondary})"
                                .ToHumanFriendlyString(),
                        });
                    }
                }
            }
            else
            {
                if (entryList.All(e => e.SecondaryKey != translationString))
                {
                    entryList.Add(new localizationPersistenceOnScreenEntry()
                    {
                        SecondaryKey = translationString,
                        FemaleVariant = $"{clothingItemData.ItemName} ({variant})".ToHumanFriendlyString(),
                    });
                }
            }

        }

        locEntries.Entries.Clear();
        foreach (var entry in entryList)
        {
            locEntries.Entries.Add(entry);
        }

        _cr2WTools.WriteCr2W(cr2W, absPath);

    }

    /// <summary>
    /// Creates an inkatlas with a dummy icon for each variant. Will do nothing if file exists.
    /// </summary>
    private void CreatePlaceholderIcons(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var absoluteInkatlasPath = Path.Combine(activeProject.ModDirectory, clothingItemData.InkatlasPath);

        if (File.Exists(absoluteInkatlasPath) && _cr2WTools.ReadCr2WNoException(absoluteInkatlasPath) is not null)
        {
            _notificationService.Warning(
                $"Inkatlas {clothingItemData.InkatlasPath} already exists, refusing to overwrite. See the log for detail.");
            _logger.Warning($"Inkatlas {clothingItemData.InkatlasPath} already exists, refusing to overwrite.");
            _logger.Info($"Delete it or run Files -> Add Files -> Generate Inkatlas");
        }

        var tempFolder = Path.Combine(Path.GetTempPath(), $"iconImages_{clothingItemData.ItemFileName}");

        InkatlasImageGenerator.GenerateDummyIcons(tempFolder, $"{clothingItemData.ItemFileName}_",
            clothingItemData.GetAllVariants());

        var fileSuccessfullyWritten = InkatlasImageGenerator.GenerateAtlas(
            tempFolder,
            Path.GetDirectoryName(clothingItemData.InkatlasPath)!,
            Path.GetFileName(clothingItemData.InkatlasPath),
            160,
            160,
            _cr2WTools,
            activeProject
        );

        if (!_importExportHelper.ImportInkatlasTextures(
                Path.GetDirectoryName(clothingItemData.InkatlasPath)!,
                Path.GetFileName(clothingItemData.InkatlasPath)))
        {
            _logger.Warning("Failed to import the dummy inkatlas textures. Import the .png files via Import Tool.");
            _notificationService.Warning("Failed to import the dummy inkatlas textures - see log for detail.");
        }

        if (fileSuccessfullyWritten)
        {
            _logger.Success("Successfully created dummy inkatlas.");
            _notificationService.Success("Successfully created dummy inkatlas.");
        }
        else
        {
            _logger.Warning(
                "Failed to overwrite dummy inkatlas (written to _new.inkatlas instead).");
            _notificationService.Warning("Failed to overwrite dummy inkatlas - see log for detail.");
        }
    }

    /// <summary>
    /// Creates mesh entity from base game files, adds tags, reads mesh files from component paths
    /// and adds them to project, then adjusts/creates mesh file appearances to match variants
    /// </summary>
    private void AddMeshEntity(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var meshEntityAbsPath = Path.Combine(activeProject.ModDirectory, clothingItemData.MeshEntityPath);
        CR2WFile? cr2W = null;

        if (File.Exists(meshEntityAbsPath) && _cr2WTools.ReadCr2W(meshEntityAbsPath) is CR2WFile f)
        {
            cr2W = f;
        }
        else if (clothingItemData.SubSlot is not EquipmentItemSubSlot.None &&
                 EquipmentItemData.FilesBySubType.TryGetValue(clothingItemData.SubSlot, out var meshEntityPath) &&
                 _archiveManager.GetCR2WFile(meshEntityPath) is
                     CR2WFile f2)
        {
            ((entEntityTemplate)f2.RootChunk).VisualTagsSchema.Chunk?.VisualTags.Tags.Clear();
            cr2W = f2;
        }
        else if (EquipmentItemData.FilesByType.TryGetValue(clothingItemData.Slot, out var defaultFilePath) &&
                 _archiveManager.GetCR2WFile(defaultFilePath) is
                     CR2WFile f3)
        {
            ((entEntityTemplate)f3.RootChunk).VisualTagsSchema.Chunk?.VisualTags.Tags.Clear();
            cr2W = f3;
        }

        if (cr2W?.RootChunk is not entEntityTemplate entTemplate)
        {
            _logger.Error($"Failed to open or create mesh entity {clothingItemData.MeshEntityPath}");
            _notificationService.Error($"Failed to open or create mesh entity {clothingItemData.MeshEntityPath}");
            return;
        }

        var relativeMeshFolder = Path.Combine(clothingItemData.FilesRelPath, "meshes");
        Directory.CreateDirectory(Path.Combine(activeProject.ModDirectory, relativeMeshFolder));


        var slotPrefix = EquipmentItemData.GetComponentPrefix(clothingItemData.Slot);

        if (clothingItemData.MeshesFromProject.Count == 0)
        {
            // we are not using meshes from project
            AdjustExistingComponents();
        }
        else
        {
            CreateMeshComponents();
        }

        // Garment support tags (size)
        var tags = entTemplate.VisualTagsSchema.Chunk ?? new entVisualTagsSchema();
        var tagsArray = tags.VisualTags.Tags;

        if (clothingItemData.GarmentSupportTag is not GarmentSupportTags.None &&
            !tagsArray.Contains(clothingItemData.GarmentSupportTag.ToString()))
        {
            tagsArray.Add(clothingItemData.GarmentSupportTag.ToString());
        }

        tags.VisualTags.Tags = tagsArray;
        _cr2WTools.WriteCr2W(cr2W, meshEntityAbsPath);

        return;

        // User wants to connect existing meshes
        void CreateMeshComponents()
        {
            var components = entTemplate.Components.Where(c => c is not IRedMeshComponent).ToList();
            entTemplate.Components.Clear();
            foreach (var comp in components)
            {
                entTemplate.Components.Add(comp);
            }

            var componentIndex = 0;
            foreach (var relativePath in clothingItemData.MeshesFromProject)
            {
                var meshPath = relativePath;
                var isSecondaryComponent = meshPath == clothingItemData.SecondaryAppearanceMesh;

                // these will be "pwa" meshes, so we need to check for "pma" equivalents
                if (activeProject.Files.Contains(meshPath.Replace("_pwa", "_pma")))
                {
                    meshPath = $"*{meshPath.Replace("_pwa", "{gender}")}";
                }

                if (activeProject.Files.Contains(meshPath.Replace("_wa_", "_ma_")))
                {
                    meshPath = $"*{meshPath.Replace("_wa_", "_{gender}_")}";
                }

                var isSoft = ArchiveXlHelper.HasSubstitution(meshPath);
                var path = isSoft && !meshPath.StartsWith("*") ? $"*{meshPath}" : meshPath;
                var flag = isSoft ? InternalEnums.EImportFlags.Soft : InternalEnums.EImportFlags.Default;
                var appearance = "*{variant}";
                var componentName = $"{slotPrefix}_{clothingItemData.ItemFileName}{componentIndex++:D2}";
                if (isSecondaryComponent)
                {
                    componentName = $"{componentName}_secondary";
                    appearance = "*{variant.2}";
                }
                else if (clothingItemData.SecondaryVariants.Count > 0)
                {
                    appearance = "*{variant.1}";
                }

                IRedMeshComponent component = new entGarmentSkinnedMeshComponent()
                {
                    Name = componentName,
                    Mesh = new CResourceAsyncReference<CMesh>(path, flag),
                    MeshAppearance = appearance
                };
                entTemplate.Components.Add(component);
            }
        }

        void AdjustExistingComponents()
        {
            var useSecondary = clothingItemData.SecondaryVariants.Count > 0;
            var componentIndex = 0;
            foreach (var entComponent in entTemplate.Components.OfType<IRedMeshComponent>())
            {

                var fileSourcePath = entComponent.Mesh.DepotPath.GetResolvedText();
                if (string.IsNullOrEmpty(fileSourcePath))
                {
                    _logger.Warning($"Failed to read depot path for {entComponent.Name}, skipping...");
                    continue;
                }

                var isSecondaryComponent = IsSecondaryComponent(entComponent.Name!);
                var componentName = $"{slotPrefix}_{clothingItemData.ItemFileName}{componentIndex++:D2}";
                if (isSecondaryComponent)
                {
                    componentName = $"{componentName}_secondary";
                }

                // components will be named like h0_my_new_hat1
                entComponent.Name = componentName;

                var fileDestPath = GetDestMeshPath(entComponent.Mesh.DepotPath.GetResolvedText() ?? "", slotPrefix,
                    componentIndex, isSecondaryComponent);

                AddMeshFilesToProject(fileSourcePath, fileDestPath, isSecondaryComponent);

                var dynamicPath = ArchiveXlHelper.MakeDynamic(fileDestPath);
                var hasSubstitution = ArchiveXlHelper.HasSubstitution(dynamicPath);

                entComponent.Mesh =
                    new CResourceAsyncReference<CMesh>(dynamicPath,
                        hasSubstitution ? InternalEnums.EImportFlags.Soft : InternalEnums.EImportFlags.Default);
                entComponent.MeshAppearance = "*{variant}";

                if (!useSecondary)
                {
                    continue;
                }

                if (isSecondaryComponent)
                {
                    entComponent.MeshAppearance = "*{variant.2}";
                }
                else
                {
                    entComponent.MeshAppearance = "*{variant.1}";
                }
            }
        }

        bool IsSecondaryComponent(string componentName) =>
            componentName.Contains("_dec", StringComparison.OrdinalIgnoreCase) ||
            componentName.Contains("_cuff", StringComparison.OrdinalIgnoreCase) ||
            componentName.Contains("_secondary", StringComparison.OrdinalIgnoreCase) ||
            componentName.Contains("_patch", StringComparison.OrdinalIgnoreCase);

        string GetDestMeshPath(string originalPath, string componentPrefix, int idx, bool isSecondaryComponent = false)
        {
            var bodyGender = originalPath.Contains("_wa_") || originalPath.Contains("_pwa_") ? "pwa" : "pma";
            var fileName = $"{componentPrefix}_{clothingItemData.ItemFileName}_{bodyGender}_base_body_{idx}.mesh";

            // if it's a secondary mesh, change file name (append that)
            if (isSecondaryComponent)
            {
                fileName =
                    $"{componentPrefix}_{clothingItemData.ItemFileName}_{bodyGender}_base_body_secondary_{idx}.mesh";
            }

            var newPath = Path.Combine(relativeMeshFolder, fileName);
            return newPath;
        }

        /*
         * Adds mesh files from .ent components to project. Will try to find pma/_ma mesh (entity is pwa/_wa).
         * Will not overwrite existing files.
         */
        void AddMeshFilesToProject(string originalRelPath, string pathInMod, bool isSecondaryComponent = false)
        {
            var destPath = Path.Combine(activeProject.ModDirectory, pathInMod);

            if (File.Exists(destPath))
            {
                _logger.Info($"Mesh {pathInMod} exists, not overwriting.");
            }
            else if (_archiveManager.GetCR2WFile(originalRelPath) is { RootChunk: CMesh mesh } componentMesh)

            {
                AdjustMeshAppearances(mesh, isSecondaryComponent);

                _cr2WTools.WriteCr2W(componentMesh, destPath);
            }

            var otherGenderDestPath = destPath.Replace("pwa", "pma").Replace("_wa_", "_ma_");
            if (File.Exists(otherGenderDestPath))
            {
                _logger.Info($"Mesh {otherGenderDestPath} exists, not overwriting.");
                return;
            }

            var otherGenderSourcePath = originalRelPath.Replace("pwa", "pma").Replace("_wa_", "_ma_");
            if (_archiveManager.GetCR2WFile(otherGenderSourcePath) is not { RootChunk: CMesh mesh2 } otherGenderMesh)
            {
                _logger.Warning($"Failed to add {otherGenderSourcePath} for masc variant. Please create it by hand!");
                return;
            }
            AdjustMeshAppearances(mesh2, isSecondaryComponent);

            _cr2WTools.WriteCr2W(otherGenderMesh, otherGenderDestPath);
        }

        /*
         * Mesh appearances will be renamed to match variants from generator, and created if they don't exist.
         */
        void AdjustMeshAppearances(CMesh mesh, bool isSecondaryComponent = false)
        {
            var entries = isSecondaryComponent ? clothingItemData.SecondaryVariants : clothingItemData.Variants;
            for (var idx = 0; idx < entries.Count; idx++)
            {
                CHandle<meshMeshAppearance> appHandle;
                if (idx < mesh.Appearances.Count)
                {
                    appHandle = mesh.Appearances[idx];
                }
                else
                {
                    appHandle = new CHandle<meshMeshAppearance>();
                }

                appHandle.Chunk ??= new meshMeshAppearance();
                appHandle.Chunk.Name = entries[idx];
            }
        }
    }

    /// <summary>
    /// Make sure that we have a valid root entity. If one already exists in the project, check
    /// if we can re-use it (e.g. if the user adds a new item with 'force_Hair', don't re-use one that
    /// doesn't have it.
    ///
    /// Calling this may change `ArchiveXlClothingItem.RootEntityPath`...
    /// so call this first, then set the path.
    /// </summary>
    private CR2WFile? CheckRootEntityPath(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        if (ReadRootEntityIfCompatible(clothingItemData, activeProject) is CR2WFile existing)
        {
            return existing;
        }

        // Tags don't match - this item needs a root entity of its own
        clothingItemData.RootEntityPath = Path.Combine(clothingItemData.ControlFilesRelPath,
            $"_{clothingItemData.ItemFileName}_root_entity.ent").ToArchiveFilePath();

        // ...which may already exist from an earlier run. Re-use it instead of blanking it.
        if (ReadRootEntityIfCompatible(clothingItemData, activeProject) is CR2WFile perItem)
        {
            return perItem;
        }

        if (_archiveManager.GetCR2WFile(EquipmentItemData.DefaultRootEntityPath) is not CR2WFile defaultFile)
        {
            return null;
        }

        ((entEntityTemplate)defaultFile.RootChunk).Appearances.Clear();
        return defaultFile;
    }

    /// <summary>
    /// Reads the root entity at `ArchiveXlClothingItem.RootEntityPath`, or returns null if
    /// it doesn't exist (or its visual tags don't match what the item asks for).
    /// </summary>
    private CR2WFile? ReadRootEntityIfCompatible(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var rootEntityAbsPath = Path.Combine(activeProject.ModDirectory, clothingItemData.RootEntityPath);

        if (!File.Exists(rootEntityAbsPath) ||
            _cr2WTools.ReadCr2W(rootEntityAbsPath) is not { RootChunk: entEntityTemplate rootEntity } f)
        {
            return null;
        }

        // force_Hair applies to the whole entity, so it has to match in both directions: an item that
        // wants it can't go into an entity without it, and one that doesn't can't go into one with it.
        var hasForceHair = rootEntity.VisualTagsSchema?.Chunk?.VisualTags?.Tags?.Contains("force_Hair") == true;

        return hasForceHair == clothingItemData.TagsForceHair ? f : null;
    }

    /// <summary>
    /// Creates root entity from base game file and adjusts path and tags
    /// </summary>
    private void AddRootEntity(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        // Check that the root entity path is correct.
        var cr2W = CheckRootEntityPath(clothingItemData, activeProject);
        var rootEntityAbsPath = Path.Combine(activeProject.ModDirectory, clothingItemData.RootEntityPath);

        if (cr2W?.RootChunk is not entEntityTemplate rootEntity)
        {
            _logger.Error($"Failed to open or create root entity {clothingItemData.RootEntityPath}");
            _notificationService.Error($"Failed to open or create root entity {clothingItemData.RootEntityPath}");
            return;
        }

        var appearanceNames = clothingItemData.GetAppearanceNames();
        foreach (var itemName in appearanceNames)
        {
            var entTemplateAppearance = new entTemplateAppearance();
            var isAdding = true;

            if (rootEntity.Appearances.FirstOrDefault(e => e.Name == itemName) is { } existingAppearance)
            {
                entTemplateAppearance = existingAppearance;
                isAdding = false;
            }

            entTemplateAppearance.Name = itemName;
            entTemplateAppearance.AppearanceName = itemName;
            entTemplateAppearance.AppearanceResource =
                new CResourceAsyncReference<appearanceAppearanceResource>(clothingItemData.AppFilePath);

            if (isAdding)
            {
                rootEntity.Appearances.Add(entTemplateAppearance);
            }
        }
        // Take care of the tags
        rootEntity.VisualTagsSchema ??= new CHandle<entVisualTagsSchema>() { Chunk = new entVisualTagsSchema() };
        rootEntity.DefaultAppearance = "default"; // checked with psiberx

        // Make sure if the chunk comes back null,
        // we don't drop any tags.
        var tags = rootEntity.VisualTagsSchema.Chunk ??= new entVisualTagsSchema();
        tags.VisualTags ??= new redTagList();
        var tagsArray = tags.VisualTags.Tags ?? [];

        if (!tagsArray.Contains("DynamicAppearance"))
        {
            tagsArray.Add("DynamicAppearance");
        }

        if (clothingItemData.TagsForceHair && !tagsArray.Contains("force_Hair"))
        {
            tagsArray.Add("force_Hair");
        }

        tags.VisualTags.Tags = tagsArray;
        _cr2WTools.WriteCr2W(cr2W, rootEntityAbsPath);
    }


    private void AddAppFile(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var appFileAbsPath = Path.Combine(activeProject.ModDirectory, clothingItemData.AppFilePath);
        CR2WFile? cr2W = null;

        if (File.Exists(appFileAbsPath) && _cr2WTools.ReadCr2W(appFileAbsPath) is CR2WFile f)
        {
            cr2W = f;
        }
        else if (_archiveManager.GetCR2WFile(EquipmentItemData.DefaultAppFilePath) is
                 CR2WFile f2)
        {
            ((appearanceAppearanceResource)f2.RootChunk).Appearances.Clear();
            cr2W = f2;
        }

        if (cr2W?.RootChunk is not appearanceAppearanceResource app)
        {
            _logger.Error($"Failed to open or create .app file {clothingItemData.AppFilePath}");
            _notificationService.Error($"Failed to open or create .app file {clothingItemData.AppFilePath}");
            return;
        }

        var appearanceNames = clothingItemData.GetAppearanceNames();

        // ArchiveXL resolves only looks at the part before '&'..
        // so match on that and ignore conditional suffixes.
        // (Otherwise toggling "hide in FPP" can result in
        // appearances getting double-appended.)
        var suffix = clothingItemData.TagsHideInFpp ? "&camera=tpp" : "";

        foreach (var name in appearanceNames)
        {
            var appAppearance = new appearanceAppearanceDefinition();
            var appHandle = new CHandle<appearanceAppearanceDefinition>(appAppearance);
            var isAdding = true;

            var baseName = name.GetResolvedText();

            if (app.Appearances.FirstOrDefault(a =>
                    a.Chunk?.Name.GetResolvedText()?.Split('&')[0] == baseName) is
                CHandle<appearanceAppearanceDefinition> existingHandle)
            {
                existingHandle.Chunk ??= appAppearance;
                appHandle = existingHandle;
                appAppearance = existingHandle.Chunk ?? appAppearance;
                isAdding = false;
            }

            CArray<CName> tags = [.. clothingItemData.HidingTags.Select(t => (CName)t.ToString()).ToArray()];

            appAppearance.Name = $"{name}{suffix}";

            appAppearance.PartsValues = new CArray<appearanceAppearancePart>([
                new appearanceAppearancePart()
                {
                    Resource = new CResourceAsyncReference<entEntityTemplate>(
                        (ResourcePath)clothingItemData.MeshEntityPath, InternalEnums.EImportFlags.Soft),
                }
            ]);

            appAppearance.PartsOverrides ??= [];

            if (clothingItemData.Toggles.Count > 0 && appAppearance.PartsOverrides.Count == 0)
            {
                CArray<appearancePartComponentOverrides> componentOverrides = [];
                foreach (var _ in clothingItemData.Toggles)
                {
                    componentOverrides.Add(new appearancePartComponentOverrides());
                }

                appAppearance.PartsOverrides.Add(
                    new appearanceAppearancePartOverrides() { ComponentsOverrides = componentOverrides }
                );
            }
            appAppearance.VisualTags = new redTagList() { Tags = tags };

            // Appearance already exists and we're just recreating it
            if (isAdding)
            {
                app.Appearances.Add(appHandle);
            }
        }

        _cr2WTools.WriteCr2W(cr2W, appFileAbsPath);
    }


    private static IEnumerable<Dictionary<string, string>> GetCombinations(
        Dictionary<string, List<string>> attributeValues)
    {
        // Start with a single empty combination
        IEnumerable<Dictionary<string, string>> combinations =
            new[] { new Dictionary<string, string>() };

        // For each attribute, cross‑join with its possible values
        foreach (var kvp in attributeValues)
        {
            var key = kvp.Key;
            var values = kvp.Value;

            if (values.Count == 0)
            {
                continue;
            }

            combinations = combinations.SelectMany(
                existingCombination => values.Select(value =>
                {
                    // Create a new dictionary based on the existing one
                    var newCombination = new Dictionary<string, string>(existingCombination);
                    newCombination[key] = value;
                    return newCombination;
                }));
        }

        return combinations;
    }

    /// <summary>
    /// Generates yaml entry and writes it to file
    /// </summary>
    private void CreateYamlEntry(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        if (!EquipmentItemData.EquipmentItemSlotNames.TryGetValue(clothingItemData.Slot, out var itemBase) ||
            string.IsNullOrEmpty(itemBase))
        {
            _logger.Error($"Failed to find item base for {clothingItemData.Slot}. Not creating .yaml entry.");
            _notificationService.Error(
                $"Failed to find item base for {clothingItemData.Slot}. Not creating .yaml entry.");
            return;
        }

        if (clothingItemData.SubSlot is not EquipmentItemSubSlot.None)
        {
            itemBase = $"Items.{clothingItemData.SubSlot}";
        }

        var yamlAbsPath = Path.Combine(activeProject.ResourcesDirectory, clothingItemData.YamlFilePath);

        var itemName = $"Items.{GetModderName()}_{clothingItemData.ItemFileName}_$(base_color)";
        var atlasPathName = $"{clothingItemData.ItemFileName}_$(base_color)";

        // Consider secondary variants
        var useSecondary = clothingItemData.SecondaryVariants.Count > 0;

        if (useSecondary)
        {
            itemName = $"{itemName}_$(secondary)";
            atlasPathName = $"{atlasPathName}_$(secondary)";
        }

        var instanceParts = new Dictionary<string, List<string>>();
        instanceParts.Add("base_color", clothingItemData.Variants);
        if (useSecondary)
        {
            instanceParts.Add("secondary", clothingItemData.SecondaryVariants);
        }

        foreach (var toggle in clothingItemData.Toggles)
        {
            instanceParts.Add(toggle, ["on", "off"]);
        }

        // Generate all combinations
        var combinations = GetCombinations(instanceParts);

        // Create YAML sequence nodes from the combinations
        var instances = new YamlSequenceNode(
            combinations.Select(combo =>
            {
                var node = new YamlMappingNode();
                foreach (var kvp in combo)
                {
                    node.Add(kvp.Key, kvp.Value);
                }

                node.Style = YamlDotNet.Core.Events.MappingStyle.Flow;
                return node;
            }));

        var icon = new YamlMappingNode
        {
            { "atlasResourcePath", clothingItemData.InkatlasPath }, { "atlasPartName", $"{atlasPathName}" }
        };

        var placementSlots = new YamlSequenceNode() { $"!append-once OutfitSlots.{clothingItemData.EqExSlot}" };

        var yamlData = new YamlMappingNode();


        if (YamlHelper.ReadYamlAsNodes(yamlAbsPath) is { } yamlFromFile)
        {
            if (yamlFromFile.Children.TryGetValue(itemName, out var n) && n is YamlMappingNode nodeFromFile)
            {
                _logger.Warning(
                    $"Yaml file {clothingItemData.YamlFilePath} already contains a definition for {itemName}. Existing properties will not be overwritten.");
                yamlData = nodeFromFile;
            }
        }

        var nameSuffix = "$(base_color)";
        if (clothingItemData.SecondaryVariants.Count > 0)
        {
            nameSuffix = $"{nameSuffix}_$(secondary)";
        }

        yamlData.Children.TryAdd("$base", itemBase);
        yamlData.Children.TryAdd("$instances", instances);
        yamlData.Children.TryAdd("appearanceName", clothingItemData.GetAppearanceName());
        yamlData.Children.TryAdd("entityName", $"{clothingItemData.ItemFileName}_factory_name");
        yamlData.Children.TryAdd("localizedDescription", $"LocKey#{clothingItemData.ItemFileName}_i18n_desc");
        yamlData.Children.TryAdd("displayName", $"LocKey#{clothingItemData.ItemFileName}_i18n_{nameSuffix}");
        yamlData.Children.TryAdd("quality", "Quality.Legendary");
        yamlData.Children.TryAdd("icon", icon);
        yamlData.Children.TryAdd("statModifiers", ArchiveXlClothingItem.StatModifiers);
        yamlData.Children.TryAdd("appearanceSuffixes", "[]");
        yamlData.Children.TryAdd("statModifierGroups", ArchiveXlClothingItem.StatModifierGroups);

        if (clothingItemData.EqExSlot is not EquipmentExSlot.None)
        {
            yamlData.Children.TryAdd("placementSlots", placementSlots);
        }

        var comment =
            clothingItemData.Variants.SelectMany(color =>
            (clothingItemData.SecondaryVariants.Count > 0 ? clothingItemData.SecondaryVariants : [""])
            .Select(var => itemName.Replace("$(base_color)", color).Replace("$(secondary)", var))
            ).Select(s => $"Game.AddToInventory(\"{s}\")")
            .ToArray();

        var yaml = new YamlMappingNode() { { itemName, yamlData } };
        YamlHelper.RemoveInExistingFileAndAppend(yamlAbsPath, itemName, yaml, comment);
    }
}
