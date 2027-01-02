using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.ViewModels.Dialogs;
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
/// The names and paths that every generated ArchiveXL item has
/// </summary>
public abstract class ArchiveXlItem
{
    public static readonly YamlSequenceNode StatModifierGroups = new(
        new YamlScalarNode("Items.IconicQualityRandomization") { Tag = "!append-once" }
    );

    public string ItemName { get; init; } = string.Empty;

    public string ItemFileName => ItemName.ToArchiveFileName();

    /// <summary>
    /// Folder for the item's own files: modderName/equipment/slot/itemName or modderName/weapons/itemName
    /// </summary>
    /// <example><code>
    /// tutorial/equipment/head/paper_bag
    /// </code></example>
    public string FilesRelPath { get; set; } = string.Empty;

    /// <summary>
    /// Folder for the control files (.csv, .ent, .app).
    /// </summary>
    /// <example><code>
    /// tutorial/paper_bag
    /// </code></example>
    public string ControlFilesRelPath { get; set; } = string.Empty;

    public string TranslationFileRelPath { get; set; } = string.Empty;

    public string RootEntityPath { get; set; } = string.Empty;
    public string AppFilePath { get; set; } = string.Empty;
    public string FactoryFilePath { get; set; } = string.Empty;
    public string XlFilePath { get; set; } = string.Empty;
    public string YamlFilePath { get; set; } = string.Empty;
    public string InkatlasPath { get; set; } = string.Empty;
}

/// <summary>
/// Created by <see cref="WolvenKit.App.ViewModels.Dialogs.AddArchiveXlFilesDialogViewModel"/>
/// </summary>
public class ArchiveXlClothingItem : ArchiveXlItem
{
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

    public string MeshEntityPath { get; set; } = string.Empty;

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
        new YamlScalarNode("Quality.IconicItem") { Tag = "!append" },
        new YamlScalarNode("Character.ScaleToPlayerLevel") { Tag = "!append" }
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

/// <param name="Comment">Written above the record</param>
internal sealed record ArchiveXlYamlRecord(string Name, YamlMappingNode Content, params string[] Comment);

public partial class ArchiveXlItemService
{
    /// <summary>
    /// The component that the meshes of player equipment are attached to
    /// </summary>
    private const string PlayerRigComponent = "Component";

    /// <summary>
    /// Matches the w in _pwa_ and _wa_, and the m in _pma_ and _ma_
    /// </summary>
    [GeneratedRegex("(?<=_p?)[wm](?=a[_.])")]
    private static partial Regex BodyGenderRegex();

    private readonly ISettingsManager _settingsManager;
    private readonly IProjectManager _projectManager;
    private readonly IAppArchiveManager _archiveManager;
    private readonly ProjectResourceTools _projectResourceTools;
    private readonly ILoggerService _logger;
    private readonly INotificationService _notificationService;
    private readonly Cr2WTools _cr2WTools;

    public ArchiveXlItemService(
        ISettingsManager settingsManager,
        IProjectManager projectManager,
        Cr2WTools cr2WTools,
        IAppArchiveManager archiveManager,
        ProjectResourceTools projectResourceTools,
        ILoggerService logger,
        INotificationService notificationService
    )
    {
        _settingsManager = settingsManager;
        _projectManager = projectManager;
        _cr2WTools = cr2WTools;
        _logger = logger;
        _archiveManager = archiveManager;
        _projectResourceTools = projectResourceTools;
        _notificationService = notificationService;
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

    private Cp77Project GetActiveProject() =>
        _projectManager.ActiveProject
        ?? throw new WolvenKitException(0x4003, "You need a Wolvenkit project to use this feature");

    public void CreateEquipmentItem(ArchiveXlClothingItem clothingItemData)
    {
        var activeProject = GetActiveProject();
        var projectFiles = activeProject.ModFiles.ToList();

        SetPathsAndCreateDirectories(clothingItemData, activeProject);

        EnsureVariantValidity(clothingItemData, activeProject);

        AddRootEntity(clothingItemData, activeProject);

        RegisterInFactory(clothingItemData, activeProject);

        RegisterInXlFile(clothingItemData, activeProject);

        CreatePlaceholderIcons(clothingItemData, activeProject, clothingItemData.GetAllVariants());

        AddMeshEntity(clothingItemData, activeProject);

        AddAppFile(clothingItemData, activeProject);

        CreateYamlEntry(clothingItemData, activeProject);

        RegisterInTranslationFile(clothingItemData, activeProject);

        ReportSuccess(clothingItemData, $"{clothingItemData.Slot}", projectFiles, activeProject);
    }

    /// <summary>
    /// Tells the user whether the item was created or updated, and lists the new files.
    /// </summary>
    private void ReportSuccess(ArchiveXlItem item, string description, List<string> previousFiles,
        Cp77Project activeProject)
    {
        var newFiles = activeProject.ModFiles.Where(f => !previousFiles.Contains(f)).ToList();
        if (newFiles.Count == 0)
        {
            _notificationService.Success($"Your ArchiveXL item {item.ItemFileName} has been updated.");
            _logger.Success($"Your ArchiveXL item {item.ItemFileName} has been updated.");
            return;
        }

        _notificationService.Success(
            $"Your ArchiveXL item for {description} has been created. See the log for detail.");
        _logger.Success($"Your ArchiveXL item for {description} has been created.");
        _logger.Success($"The following files were added:\n\t{string.Join("\n\t", newFiles)}");

        var guide = item is ArchiveXLWeaponData
            ? WikiLinks.AddingNewItems_Weapons
            : WikiLinks.ClothingGenerator;
        _logger.Success($"You can learn more about this process here:\n\t{guide}");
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

        clothingItemData.YamlFilePath = Path.Join(
            activeProject.GetRelativeResourceTweakDirectory(),
            GetModderName(),
            $"{activeProject.ModName}.yaml"
        ).ToOsFilePath();

        if (activeProject.ModFiles.Where(p => p.HasFileExtension(".json")).ToList() is { Count: 1 } list)
        {
            clothingItemData.TranslationFileRelPath = list.First();
        }
        else
        {
            clothingItemData.TranslationFileRelPath =
                Path.Combine(clothingItemData.ControlFilesRelPath, "i18n", "en_us.json");
        }

        var relativeFactoryPath = Path.Combine(clothingItemData.ControlFilesRelPath, "factory.csv");
        if (activeProject.ModFiles.Where(f => f.HasFileExtension("csv")).ToList() is { Count: 1 } l)
        {
            relativeFactoryPath = l.First();
        }

        clothingItemData.FactoryFilePath = relativeFactoryPath;

        SetSharedPathsAndCreateDirectories(clothingItemData, activeProject);
    }

    /// <summary>
    /// Sets the paths that work the same way for all items, then creates the item's folders.
    /// Re-uses the project's .xl and .yaml file if there is exactly one.
    /// Set the folders and the default <see cref="ArchiveXlItem.YamlFilePath"/> first.
    /// </summary>
    private static void SetSharedPathsAndCreateDirectories(ArchiveXlItem item, Cp77Project activeProject)
    {
        item.InkatlasPath = Path.Combine(item.ControlFilesRelPath, $"{item.ItemFileName}_icons.inkatlas")
            .ToArchiveFilePath();

        var xlFiles = activeProject.ResourceFiles.Where(f => f.HasFileExtension("xl")).ToList();
        item.XlFilePath = xlFiles.Count == 1 ? xlFiles.First() : $"{activeProject.ModName.ToArchiveFileName()}.archive.xl";

        var yamlFiles = activeProject.ResourceFiles.Where(f => f.HasFileExtension("yaml")).ToList();
        if (yamlFiles.Count == 1)
        {
            item.YamlFilePath = yamlFiles.First();
        }

        Directory.CreateDirectory(Path.Combine(activeProject.ModDirectory, item.FilesRelPath));
        Directory.CreateDirectory(Path.Combine(activeProject.ModDirectory, item.ControlFilesRelPath));

        if (Path.GetDirectoryName(item.YamlFilePath) is string parentPath)
        {
            Directory.CreateDirectory(Path.Combine(activeProject.ResourcesDirectory, parentPath));
        }
    }

    /// <summary>
    /// If necessary, adds .csv and .json file to the generated .xl file.
    /// </summary>
    private static void RegisterInXlFile(ArchiveXlItem item, Cp77Project activeProject)
    {
        var xlFileAbsPath = Path.Join(activeProject.ResourcesDirectory, item.XlFilePath);
        var xlFileContent = YamlHelper.ReadYamlAsNodes(xlFileAbsPath) ?? new YamlMappingNode();

        /*
         * Make sure the factory exists
         */

        if (xlFileContent.Children.TryGetValue("factories", out var facNode) && facNode is YamlSequenceNode factoryNode)
        {
            if (!factoryNode.Children.Contains(item.FactoryFilePath))
            {
                factoryNode.Children.Add(item.FactoryFilePath);
            }
        }
        else
        {
            xlFileContent.Children.Add("factories", new YamlSequenceNode() { item.FactoryFilePath });
        }

        var onscreensNode = YamlHelper.EnsureNestedMapping(xlFileContent, "localization", "onscreens");
        YamlHelper.AddToScalarOrSequence(onscreensNode, "en-us", item.TranslationFileRelPath,
            StringComparison.OrdinalIgnoreCase);

        YamlHelper.WriteYaml(xlFileAbsPath, xlFileContent);
    }

    private void RegisterInFactory(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject) =>
        RegisterInFactory(clothingItemData, activeProject,
        [
            [$"{clothingItemData.ItemFileName}_factory_name", clothingItemData.RootEntityPath, "true"]
        ]);

    /// <summary>
    /// Creates .csv factory file if it doesn't exist. Adds each entry that the factory doesn't have yet.
    /// </summary>
    /// <param name="entries">Factory rows: name, path, preload</param>
    /// <returns>False if an entry could not be registered. The reason is in the log.</returns>
    private bool RegisterInFactory(ArchiveXlItem item, Cp77Project activeProject, List<CArray<CString>> entries)
    {
        var absoluteFactoryPath = Path.Combine(activeProject.ModDirectory, item.FactoryFilePath);

        // check if factory file exists in project folder, create if not
        var cr2W = File.Exists(absoluteFactoryPath)
            ? _cr2WTools.ReadCr2WNoException(absoluteFactoryPath)
            : new CR2WFile()
            {
                RootChunk = new C2dArray()
                {
                    Headers = ["name", "path", "preload"], CompiledHeaders = ["name", "path", "preload"]
                }
            };

        if (cr2W?.RootChunk is not C2dArray factory)
        {
            _notificationService.Error("Couldn't add factory entries. See the log for detail.");
            _logger.Error($"Failed when adding to factory {item.FactoryFilePath}. Add to CompiledData by hand:\n\t" +
                          string.Join("\n\t", entries.Select(e => string.Join(", ", e))));
            return false;
        }

        var success = true;
        foreach (var entry in entries)
        {
            var existing = factory.CompiledData.FirstOrDefault(row => row.Count > 0 && row[0] == entry[0]);
            if (existing is null)
            {
                factory.CompiledData.Add(entry);
            }
            else if (existing.Count > 1 && existing[1] == entry[1])
            {
                _logger.Info($"Factory entry for {entry[0]} already exists.");
            }
            else
            {
                _logger.Warning($"Factory entry {entry[0]} already points to another file than {entry[1]}.");
                success = false;
            }
        }

        // write factory back
        return _cr2WTools.WriteCr2W(cr2W, absoluteFactoryPath) && success;
    }

    /// <summary>
    /// Makes sure that the item has variants. The dialog fills them from the selected mesh(es), and the user can
    /// edit them. If they are empty, reads them from the mesh(es).
    /// </summary>
    private void EnsureVariantValidity(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        AddAppearancesIfEmpty(clothingItemData.Variants, clothingItemData.PrimaryAppearanceMesh);

        // make sure we always have at least one appearance
        if (clothingItemData.Variants.Count == 0)
        {
            clothingItemData.Variants.Add("default");
        }

        if (string.IsNullOrEmpty(clothingItemData.SecondaryAppearanceMesh) ||
            !activeProject.ModFiles.Contains(clothingItemData.SecondaryAppearanceMesh))
        {
            return;
        }

        AddAppearancesIfEmpty(clothingItemData.SecondaryVariants, clothingItemData.SecondaryAppearanceMesh);

        if (clothingItemData.SecondaryVariants.Count == 0)
        {
            clothingItemData.SecondaryVariants.Add("default");
        }

        return;

        void AddAppearancesIfEmpty(List<string> variants, string? meshPath)
        {
            if (variants.Count == 0 && !string.IsNullOrEmpty(meshPath))
            {
                variants.AddRange(_projectResourceTools.GetAppearanceNames(meshPath));
            }
        }
    }

    /// <summary>
    /// Creates translation file entries generated from description, display name and variants.
    /// </summary>
    private void RegisterInTranslationFile(ArchiveXlClothingItem clothingItemData, Cp77Project activeProject)
    {
        var itemName = clothingItemData.ItemName;
        var keyPrefix = $"{clothingItemData.ItemFileName}_i18n";

        var entries = new Dictionary<string, string>
        {
            [$"{keyPrefix}_desc"] = $"{itemName} description".ToHumanFriendlyString()
        };

        foreach (var variant in clothingItemData.Variants)
        {
            if (clothingItemData.SecondaryVariants.Count == 0)
            {
                entries.TryAdd($"{keyPrefix}_{variant}", $"{itemName} ({variant})".ToHumanFriendlyString());
                continue;
            }

            foreach (var secondary in clothingItemData.SecondaryVariants)
            {
                entries.TryAdd($"{keyPrefix}_{variant}_{secondary}",
                    $"{itemName} ({variant} {secondary})".ToHumanFriendlyString());
            }
        }

        RegisterInTranslationFile(clothingItemData, activeProject, entries, []);
    }

    /// <summary>
    /// Will re-use existing i18n file if it exists.
    /// </summary>
    /// <param name="generatedEntries">Key => text. Appended, but never overwrites an existing entry.</param>
    /// <param name="userEntries">Key => text that the user typed in the dialog. Overwrites an existing entry.</param>
    /// <returns>False if the file could not be read or written. The reason is in the log.</returns>
    private bool RegisterInTranslationFile(ArchiveXlItem item, Cp77Project activeProject,
        Dictionary<string, string> generatedEntries, Dictionary<string, string> userEntries)
    {
        var absPath = Path.Combine(activeProject.ModDirectory, item.TranslationFileRelPath);

        var cr2W = File.Exists(absPath)
            ? _cr2WTools.ReadCr2W(absPath)
            : new CR2WFile()
            {
                RootChunk = new JsonResource()
                {
                    Root = new CHandle<ISerializable>() { Chunk = new localizationPersistenceOnScreenEntries() }
                }
            };

        if (cr2W.RootChunk is not JsonResource { Root.Chunk: localizationPersistenceOnScreenEntries locEntries })
        {
            _logger.Error($"Failed to open or create translation file {item.TranslationFileRelPath}");
            _notificationService.Error($"Failed to open or create translation file {item.TranslationFileRelPath}");
            return false;
        }

        foreach (var (key, text) in userEntries)
        {
            if (locEntries.Entries.FirstOrDefault(e => e.SecondaryKey == key) is { } existing)
            {
                existing.FemaleVariant = text;
            }
        }

        foreach (var (key, text) in userEntries.Concat(generatedEntries))
        {
            if (locEntries.Entries.All(e => e.SecondaryKey != key))
            {
                locEntries.Entries.Add(
                    new localizationPersistenceOnScreenEntry() { SecondaryKey = key, FemaleVariant = text });
            }
        }

        return _cr2WTools.WriteCr2W(cr2W, absPath);
    }

    /// <summary>
    /// Creates an inkatlas with a dummy icon for each variant. Will do nothing if file exists.
    /// </summary>
    private void CreatePlaceholderIcons(ArchiveXlItem item, Cp77Project activeProject, string[] variants) =>
        CreatePlaceholderInkatlas(item, activeProject, item.InkatlasPath, variants, 160, 160, false);

    private void CreatePlaceholderInkatlas(ArchiveXlItem item, Cp77Project activeProject, string inkatlasPath,
        string[] variants, int width, int height, bool isHudIcon)
    {
        var absoluteInkatlasPath = Path.Combine(activeProject.ModDirectory, inkatlasPath);

        if (File.Exists(absoluteInkatlasPath) && _cr2WTools.ReadCr2WNoException(absoluteInkatlasPath) is not null)
        {
            _notificationService.Warning(
                $"Inkatlas {inkatlasPath} already exists, refusing to overwrite. See the log for detail.");
            _logger.Warning($"Inkatlas {inkatlasPath} already exists, refusing to overwrite.");
            _logger.Info($"Delete it or run Files -> Add Files -> Generate Inkatlas");
            return;
        }

        var tempFolder = Path.Combine(Path.GetTempPath(),
            $"iconImages_{Path.GetFileNameWithoutExtension(inkatlasPath)}");

        InkatlasImageGenerator.GenerateDummyIcons(tempFolder, $"{item.ItemFileName}_", variants, width, height,
            isHudIcon);

        var fileSuccessfullyWritten = InkatlasImageGenerator.GenerateAtlas(
            tempFolder,
            Path.GetDirectoryName(inkatlasPath)!,
            Path.GetFileName(inkatlasPath),
            width,
            height,
            _cr2WTools,
            activeProject
        );

        if (fileSuccessfullyWritten)
        {
            _logger.Success(
                "Successfully created dummy inkatlas. To make it work, import the .png files via Import Tool.");
            _notificationService.Success("Successfully created dummy inkatlas, you can import the .png files now.");
        }
        else
        {
            _logger.Warning(
                "Failed to overwrite dummy inkatlas (written to _new.inkatlas instead). Remember to import the .png files via Import Tool.");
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

            // The pwa and pma versions of a mesh share one component
            var meshes = clothingItemData.MeshesFromProject.GroupBy(GetGenderedPath, StringComparer.OrdinalIgnoreCase);

            var componentIndex = 0;
            foreach (var mesh in meshes)
            {
                var componentName = $"{slotPrefix}_{clothingItemData.ItemFileName}{componentIndex++:D2}";
                var appearance = clothingItemData.SecondaryVariants.Count > 0 ? "*{variant.1}" : "*{variant}";

                if (clothingItemData.SecondaryVariants.Count > 0 &&
                    !string.IsNullOrEmpty(clothingItemData.SecondaryAppearanceMesh) &&
                    mesh.Key == GetGenderedPath(clothingItemData.SecondaryAppearanceMesh))
                {
                    componentName = $"{componentName}_secondary";
                    appearance = "*{variant.2}";
                }

                entTemplate.Components.Add(new entGarmentSkinnedMeshComponent
                {
                    Id = CRUIDService.GenerateRandomCRUID(),
                    Name = componentName,
                    Mesh = new CResourceAsyncReference<CMesh>(mesh.Key,
                        ArchiveXlHelper.HasSubstitution(mesh.Key)
                            ? InternalEnums.EImportFlags.Soft
                            : InternalEnums.EImportFlags.Default),
                    MeshAppearance = appearance,
                    // Without these, the mesh does not follow the player's body
                    ParentTransform = new CHandle<entITransformBinding>(
                        new entHardTransformBinding { BindName = PlayerRigComponent }),
                    Skinning = new CHandle<entSkinningBinding>(
                        new entSkinningBinding { BindName = PlayerRigComponent })
                });
            }
        }

        // Turns _pwa_ and _wa_ (or _pma_ and _ma_) into a dynamic path if the project has the mesh for both body genders
        string GetGenderedPath(string meshPath)
        {
            var femalePath = BodyGenderRegex().Replace(meshPath, "w");
            var malePath = BodyGenderRegex().Replace(meshPath, "m");

            return femalePath != malePath &&
                   File.Exists(Path.Combine(activeProject.ModDirectory, femalePath)) &&
                   File.Exists(Path.Combine(activeProject.ModDirectory, malePath))
                ? $"*{BodyGenderRegex().Replace(meshPath, "{gender}")}"
                : meshPath;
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
            // The components of an existing mesh entity already have dynamic paths
            var isFemale = originalPath.Contains("_wa_") || originalPath.Contains("_pwa_") ||
                           originalPath.Contains("{gender}");
            var bodyGender = isFemale ? "pwa" : "pma";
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
                AddVariantsToExistingMesh(destPath, isSecondaryComponent);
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
                AddVariantsToExistingMesh(otherGenderDestPath, isSecondaryComponent);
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

        // Renames the mesh's appearances to the variants. Adds missing ones and removes the rest.
        void AdjustMeshAppearances(CMesh mesh, bool isSecondaryComponent)
        {
            var variants = GetMeshVariants(isSecondaryComponent);
            var appearances = mesh.Appearances.Where(handle => handle.Chunk is not null).Take(variants.Count).ToList();
            for (var idx = 0; idx < appearances.Count; idx++)
            {
                appearances[idx].Chunk!.Name = variants[idx];
            }

            mesh.Appearances = [.. appearances];
            AddMissingMeshAppearances(mesh, variants);
        }

        // The user can have edited the mesh, so this does not change its existing appearances
        void AddVariantsToExistingMesh(string meshAbsPath, bool isSecondaryComponent)
        {
            if (_cr2WTools.ReadCr2W(meshAbsPath) is { RootChunk: CMesh mesh } file &&
                AddMissingMeshAppearances(mesh, GetMeshVariants(isSecondaryComponent)))
            {
                _cr2WTools.WriteCr2W(file, meshAbsPath);
            }
        }

        // Secondary components only use the secondary variants if the item has any
        List<string> GetMeshVariants(bool isSecondaryComponent) =>
            (isSecondaryComponent && clothingItemData.SecondaryVariants.Count > 0
                ? clothingItemData.SecondaryVariants
                : clothingItemData.Variants).Distinct().ToList();
    }

    /// <summary>
    /// Adds a copy of the mesh's first appearance for each name that the mesh doesn't have
    /// </summary>
    /// <returns>True if the mesh was changed</returns>
    private static bool AddMissingMeshAppearances(CMesh mesh, IEnumerable<string> names)
    {
        var template = mesh.Appearances.FirstOrDefault(handle => handle.Chunk is not null);
        var missing = names.Where(name => mesh.Appearances.All(handle => handle.Chunk?.Name != name)).ToList();
        foreach (var name in missing)
        {
            AddMeshAppearance(mesh, template, name);
        }

        return missing.Count > 0;
    }

    private static void AddMeshAppearance(CMesh mesh, CHandle<meshMeshAppearance>? template, CName name)
    {
        var copy = (CHandle<meshMeshAppearance>?)template?.DeepCopy() ??
                   new CHandle<meshMeshAppearance>(new meshMeshAppearance());
        copy.Chunk!.Name = name;
        mesh.Appearances.Add(copy);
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


    /// <summary>
    /// Generates all combinations of attribute values for the given attributes.
    /// </summary>
    private static IEnumerable<Dictionary<string, string>> GetCombinations(
        Dictionary<string, List<string>> attributeValues)
    {
        // Start with a single empty combination
        IEnumerable<Dictionary<string, string>> combinations = [new()];

        // For each attribute, cross‑join with its possible values
        foreach (var (key, values) in attributeValues)
        {
            if (values.Count == 0)
            {
                continue;
            }

            combinations = combinations.SelectMany(
                existingCombination => values.Select(value =>
                {
                    // Create a new dictionary based on the existing one
                    var newCombination = new Dictionary<string, string>(existingCombination) { [key] = value };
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

        var itemName = $"Items.{GetModderName()}_{clothingItemData.ItemFileName}_$(base_color)";
        var iconVariant = "$(base_color)";

        // Consider secondary variants
        var useSecondary = clothingItemData.SecondaryVariants.Count > 0;

        if (useSecondary)
        {
            itemName = $"{itemName}_$(secondary)";
            iconVariant = $"{iconVariant}_$(secondary)";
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

        var placementSlots = new YamlSequenceNode(
            new YamlScalarNode($"OutfitSlots.{clothingItemData.EqExSlot}") { Tag = "!append-once" }
        );

        var nameSuffix = "$(base_color)";
        if (clothingItemData.SecondaryVariants.Count > 0)
        {
            nameSuffix = $"{nameSuffix}_$(secondary)";
        }

        var yamlData = new YamlMappingNode
        {
            { "$base", itemBase },
            { "$instances", instances },
            { "appearanceName", clothingItemData.GetAppearanceName() },
            { "entityName", $"{clothingItemData.ItemFileName}_factory_name" },
            { "localizedDescription", $"LocKey#{clothingItemData.ItemFileName}_i18n_desc" },
            { "displayName", $"LocKey#{clothingItemData.ItemFileName}_i18n_{nameSuffix}" },
            { "quality", "Quality.Legendary" },
            { "icon", CreateIconNode(clothingItemData, iconVariant) },
            { "statModifiers", ArchiveXlClothingItem.StatModifiers },
            { "appearanceSuffixes", new YamlSequenceNode() },
            { "statModifierGroups", ArchiveXlItem.StatModifierGroups }
        };

        if (clothingItemData.EqExSlot is not EquipmentExSlot.None)
        {
            yamlData.Add("placementSlots", placementSlots);
        }

        var comment =
            clothingItemData.Variants.SelectMany(color =>
            (clothingItemData.SecondaryVariants.Count > 0 ? clothingItemData.SecondaryVariants : [""])
            .Select(var => itemName.Replace("$(base_color)", color).Replace("$(secondary)", var))
            ).Select(s => $"Game.AddToInventory(\"{s}\")")
            .ToArray();

        WriteYamlRecords(clothingItemData, activeProject,
            [new ArchiveXlYamlRecord(itemName, yamlData, comment)]);
    }

    /// <summary>
    /// Points to the icon that <see cref="CreatePlaceholderIcons"/> generates for the variant
    /// </summary>
    private static YamlMappingNode CreateIconNode(ArchiveXlItem item, string variant) =>
        CreateIconNode(item, item.InkatlasPath, variant);

    private static YamlMappingNode CreateIconNode(ArchiveXlItem item, string inkatlasPath, string variant) => new()
    {
        { "atlasResourcePath", inkatlasPath }, { "atlasPartName", $"{item.ItemFileName}_{variant}" }
    };

    /// <summary>
    /// Writes the records to the item's .yaml file. Will not touch existing records that are identical.
    /// If existing records are different, the user decides whether to overwrite or keep them.
    /// </summary>
    private void WriteYamlRecords(ArchiveXlItem item, Cp77Project activeProject, List<ArchiveXlYamlRecord> records)
    {
        var yamlAbsPath = Path.Combine(activeProject.ResourcesDirectory, item.YamlFilePath);
        var existingRecords = YamlHelper.ReadYamlAsNodes(yamlAbsPath)?.Children ?? new YamlMappingNode().Children;

        var newRecords = records.Where(r => !existingRecords.ContainsKey(r.Name)).ToList();
        var changedRecords = records
            .Where(r => existingRecords.TryGetValue(r.Name, out var existing) && !existing.Equals(r.Content))
            .ToList();

        if (changedRecords.Count > 0 && !AskOverwriteRecords(item, changedRecords))
        {
            _logger.Info($"Kept existing records in {item.YamlFilePath}:\n\t" +
                         string.Join("\n\t", changedRecords.Select(r => r.Name)));
            changedRecords.Clear();
        }

        foreach (var record in records.Where(r => newRecords.Contains(r) || changedRecords.Contains(r)))
        {
            YamlHelper.ReplaceOrAppendRecord(yamlAbsPath, record.Name,
                new YamlMappingNode() { { record.Name, record.Content } }, record.Comment, preserveQuotes: true);
        }
    }

    private static bool AskOverwriteRecords(ArchiveXlItem item, List<ArchiveXlYamlRecord> records) =>
        Interactions.ShowConfirmation((
            $"These records in {item.YamlFilePath} are different from the generated ones:\n\n" +
            $"{string.Join("\n", records.Select(r => r.Name))}\n\n" +
            "Do you really want to overwrite them? You will lose your changes to these records.\n" +
            "Select No to keep them as they are.",
            "Overwrite existing records?",
            WMessageBoxImage.Warning,
            WMessageBoxButtons.YesNo)) == WMessageBoxResult.Yes;
}
