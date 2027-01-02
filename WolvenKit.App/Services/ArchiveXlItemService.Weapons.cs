using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.Common.Services;
using WolvenKit.Interfaces.Extensions;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.App.Services;

/// <summary>
/// Created by <see cref="WolvenKit.App.ViewModels.Dialogs.AddArchiveXlWeaponDialogViewModel"/>
/// </summary>
public class ArchiveXLWeaponData : ArchiveXlItem
{
    public static readonly YamlSequenceNode StatModifiers = new(
        new YamlScalarNode("Quality.IconicItem") { Tag = "!append-once" },
        new YamlScalarNode("Character.ScaleToPlayerLevel") { Tag = "!append-once" }
    );

    public string WeaponDescription { get; init; } = string.Empty;

    /// <summary>
    /// Record name of the base game weapon, e.g. Items.Preset_Katana_Default
    /// </summary>
    public string WeaponBase { get; init; } = string.Empty;

    /// <summary>
    /// Name of the iconic mod to take the effects from, without the "Items." prefix
    /// </summary>
    public string? IconicMod { get; init; }

    public bool IsMelee { get; init; }

    /// <summary>
    /// The first one is the look of the weapon itself. Each of the others gets its own item.
    /// </summary>
    public List<string> Appearances { get; init; } = ["default"];

    internal string DefaultAppearance => Appearances[0];

    internal IEnumerable<string> ExtraAppearances => Appearances.Skip(1);

    /// <summary>
    /// The HUD icon is next to the ammo counter. All appearances share it.
    /// </summary>
    public string HudInkatlasPath { get; set; } = string.Empty;

    /// <summary>
    /// The mesh appearances that the extra appearances use, in the order of <see cref="Appearances"/>
    /// </summary>
    internal List<ArchiveXLWeaponMeshAppearance> MeshAppearances { get; } = [];

    /// <summary>
    /// Names of the extra appearances in the .app files
    /// </summary>
    internal HashSet<CName> VariantAppearances { get; } = [];

    /// <summary>
    /// Project paths of the meshes that the current run has copied
    /// </summary>
    internal HashSet<string> NewMeshes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// modderName_itemName. Prefix for all generated names.
    /// </summary>
    internal string Identifier { get; set; } = string.Empty;

    internal string EntityFactoryName => $"{Identifier}_weapon_root";
    internal string AppearanceFactoryName => $"{Identifier}_weapon_appearance";
    internal string ProjectileFactoryName => $"{Identifier}_projectile";

    internal string WeaponRecord => $"Items.{Identifier}";
    internal string BlueprintRecord => $"{WeaponRecord}_blueprint";
    internal string IconicModRecord => $"{WeaponRecord}_iconic_mod";
    internal string ThrowAttackRecord => $"Attacks.{Identifier}_projectile";

    internal string GetVariantRecord(string appearance) => $"{WeaponRecord}_{appearance}";

    internal string IconicModBase => IsMelee ? "Items.IconicMeleeWeaponModBase" : "Items.IconicWeaponModBase";

    internal string IconicSlot =>
        IsMelee ? "AttachmentSlots.IconicMeleeWeaponMod1" : "AttachmentSlots.IconicWeaponModLegendary";

    internal string IconicSlotElement =>
        IsMelee ? "Items.IconicMeleeWeaponModElement" : "Items.IconicRangedWeaponModElement";

    /// <summary>
    /// Base game files that the weapon's root entity and .app are copied from
    /// </summary>
    internal string EntitySource { get; set; } = string.Empty;
    internal string AppearanceSource { get; set; } = string.Empty;

    /// <summary>
    /// Null if the weapon can't be thrown
    /// </summary>
    internal ArchiveXLWeaponProjectile? Projectile { get; set; }

    internal string ProjectileEntityPath => Path.Combine(FilesRelPath, "projectile.ent").ToArchiveFilePath();
    internal string ProjectileAppPath => Path.Combine(FilesRelPath, "projectile.app").ToArchiveFilePath();

    internal YamlMappingNode Blueprint { get; set; } = [];
    internal List<ArchiveXLWeaponPart> Parts { get; } = [];

    /// <summary>
    /// Part presets of the base weapon that already fill the iconic slot
    /// </summary>
    internal List<string> InheritedIconicPresets { get; } = [];

    /// <summary>
    /// Everything that goes into the iconic mod's OnAttach: our own abilities and unchanged base game ones
    /// </summary>
    internal List<string> IconicAttachments { get; } = [];
    internal List<ArchiveXLWeaponAbility> IconicAbilities { get; } = [];

    /// <summary>
    /// Path in project => base game path. Finds different files that would end up under the same path.
    /// </summary>
    internal Dictionary<string, string> ResourceSources { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static bool AreAppearancesValid(IReadOnlyCollection<string> appearances) =>
        appearances.Count > 0 &&
        appearances.All(name => !string.IsNullOrEmpty(name) &&
                                name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')) &&
        appearances.Distinct(StringComparer.Ordinal).Count() == appearances.Count;
}

internal sealed record ArchiveXLWeaponPart(
    string Slot,
    string OriginalPreset,
    List<string> OriginalListElements,
    string OriginalItem,
    string ItemName,
    string AppearanceName,
    string AppearanceSource,
    string AppearancePath);

internal sealed record ArchiveXLWeaponAbility(string? Source, string Record);

/// <param name="AbsolutePath">Path of the .app or .ent file</param>
/// <param name="File">The file's content</param>
/// <param name="Components">All mesh components, and whether they belong to an extra appearance</param>
internal sealed record ArchiveXLWeaponFile(
    string AbsolutePath,
    CR2WFile File,
    List<(IRedMeshComponent Component, bool IsVariant)> Components);

/// <param name="MeshPath">Project path of the mesh</param>
/// <param name="Source">The mesh appearance to copy</param>
/// <param name="Name">The name of the copy</param>
internal sealed record ArchiveXLWeaponMeshAppearance(string MeshPath, CName Source, CName Name);

/// <summary>
/// The entity that replaces a weapon in flight after the player throws it.
/// </summary>
/// <param name="EntitySource">Base game projectile entity</param>
/// <param name="AttackSource">Base game attack that spawns the projectile, if the weapon has one</param>
internal sealed record ArchiveXLWeaponProjectile(string EntitySource, string? AttackSource);

public partial class ArchiveXlItemService
{
    private static readonly string[] s_weaponFactories =
    [
        @"ep1\gameplay\factories\items\weapons\weapons.csv",
        @"base\gameplay\factories\items\weapons\weapons.csv"
    ];

    private static readonly string[] s_weaponAppearanceFactories =
    [
        @"ep1\gameplay\factories\items\weapons\weapons_appearances.csv",
        @"base\gameplay\factories\items\weapons\weapons_appearances.csv"
    ];

    private static readonly string[] s_weaponPartAppearanceFactories =
    [
        @"ep1\gameplay\factories\items\weapons\parts_appearances.csv",
        @"base\gameplay\factories\items\weapons\parts_appearances.csv"
    ];

    private static readonly string[] s_projectileFactories = [@"base\gameplay\factories\items\projectiles.csv"];

    /// <summary>
    /// Weapon parts that get their own item and .app file, and the suffix for their names
    /// </summary>
    private static readonly Dictionary<string, string> s_weaponPartSuffixes = new()
    {
        ["AttachmentSlots.Receiver"] = "rcv",
        ["AttachmentSlots.Magazine"] = "mag_std",
        ["AttachmentSlots.MagazineEmpty"] = "mag_stdr"
    };

    /// <summary>
    /// Base game weapons that the generator can't copy, because their parts or appearance can't be resolved
    /// </summary>
    public static readonly HashSet<string> UnsupportedWeaponBases =
    [
        "Items.Preset_HMG_Invisible",
        "Items.Preset_Hercules_Prototype",
        "Items.Preset_Kenshin_MQ041",
        "Items.Preset_Knife_Boar_Carver",
        "Items.Preset_Kolac_Tiny_Mike",
        "Items.Preset_Kolac_Tiny_Mike_Legendary",
        "Items.Preset_Metel_AirDrop",
        "Items.Preset_Metel_Kurt",
        "Items.Preset_Osprey_Prototype",
        "Items.Preset_Ticon_Gwent",
        "Items.Preset_Ticon_Reed"
    ];

    private static readonly (string StatType, string ModifierType)[] s_weaponStatModifiers =
    [
        ("BaseStats.DPS", "Multiplier"),
        ("BaseStats.CritChance", "Multiplier"),
        ("BaseStats.PhysicalDamage", "Multiplier"),
        ("BaseStats.Accuracy", "Multiplier"),
        ("BaseStats.ThermalDamage", "Additive"),
        ("BaseStats.BurningApplicationRate", "Additive")
    ];

    public void CreateEquipmentItem(ArchiveXLWeaponData weaponData)
    {
        var activeProject = GetActiveProject();
        var projectFiles = activeProject.ModFiles.ToList();

        EnsureInputValidity(weaponData);

        SetPathsAndCreateDirectories(weaponData, activeProject);

        ReadBaseWeapon(weaponData);

        EnsureRecordValidity(weaponData);

        AddRootEntity(weaponData, activeProject);

        RegisterInFactory(weaponData, activeProject);

        RegisterInXlFile(weaponData, activeProject);

        CreatePlaceholderIcons(weaponData, activeProject, [.. weaponData.Appearances]);

        CreatePlaceholderInkatlas(weaponData, activeProject, weaponData.HudInkatlasPath, ["hudicon"], 180, 80, true);

        AddAppFile(weaponData, activeProject);

        AddProjectileFiles(weaponData, activeProject);

        AdjustWeaponMeshes(weaponData, activeProject);

        CreateYamlEntry(weaponData, activeProject);

        RegisterInTranslationFile(weaponData, activeProject);

        ReportSuccess(weaponData, weaponData.ItemName, projectFiles, activeProject);
    }

    private static void EnsureInputValidity(ArchiveXLWeaponData weaponData)
    {
        if (!IsValidItemName(weaponData.ItemName) || string.IsNullOrWhiteSpace(weaponData.ItemFileName))
        {
            throw new InvalidOperationException("Select a weapon base and enter a valid weapon name.");
        }

        if (!ArchiveXLWeaponData.AreAppearancesValid(weaponData.Appearances))
        {
            throw new InvalidOperationException(
                "Appearances must be unique lowercase names containing only letters, numbers and underscores.");
        }
    }

    /// <summary>
    /// Sets default paths in weaponData and creates folders if necessary. All files go into modderName/weapons/itemName.
    /// </summary>
    private void SetPathsAndCreateDirectories(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        weaponData.Identifier = $"{GetModderName()}_{weaponData.ItemFileName}";

        var directory = Path.Combine(GetModderName(), "weapons", weaponData.ItemFileName).ToArchiveFilePath();
        weaponData.FilesRelPath = directory;
        weaponData.ControlFilesRelPath = directory;

        weaponData.RootEntityPath = Path.Combine(directory, "weapon_root.ent");
        weaponData.AppFilePath = Path.Combine(directory, "weapon.app");
        weaponData.FactoryFilePath = Path.Combine(directory, "factory.csv");
        weaponData.HudInkatlasPath = Path.Combine(directory, $"{weaponData.ItemFileName}_hudicon.inkatlas")
            .ToArchiveFilePath();
        weaponData.TranslationFileRelPath = Path.Combine(directory, "i18n", "en_us.json");
        weaponData.YamlFilePath = Path.Combine(
            activeProject.GetRelativeResourceTweakDirectory(true),
            $"{activeProject.ModName.ToArchiveFileName()}.yaml").ToOsFilePath();

        SetSharedPathsAndCreateDirectories(weaponData, activeProject);
    }

    #region base weapon

    /// <summary>
    /// Collects everything we need from the base game weapon
    /// </summary>
    private void ReadBaseWeapon(ArchiveXLWeaponData weaponData)
    {
        weaponData.ResourceSources.Clear();
        weaponData.MeshAppearances.Clear();
        weaponData.VariantAppearances.Clear();
        weaponData.NewMeshes.Clear();
        weaponData.EntitySource =
            FindWeaponFactoryPath(s_weaponFactories, GetWeaponFlatName(weaponData.WeaponBase, "entityName"));
        weaponData.AppearanceSource = FindWeaponFactoryPath(s_weaponAppearanceFactories,
            GetWeaponFlatName(weaponData.WeaponBase, "appearanceResourceName"));
        weaponData.Projectile = ReadProjectile(weaponData.WeaponBase);

        CollectWeaponParts(weaponData);
        CollectIconicAbilities(weaponData);
        weaponData.Blueprint = CreateWeaponBlueprint(weaponData);
    }

    private void CollectWeaponParts(ArchiveXLWeaponData weaponData)
    {
        weaponData.Parts.Clear();
        weaponData.InheritedIconicPresets.Clear();

        if (TweakDBService.GetFlat((TweakDBID)$"{weaponData.WeaponBase}.slotPartListPreset") is not
            CArray<TweakDBID> presets)
        {
            return;
        }

        foreach (var preset in presets)
        {
            var presetName = preset.GetResolvedText() ??
                             throw new InvalidOperationException(
                                 $"Weapon {weaponData.WeaponBase} has an unresolved part preset.");
            var slot = GetRequiredLink(presetName, "slot");

            if (slot == weaponData.IconicSlot)
            {
                weaponData.InheritedIconicPresets.Add(presetName);
            }

            if (!s_weaponPartSuffixes.TryGetValue(slot, out var suffix))
            {
                continue;
            }

            if (weaponData.Parts.Any(part => part.Slot == slot))
            {
                throw new InvalidOperationException(
                    $"Weapon {weaponData.WeaponBase} has multiple presets for {slot}.");
            }

            var originalItem = GetRequiredLink(presetName, "itemPartPreset");
            weaponData.Parts.Add(new ArchiveXLWeaponPart(
                slot,
                presetName,
                GetPartListElements(weaponData.WeaponBase, slot),
                originalItem,
                $"{weaponData.WeaponRecord}_{suffix}",
                $"{weaponData.Identifier}_{suffix}_appearance",
                FindWeaponFactoryPath(s_weaponPartAppearanceFactories,
                    GetWeaponFlatName(originalItem, "appearanceResourceName")),
                Path.Combine(weaponData.FilesRelPath, $"{suffix}.app")));
        }
    }

    /// <summary>
    /// Finds the entries in the weapon's slotPartList, which holds the parts that are allowed in each slot.
    /// Some weapons have none.
    /// </summary>
    private static List<string> GetPartListElements(string weaponBase, string slot) =>
        TweakDBService.GetFlat((TweakDBID)$"{weaponBase}.slotPartList") is CArray<TweakDBID> elements
            ? elements.Select(element => element.GetResolvedText() ??
                                         throw new InvalidOperationException(
                                             $"Weapon {weaponBase} has an unresolved part list."))
                .Where(element => GetLink(element, "slot") == slot).ToList()
            : [];

    /// <summary>
    /// Abilities with a UI description are cloned, so that they can show the description from the dialog.
    /// All others are attached as they are.
    /// </summary>
    private static void CollectIconicAbilities(ArchiveXLWeaponData weaponData)
    {
        weaponData.IconicAttachments.Clear();
        weaponData.IconicAbilities.Clear();

        foreach (var source in GetIconicModAttachments(weaponData.IconicMod))
        {
            if (GetLink(source, "UIData") is not null)
            {
                AddAbility(source);
            }
            else
            {
                weaponData.IconicAttachments.Add(source);
            }
        }

        // make sure we always have an ability to show the description
        if (weaponData.IconicAbilities.Count == 0)
        {
            AddAbility(null);
        }

        return;

        void AddAbility(string? source)
        {
            var count = weaponData.IconicAbilities.Count;
            var suffix = count == 0 ? "" : $"_{count + 1}";
            var ability = new ArchiveXLWeaponAbility(source, $"{weaponData.WeaponRecord}_iconic_ability{suffix}");

            weaponData.IconicAbilities.Add(ability);
            weaponData.IconicAttachments.Add(ability.Record);
        }
    }

    private static IEnumerable<string> GetIconicModAttachments(string? iconicMod)
    {
        if (string.IsNullOrEmpty(iconicMod))
        {
            return [];
        }

        if (TweakDBService.GetFlat((TweakDBID)$"Items.{iconicMod}.OnAttach") is not CArray<TweakDBID> attachments)
        {
            throw new InvalidOperationException($"Items.{iconicMod} has no resolvable OnAttach list.");
        }

        return attachments.Select(id => id.GetResolvedText() ??
                                        throw new InvalidOperationException(
                                            $"Items.{iconicMod} has an unresolved OnAttach record."));
    }

    /// <summary>
    /// Copies the base weapon's blueprint and adds the iconic slot if it doesn't have one
    /// </summary>
    private static YamlMappingNode CreateWeaponBlueprint(ArchiveXLWeaponData weaponData)
    {
        var blueprint = GetRequiredLink(weaponData.WeaponBase, "blueprint");
        var rootElement = CopyBlueprintElement(GetRequiredLink(blueprint, "rootElement"), []);

        if (!HasSlot(rootElement))
        {
            ((YamlSequenceNode)rootElement.Children["childElements"]).Add(weaponData.IconicSlotElement);
        }

        return new YamlMappingNode { { "$type", "ItemBlueprint" }, { "rootElement", rootElement } };

        bool HasSlot(YamlMappingNode element) =>
            element.Children["slot"].ToString() == weaponData.IconicSlot ||
            ((YamlSequenceNode)element.Children["childElements"]).OfType<YamlMappingNode>().Any(HasSlot);
    }

    private static YamlMappingNode CopyBlueprintElement(string elementName, string[] ancestors)
    {
        if (ancestors.Contains(elementName))
        {
            throw new InvalidOperationException($"Weapon blueprint element {elementName} contains itself.");
        }

        if (TweakDBService.GetFlat((TweakDBID)$"{elementName}.childElements") is not CArray<TweakDBID> childIds)
        {
            throw new InvalidOperationException($"Weapon blueprint element {elementName} has no child list.");
        }

        var children = childIds.Select(id => CopyBlueprintElement(
            id.GetResolvedText() ??
            throw new InvalidOperationException($"Weapon blueprint element {elementName} has an unresolved child."),
            [.. ancestors, elementName]));

        var element = new YamlMappingNode
        {
            { "$type", "ItemBlueprintElement" },
            { "slot", GetRequiredLink(elementName, "slot") },
            { "childElements", new YamlSequenceNode(children) }
        };

        if (GetLink(elementName, "prereqID") is { } prerequisite)
        {
            element.Add("prereqID", prerequisite);
        }

        return element;
    }

    /// <summary>
    /// Returns the name of the record that a TweakDB property points to, or null if it is not set.
    /// </summary>
    private static string? GetLink(string record, string property) =>
        TweakDBService.GetFlat((TweakDBID)$"{record}.{property}") switch
        {
            null => null,
            TweakDBID id when id == TweakDBID.Empty => null,
            TweakDBID id when id.GetResolvedText() is { Length: > 0 } name => name,
            _ => throw new InvalidOperationException($"{record}.{property} does not point to a known record.")
        };

    private static string GetRequiredLink(string record, string property) =>
        GetLink(record, property) ?? throw new InvalidOperationException($"{record} has no {property}.");

    private static string GetWeaponFlatName(string record, string property)
    {
        if (TweakDBService.GetFlat((TweakDBID)$"{record}.{property}") is CName value &&
            value.GetResolvedText() is { Length: > 0 } name && name != "None")
        {
            return name;
        }

        throw new InvalidOperationException($"Weapon {record} has no resolvable {property}.");
    }

    private string FindWeaponFactoryPath(IEnumerable<string> factories, string name) =>
        factories
            .Select(path => _archiveManager.GetCR2WFile(path)?.RootChunk)
            .OfType<C2dArray>()
            .Select(factory => factory.CompiledData.FirstOrDefault(r => r.Count >= 2 && r[0].GetString() == name))
            .Select(row => row?[1].GetString())
            .FirstOrDefault(path => !string.IsNullOrEmpty(path))
        ?? throw new InvalidOperationException($"No weapon factory entry found for {name}.");

    #endregion

    #region validation

    /// <summary>
    /// Makes sure that the generated record names don't conflict with each other, or with the game's own records
    /// </summary>
    private static void EnsureRecordValidity(ArchiveXLWeaponData weaponData)
    {
        string[] generatedRecords =
        [
            weaponData.BlueprintRecord,
            weaponData.IconicModRecord,
            weaponData.ThrowAttackRecord,
            .. weaponData.Parts.Select(part => part.ItemName),
            .. weaponData.IconicAbilities.Select(ability => ability.Record)
        ];
        var variantRecords = weaponData.ExtraAppearances.Select(weaponData.GetVariantRecord).ToList();

        if (variantRecords.FirstOrDefault(generatedRecords.Contains) is { } conflict)
        {
            throw new InvalidOperationException(
                $"An appearance would overwrite the generated record {conflict}. Please pick another name.");
        }

        if (generatedRecords.Concat(variantRecords)
                .FirstOrDefault(name => TweakDBService.GetRecord((TweakDBID)name) is not null) is { } existing)
        {
            throw new InvalidOperationException($"{existing} already exists in TweakDB.");
        }
    }

    #endregion

    #region entity and appearance files

    private void AddRootEntity(ArchiveXLWeaponData weaponData, Cp77Project activeProject) =>
        CopyWeaponEntity(weaponData, activeProject, weaponData.EntitySource, weaponData.RootEntityPath);

    private void AddAppFile(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        CopyWeaponAppFile(weaponData, activeProject, weaponData.AppearanceSource, weaponData.AppFilePath,
            weaponData.WeaponBase);

        foreach (var part in weaponData.Parts)
        {
            CopyWeaponAppFile(weaponData, activeProject, part.AppearanceSource, part.AppearancePath,
                part.OriginalItem);
        }
    }

    /// <summary>
    /// Copies an entity and its meshes from the base game. Will do nothing if the entity exists.
    /// </summary>
    private void CopyWeaponEntity(ArchiveXLWeaponData weaponData, Cp77Project activeProject, string sourcePath,
        string destPath)
    {
        var (cr2W, entity) = ReadGameFile<entEntityTemplate>(sourcePath);

        // Do this even if the entity exists, so that we find files with conflicting paths
        var meshes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        RedirectMeshes(weaponData, entity.Components, meshes);

        var entityAbsPath = Path.Combine(activeProject.ModDirectory, destPath);
        if (File.Exists(entityAbsPath))
        {
            return;
        }

        AddWeaponMeshes(weaponData, meshes, activeProject);
        WriteWeaponCr2W(cr2W, entityAbsPath);
    }

    /// <summary>
    /// Copies the item's appearances and their meshes from a base game .app file, then adds the extra appearances.
    /// Will not change appearances that already exist in the project.
    /// </summary>
    private void CopyWeaponAppFile(ArchiveXLWeaponData weaponData, Cp77Project activeProject, string sourcePath,
        string destPath, string itemRecord)
    {
        var (cr2W, app) = ReadGameFile<appearanceAppearanceResource>(sourcePath);
        var appFileAbsPath = Path.Combine(activeProject.ModDirectory, destPath);

        RemoveUnusedAppearances(app, itemRecord, sourcePath);

        if (app.BaseEntity.DepotPath != ResourcePath.Empty)
        {
            var entityPath = app.BaseEntity.DepotPath.GetResolvedText() ??
                             throw new InvalidOperationException(
                                 $"The base entity in {sourcePath} has an unresolved path.");
            var entityDestPath = GetWeaponResourceTarget(weaponData.FilesRelPath, entityPath, "entities",
                weaponData.ResourceSources);
            CopyWeaponEntity(weaponData, activeProject, entityPath, entityDestPath);
            app.BaseEntity = new CResourceAsyncReference<entEntityTemplate>(entityDestPath, app.BaseEntity.Flags);
        }

        var meshes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var appearance in app.Appearances.Select(handle => handle.Chunk)
                     .OfType<appearanceAppearanceDefinition>())
        {
            // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
            // Components are null in slaughtomatic's receiver .app
            RedirectMeshes(weaponData, appearance.Components ?? [], meshes);

            appearance.ResolvedDependencies =
            [
                .. appearance.ResolvedDependencies
                    .Where(dependency => !meshes.ContainsKey(dependency.DepotPath.GetResolvedText() ?? ""))
                    .ToList()
            ];
        }

        if (!File.Exists(appFileAbsPath))
        {
            AddWeaponMeshes(weaponData, meshes, activeProject);
            NameDefaultAppearance(weaponData, app);
            AddExtraAppearances(weaponData, app, destPath, itemRecord);
            WriteWeaponCr2W(cr2W, appFileAbsPath);
            return;
        }

        _logger.Info($"Appearance {destPath} already exists; preserving its existing appearances.");
        if (!weaponData.ExtraAppearances.Any())
        {
            return;
        }

        cr2W = _cr2WTools.ReadCr2W(appFileAbsPath);
        if (cr2W.RootChunk is not appearanceAppearanceResource existingApp)
        {
            throw new InvalidOperationException($"Appearance {destPath} is not an appearance resource.");
        }

        AddExtraAppearances(weaponData, existingApp, destPath, itemRecord);
        WriteWeaponCr2W(cr2W, appFileAbsPath);
    }

    /// <summary>
    /// Base game .app files can hold appearances for many items, and several for the same item.
    /// Keeps only the one that becomes the weapon's default appearance.
    /// </summary>
    private void RemoveUnusedAppearances(appearanceAppearanceResource app, string itemRecord, string appPath)
    {
        var tags = GetVisualTags(itemRecord);
        var matching = app.Appearances.Where(handle => HasAnyTag(handle, tags)).ToList();

        if (matching.Count > 0)
        {
            app.Appearances = [.. matching];
        }
        else if (tags.Count > 0)
        {
            _logger.Warning(
                $"No appearance in {appPath} matches {itemRecord}'s visual tags; using the default appearance.");
        }

        if ((FindDefaultAppearance(app) ?? app.Appearances.FirstOrDefault()) is not { Chunk: not null } defaultAppearance)
        {
            throw new InvalidOperationException($"Cannot find a usable default appearance in {appPath}.");
        }

        app.Appearances = [defaultAppearance];
    }

    public static bool IsValidItemName(string s)
    {
        return !string.IsNullOrWhiteSpace(s) && s.All(c =>
            char.IsLetterOrDigit(c) || c == ' ' || c == '_' || c == '-');
    }

    /// <summary>
    /// Names the only appearance after the weapon's first variant.
    /// The game finds it by its tag, so the name can be anything.
    /// </summary>
    private static void NameDefaultAppearance(ArchiveXLWeaponData weaponData, appearanceAppearanceResource app)
    {
        var defaultHandle = app.Appearances[0];
        defaultHandle.Chunk!.Name = weaponData.DefaultAppearance;
        if (!HasAnyTag(defaultHandle, ["Default"]))
        {
            defaultHandle.Chunk.VisualTags.Tags.Add("Default");
        }
    }

    /// <summary>
    /// Adds a copy of the default appearance for each extra appearance that doesn't exist yet
    /// </summary>
    private static void AddExtraAppearances(ArchiveXLWeaponData weaponData, appearanceAppearanceResource app,
        string appPath, string itemRecord)
    {
        if (!weaponData.ExtraAppearances.Any())
        {
            return;
        }

        if (FindDefaultAppearance(app) is not { Chunk: { } defaultAppearance } defaultHandle ||
            defaultAppearance.Name.GetResolvedText() is not { } defaultName)
        {
            throw new InvalidOperationException($"Cannot find a usable default appearance in {appPath}.");
        }

        // The copy must not match the original item's tags
        HashSet<string> originalTags = [.. GetVisualTags(itemRecord), "Default"];

        foreach (var name in weaponData.ExtraAppearances)
        {
            // Weapons from older WolvenKit versions have the default appearance's name as a prefix
            if (app.Appearances.Select(handle => handle.Chunk?.Name.GetResolvedText())
                    .FirstOrDefault(other => other == name || other == $"{defaultName}_{name}") is { } existingName)
            {
                weaponData.VariantAppearances.Add(existingName);
                continue;
            }

            weaponData.VariantAppearances.Add(name);

            var copy = (CHandle<appearanceAppearanceDefinition>)defaultHandle.DeepCopy();
            var tags = copy.Chunk!.VisualTags.Tags
                .Where(tag => tag.GetResolvedText() is not { } text || (text != name && !originalTags.Contains(text)))
                .ToList();

            copy.Chunk.Name = name;
            copy.Chunk.VisualTags.Tags = [.. tags, name];
            SetMeshAppearances(weaponData, copy.Chunk, name);
            app.Appearances.Add(copy);
        }
    }

    /// <summary>
    /// Gives the extra appearance its own appearance in each mesh. <see cref="AdjustWeaponMeshes"/> creates them.
    /// </summary>
    private static void SetMeshAppearances(ArchiveXLWeaponData weaponData, appearanceAppearanceDefinition appearance,
        string name)
    {
        // ReSharper disable once NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
        // Components are null in slaughtomatic's receiver .app
        foreach (var component in (appearance.Components ?? []).OfType<IRedMeshComponent>())
        {
            if (component.Mesh.DepotPath.GetResolvedText() is not { Length: > 0 } meshPath)
            {
                continue;
            }

            // Components can show the same mesh with different appearances
            var source = component.MeshAppearance;
            var isNameTaken = weaponData.MeshAppearances.Any(other =>
                other.MeshPath == meshPath && other.Name == name && other.Source != source);
            CName meshAppearance = isNameTaken ? $"{name}_{source.GetResolvedText()}" : name;

            var newAppearance = new ArchiveXLWeaponMeshAppearance(meshPath, source, meshAppearance);
            if (!weaponData.MeshAppearances.Contains(newAppearance))
            {
                weaponData.MeshAppearances.Add(newAppearance);
            }

            component.MeshAppearance = meshAppearance;
        }
    }

    /// <summary>
    /// Gives each mesh one appearance per variant, in the same order.
    /// Meshes from earlier runs keep their appearances and only get the missing ones.
    /// </summary>
    private void AdjustWeaponMeshes(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        var files = ReadWeaponFiles(weaponData, activeProject);
        var componentsByMesh = files.SelectMany(file => file.Components)
            .Where(c => c.Component.Mesh.DepotPath.GetResolvedText() is { Length: > 0 })
            .ToLookup(c => c.Component.Mesh.DepotPath.GetResolvedText()!, StringComparer.OrdinalIgnoreCase);

        foreach (var meshPath in weaponData.NewMeshes.Union(weaponData.MeshAppearances.Select(a => a.MeshPath),
                     StringComparer.OrdinalIgnoreCase))
        {
            var meshAbsPath = Path.Combine(activeProject.ModDirectory, meshPath);
            if (!File.Exists(meshAbsPath))
            {
                continue;
            }

            var (file, mesh) = ReadProjectFile<CMesh>(activeProject, meshPath);
            var variants = weaponData.MeshAppearances
                .Where(a => string.Equals(a.MeshPath, meshPath, StringComparison.OrdinalIgnoreCase)).ToList();

            if (weaponData.NewMeshes.Contains(meshPath))
            {
                var components = componentsByMesh[meshPath].Where(c => !c.IsVariant).Select(c => c.Component).ToList();
                if (components.Count == 0)
                {
                    continue;
                }

                SetWeaponMeshAppearances(mesh, components, weaponData.DefaultAppearance, variants);
                WriteWeaponCr2W(file, meshAbsPath);
                continue;
            }

            var missing = variants.Where(a => mesh.Appearances.All(handle => handle.Chunk?.Name != a.Name)).ToList();
            foreach (var (_, source, name) in missing)
            {
                AddMeshAppearance(mesh, FindMeshAppearance(mesh, source), name);
            }

            if (missing.Count > 0)
            {
                WriteWeaponCr2W(file, meshAbsPath);
            }
        }

        if (weaponData.NewMeshes.Count == 0)
        {
            return;
        }

        foreach (var file in files.Where(file => file.Components.Any(c =>
                     weaponData.NewMeshes.Contains(c.Component.Mesh.DepotPath.GetResolvedText() ?? ""))))
        {
            WriteWeaponCr2W(file.File, file.AbsolutePath);
        }
    }

    /// <summary>
    /// Replaces the mesh's appearances with one for each variant, and any others that the components use
    /// </summary>
    /// <param name="mesh">The copied base game mesh</param>
    /// <param name="components">The components that don't belong to a variant. The first one shows the default look.</param>
    /// <param name="defaultName">The new name for the default look</param>
    /// <param name="variants">The appearances to create for the other variants</param>
    private static void SetWeaponMeshAppearances(CMesh mesh, List<IRedMeshComponent> components, string defaultName,
        List<ArchiveXLWeaponMeshAppearance> variants)
    {
        var defaultAppearance = FindMeshAppearance(mesh, components[0].MeshAppearance) ??
                                new CHandle<meshMeshAppearance>(new meshMeshAppearance());
        var usedAppearances = components
            .Select(component => (Component: component,
                Appearance: FindMeshAppearance(mesh, component.MeshAppearance) ?? defaultAppearance)).ToList();
        var otherAppearances = usedAppearances.Select(used => used.Appearance).Distinct()
            .Where(appearance => appearance != defaultAppearance).ToList();
        var templates = variants
            .Select(variant => (variant.Name, Template: FindMeshAppearance(mesh, variant.Source) ?? defaultAppearance))
            .ToList();

        mesh.Appearances = [defaultAppearance];
        foreach (var (name, template) in templates)
        {
            AddMeshAppearance(mesh, template, name);
        }

        defaultAppearance.Chunk!.Name = defaultName;

        foreach (var appearance in otherAppearances)
        {
            if (mesh.Appearances.Any(handle => handle.Chunk?.Name == appearance.Chunk!.Name))
            {
                appearance.Chunk!.Name = $"{appearance.Chunk.Name.GetResolvedText()}_original";
            }

            mesh.Appearances.Add(appearance);
        }

        foreach (var (component, appearance) in usedAppearances)
        {
            component.MeshAppearance = appearance.Chunk!.Name;
        }
    }

    /// <summary>
    /// A mesh without the requested appearance shows its default appearance
    /// </summary>
    private static CHandle<meshMeshAppearance>? FindMeshAppearance(CMesh mesh, CName name) =>
        mesh.Appearances.FirstOrDefault(handle => handle.Chunk?.Name == name) ??
        mesh.Appearances.FirstOrDefault(handle => handle.Chunk?.Name == "default") ??
        mesh.Appearances.FirstOrDefault(handle => handle.Chunk is not null);

    /// <summary>
    /// Reads the mesh components of the weapon's .app and .ent files.
    /// The components of the default appearances come first.
    /// </summary>
    private List<ArchiveXLWeaponFile> ReadWeaponFiles(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        var weaponAppPath = Path.Combine(activeProject.ModDirectory, weaponData.AppFilePath);
        return Directory.EnumerateFiles(Path.Combine(activeProject.ModDirectory, weaponData.FilesRelPath), "*.*",
                SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".app" or ".ent")
            .OrderByDescending(path => string.Equals(path, weaponAppPath, StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, File: _cr2WTools.ReadCr2W(path)))
            .Select(file => new ArchiveXLWeaponFile(file.Path, file.File, file.File.RootChunk switch
            {
                appearanceAppearanceResource app => ReadAppComponents(app),
                entEntityTemplate entity => [.. GetMeshes(entity.Components).Select(component => (component, false))],
                _ => []
            })).ToList();

        List<(IRedMeshComponent, bool)> ReadAppComponents(appearanceAppearanceResource app)
        {
            var defaultAppearance = FindDefaultAppearance(app);
            return app.Appearances.OrderByDescending(handle => handle == defaultAppearance)
                .Select(handle => handle.Chunk).OfType<appearanceAppearanceDefinition>()
                .SelectMany(appearance => GetMeshes(appearance.Components).Select(component =>
                    (component, weaponData.VariantAppearances.Contains(appearance.Name)))).ToList();
        }

        static IEnumerable<IRedMeshComponent> GetMeshes(IEnumerable<entIComponent>? components) =>
            (components ?? []).OfType<IRedMeshComponent>();
    }

    private static HashSet<string> GetVisualTags(string itemRecord) =>
        TweakDBService.GetFlat((TweakDBID)$"{itemRecord}.visualTags") is CArray<CName> tags
            ? tags.Select(tag => tag.GetResolvedText()).OfType<string>().Where(tag => tag != "").ToHashSet()
            : [];

    private static bool HasAnyTag(CHandle<appearanceAppearanceDefinition> handle, HashSet<string> tags) =>
        handle.Chunk?.VisualTags.Tags.Any(tag => tag.GetResolvedText() is { } name && tags.Contains(name)) == true;

    private static CHandle<appearanceAppearanceDefinition>? FindDefaultAppearance(appearanceAppearanceResource app) =>
        app.Appearances.FirstOrDefault(handle =>
            HasAnyTag(handle, ["Default"]) || handle.Chunk?.Name.GetResolvedText() == "default") ??
        app.Appearances.FirstOrDefault(handle => handle.Chunk?.Components is not null);

    /// <summary>
    /// Points mesh components to the weapon's mesh folder, and adds the paths to meshes (base game path => project path)
    /// </summary>
    private static void RedirectMeshes(ArchiveXLWeaponData weaponData, IEnumerable<entIComponent> components,
        Dictionary<string, string> meshes)
    {
        foreach (var component in components.OfType<IRedMeshComponent>())
        {
            if (component.Mesh.DepotPath == ResourcePath.Empty)
            {
                continue;
            }

            var sourcePath = component.Mesh.DepotPath.GetResolvedText() ??
                             throw new InvalidOperationException("A weapon component has an unresolved mesh path.");
            var destPath = GetWeaponResourceTarget(weaponData.FilesRelPath, sourcePath, "meshes",
                weaponData.ResourceSources);

            meshes[sourcePath] = destPath;
            component.Mesh = new CResourceAsyncReference<CMesh>(destPath, component.Mesh.Flags);
        }
    }

    /// <summary>
    /// Copies meshes from the base game. Will not overwrite existing files.
    /// </summary>
    private void AddWeaponMeshes(ArchiveXLWeaponData weaponData, Dictionary<string, string> meshes,
        Cp77Project activeProject)
    {
        foreach (var (sourcePath, destPath) in meshes)
        {
            var meshAbsPath = Path.Combine(activeProject.ModDirectory, destPath);
            if (!File.Exists(meshAbsPath))
            {
                WriteWeaponCr2W(ReadGameFile<CMesh>(sourcePath).File, meshAbsPath);
                weaponData.NewMeshes.Add(destPath);
            }
        }
    }

    internal static string GetWeaponResourceTarget(string directory, string source, string folder,
        Dictionary<string, string> resourceSources)
    {
        var target = Path.Combine(directory, folder, Path.GetFileName(source)).ToArchiveFilePath();
        if (resourceSources.TryGetValue(target, out var previous) &&
            !string.Equals(previous, source, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Weapon resources {previous} and {source} both map to {target}.");
        }

        resourceSources[target] = source;
        return target;
    }

    private (CR2WFile File, T RootChunk) ReadGameFile<T>(string path) where T : RedBaseClass =>
        _archiveManager.GetCR2WFile(path) is { RootChunk: T rootChunk } file
            ? (file, rootChunk)
            : throw new InvalidOperationException($"Cannot read {typeof(T).Name} {path}.");

    private void WriteWeaponCr2W(CR2WFile file, string path)
    {
        if (!_cr2WTools.WriteCr2W(file, path))
        {
            throw new IOException($"Could not write {path}; see the log for details.");
        }
    }

    #endregion

    #region projectile

    /// <summary>
    /// Finds the base weapon's projectile. Returns null if the weapon can't be thrown.
    /// </summary>
    private ArchiveXLWeaponProjectile? ReadProjectile(string weaponBase)
    {
        if (TweakDBService.GetFlat((TweakDBID)$"{weaponBase}.tags") is not CArray<CName> tags ||
            tags.All(tag => tag.GetResolvedText() != "Throwable") ||
            GetProjectileName(weaponBase) is not { } projectileName)
        {
            return null;
        }

        var attacks = TweakDBService.GetFlat((TweakDBID)$"{weaponBase}.attacks") as CArray<TweakDBID> ?? [];

        return new ArchiveXLWeaponProjectile(
            FindWeaponFactoryPath(s_projectileFactories, projectileName),
            attacks.Select(attack => attack.GetResolvedText())
                .FirstOrDefault(attack => attack is not null && GetProjectileName(attack) == projectileName));
    }

    private static string? GetProjectileName(string record) =>
        TweakDBService.GetFlat((TweakDBID)$"{record}.projectileTemplateName") is CName value &&
        value.GetResolvedText() is { Length: > 0 } name && name != "None"
            ? name
            : null;

    /// <summary>
    /// Creates the projectile's root entity and .app file, with one appearance for each appearance in the weapon's
    /// .app file. The game looks up the projectile's appearance by the name of the weapon's appearance.
    /// Will not change appearances that already exist in the project.
    /// </summary>
    private void AddProjectileFiles(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        if (weaponData.Projectile is null)
        {
            return;
        }

        var (entityFile, entity) = ReadGameFile<entEntityTemplate>(weaponData.Projectile.EntitySource);
        var meshComponents = TakeProjectileMeshes(entity, weaponData.Projectile.EntitySource);

        var weaponApp = ReadProjectFile<appearanceAppearanceResource>(activeProject, weaponData.AppFilePath).RootChunk;
        var appearances = weaponApp.Appearances.Select(handle => handle.Chunk)
            .OfType<appearanceAppearanceDefinition>().ToList();

        AddProjectileApp(weaponData, activeProject, appearances, meshComponents);

        if (File.Exists(Path.Combine(activeProject.ModDirectory, weaponData.ProjectileEntityPath)))
        {
            (entityFile, entity) = ReadProjectFile<entEntityTemplate>(activeProject, weaponData.ProjectileEntityPath);
        }
        else
        {
            entity.Appearances = [];
            entity.DefaultAppearance = FindDefaultAppearance(weaponApp)?.Chunk?.Name ?? "default";
        }

        var newAppearances = appearances.Where(appearance => entity.Appearances.All(a => a.Name != appearance.Name))
            .ToList();
        foreach (var appearance in newAppearances)
        {
            entity.Appearances.Add(new entTemplateAppearance
            {
                Name = appearance.Name,
                AppearanceName = appearance.Name,
                AppearanceResource =
                    new CResourceAsyncReference<appearanceAppearanceResource>(weaponData.ProjectileAppPath)
            });
        }

        if (newAppearances.Count > 0)
        {
            WriteWeaponCr2W(entityFile, Path.Combine(activeProject.ModDirectory, weaponData.ProjectileEntityPath));
        }
    }

    /// <summary>
    /// Returns the projectile's mesh components. Some projectiles have them in the entity, others in an .app file.
    /// Removes them from the entity, because the generated projectile always has an .app file.
    /// </summary>
    private List<entIComponent> TakeProjectileMeshes(entEntityTemplate entity, string entityPath)
    {
        var meshComponents = entity.Components.Where(component => component is IRedMeshComponent).ToList();
        if (meshComponents.Count > 0)
        {
            entity.Components = [.. entity.Components.Except(meshComponents).ToList()];
            entity.ResolvedDependencies = [];
            return meshComponents;
        }

        var appPath = entity.Appearances.Select(a => a.AppearanceResource.DepotPath.GetResolvedText())
            .FirstOrDefault(path => !string.IsNullOrEmpty(path));
        if (appPath is not null)
        {
            meshComponents = ReadGameFile<appearanceAppearanceResource>(appPath).RootChunk.Appearances
                .Select(handle => handle.Chunk?.Components.Where(component => component is IRedMeshComponent).ToList())
                .FirstOrDefault(components => components is { Count: > 0 }) ?? [];
        }

        return meshComponents.Count > 0
            ? meshComponents
            : throw new InvalidOperationException($"Projectile {entityPath} has no mesh.");
    }

    private void AddProjectileApp(ArchiveXLWeaponData weaponData, Cp77Project activeProject,
        List<appearanceAppearanceDefinition> weaponAppearances, List<entIComponent> meshComponents)
    {
        var appAbsPath = Path.Combine(activeProject.ModDirectory, weaponData.ProjectileAppPath);

        var app = new appearanceAppearanceResource();
        var file = new CR2WFile { RootChunk = app };
        if (File.Exists(appAbsPath))
        {
            (file, app) = ReadProjectFile<appearanceAppearanceResource>(activeProject, weaponData.ProjectileAppPath);
        }

        var newAppearances = weaponAppearances
            .Where(appearance => app.Appearances.All(handle => handle.Chunk?.Name != appearance.Name)).ToList();
        foreach (var appearance in newAppearances)
        {
            var components = CreateProjectileMeshes(weaponData, appearance, meshComponents);
            app.Appearances.Add(new CHandle<appearanceAppearanceDefinition>(new appearanceAppearanceDefinition
            {
                Name = appearance.Name,
                Components = [.. components],
                ResolvedDependencies =
                [
                    .. components.OfType<IRedMeshComponent>().Select(component => component.Mesh.DepotPath).Distinct()
                        .Select(path => new CResourceAsyncReference<CResource>(path)).ToList()
                ]
            }));
        }

        if (newAppearances.Count > 0)
        {
            WriteWeaponCr2W(file, appAbsPath);
        }
    }

    /// <summary>
    /// Copies the projectile's mesh components and points them to the meshes that the weapon uses.
    /// If the projectile and the weapon have no mesh in common, the projectile shows the weapon's main mesh.
    /// </summary>
    private static List<entIComponent> CreateProjectileMeshes(ArchiveXLWeaponData weaponData,
        appearanceAppearanceDefinition weaponAppearance, List<entIComponent> meshComponents)
    {
        var weaponMeshes = (weaponAppearance.Components ?? []).OfType<IRedMeshComponent>()
            .Where(component => component.Mesh.DepotPath != ResourcePath.Empty).ToList();

        var result = new List<entIComponent>();
        foreach (var component in meshComponents)
        {
            var source = ((IRedMeshComponent)component).Mesh.DepotPath.GetResolvedText() ?? "";
            var target = Path.Combine(weaponData.FilesRelPath, "meshes", Path.GetFileName(source)).ToArchiveFilePath();

            // An earlier weapon resource can have the same file name as an unrelated projectile mesh
            if (weaponData.ResourceSources.TryGetValue(target, out var weaponSource) &&
                string.Equals(weaponSource, source, StringComparison.OrdinalIgnoreCase) &&
                weaponMeshes.FirstOrDefault(mesh => mesh.Mesh.DepotPath == (ResourcePath)target) is { } match)
            {
                result.Add(CopyWithMesh(component, match));
            }
        }

        if (result.Count > 0)
        {
            return result;
        }

        var mainMesh = weaponMeshes.FirstOrDefault(mesh => mesh is entSkinnedMeshComponent) ??
                       weaponMeshes.FirstOrDefault() ??
                       throw new InvalidOperationException(
                           $"Weapon appearance {weaponAppearance.Name.GetResolvedText()} has no mesh.");
        return [CopyWithMesh(meshComponents[0], mainMesh)];

        static entIComponent CopyWithMesh(entIComponent component, IRedMeshComponent weaponMesh)
        {
            var copy = (entIComponent)component.DeepCopy();
            var mesh = (IRedMeshComponent)copy;
            mesh.Mesh = new CResourceAsyncReference<CMesh>(weaponMesh.Mesh.DepotPath, mesh.Mesh.Flags);
            mesh.MeshAppearance = weaponMesh.MeshAppearance;
            return copy;
        }
    }

    private (CR2WFile File, T RootChunk) ReadProjectFile<T>(Cp77Project activeProject, string relativePath)
        where T : RedBaseClass =>
        _cr2WTools.ReadCr2W(Path.Combine(activeProject.ModDirectory, relativePath)) is { RootChunk: T rootChunk } file
            ? (file, rootChunk)
            : throw new InvalidOperationException($"{relativePath} is not a valid {typeof(T).Name}.");

    #endregion

    private void RegisterInFactory(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        List<CArray<CString>> entries =
        [
            [weaponData.EntityFactoryName, weaponData.RootEntityPath, "false"],
            [weaponData.AppearanceFactoryName, weaponData.AppFilePath, "false"]
        ];

        foreach (var part in weaponData.Parts)
        {
            entries.Add([part.AppearanceName, part.AppearancePath, "false"]);
        }

        if (weaponData.Projectile is not null)
        {
            entries.Add([weaponData.ProjectileFactoryName, weaponData.ProjectileEntityPath, "false"]);
        }

        if (!RegisterInFactory(weaponData, activeProject, entries))
        {
            throw new InvalidOperationException(
                $"Could not register the weapon in {weaponData.FactoryFilePath}; see the log for details.");
        }
    }

    private void RegisterInTranslationFile(ArchiveXLWeaponData weaponData, Cp77Project activeProject)
    {
        var nameKey = $"{weaponData.Identifier}_name";

        var userEntries = new Dictionary<string, string>
        {
            [nameKey] = weaponData.ItemName,
            [$"{weaponData.Identifier}_description"] = weaponData.WeaponDescription
        };

        var variantEntries = weaponData.ExtraAppearances.ToDictionary(
            appearance => $"{nameKey}_{appearance}",
            appearance => $"{weaponData.ItemName} ({appearance})");

        if (!RegisterInTranslationFile(weaponData, activeProject, variantEntries, userEntries))
        {
            throw new InvalidOperationException(
                $"Could not add translations to {weaponData.TranslationFileRelPath}; see the log for details.");
        }
    }

    #region yaml

    /// <summary>
    /// Generates yaml entries for the weapon, its variants, blueprint, iconic mod, parts and projectile
    /// </summary>
    private void CreateYamlEntry(ArchiveXLWeaponData weaponData, Cp77Project activeProject) =>
        WriteYamlRecords(weaponData, activeProject,
        [
            CreateWeaponRecord(weaponData),
            .. weaponData.ExtraAppearances.Select(appearance => CreateVariantRecord(weaponData, appearance)),
            new ArchiveXlYamlRecord(weaponData.BlueprintRecord, weaponData.Blueprint),
            CreateIconicModRecord(weaponData),
            .. weaponData.IconicAbilities.Select(ability => CreateAbilityRecord(weaponData, ability)),
            .. weaponData.Parts.Select(part => new ArchiveXlYamlRecord(part.ItemName, new YamlMappingNode
            {
                { "$base", part.OriginalItem }, { "appearanceResourceName", part.AppearanceName }
            })),
            .. weaponData.Projectile is { } projectile
                ? [CreateThrowAttackRecord(weaponData, projectile.AttackSource)]
                : Array.Empty<ArchiveXlYamlRecord>()
        ]);

    private static ArchiveXlYamlRecord CreateWeaponRecord(ArchiveXLWeaponData weaponData)
    {
        // Replace the base weapon's iconic mod and parts with ours
        var partPresets = new YamlSequenceNode(
            weaponData.InheritedIconicPresets
                .Concat(weaponData.Parts.Select(part => part.OriginalPreset))
                .Select(preset => new YamlScalarNode(preset) { Tag = "!remove" }))
        {
            CreatePartPreset(weaponData.IconicSlot, weaponData.IconicModRecord)
        };

        foreach (var part in weaponData.Parts)
        {
            partPresets.Add(CreatePartPreset(part.Slot, part.ItemName));
        }

        var record = new YamlMappingNode
        {
            { "$base", weaponData.WeaponBase },
            { "entityName", weaponData.EntityFactoryName },
            { "blueprint", weaponData.BlueprintRecord },
            { "appearanceResourceName", weaponData.AppearanceFactoryName },
            { "displayName", $"LocKey#{weaponData.Identifier}_name" },
            { "quality", "Quality.Legendary" },
            { "icon", CreateIconNode(weaponData, weaponData.DefaultAppearance) },
            { "hudIcon", CreateIconNode(weaponData, weaponData.HudInkatlasPath, "hudicon") },
            { "tags", new YamlSequenceNode(new YamlScalarNode("IconicWeapon") { Tag = "!append-once" }) },
            { "statModifiers", ArchiveXLWeaponData.StatModifiers },
            { "statModifierGroups", ArchiveXlItem.StatModifierGroups },
            { "slotPartListPreset", partPresets }
        };

        var listedParts = weaponData.Parts.Where(part => part.OriginalListElements.Count > 0).ToList();
        if (listedParts.Count > 0)
        {
            record.Add("slotPartList", new YamlSequenceNode(
            [
                .. listedParts.SelectMany(part => part.OriginalListElements)
                    .Select(element => new YamlScalarNode(element) { Tag = "!remove" }),
                .. listedParts.Select(CreatePartListElement)
            ]));
        }

        if (weaponData.Projectile is not null)
        {
            AddProjectileProperties(weaponData, record);
        }

        return new ArchiveXlYamlRecord(weaponData.WeaponRecord, record,
            $"Game.AddToInventory(\"{weaponData.WeaponRecord}\")");
    }

    private static YamlMappingNode CreatePartPreset(string slot, string item) => new()
    {
        Tag = "!append-once",
        Children = { { "$type", "SlotItemPartPreset" }, { "slot", slot }, { "itemPartPreset", item } }
    };

    private static YamlNode CreatePartListElement(ArchiveXLWeaponPart part) => new YamlMappingNode
    {
        Tag = "!append-once",
        Children =
        {
            { "$type", "SlotItemPartListElement" },
            { "slot", part.Slot },
            {
                "itemPartList", new YamlSequenceNode(new YamlMappingNode
                {
                    { "$type", "ItemPartListElement" }, { "item", part.ItemName }, { "weight", "1.0" }
                })
            }
        }
    };

    private static ArchiveXlYamlRecord CreateVariantRecord(ArchiveXLWeaponData weaponData, string appearance)
    {
        var recordName = weaponData.GetVariantRecord(appearance);
        return new ArchiveXlYamlRecord(recordName, new YamlMappingNode
        {
            { "$base", weaponData.WeaponRecord },
            { "displayName", $"LocKey#{weaponData.Identifier}_name_{appearance}" },
            { "icon", CreateIconNode(weaponData, appearance) },
            { "visualTags", new YamlSequenceNode(appearance) }
        }, $"Game.AddToInventory(\"{recordName}\")");
    }

    /// <summary>
    /// The stat modifiers have neutral values. They are there for the user to edit.
    /// </summary>
    private static ArchiveXlYamlRecord CreateIconicModRecord(ArchiveXLWeaponData weaponData) =>
        new(weaponData.IconicModRecord, new YamlMappingNode
        {
            { "$base", weaponData.IconicModBase },
            { "OnAttach", new YamlSequenceNode(weaponData.IconicAttachments.Select(name => new YamlScalarNode(name))) },
            {
                "statModifiers", new YamlSequenceNode(s_weaponStatModifiers.Select(stat => new YamlMappingNode
                {
                    Tag = "!append",
                    Children =
                    {
                        { "$type", "ConstantStatModifier" },
                        { "statType", stat.StatType },
                        { "modifierType", stat.ModifierType },
                        { "value", "1.0" }
                    }
                }))
            }
        });

    private static ArchiveXlYamlRecord CreateAbilityRecord(ArchiveXLWeaponData weaponData,
        ArchiveXLWeaponAbility ability) =>
        new(ability.Record, new YamlMappingNode
        {
            { ability.Source is null ? "$type" : "$base", ability.Source ?? "GameplayLogicPackage" },
            {
                "UIData", new YamlMappingNode
                {
                    { "iconPath", "ability_offensive" },
                    { "localizedDescription", $"LocKey#{weaponData.Identifier}_description" }
                }
            }
        });

    private static ArchiveXlYamlRecord CreateThrowAttackRecord(ArchiveXLWeaponData weaponData, string? attackSource) =>
        new(weaponData.ThrowAttackRecord, new YamlMappingNode
        {
            { attackSource is null ? "$type" : "$base", attackSource ?? "Attack_Projectile" },
            { "projectileTemplateName", weaponData.ProjectileFactoryName }
        });

    private static void AddProjectileProperties(ArchiveXLWeaponData weaponData, YamlMappingNode weaponRecord)
    {
        weaponRecord.Add("projectileTemplateName", weaponData.ProjectileFactoryName);
        weaponRecord.Add("useProjectileAppearance", "true");
        weaponRecord.Add("attacks",
            new YamlSequenceNode(new YamlScalarNode(weaponData.ThrowAttackRecord) { Tag = "!append-once" }));
    }

    #endregion
}
