using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.Common.Services;
using WolvenKit.Core;
using WolvenKit.Core.Exceptions;
using WolvenKit.Interfaces.Extensions;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.App.Services;

public class ArchiveXLWeaponData
{
    public string WeaponName { get; init; } = string.Empty;
    public string WeaponDescription { get; init; } = string.Empty;
    public string WeaponBase { get; init; } = string.Empty;
    public string? IconicMod { get; init; }
    public List<string> Appearances { get; init; } = ["default"];

    public bool IsMelee { get; init; }

    public static bool AreAppearancesValid(IReadOnlyCollection<string> appearances) =>
        appearances.Count > 0 &&
        appearances.All(name => !string.IsNullOrEmpty(name) &&
                                name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')) &&
        appearances.Distinct(StringComparer.Ordinal).Count() == appearances.Count;

    public string FilesRelPath { get; set; } = string.Empty;
    public string RootEntityPath { get; set; } = string.Empty;
    public string AppFilePath { get; set; } = string.Empty;
    public string FactoryFilePath { get; set; } = string.Empty;
    public string TranslationFileRelPath { get; set; } = string.Empty;
    public string XlFilePath { get; set; } = string.Empty;
    public string YamlFilePath { get; set; } = string.Empty;

    internal string Identifier { get; set; } = string.Empty;
    internal string EntitySource { get; set; } = string.Empty;
    internal string AppearanceSource { get; set; } = string.Empty;
    internal string EntityFactoryName => $"{Identifier}_weapon_root";
    internal string AppearanceFactoryName => $"{Identifier}_weapon_appearance";
    internal string IconicModRecord => $"Items.{Identifier}_iconic_mod";
    internal string BlueprintRecord => $"Items.{Identifier}_blueprint";
    internal YamlMappingNode? Blueprint { get; set; }
    internal string IconicSlot { get; set; } = string.Empty;
    internal string IconicModBase { get; set; } = string.Empty;
    internal List<string> SlotEntries { get; set; } = [];
    internal List<ArchiveXLWeaponPart> Parts { get; set; } = [];
    internal List<string> IconicAttachments { get; set; } = [];
    internal List<ArchiveXLWeaponAbility> IconicAbilities { get; set; } = [];
    internal Dictionary<string, string> ResourceSources { get; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed record ArchiveXLWeaponPart(
    string Slot,
    string OriginalEntry,
    string OriginalItem,
    string ItemName,
    string AppearanceName,
    string AppearanceSource,
    string AppearancePath);

internal sealed record ArchiveXLWeaponAbility(string? Source, string? UiSource, string Record, string UiRecord);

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

    public void CreateWeapon(ArchiveXLWeaponData item)
    {
        if (_projectManager.ActiveProject is not { } project)
        {
            throw new WolvenKitException(0x4003, "You need a Wolvenkit project to use this feature");
        }

        if (string.IsNullOrWhiteSpace(item.WeaponBase) || string.IsNullOrWhiteSpace(item.WeaponName) ||
            !item.WeaponName.All(c => char.IsLetterOrDigit(c) || c == ' ') ||
            string.IsNullOrWhiteSpace(item.WeaponName.ToArchiveFileName()))
        {
            throw new InvalidOperationException("Select a weapon base and enter a valid weapon name.");
        }
        if (!ArchiveXLWeaponData.AreAppearancesValid(item.Appearances))
        {
            throw new InvalidOperationException("Appearances must be unique lowercase names containing only letters, numbers and underscores.");
        }

        SetPathsAndCreateDirectories(item, project);
        AddRootEntity(item, project);
        RegisterInFactory(item, project);
        RegisterInXlFile(item, project);
        AddAppFile(item, project);
        CreateYamlEntry(item, project);
        RegisterInTranslationFile(item, project);

        _logger.Success($"Created ArchiveXL weapon Items.{item.Identifier}.");
        _notificationService.Success($"Created ArchiveXL weapon {item.WeaponName}.");
    }

    private void SetPathsAndCreateDirectories(ArchiveXLWeaponData item, Cp77Project project)
    {
        var name = item.WeaponName.ToArchiveFileName();
        var entityName = GetWeaponFlatName(item.WeaponBase, "entityName");
        var appearanceName = GetWeaponFlatName(item.WeaponBase, "appearanceResourceName");

        item.IconicModBase = item.IsMelee ? "Items.IconicMeleeWeaponModBase" : "Items.IconicWeaponModBase";
        item.IconicSlot = item.IsMelee
            ? "AttachmentSlots.IconicMeleeWeaponMod1"
            : "AttachmentSlots.IconicWeaponModLegendary";

        item.EntitySource = FindWeaponFactoryPath(s_weaponFactories, entityName);
        item.AppearanceSource = FindWeaponFactoryPath(s_weaponAppearanceFactories, appearanceName);
        item.FilesRelPath = Path.Combine(GetModderName(), "weapons", name).ToArchiveFilePath();
        item.RootEntityPath = Path.Combine(item.FilesRelPath, "weapon_root.ent").ToArchiveFilePath();
        item.AppFilePath = Path.Combine(item.FilesRelPath, "weapon.app").ToArchiveFilePath();
        item.FactoryFilePath = Path.Combine(item.FilesRelPath, "factory.csv").ToArchiveFilePath();
        item.TranslationFileRelPath = Path.Combine(item.FilesRelPath, "i18n", "en_us.json").ToArchiveFilePath();
        var xlFiles = project.ResourceFiles.Where(f => f.HasFileExtension("xl")).ToList();

        item.XlFilePath = xlFiles.Count == 1 ? xlFiles[0] : $"{project.ModName.ToArchiveFileName()}.archive.xl";
        var yamlFiles = project.ResourceFiles.Where(f => f.HasFileExtension("yaml")).ToList();
        if (yamlFiles.Count == 1)
        {
            item.YamlFilePath = yamlFiles[0];
        }
        else
        {
            item.YamlFilePath = Path.Combine(
                project.GetRelativeResourceTweakDirectory(true),
                $"{project.ModName.ToArchiveFileName()}.yaml").ToOsFilePath();
        }

        item.Identifier = $"{GetModderName()}_{name}";
        item.ResourceSources.Clear();
        (item.SlotEntries, item.Parts) = FindWeaponParts(item.WeaponBase, item.Identifier, item.FilesRelPath);
        item.Blueprint = CreateWeaponBlueprint(item);
        {
            PrepareIconicAbilities(item);
            var existing = YamlHelper.ReadYamlAsNodes(Path.Combine(project.ResourcesDirectory, item.YamlFilePath));
            var reservedRecords = item.Parts.Select(part => part.ItemName)
                .Concat([item.BlueprintRecord, item.IconicModRecord])
                .Concat(item.IconicAbilities.SelectMany(ability => new[] { ability.Record, ability.UiRecord }))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var appearance in item.Appearances.Where(name => name != "default"))
            {
                var variantName = $"Items.{item.Identifier}_{appearance}";
                if (reservedRecords.Contains(variantName))
                {
                    throw new InvalidOperationException($"Appearance '{appearance}' conflicts with a generated weapon record.");
                }
                if (existing?.Children.TryGetValue(variantName, out var variantNode) == true &&
                    (variantNode is not YamlMappingNode variant ||
                     !variant.Children.TryGetValue("$base", out var variantBase) ||
                     variantBase.ToString() != $"Items.{item.Identifier}"))
                {
                    throw new InvalidOperationException($"{variantName} already exists with a different base.");
                }
                if (TweakDBService.GetRecord((TweakDBID)variantName) is not null)
                {
                    throw new InvalidOperationException($"{variantName} already exists in TweakDB.");
                }
            }
            if (existing?.Children.TryGetValue($"Items.{item.Identifier}", out var weaponNode) == true &&
                weaponNode is YamlMappingNode weapon &&
                weapon.Children.TryGetValue("blueprint", out var blueprintValue) &&
                blueprintValue.ToString() != item.BlueprintRecord)
            {
                throw new InvalidOperationException($"Items.{item.Identifier}.blueprint has a custom value; it cannot be replaced automatically.");
            }

            if (existing?.Children.TryGetValue(item.BlueprintRecord, out var blueprintNode) == true &&
                (blueprintNode is not YamlMappingNode blueprintMapping ||
                 !blueprintMapping.Children.TryGetValue("$type", out var blueprintType) ||
                 blueprintType.ToString() != "ItemBlueprint" ||
                 !blueprintMapping.Children.TryGetValue("rootElement", out var blueprintRoot) ||
                 blueprintRoot is not YamlMappingNode))
            {
                throw new InvalidOperationException($"{item.BlueprintRecord} is not a generated item blueprint.");
            }

            if (TweakDBService.GetRecord((TweakDBID)item.BlueprintRecord) is not null)
            {
                throw new InvalidOperationException($"{item.BlueprintRecord} already exists in TweakDB.");
            }
            var oldModBase = string.IsNullOrEmpty(item.IconicMod) ? null : $"Items.{item.IconicMod}";
            foreach (var ability in item.IconicAbilities)
            {
                ValidateClone(ability.Record, ability.Source is null ? "$type" : "$base",
                    ability.Source ?? "GameplayLogicPackage");
                YamlNode? uiData = null;
                if (existing?.Children.TryGetValue(ability.Record, out var abilityNode) == true &&
                    abilityNode is YamlMappingNode abilityMapping &&
                    abilityMapping.Children.TryGetValue("UIData", out uiData) &&
                    uiData is not YamlMappingNode &&
                    (uiData is not YamlScalarNode scalar || scalar.Value != ability.UiRecord))
                {
                    throw new InvalidOperationException(
                        $"{ability.Record}.UIData has a custom value; it cannot be replaced automatically.");
                }

                if (uiData is not YamlMappingNode)
                {
                    ValidateUiClone(ability.UiRecord, ability.UiSource);
                }
            }


            void ValidateClone(string recordName, string property, string expected)
            {
                if (existing?.Children.TryGetValue(recordName, out var node) == true &&
                    (node is not YamlMappingNode mapping ||
                     !mapping.Children.TryGetValue(property, out var value) || value.ToString() != expected))
                {
                    throw new InvalidOperationException($"{recordName} already exists with a different {property}.");
                }

                if (TweakDBService.GetRecord((TweakDBID)recordName) is not null)
                {
                    throw new InvalidOperationException($"{recordName} already exists in TweakDB.");
                }
            }

            void ValidateUiClone(string recordName, string? source)
            {
                if (existing?.Children.TryGetValue(recordName, out var node) == true &&
                    (node is not YamlMappingNode mapping ||
                     !((mapping.Children.TryGetValue("$type", out var type) &&
                        type.ToString() == "GameplayLogicPackageUIData") ||
                       (source is not null && mapping.Children.TryGetValue("$base", out var baseNode) &&
                        baseNode.ToString() == source))))
                {
                    throw new InvalidOperationException($"{recordName} already exists with a different type or base.");
                }

                if (TweakDBService.GetRecord((TweakDBID)recordName) is not null)
                {
                    throw new InvalidOperationException($"{recordName} already exists in TweakDB.");
                }
            }
        }

        Directory.CreateDirectory(Path.Combine(project.ModDirectory, item.FilesRelPath));
        if (Path.GetDirectoryName(item.YamlFilePath) is { } parentPath)
        {
            Directory.CreateDirectory(Path.Combine(project.ResourcesDirectory, parentPath));
        }
    }

    private static YamlMappingNode CreateWeaponBlueprint(ArchiveXLWeaponData item)
    {
        if (TweakDBService.GetFlat((TweakDBID)$"{item.WeaponBase}.blueprint") is not TweakDBID blueprintId ||
            blueprintId == TweakDBID.Empty || blueprintId.GetResolvedText() is not { Length: > 0 } blueprint ||
            TweakDBService.GetRecord(blueprintId) is not gamedataItemBlueprint_Record ||
            TweakDBService.GetFlat((TweakDBID)$"{blueprint}.rootElement") is not TweakDBID rootId ||
            rootId == TweakDBID.Empty)
        {
            throw new InvalidOperationException($"Weapon {item.WeaponBase} has no resolvable blueprint root.");
        }

        var ancestors = new HashSet<TweakDBID>();
        var hasIconicSlot = false;
        var root = CopyElement(rootId);
        if (!hasIconicSlot)
        {
            ((YamlSequenceNode)root.Children["childElements"]).Add(
                item.IsMelee ? "Items.IconicMeleeWeaponModElement" : "Items.IconicRangedWeaponModElement");
        }

        return new YamlMappingNode { { "$type", "ItemBlueprint" }, { "rootElement", root } };

        YamlMappingNode CopyElement(TweakDBID id)
        {
            if (!ancestors.Add(id))
            {
                throw new InvalidOperationException($"Weapon blueprint {blueprint} contains a cycle.");
            }

            var name = id.GetResolvedText();
            if (string.IsNullOrEmpty(name) || TweakDBService.GetRecord(id) is not gamedataItemBlueprintElement_Record ||
                TweakDBService.GetFlat((TweakDBID)$"{name}.slot") is not TweakDBID slot ||
                slot == TweakDBID.Empty || slot.GetResolvedText() is not { Length: > 0 } slotName ||
                TweakDBService.GetFlat((TweakDBID)$"{name}.childElements") is not CArray<TweakDBID> childIds)
            {
                throw new InvalidOperationException($"Weapon blueprint {blueprint} has an invalid or unresolved element {name ?? id.ToString()}.");
            }

            hasIconicSlot |= slotName == item.IconicSlot;
            var children = new YamlSequenceNode();
            foreach (var child in childIds)
            {
                children.Add(CopyElement(child));
            }

            var result = new YamlMappingNode
            {
                { "$type", "ItemBlueprintElement" },
                { "slot", slotName },
                { "childElements", children }
            };
            if (TweakDBService.GetFlat((TweakDBID)$"{name}.prereqID") is TweakDBID prereq &&
                prereq != TweakDBID.Empty)
            {
                result.Add("prereqID", prereq.GetResolvedText()
                    ?? throw new InvalidOperationException($"Weapon blueprint element {name} has an unresolved prerequisite."));
            }

            ancestors.Remove(id);
            return result;
        }
    }

    private static void PrepareIconicAbilities(ArchiveXLWeaponData item)
    {
        item.IconicAttachments = [];
        item.IconicAbilities = [];
        var sourceMod = $"Items.{item.IconicMod}";
        if (!string.IsNullOrEmpty(item.IconicMod))
        {
            if (TweakDBService.GetFlat((TweakDBID)$"{sourceMod}.OnAttach") is not CArray<TweakDBID> attachments)
            {
                throw new InvalidOperationException($"{sourceMod} has no resolvable OnAttach list.");
            }

            foreach (var attachment in attachments)
            {
                var source = attachment.GetResolvedText()
                             ?? throw new InvalidOperationException($"{sourceMod} has an unresolved OnAttach record.");
                if (TweakDBService.GetRecord(attachment) is not gamedataGameplayLogicPackage_Record)
                {
                    throw new InvalidOperationException($"{source} is not a gameplay logic package.");
                }

                var uiValue = TweakDBService.GetFlat((TweakDBID)$"{source}.UIData");
                if (uiValue is TweakDBID uiId && uiId != TweakDBID.Empty)
                {
                    var uiSource = uiId.GetResolvedText()
                                   ?? throw new InvalidOperationException($"{source} has an unresolved UIData record.");
                    if (TweakDBService.GetRecord(uiId) is not gamedataGameplayLogicPackageUIData_Record)
                    {
                        throw new InvalidOperationException($"{source} references invalid UIData {uiSource}.");
                    }

                    var ability = AddAbility(source, uiSource);
                    item.IconicAttachments.Add(ability.Record);
                }
                else if (uiValue is not null && uiValue is not TweakDBID)
                {
                    throw new InvalidOperationException($"{source} has an invalid UIData value.");
                }
                else
                {
                    item.IconicAttachments.Add(source);
                }
            }
        }

        if (item.IconicAbilities.Count == 0)
        {
            item.IconicAttachments.Add(AddAbility(null, null).Record);
        }

        return;

        ArchiveXLWeaponAbility AddAbility(string? source, string? uiSource)
        {
            var suffix = item.IconicAbilities.Count == 0 ? "" : $"_{item.IconicAbilities.Count + 1}";
            var ability = new ArchiveXLWeaponAbility(source, uiSource,
                $"Items.{item.Identifier}_iconic_ability{suffix}", $"Items.{item.Identifier}_iconic_ui{suffix}");
            item.IconicAbilities.Add(ability);
            return ability;
        }
    }

    private (List<string> Entries, List<ArchiveXLWeaponPart> Parts) FindWeaponParts(string weaponBase,
        string identifier,
        string directory)
    {
        var slotEntries = new List<string>();
        var result = new List<ArchiveXLWeaponPart>();
        if (TweakDBService.GetFlat((TweakDBID)$"{weaponBase}.slotPartListPreset") is not CArray<TweakDBID> entries)
        {
            return (slotEntries, result);
        }

        foreach (var entry in entries)
        {
            var entryName = entry.GetResolvedText();
            if (entryName is null)
            {
                throw new InvalidOperationException($"Weapon {weaponBase} has an unresolved part preset.");
            }

            slotEntries.Add(entryName);

            if (TweakDBService.GetFlat((TweakDBID)$"{entryName}.slot") is not TweakDBID slotId)
            {
                throw new InvalidOperationException($"Weapon part preset {entryName} has no slot.");
            }

            var slot = slotId.GetResolvedText();
            var suffix = slot switch
            {
                "AttachmentSlots.Receiver" => "rcv",
                "AttachmentSlots.Magazine" => "mag_std",
                "AttachmentSlots.MagazineEmpty" => "mag_stdr",
                _ => null
            };
            if (suffix is null)
            {
                continue;
            }

            if (result.Any(part => part.Slot == slot))
            {
                throw new InvalidOperationException($"Weapon {weaponBase} has multiple presets for {slot}.");
            }

            if (TweakDBService.GetFlat((TweakDBID)$"{entryName}.itemPartPreset") is not TweakDBID partId ||
                partId.GetResolvedText() is not { Length: > 0 } partName)
            {
                throw new InvalidOperationException($"Weapon part preset {entryName} has no resolvable item.");
            }

            var sourceName = GetWeaponFlatName(partName, "appearanceResourceName");
            var sourcePath = FindWeaponFactoryPath(s_weaponPartAppearanceFactories, sourceName);
            result.Add(new ArchiveXLWeaponPart(slot!, entryName, partName, $"Items.{identifier}_{suffix}",
                $"{identifier}_{suffix}_appearance", sourcePath,
                Path.Combine(directory, $"{suffix}.app").ToArchiveFilePath()));
        }

        return (slotEntries, result);
    }

    private static string GetWeaponFlatName(string record, string property)
    {
        if (TweakDBService.GetFlat((TweakDBID)$"{record}.{property}") is CName value &&
            value.GetResolvedText() is { Length: > 0 } name && name != "None")
        {
            return name;
        }

        throw new InvalidOperationException($"Weapon {record} has no resolvable {property}.");
    }


    private string FindWeaponFactoryPath(IEnumerable<string> factories, string name)
    {
        foreach (var factoryPath in factories)
        {
            if (_archiveManager.GetCR2WFile(factoryPath)?.RootChunk is not C2dArray factory)
            {
                continue;
            }

            var row = factory.CompiledData.FirstOrDefault(r => r.Count >= 2 && r[0].GetString() == name);
            if (row?[1].GetString() is { Length: > 0 } path)
            {
                return path;
            }
        }

        throw new InvalidOperationException($"No weapon factory entry found for {name}.");
    }

    private void AddRootEntity(ArchiveXLWeaponData item, Cp77Project project) =>
        CopyWeaponEntity(project, item.EntitySource, item.RootEntityPath, item.FilesRelPath, item.ResourceSources);

    private void AddAppFile(ArchiveXLWeaponData item, Cp77Project project)
    {
        CopyWeaponAppearance(project, item.AppearanceSource, item.AppFilePath, item.FilesRelPath, item.ResourceSources,
            item.WeaponBase, item.Appearances);
        foreach (var part in item.Parts)
        {
            CopyWeaponAppearance(project, part.AppearanceSource, part.AppearancePath, item.FilesRelPath,
                item.ResourceSources, part.OriginalItem, item.Appearances);
        }
    }

    private void CopyWeaponAppearance(Cp77Project project, string appearanceSource, string appPath, string directory,
        Dictionary<string, string> resourceSources, string itemRecord, IReadOnlyCollection<string> appearances)
    {
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var absoluteApp = Path.Combine(project.ModDirectory, appPath);
        var exists = File.Exists(absoluteApp);
        if (exists)
        {
            _logger.Info($"Appearance {appPath} already exists; preserving its existing appearances.");
        }

        if (_archiveManager.GetCR2WFile(appearanceSource) is not
            { RootChunk: appearanceAppearanceResource app } appFile)
        {
            throw new InvalidOperationException($"Cannot read weapon appearance {appearanceSource}.");
        }

        SelectAppearance(app, itemRecord, appearanceSource);

        if (app.BaseEntity.DepotPath != ResourcePath.Empty)
        {
            var source = app.BaseEntity.DepotPath.GetResolvedText()
                         ?? throw new InvalidOperationException(
                             $"The base entity in {appearanceSource} has an unresolved path.");
            var target = GetWeaponResourceTarget(directory, source, "entities", resourceSources);
            CopyWeaponEntity(project, source, target, directory, resourceSources, !exists);
            app.BaseEntity = new CResourceAsyncReference<entEntityTemplate>(target, app.BaseEntity.Flags);
        }

        foreach (var handle in app.Appearances)
        {
            if (handle.Chunk is not { } appearance)
            {
                continue;
            }

            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            // one would ASSUME that this is the case, but it happens for slaughtomatic's receiver .app
            if (appearance.Components is not null)
            {
                CopyWeaponMeshes(project, appearance.Components, directory, copies, resourceSources, !exists);
            }

            var dependencies = appearance.ResolvedDependencies
                .Where(reference => !copies.ContainsKey(reference.DepotPath.GetResolvedText() ?? "")).ToList();
            appearance.ResolvedDependencies.Clear();
            foreach (var dependency in dependencies)
            {
                appearance.ResolvedDependencies.Add(dependency);
            }
        }

        if (exists && appearances.All(name => name == "default"))
        {
            return;
        }

        var targetFile = exists ? _cr2WTools.ReadCr2W(absoluteApp) : appFile;
        if (targetFile.RootChunk is not appearanceAppearanceResource targetApp)
        {
            throw new InvalidOperationException($"Appearance {appPath} is not an appearance resource.");
        }

        if (AddWeaponAppearances(targetApp, appearances, appPath, itemRecord) || !exists)
        {
            WriteWeaponCr2W(targetFile, absoluteApp);
        }
    }

    private static bool AddWeaponAppearances(appearanceAppearanceResource app, IReadOnlyCollection<string> appearances,
        string appPath, string itemRecord)
    {
        var extras = appearances.Where(name => name != "default").ToList();
        if (extras.Count == 0)
        {
            return false;
        }

        var source = app.Appearances.FirstOrDefault(handle => handle.Chunk is { } appearance &&
            appearance.VisualTags.Tags.Any(tag => tag.GetResolvedText() == "Default"))
            ?? app.Appearances.FirstOrDefault(handle => handle.Chunk?.Components is not null);
        if (source?.Chunk is not { } sourceAppearance || sourceAppearance.Name.GetResolvedText() is not { } sourceName)
        {
            throw new InvalidOperationException($"Cannot find a usable default appearance in {appPath}.");
        }

        var originalTags = (TweakDBService.GetFlat((TweakDBID)$"{itemRecord}.visualTags") as CArray<CName>)
            ?.Select(tag => tag.GetResolvedText()).OfType<string>().ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        originalTags.Add("Default");
        var changed = false;
        foreach (var name in extras)
        {
            var appearanceName = $"{sourceName}_{name}";

            var copy = (CHandle<appearanceAppearanceDefinition>)source.DeepCopy();
            copy.Chunk!.Name = appearanceName;
            var retainedTags = copy.Chunk.VisualTags.Tags.Where(tag =>
                tag.GetResolvedText() is not { } value || !originalTags.Contains(value)).ToList();
            copy.Chunk.VisualTags.Tags.Clear();
            foreach (var tag in retainedTags)
            {
                copy.Chunk.VisualTags.Tags.Add(tag);
            }

            if (retainedTags.All(tag => tag.GetResolvedText() != name))
            {
                copy.Chunk.VisualTags.Tags.Add(name);
            }
            app.Appearances.Add(copy);
            changed = true;
        }

        return changed;
    }

    private void SelectAppearance(appearanceAppearanceResource app, string itemRecord, string appearanceSource)
    {
        var tags = TweakDBService.GetFlat((TweakDBID)$"{itemRecord}.visualTags") as CArray<CName>;
        var tagNames = new HashSet<string>(StringComparer.Ordinal);
        if (tags is not null)
        {
            foreach (var tag in tags)
            {
                var name = tag.GetResolvedText();
                if (!string.IsNullOrEmpty(name))
                {
                    tagNames.Add(name);
                }
            }
        }

        var matching = app.Appearances.Where(handle =>
            handle.Chunk is { } appearance && appearance.VisualTags.Tags.Any(tag =>
                tag.GetResolvedText() is { } name && tagNames.Contains(name))).ToList();
        if (matching.Count == 0)
        {
            if (tagNames.Count > 0)
            {
                _logger.Warning($"No appearance in {appearanceSource} matches {itemRecord}'s visual tags; preserving all appearances.");
                return;
            }

            var fallback = app.Appearances.FirstOrDefault(handle =>
                handle.Chunk is { } appearance && appearance.VisualTags.Tags.Any(tag =>
                    string.Equals(tag.GetResolvedText(), "Default", StringComparison.Ordinal)))
                ?? app.Appearances.FirstOrDefault(handle => handle.Chunk?.Components is not null);
            if (fallback is null)
            {
                _logger.Warning($"No usable appearance found in {appearanceSource}; preserving all appearances.");
                return;
            }
            matching.Add(fallback);
        }

        app.Appearances.Clear();
        foreach (var appearance in matching)
        {
            app.Appearances.Add(appearance);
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

    private void CopyWeaponEntity(Cp77Project project, string source, string target, string directory,
        Dictionary<string, string> resourceSources, bool write = true)
    {
        var absolute = Path.Combine(project.ModDirectory, target);
        write = write && !File.Exists(absolute);

        if (_archiveManager.GetCR2WFile(source) is not { RootChunk: entEntityTemplate entity } file)
        {
            throw new InvalidOperationException($"Cannot read weapon entity {source}.");
        }

        CopyWeaponMeshes(project, entity.Components, directory,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), resourceSources, write);
        if (write)
        {
            WriteWeaponCr2W(file, absolute);
        }
    }

    private void CopyWeaponMeshes(Cp77Project project, IEnumerable<entIComponent> components, string directory,
        Dictionary<string, string> copies, Dictionary<string, string> resourceSources, bool write)
    {
        foreach (var component in components.OfType<IRedMeshComponent>())
        {
            if (component.Mesh.DepotPath == ResourcePath.Empty)
            {
                continue;
            }

            var source = component.Mesh.DepotPath.GetResolvedText()
                         ?? throw new InvalidOperationException("A weapon component has an unresolved mesh path.");
            var target = GetWeaponResourceTarget(directory, source, "meshes", resourceSources);
            copies[source] = target;
            var absolute = Path.Combine(project.ModDirectory, target);
            if (write && !File.Exists(absolute))
            {
                if (_archiveManager.GetCR2WFile(source) is not { RootChunk: CMesh } mesh)
                {
                    throw new InvalidOperationException($"Cannot read weapon mesh {source}.");
                }

                WriteWeaponCr2W(mesh, absolute);
            }

            component.Mesh = new CResourceAsyncReference<CMesh>(target, component.Mesh.Flags);
        }
    }

    private void WriteWeaponCr2W(CR2WFile file, string path)
    {
        if (!_cr2WTools.WriteCr2W(file, path))
        {
            throw new IOException($"Could not write {path}; see the log for details.");
        }
    }

    private void RegisterInFactory(ArchiveXLWeaponData item, Cp77Project project)
    {
        var absolute = Path.Combine(project.ModDirectory, item.FactoryFilePath);
        var file = File.Exists(absolute)
            ? _cr2WTools.ReadCr2W(absolute)
            : new CR2WFile
            {
                RootChunk = new C2dArray
                {
                    Headers = ["name", "path", "preload"], CompiledHeaders = ["name", "path", "preload"]
                }
            };
        if (file.RootChunk is not C2dArray factory)
        {
            throw new InvalidOperationException($"Factory {item.FactoryFilePath} is not a C2dArray.");
        }

        SetEntry(item.EntityFactoryName, item.RootEntityPath);
        SetEntry(item.AppearanceFactoryName, item.AppFilePath);
        foreach (var part in item.Parts)
        {
            SetEntry(part.AppearanceName, part.AppearancePath);
        }

        WriteWeaponCr2W(file, absolute);
        return;

        void SetEntry(string name, string target)
        {
            var row = factory.CompiledData.FirstOrDefault(r => r.Count > 0 && r[0].GetString() == name);
            if (row is not null)
            {
                if (row.Count < 2 || row[1].GetString() != target)
                {
                    throw new InvalidOperationException($"Factory entry {name} already points to another resource.");
                }

                return;
            }

            factory.CompiledData.Add(new CArray<CString>([name, target, "false"]));
        }
    }

    private void RegisterInTranslationFile(ArchiveXLWeaponData item, Cp77Project project)
    {
        var absolute = Path.Combine(project.ModDirectory, item.TranslationFileRelPath);
        var file = File.Exists(absolute)
            ? _cr2WTools.ReadCr2W(absolute)
            : new CR2WFile
            {
                RootChunk = new JsonResource
                {
                    Root = new CHandle<ISerializable>(new localizationPersistenceOnScreenEntries())
                }
            };
        if (file.RootChunk is not JsonResource { Root.Chunk: localizationPersistenceOnScreenEntries entries })
        {
            throw new InvalidOperationException(
                $"Localization file {item.TranslationFileRelPath} is not an onscreens resource.");
        }

        SetEntry($"{item.Identifier}_name", item.WeaponName);
        SetEntry($"{item.Identifier}_description", item.WeaponDescription);
        foreach (var appearance in item.Appearances.Where(name => name != "default"))
        {
            var key = $"{item.Identifier}_name_{appearance}";
            if (entries.Entries.All(entry => entry.SecondaryKey != key))
            {
                SetEntry(key, $"{item.WeaponName} ({appearance})");
            }
        }
        WriteWeaponCr2W(file, absolute);
        return;

        void SetEntry(string key, string value)
        {
            var entry = entries.Entries.FirstOrDefault(e => e.SecondaryKey == key);
            if (entry is null)
            {
                entry = new localizationPersistenceOnScreenEntry { SecondaryKey = key };
                entries.Entries.Add(entry);
            }

            entry.FemaleVariant = value;
        }
    }

    private void RegisterInXlFile(ArchiveXLWeaponData item, Cp77Project project)
    {
        var absolute = Path.Combine(project.ResourcesDirectory, item.XlFilePath);
        var xl = YamlHelper.ReadYamlAsNodes(absolute) ?? new YamlMappingNode();
        AddPath(xl, "factories", item.FactoryFilePath);
        AddPath(YamlHelper.EnsureNestedMapping(xl, "localization", "onscreens"), "en-us", item.TranslationFileRelPath);
        YamlHelper.WriteYaml(absolute, xl);
        return;

        static void AddPath(YamlMappingNode parent, string key, string path)
        {
            if (!parent.Children.TryGetValue(key, out var node))
            {
                node = new YamlSequenceNode();
                parent.Add(key, node);
            }

            if (node is not YamlSequenceNode sequence)
            {
                throw new InvalidOperationException($"ArchiveXL {key} must be a sequence.");
            }

            if (sequence.Children.All(n => n.ToString() != path))
            {
                sequence.Add(path);
            }
        }
    }

    private void CreateYamlEntry(ArchiveXLWeaponData item, Cp77Project project)
    {
        var recordName = $"Items.{item.Identifier}";
        var absolute = Path.Combine(project.ResourcesDirectory, item.YamlFilePath);
        var existing = YamlHelper.ReadYamlAsNodes(absolute);
        var recordExists = existing?.Children.ContainsKey(recordName) == true;
        var record = recordExists
            ? (YamlMappingNode)existing!.Children[new YamlScalarNode(recordName)]
            : new YamlMappingNode();
        record.Children.TryAdd("$base", item.WeaponBase);
        record.Children.TryAdd("entityName", item.EntityFactoryName);
        record.Children.TryAdd("blueprint", item.BlueprintRecord);
        record.Children.TryAdd("appearanceResourceName", item.AppearanceFactoryName);
        record.Children.TryAdd("displayName", $"LocKey#{item.Identifier}_name");
        record.Children.TryAdd("quality", $"Quality.Legendary");

        var partPresets = new YamlSequenceNode();

        record.Children.TryAdd("tags",
            new YamlSequenceNode(new YamlScalarNode("IconicWeapon") { Tag = "!append-once" }));
        record.Children.TryAdd("statModifiers",
            new YamlSequenceNode(
                new YamlScalarNode("Quality.IconicItem") { Tag = "!append-once" },
                new YamlScalarNode("Character.ScaleToPlayerLevel") { Tag = "!append-once" }
            )
        );
        record.Children.TryAdd("statModifierGroups",
            new YamlSequenceNode(new YamlScalarNode("Items.IconicQualityRandomization") { Tag = "!append-once" }));

        foreach (var entry in item.SlotEntries)
        {
            if (TweakDBService.GetFlat((TweakDBID)$"{entry}.slot") is TweakDBID slot &&
                slot.GetResolvedText() == item.IconicSlot)
            {
                partPresets.Add(new YamlScalarNode(entry) { Tag = "!remove" });
            }
        }

        partPresets.Add(new YamlMappingNode
        {
            Tag = "!append-once",
            Children =
            {
                { "$type", "SlotItemPartPreset" },
                { "slot", item.IconicSlot },
                { "itemPartPreset", item.IconicModRecord }
            }
        });

        record.Children[new YamlScalarNode("slotPartListPreset")] = partPresets;

        YamlHelper.RemoveInExistingFileAndAppend(absolute, recordName, new YamlMappingNode { { recordName, record } },
            [$"Game.AddToInventory(\"{recordName}\")"], true);

        foreach (var appearance in item.Appearances.Where(name => name != "default"))
        {
            var variantName = $"{recordName}_{appearance}";
            if (existing?.Children.ContainsKey(variantName) == true)
            {
                continue;
            }

            var variant = new YamlMappingNode
            {
                { "$base", recordName },
                { "displayName", $"LocKey#{item.Identifier}_name_{appearance}" },
                { "visualTags", new YamlSequenceNode(appearance) }
            };
            YamlHelper.RemoveInExistingFileAndAppend(absolute, variantName,
                new YamlMappingNode { { variantName, variant } },
                [$"Game.AddToInventory(\"{variantName}\")"], true);
        }

        if (existing?.Children.ContainsKey(item.BlueprintRecord) != true)
        {
            YamlHelper.RemoveInExistingFileAndAppend(absolute, item.BlueprintRecord,
                new YamlMappingNode { { item.BlueprintRecord, item.Blueprint! } }, preserveQuotes: true);
        }

        {
            var modRecord = existing?.Children.TryGetValue(item.IconicModRecord, out var node) == true
                ? (YamlMappingNode)node
                : new YamlMappingNode();
            modRecord.Children[new YamlScalarNode("$base")] = new YamlScalarNode(item.IconicModBase);
            modRecord.Children[new YamlScalarNode("OnAttach")] =
                new YamlSequenceNode(item.IconicAttachments.Select(s => new YamlScalarNode(s)));
            AddWeaponStatModifiers(modRecord);
            YamlHelper.RemoveInExistingFileAndAppend(absolute, item.IconicModRecord,
                new YamlMappingNode { { item.IconicModRecord, modRecord } }, preserveQuotes: true);

            foreach (var ability in item.IconicAbilities)
            {
                var abilityRecord = GetClone(ability.Record, ability.Source, "GameplayLogicPackage");
                var uiRecord = new YamlMappingNode();

                uiRecord.Children.TryAdd("iconPath", "ability_offensive");
                uiRecord.Children[new YamlScalarNode("localizedDescription")] =
                    new YamlScalarNode($"LocKey#{item.Identifier}_description");
                abilityRecord.Children[new YamlScalarNode("UIData")] = uiRecord;
                YamlHelper.RemoveInExistingFileAndAppend(absolute, ability.Record,
                    new YamlMappingNode { { ability.Record, abilityRecord } }, preserveQuotes: true);
            }

            YamlMappingNode GetClone(string name, string? source, string type)
            {
                return existing?.Children.TryGetValue(name, out var value) == true
                    ? (YamlMappingNode)value
                    : source is null
                        ? new YamlMappingNode { { "$type", type } }
                        : new YamlMappingNode { { "$base", source } };
            }
        }

        foreach (var part in item.Parts)
        {
            if (existing?.Children.ContainsKey(part.ItemName) == true)
            {
                continue;
            }

            var partRecord = new YamlMappingNode
            {
                { "$base", part.OriginalItem }, { "appearanceResourceName", part.AppearanceName }
            };
            YamlHelper.RemoveInExistingFileAndAppend(absolute, part.ItemName,
                new YamlMappingNode { { part.ItemName, partRecord } }, preserveQuotes: true);
        }
    }

    private static void AddWeaponStatModifiers(YamlMappingNode modRecord)
    {
        var modifiers = modRecord.Children.TryGetValue("statModifiers", out var node)
            ? (YamlSequenceNode)node
            : new YamlSequenceNode();
        foreach (var (stat, modifierType) in new[]
                 {
                     ("BaseStats.DPS", "Multiplier"), ("BaseStats.CritChance", "Multiplier"),
                     ("BaseStats.PhysicalDamage", "Multiplier"), ("BaseStats.Accuracy", "Multiplier"),
                     ("BaseStats.ThermalDamage", "Additive"), ("BaseStats.BurningApplicationRate", "Additive")
                 })
        {
            if (modifiers.Children.OfType<YamlMappingNode>().Any(m =>
                    m.Children.TryGetValue("statType", out var value) && value.ToString() == stat))
            {
                continue;
            }

            modifiers.Add(new YamlMappingNode
            {
                Tag = "!append",
                Children =
                {
                    { "$type", "ConstantStatModifier" },
                    { "statType", stat },
                    { "modifierType", modifierType },
                    { "value", "1.0" }
                }
            });
        }

        modRecord.Children[new YamlScalarNode("statModifiers")] = modifiers;
    }

    private static void CopyUiData(string source, YamlMappingNode target)
    {
        Copy("floatValues", value => value is CArray<CFloat> floats
            ? new YamlSequenceNode(floats.Select(v => new YamlScalarNode(v.ToString(CultureInfo.InvariantCulture))))
            : null);
        Copy("intValues", value => value is CArray<CInt32> integers
            ? new YamlSequenceNode(integers.Select(v =>
                new YamlScalarNode(((int)v).ToString(CultureInfo.InvariantCulture))))
            : null);
        Copy("nameValues", value => value is CArray<CName> names
            ? new YamlSequenceNode(names.Select(v => new YamlScalarNode(v.GetResolvedText()
                                                                        ?? throw new InvalidOperationException(
                                                                            $"{source}.nameValues contains an unresolved name."))))
            : null);
        Copy("stats", value => value is CArray<TweakDBID> stats
            ? new YamlSequenceNode(stats.Select(v => new YamlScalarNode(v.GetResolvedText()
                                                                        ?? throw new InvalidOperationException(
                                                                            $"{source}.stats contains an unresolved record."))))
            : null);
        Copy("iconPath", value => value is CName name
            ? new YamlScalarNode(name.GetResolvedText() ??
                                 throw new InvalidOperationException($"{source}.iconPath is unresolved."))
            : null);
        Copy("localizedName", value => value is CString text ? new YamlScalarNode(text.GetString()) : null);
        Copy("maxFactor",
            value => value is CFloat number ? new YamlScalarNode(number.ToString(CultureInfo.InvariantCulture)) : null);
        return;

        void Copy(string property, Func<IRedType, YamlNode?> convert)
        {
            if (target.Children.ContainsKey(property))
            {
                return;
            }

            var value = TweakDBService.GetFlat((TweakDBID)$"{source}.{property}");
            if (value is not null)
            {
                target.Add(property, convert(value)
                                     ?? throw new InvalidOperationException(
                                         $"{source}.{property} has an unexpected type."));
            }
        }
    }
}
