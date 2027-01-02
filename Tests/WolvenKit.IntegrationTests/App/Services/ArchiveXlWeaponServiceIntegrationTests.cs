using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.Common.Services;
using WolvenKit.IntegrationTests.Helpers;
using WolvenKit.RED4.Types;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.IntegrationTests.App.Services;

[Collection(nameof(ArchiveXlItemTestCollection))]
public class ArchiveXlWeaponServiceIntegrationTests : IDisposable
{
    private readonly ArchiveXlItemTestFixture _fixture;
    private readonly Cp77Project _project;
    private readonly string _root;
    private readonly Func<(string, string, WMessageBoxImage, WMessageBoxButtons), WMessageBoxResult> _showConfirmation =
        Interactions.ShowConfirmation;
    private readonly List<string> _prompts = [];
    private bool _confirmOverwrite;

    public ArchiveXlWeaponServiceIntegrationTests(ArchiveXlItemTestFixture fixture)
    {
        _fixture = fixture;
        _project = fixture.CreateTempProject(out _root);
        Interactions.ShowConfirmation = args =>
        {
            _prompts.Add(args.text);
            return _confirmOverwrite ? WMessageBoxResult.Yes : WMessageBoxResult.No;
        };
        var game = Environment.GetEnvironmentVariable("CP77_DIR") ??
                   Environment.GetEnvironmentVariable("CP77_DIR", EnvironmentVariableTarget.User)!;
        var database = Path.Combine(game, "r6", "cache", "tweakdb_ep1.bin");
        if (!File.Exists(database))
        {
            database = Path.Combine(game, "r6", "cache", "tweakdb.bin");
        }
        fixture.Services.GetRequiredService<ITweakDBService>()
            .LoadDB(database).GetAwaiter().GetResult();
    }

    [WpfFact]
    public async Task LoadsPresetsOnStartupAndFiltersTheCurrentWeaponType()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(_project, _fixture.Services.GetRequiredService<ITweakDBService>());
        Assert.True(model.IsLoadingPresets);

        var loading = model.LoadAllPresetsCommand.ExecuteAsync(null);
        model.WeaponType = "ItemType.Wea_Revolver";
        model.WeaponType = "ItemType.Wea_Katana";
        await loading;

        Assert.False(model.IsLoadingPresets);
        Assert.Null(model.PresetLoadError);
        Assert.NotEmpty(model.AllPresets);
        Assert.Contains("Items.Preset_Katana_Default", model.WeaponBases);
        Assert.All(model.WeaponBases, preset => Assert.Equal(model.WeaponType, model.AllPresets[preset]));
        var loadedPresets = model.AllPresets;
        await model.LoadAllPresetsCommand.ExecuteAsync(null);
        Assert.Same(loadedPresets, model.AllPresets);
    }

    [WpfFact]
    public async Task RetryLoadsPresetsWithoutAWeaponType()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(_project, _fixture.Services.GetRequiredService<ITweakDBService>())
        {
            IsLoadingPresets = false,
            PresetLoadError = "Previous load failed"
        };
        Assert.False(model.CanSelectWeaponBase);

        await model.LoadAllPresetsCommand.ExecuteAsync(null);

        Assert.Null(model.PresetLoadError);
        Assert.False(model.IsLoadingPresets);
        Assert.NotEmpty(model.AllPresets);
        model.WeaponType = "ItemType.Wea_Katana";
        Assert.True(model.CanSelectWeaponBase);
        Assert.Contains("Items.Preset_Katana_Default", model.WeaponBases);
    }

    /// <summary>
    /// Reads every weapon in the dropdown the way the generator does. Only the unsupported ones may be missing.
    /// </summary>
    [WpfFact]
    public async Task OnlySupportedWeaponsAreOffered()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(_project, _fixture.Services.GetRequiredService<ITweakDBService>());
        await model.LoadAllPresetsCommand.ExecuteAsync(null);

        var missing = TweakDBService.GetRecords().Select(record => record.GetResolvedText()).OfType<string>()
            .Where(name => name.StartsWith("Items.Preset_", StringComparison.Ordinal) &&
                           TweakDBService.GetFlat((TweakDBID)$"{name}.itemType") is TweakDBID type &&
                           type.GetResolvedText()?.StartsWith("ItemType.Wea_", StringComparison.Ordinal) == true)
            .Except(model.AllPresets.Keys);
        Assert.Equal(ArchiveXlItemService.UnsupportedWeaponBases.Order(StringComparer.Ordinal),
            missing.Order(StringComparer.Ordinal));

        var readBaseWeapon = typeof(ArchiveXlItemService).GetMethod("ReadBaseWeapon",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var (name, type) in model.AllPresets)
        {
            readBaseWeapon.Invoke(_fixture.ItemService,
            [
                new ArchiveXLWeaponData
                {
                    WeaponBase = name,
                    ItemName = "Test Weapon",
                    IsMelee = ArchiveXlWeaponData.MeleeTypes.ContainsValue(type)
                }
            ]);
        }
    }

    [WpfFact]
    public async Task SupportedPresetsIdentifyTheirWeaponCategory()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(_project, _fixture.Services.GetRequiredService<ITweakDBService>());
        await model.LoadAllPresetsCommand.ExecuteAsync(null);
        var supportedTypes = ArchiveXlWeaponData.MeleeTypes.Values.Concat(ArchiveXlWeaponData.GunTypes.Values).ToHashSet();
        var ambiguous = model.AllPresets.Where(p => supportedTypes.Contains(p.Value))
            .Where(p => TweakDBService.GetFlat((TweakDBID)$"{p.Key}.tags") is not CArray<CName> tags ||
                        tags.Any(t => t.GetResolvedText() == "MeleeWeapon") ==
                        tags.Any(t => t.GetResolvedText() == "RangedWeapon") ||
                        tags.Any(t => t.GetResolvedText() == "MeleeWeapon") !=
                        ArchiveXlWeaponData.MeleeTypes.ContainsValue(p.Value))
            .Select(p => p.Key).ToList();
        Assert.True(ambiguous.Count == 0, $"Presets without a unique category: {string.Join(", ", ambiguous)}");
    }

    [Theory]
    [InlineData("Items.Preset_Katana_Cocktail", true)]
    [InlineData("Items.Preset_Overture_Default", false)]
    public void GeneratesAdditionalAppearancesAndWeaponRecords(string weaponBase, bool melee)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = weaponBase,
            ItemName = "Test Weapon",
            IsMelee = melee,
            Appearances = ["default", "red", "blue"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var initialYaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var red = Assert.IsType<YamlMappingNode>(initialYaml.Children["Items.tester_test_weapon_red"]);
        red.Children["customValue"] = new YamlScalarNode("Keep my changes");
        YamlHelper.WriteYaml(yamlFile, initialYaml);
        item.Appearances.Add("green");
        _fixture.ItemService.CreateEquipmentItem(item);
        _fixture.ItemService.CreateEquipmentItem(item);

        var appFiles = Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories);
        Assert.NotEmpty(appFiles);
        if (!melee)
        {
            Assert.True(appFiles.Length > 1);
        }
        foreach (var path in appFiles)
        {
            var app = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(path).RootChunk);
            var source = app.Appearances.FirstOrDefault(handle => handle.Chunk!.VisualTags.Tags.Any(tag => tag.GetResolvedText() == "Default"))
                         ?? app.Appearances.First(handle => handle.Chunk?.Components is not null);
            Assert.Equal("default", source.Chunk!.Name.GetResolvedText());
            foreach (var name in new[] { "red", "blue", "green" })
            {
                var variant = Assert.Single(app.Appearances.Where(handle => handle.Chunk!.Name.GetResolvedText() == name)).Chunk!;
                Assert.Contains(variant.VisualTags.Tags, tag => tag.GetResolvedText() == name);
                Assert.DoesNotContain(variant.VisualTags.Tags, tag => tag.GetResolvedText() == "Default");
                if (melee && path.EndsWith("weapon.app", StringComparison.Ordinal))
                {
                    Assert.DoesNotContain(variant.VisualTags.Tags, tag => tag.GetResolvedText() == "Cocktail_Stick");
                }
                Assert.Equal(source.Chunk.Components.Count, variant.Components.Count);
                Assert.Equal(
                    source.Chunk.Components.OfType<IRedMeshComponent>().Select(mesh => mesh.Mesh.DepotPath.GetResolvedText()),
                    variant.Components.OfType<IRedMeshComponent>().Select(mesh => mesh.Mesh.DepotPath.GetResolvedText()));
            }
        }

        Assert.All(_prompts, prompt => Assert.Contains("Items.tester_test_weapon_red\n", prompt));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        Assert.Equal("Keep my changes", ((YamlMappingNode)yaml.Children["Items.tester_test_weapon_red"]).Children["customValue"].ToString());
        var locPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "en_us.json", SearchOption.AllDirectories));
        var loc = Assert.IsType<JsonResource>(_fixture.Cr2WTools.ReadCr2W(locPath).RootChunk);
        var entries = Assert.IsType<localizationPersistenceOnScreenEntries>(loc.Root.Chunk);
        foreach (var name in new[] { "red", "blue", "green" })
        {
            var variant = Assert.IsType<YamlMappingNode>(yaml.Children[$"Items.tester_test_weapon_{name}"]);
            Assert.Equal("Items.tester_test_weapon", variant.Children["$base"].ToString());
            Assert.Equal($"LocKey#tester_test_weapon_name_{name}", variant.Children["displayName"].ToString());
            Assert.Equal(name, Assert.Single(Assert.IsType<YamlSequenceNode>(variant.Children["visualTags"]).Children).ToString());
            var entry = Assert.Single(entries.Entries.Where(entry => entry.SecondaryKey == $"tester_test_weapon_name_{name}"));
            Assert.Equal($"Test Weapon ({name})", entry.FemaleVariant.ToString());
        }
    }

    /// <summary>
    /// The HUD icon has its own inkatlas. The variants inherit it, and regenerating must not overwrite it.
    /// </summary>
    [Fact]
    public void GeneratesHudIconInItsOwnInkatlas()
    {
        var item = CreateSlaughtomatic();
        _fixture.ItemService.CreateEquipmentItem(item);

        Assert.NotEqual(item.InkatlasPath, item.HudInkatlasPath);
        var inkatlasPath = Path.Combine(_project.ModDirectory, item.HudInkatlasPath);
        var inkatlas = Assert.IsType<inkTextureAtlas>(_fixture.Cr2WTools.ReadCr2W(inkatlasPath).RootChunk);
        var part = Assert.Single(inkatlas.Slots[0].Parts);
        Assert.Equal("test_weapon_hudicon", part.PartName.GetResolvedText());
        Assert.Equal(180, (int)part.ClippingRectInPixels.Right);
        Assert.Equal(80, (int)part.ClippingRectInPixels.Bottom);

        var texture = inkatlas.Slots[0].Texture.DepotPath.GetResolvedText()!;
        Assert.True(File.Exists(Path.Combine(_project.RawDirectory, Path.ChangeExtension(texture, "png"))));

        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var hudIcon = YamlHelper.FindNestedMapping(yaml, "Items.tester_test_weapon", "hudIcon")!;
        Assert.Equal(item.HudInkatlasPath, hudIcon.Children["atlasResourcePath"].ToString());
        Assert.Equal("test_weapon_hudicon", hudIcon.Children["atlasPartName"].ToString());
        Assert.Null(YamlHelper.FindNestedMapping(yaml, "Items.tester_test_weapon_red", "hudIcon"));

        var bytes = File.ReadAllBytes(inkatlasPath);
        File.Delete(Path.Combine(_project.RawDirectory, Path.ChangeExtension(texture, "png")));
        _fixture.ItemService.CreateEquipmentItem(item);
        Assert.Equal(bytes, File.ReadAllBytes(inkatlasPath));
        Assert.False(File.Exists(Path.Combine(_project.RawDirectory, Path.ChangeExtension(texture, "png"))));
    }

    /// <summary>
    /// Generates a weapon with an extra appearance, and asserts that each record's icon points to an existing part.
    /// Then replaces the inkatlas and regenerates: custom icons must not be overwritten.
    /// </summary>
    [Fact]
    public void GeneratesIconsAndPreservesExistingInkatlas()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            ItemName = "Test Weapon",
            IsMelee = true,
            Appearances = ["default", "red"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);

        var inkatlasPath = Path.Combine(_project.ModDirectory, item.InkatlasPath);
        var inkatlasFile = _fixture.Cr2WTools.ReadCr2W(inkatlasPath);
        var inkatlas = Assert.IsType<inkTextureAtlas>(inkatlasFile.RootChunk);
        var partNames = inkatlas.Slots[0].Parts.Select(part => part.PartName.GetResolvedText()).ToList();

        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        foreach (var (record, partName) in new[]
                 {
                     ("Items.tester_test_weapon", "test_weapon_default"),
                     ("Items.tester_test_weapon_red", "test_weapon_red")
                 })
        {
            var icon = YamlHelper.FindNestedMapping(yaml, record, "icon");
            Assert.NotNull(icon);
            Assert.Equal(item.InkatlasPath, icon.Children["atlasResourcePath"].ToString());
            Assert.Equal(partName, icon.Children["atlasPartName"].ToString());
            Assert.Contains(partName, partNames);
        }

        inkatlas.Slots[0].Parts[0].PartName = "custom_icon";
        Assert.True(_fixture.Cr2WTools.WriteCr2W(inkatlasFile, inkatlasPath));
        var customBytes = File.ReadAllBytes(inkatlasPath);
        _fixture.ItemService.CreateEquipmentItem(item);
        Assert.Equal(customBytes, File.ReadAllBytes(inkatlasPath));
    }

    [Theory]
    [InlineData("Default")]
    [InlineData("bad-name")]
    [InlineData("iconic_mod")]
    [InlineData("blueprint")]
    public void RejectsInvalidOrConflictingAppearanceNames(string appearance)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            ItemName = "Test Weapon",
            IsMelee = true,
            Appearances = ["default", appearance]
        };
        Assert.Throws<InvalidOperationException>(() => _fixture.ItemService.CreateEquipmentItem(item));
        Assert.Empty(Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("Items.Preset_Katana_Default", "ItemType.Wea_Katana", "E3KatanaWeaponMod", "AttachmentSlots.IconicMeleeWeaponMod1")]
    [InlineData("Items.Preset_Overture_Default", "ItemType.Wea_Revolver", "DoomDoomWeaponMod", "AttachmentSlots.IconicWeaponModLegendary")]
    public void GeneratesEditableWeapon(string baseRecord, string type, string mod, string slot)
    {
        var model = new AddArchiveXlWeaponDialogViewModel(_project, _fixture.Services.GetRequiredService<ITweakDBService>())
        {
            AllPresets = new Dictionary<string, string> { [baseRecord] = type },
            IsLoadingPresets = false,
            IsMelee = type == "ItemType.Wea_Katana",
            WeaponType = type,
            WeaponBase = baseRecord,
            WeaponName = "Test Weapon",
            WeaponDescription = "Custom description",
            IconicMod = mod
        };
        Assert.True(model.IsFormValid);
        _fixture.ItemService.CreateEquipmentItem(model.CollectItemInfo());
        if (type == "ItemType.Wea_Revolver")
        {
            var oldYaml = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
            File.WriteAllText(oldYaml, """
                # Existing customization
                Items.tester_test_weapon:
                  $base: Items.Preset_Overture_Default
                  customValue: "Don't change: this"
                  customList:
                    - !append
                      name: "Don't change: this either"
                  tags:
                    - !append-once IconicWeapon
                  slotPartListPreset:
                    - !append
                      slot: AttachmentSlots.IconicWeaponModLegendary
                      itemPartPreset: Items.DoomDoomWeaponMod

                # Unrelated record
                Items.some_other_weapon:
                  displayName: "Don't change: this either"

                Items.tester_test_weapon_iconic_mod:
                  $base: Items.DoomDoomWeaponMod
                  customValue: "User mod settings"

                Items.tester_test_weapon_iconic_ability:
                  $base: Items.DoomDoomWeaponModAbility
                  UIData: Items.tester_test_weapon_iconic_ui

                Items.tester_test_weapon_iconic_ui:
                  $base: Items.DoomDoomWeaponModAbility_inline0
                  iconPath: custom_icon
                  customValue: "User UI settings"
                """);
            _confirmOverwrite = true;
        }
        _fixture.ItemService.CreateEquipmentItem(model.CollectItemInfo());
        _fixture.ItemService.CreateEquipmentItem(model.CollectItemInfo());

        var appPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "weapon.app", SearchOption.AllDirectories));
        var app = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(appPath).RootChunk);
        if (type == "ItemType.Wea_Katana")
        {
            var appearance = Assert.Single(app.Appearances).Chunk!;
            Assert.Equal("default", appearance.Name.GetResolvedText());
            Assert.Contains(appearance.VisualTags.Tags, tag => tag.GetResolvedText() == "Default");
        }
        else
        {
            Assert.Equal("default", Assert.Single(app.Appearances).Chunk!.Name.GetResolvedText());
            foreach (var partPath in Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories)
                         .Where(path => path != appPath))
            {
                var partApp = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(partPath).RootChunk);
                Assert.Equal("default", Assert.Single(partApp.Appearances).Chunk!.Name.GetResolvedText());
            }
            Assert.Empty(Directory.GetFiles(_project.ModDirectory, "*river*.mesh", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(_project.ModDirectory, "*rosco*.mesh", SearchOption.AllDirectories));
        }
        var meshes = app.Appearances.SelectMany(a => a.Chunk?.Components ?? [])
            .OfType<IRedMeshComponent>()
            .Where(c => c.Mesh.DepotPath != ResourcePath.Empty).ToList();
        Assert.NotEmpty(meshes);
        Assert.All(meshes, mesh => AssertMeshPath(mesh.Mesh.DepotPath.GetResolvedText()!));

        var factoryPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "factory.csv", SearchOption.AllDirectories));
        var factory = Assert.IsType<C2dArray>(_fixture.Cr2WTools.ReadCr2W(factoryPath).RootChunk);
        Assert.Equal(type == "ItemType.Wea_Revolver" ? 5 : 2, factory.CompiledData.Count);
        var rootRow = Assert.Single(factory.CompiledData.Where(row => row[0].GetString() == "tester_test_weapon_weapon_root"));
        var rootPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "weapon_root.ent", SearchOption.AllDirectories));
        Assert.Equal(rootPath, Path.Combine(_project.ModDirectory, rootRow[1].GetString()));
        Assert.IsType<entEntityTemplate>(_fixture.Cr2WTools.ReadCr2W(rootPath).RootChunk);
        Assert.All(factory.CompiledData, row => Assert.True(File.Exists(Path.Combine(_project.ModDirectory, row[1].GetString()))));

        var locPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "en_us.json", SearchOption.AllDirectories));
        var loc = Assert.IsType<JsonResource>(_fixture.Cr2WTools.ReadCr2W(locPath).RootChunk);
        var entries = Assert.IsType<localizationPersistenceOnScreenEntries>(loc.Root.Chunk);
        Assert.Contains(entries.Entries, entry => entry.FemaleVariant == "Custom description");
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var record = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon")]);
        Assert.Equal(baseRecord, record.Children[new YamlScalarNode("$base")].ToString());
        Assert.Equal("tester_test_weapon_weapon_root", record.Children["entityName"].ToString());
        var tags = Assert.IsType<YamlSequenceNode>(record.Children[new YamlScalarNode("tags")]);
        Assert.Contains(tags.Children.OfType<YamlScalarNode>(), n => n.Value == "IconicWeapon" && n.Tag.ToString() == "!append-once");
        var parts = Assert.IsType<YamlSequenceNode>(record.Children[new YamlScalarNode("slotPartListPreset")]);
        var part = Assert.Single(parts.Children.OfType<YamlMappingNode>().Where(n =>
            n.Children.TryGetValue("itemPartPreset", out var value) && value.ToString() == "Items.tester_test_weapon_iconic_mod"));
        Assert.Equal("!append-once", part.Tag.ToString());
        Assert.Equal(slot, part.Children[new YamlScalarNode("slot")].ToString());
        var iconicMod = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_mod")]);
        Assert.Equal(type == "ItemType.Wea_Revolver" ? "Items.IconicWeaponModBase" : "Items.IconicMeleeWeaponModBase",
            iconicMod.Children[new YamlScalarNode("$base")].ToString());
        AssertWeaponModifiers(iconicMod);
        var attachments = Assert.IsType<YamlSequenceNode>(iconicMod.Children[new YamlScalarNode("OnAttach")]);
        Assert.Equal("Items.tester_test_weapon_iconic_ability", Assert.Single(attachments.Children).ToString());
        var ability = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_ability")]);
        var originalAbility = Assert.IsType<CArray<TweakDBID>>(TweakDBService.GetFlat((TweakDBID)$"Items.{mod}.OnAttach"));
        var originalAbilityName = Assert.Single(originalAbility).GetResolvedText()!;
        Assert.Equal(originalAbilityName, ability.Children[new YamlScalarNode("$base")].ToString());
        var ui = Assert.IsType<YamlMappingNode>(ability.Children[new YamlScalarNode("UIData")]);
        Assert.False(ui.Children.ContainsKey("$base"));
        Assert.False(ui.Children.ContainsKey("$type"));
        Assert.Equal(type == "ItemType.Wea_Revolver", yaml.Children.ContainsKey("Items.tester_test_weapon_iconic_ui"));
        Assert.Equal("ability_offensive", ui.Children[new YamlScalarNode("iconPath")].ToString());
        Assert.Equal("LocKey#tester_test_weapon_description", ui.Children[new YamlScalarNode("localizedDescription")].ToString());
        var vanillaEntries = Assert.IsType<CArray<TweakDBID>>(
            TweakDBService.GetFlat((TweakDBID)$"{baseRecord}.slotPartListPreset"));
        var removedEntries = vanillaEntries.Where(entry =>
            TweakDBService.GetFlat((TweakDBID)$"{entry.GetResolvedText()}.slot") is TweakDBID entrySlot &&
            (entrySlot.GetResolvedText() == slot || s_partSlots.Contains(entrySlot.GetResolvedText()))).Select(entry => entry.GetResolvedText()).ToList();
        var generatedParts = yaml.Children.Keys.Count(key => s_partSuffixes.Any(key.ToString().EndsWith));
        Assert.Equal(removedEntries.Count + 1 + generatedParts, parts.Children.Count);
        Assert.All(removedEntries, name => Assert.Contains(parts.Children.OfType<YamlScalarNode>(),
            node => node.Value == name && node.Tag.ToString() == "!remove"));
        if (type == "ItemType.Wea_Revolver")
        {
            Assert.Single(_prompts);
            Assert.False(record.Children.ContainsKey("customValue"));
            Assert.False(iconicMod.Children.ContainsKey("customValue"));
            Assert.Contains("# Unrelated record", File.ReadAllText(yamlFile));
            var otherRecord = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.some_other_weapon")]);
            Assert.Equal("Don't change: this either", otherRecord.Children[new YamlScalarNode("displayName")].ToString());
            foreach (var (suffix, attachment, original) in new[]
            {
                ("rcv", "Receiver", "Items.w_revolver__malorian_overture__rcv1"),
                ("mag_std", "Magazine", "Items.w_revolver__malorian_overture__mag_std"),
                ("mag_stdr", "MagazineEmpty", "Items.w_revolver__malorian_overture__mag_stdr")
            })
            {
                var partId = $"Items.tester_test_weapon_{suffix}";
                var partRecord = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode(partId)]);
                Assert.Equal(original, partRecord.Children[new YamlScalarNode("$base")].ToString());
                var factoryName = partRecord.Children[new YamlScalarNode("appearanceResourceName")].ToString();
                var factoryRow = Assert.Single(factory.CompiledData.Where(row => row[0].GetString() == factoryName));
                var partApp = Assert.IsType<appearanceAppearanceResource>(
                    _fixture.Cr2WTools.ReadCr2W(Path.Combine(_project.ModDirectory, factoryRow[1].GetString())).RootChunk);
                var partMeshes = partApp.Appearances.SelectMany(a => a.Chunk?.Components ?? [])
                    .OfType<IRedMeshComponent>().Where(c => c.Mesh.DepotPath != ResourcePath.Empty).ToList();
                Assert.NotEmpty(partMeshes);
                Assert.All(partMeshes, mesh =>
                {
                    var meshPath = mesh.Mesh.DepotPath.GetResolvedText()!;
                    AssertMeshPath(meshPath);
                });
            }
        }
    }

    [Theory]
    [InlineData("Items.Preset_Katana_Cocktail", "Cocktail_Stick", "Items.Preset_Katana_Cocktail_inline4")]
    [InlineData("Items.Preset_Katana_Default", "Default", null)]
    public void KatanaAppearanceAndIconicPresetMatchBase(string weaponBase, string visualTag, string? inheritedIconic)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = weaponBase,
            ItemName = "Test Weapon",
            WeaponDescription = "Custom description",
            IsMelee = true
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        _fixture.ItemService.CreateEquipmentItem(item);

        var appPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "weapon.app", SearchOption.AllDirectories));
        var app = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(appPath).RootChunk);
        Assert.NotEmpty(app.Appearances);
        Assert.All(app.Appearances, handle => Assert.Contains(handle.Chunk!.VisualTags.Tags,
            tag => tag.GetResolvedText() == visualTag));
        Assert.NotEmpty(app.Appearances.SelectMany(a => a.Chunk!.Components).OfType<IRedMeshComponent>()
            .Where(component => component.Mesh.DepotPath != ResourcePath.Empty));

        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        var parts = Assert.IsType<YamlSequenceNode>(weapon.Children["slotPartListPreset"]);
        var mod = Assert.Single(parts.Children.OfType<YamlMappingNode>());
        Assert.Equal("!append-once", mod.Tag.ToString());
        Assert.Equal("AttachmentSlots.IconicMeleeWeaponMod1", mod.Children["slot"].ToString());
        Assert.Equal("Items.tester_test_weapon_iconic_mod", mod.Children["itemPartPreset"].ToString());
        var removals = parts.Children.OfType<YamlScalarNode>().ToList();
        if (inheritedIconic is null)
        {
            Assert.Empty(removals);
        }
        else
        {
            var removal = Assert.Single(removals);
            Assert.Equal("!remove", removal.Tag.ToString());
            Assert.Equal(inheritedIconic, removal.Value);
        }
    }

    [Fact]
    public void RangedIconicPresetReplacesInheritedMod()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Burya_Comrade",
            ItemName = "Test Weapon"
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        _fixture.ItemService.CreateEquipmentItem(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        var parts = Assert.IsType<YamlSequenceNode>(weapon.Children["slotPartListPreset"]);
        var removal = Assert.Single(parts.Children.OfType<YamlScalarNode>(),
            node => node.Value == "Items.Preset_Burya_Comrade_inline8");
        Assert.Equal("!remove", removal.Tag.ToString());
        var mod = Assert.Single(parts.Children.OfType<YamlMappingNode>(),
            node => node.Children["slot"].ToString() == "AttachmentSlots.IconicWeaponModLegendary");
        Assert.Equal("!append-once", mod.Tag.ToString());
        Assert.Equal("Items.tester_test_weapon_iconic_mod", mod.Children["itemPartPreset"].ToString());
    }

    [Fact]
    public void Ep1WeaponMeshesUseFlatCustomPaths()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Osprey_Default",
            ItemName = "Test Weapon"
        };
        _fixture.ItemService.CreateEquipmentItem(item);

        var appFiles = Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories);
        Assert.NotEmpty(appFiles);
        var meshes = appFiles.SelectMany(path =>
            Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(path).RootChunk)
                .Appearances.SelectMany(a => a.Chunk?.Components ?? []))
            .OfType<IRedMeshComponent>().Where(c => c.Mesh.DepotPath != ResourcePath.Empty).ToList();
        Assert.NotEmpty(meshes);
        Assert.All(meshes, mesh => AssertMeshPath(mesh.Mesh.DepotPath.GetResolvedText()!));
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        Assert.True(yaml.Children.ContainsKey("Items.tester_test_weapon_iconic_mod"));
    }

    [Theory]
    [InlineData("Items.Preset_Katana_Default", true)]
    [InlineData("Items.Preset_Overture_Default", false)]
    public void CreatesRootEntityAndRegistersIt(string weaponBase, bool isMelee)
    {
        var item = new ArchiveXLWeaponData { WeaponBase = weaponBase, ItemName = "Test Weapon", IsMelee = isMelee };
        _fixture.ItemService.CreateEquipmentItem(item);

        var rootFile = Assert.Single(Directory.GetFiles(_project.ModDirectory, "weapon_root.ent", SearchOption.AllDirectories));
        var entity = Assert.IsType<entEntityTemplate>(_fixture.Cr2WTools.ReadCr2W(rootFile).RootChunk);
        foreach (var mesh in entity.Components.OfType<IRedMeshComponent>()
                     .Where(component => component.Mesh.DepotPath != ResourcePath.Empty))
        {
            var path = mesh.Mesh.DepotPath.GetResolvedText()!;
            Assert.StartsWith(@"tester\weapons\test_weapon\meshes\", path);
            Assert.True(File.Exists(Path.Combine(_project.ModDirectory, path)));
        }

        var factoryFile = Assert.Single(Directory.GetFiles(_project.ModDirectory, "factory.csv", SearchOption.AllDirectories));
        var factory = Assert.IsType<C2dArray>(_fixture.Cr2WTools.ReadCr2W(factoryFile).RootChunk);
        var row = Assert.Single(factory.CompiledData.Where(entry => entry[0].GetString() == "tester_test_weapon_weapon_root"));
        Assert.Equal(rootFile, Path.Combine(_project.ModDirectory, row[1].GetString()));
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        Assert.Equal("tester_test_weapon_weapon_root", weapon.Children["entityName"].ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegenerationRegistersRootAndPreservesExistingRootEntity(bool existingRoot)
    {
        var item = new ArchiveXLWeaponData { WeaponBase = "Items.Preset_Overture_Default", ItemName = "Test Weapon" };
        _fixture.ItemService.CreateEquipmentItem(item);
        var factoryPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "factory.csv", SearchOption.AllDirectories));
        var factoryFile = _fixture.Cr2WTools.ReadCr2W(factoryPath);
        var factory = Assert.IsType<C2dArray>(factoryFile.RootChunk);
        const string name = "tester_test_weapon_weapon_root";
        const string rootPath = @"tester\weapons\test_weapon\weapon_root.ent";
        Assert.Single(factory.CompiledData.Where(row => row[0].GetString() == name));
        var rootFile = Path.Combine(_project.ModDirectory, rootPath);
        var rootBytes = File.ReadAllBytes(rootFile);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon")]);
        if (!existingRoot)
        {
            factory.CompiledData.Remove(factory.CompiledData.Single(row => row[0].GetString() == name));
            Assert.True(_fixture.Cr2WTools.WriteCr2W(factoryFile, factoryPath));
            File.Delete(rootFile);
            weapon.Children.Remove(new YamlScalarNode("entityName"));
            _confirmOverwrite = true;
        }
        YamlHelper.ReplaceOrAppendRecord(yamlFile, "Items.tester_test_weapon",
            new YamlMappingNode { { "Items.tester_test_weapon", weapon } }, preserveQuotes: true);

        // Use a valid existing mod base so this test isolates root entity regeneration.
        var mod = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon_iconic_mod"]);
        mod.Children[new YamlScalarNode("$base")] = new YamlScalarNode("Items.IconicWeaponModBase");
        YamlHelper.ReplaceOrAppendRecord(yamlFile, "Items.tester_test_weapon_iconic_mod",
            new YamlMappingNode { { "Items.tester_test_weapon_iconic_mod", mod } }, preserveQuotes: true);

        _fixture.ItemService.CreateEquipmentItem(item);

        factory = Assert.IsType<C2dArray>(_fixture.Cr2WTools.ReadCr2W(factoryPath).RootChunk);
        var row = Assert.Single(factory.CompiledData.Where(r => r[0].GetString() == name));
        Assert.Equal(rootPath, row[1].GetString());
        Assert.True(File.Exists(rootFile));
        if (existingRoot)
        {
            Assert.Equal(rootBytes, File.ReadAllBytes(rootFile));
        }
        yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        weapon = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon")]);
        Assert.Equal(name, weapon.Children[new YamlScalarNode("entityName")].ToString());
    }

    /// <summary>
    /// Changes one record in the .yaml file, then generates the same weapon again. Asserts that the popup lists only
    /// the changed record, and that the record is only overwritten if the user confirms.
    /// </summary>
    [Theory]
    [InlineData("Items.tester_test_weapon", "blueprint: Items.tester_test_weapon_blueprint", "blueprint: Items.CustomBlueprint", true)]
    [InlineData("Items.tester_test_weapon", "blueprint: Items.tester_test_weapon_blueprint", "blueprint: Items.CustomBlueprint", false)]
    [InlineData("Items.tester_test_weapon_red", "visualTags:", "customValue: 1\n  visualTags:", true)]
    [InlineData("Items.tester_test_weapon_red", "visualTags:", "customValue: 1\n  visualTags:", false)]
    [InlineData("Items.tester_test_weapon_blueprint", "rootElement:", "customValue: 1\n\n  rootElement:", true)]
    [InlineData("Items.tester_test_weapon_blueprint", "rootElement:", "customValue: 1\n\n  rootElement:", false)]
    [InlineData("Items.tester_test_weapon_iconic_mod", "$base: Items.IconicMeleeWeaponModBase", "$base: Items.DoomDoomWeaponMod", true)]
    [InlineData("Items.tester_test_weapon_iconic_mod", "$base: Items.IconicMeleeWeaponModBase", "$base: Items.DoomDoomWeaponMod", false)]
    [InlineData("Items.tester_test_weapon_iconic_mod", "value: 1.0", "value: 2.5", true)]
    [InlineData("Items.tester_test_weapon_iconic_mod", "value: 1.0", "value: 2.5", false)]
    [InlineData("Items.tester_test_weapon_iconic_ability", "iconPath: ability_offensive", "iconPath: custom_icon", true)]
    [InlineData("Items.tester_test_weapon_iconic_ability", "iconPath: ability_offensive", "iconPath: custom_icon", false)]
    public void ChangedRecordIsOnlyOverwrittenAfterConfirmation(string recordName, string oldText, string newText,
        bool confirm)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            ItemName = "Test Weapon",
            IsMelee = true,
            IconicMod = "E3KatanaWeaponMod",
            Appearances = ["default", "red"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var generatedText = File.ReadAllText(yamlFile);
        var generated = YamlHelper.ReadYamlAsNodes(yamlFile)!;

        _fixture.ItemService.CreateEquipmentItem(item);
        Assert.Empty(_prompts);
        Assert.Equal(generatedText, File.ReadAllText(yamlFile));

        var index = generatedText.IndexOf(oldText, StringComparison.Ordinal);
        Assert.True(index >= 0);
        var changedText = generatedText.Remove(index, oldText.Length).Insert(index, newText);
        File.WriteAllText(yamlFile, changedText);

        _confirmOverwrite = confirm;
        _fixture.ItemService.CreateEquipmentItem(item);

        Assert.Equal([recordName], Assert.Single(_prompts).Split('\n').Where(line => line.StartsWith("Items.")));
        if (confirm)
        {
            Assert.True(generated.Equals(YamlHelper.ReadYamlAsNodes(yamlFile)));
            Assert.Contains("# Game.AddToInventory(\"Items.tester_test_weapon_red\")", File.ReadAllLines(yamlFile));
        }
        else
        {
            Assert.Equal(changedText, File.ReadAllText(yamlFile));
        }
    }

    /// <summary>
    /// Generates a weapon, then adds an appearance and changes the weapon record.
    /// TweakXL can only clone records that come earlier in the file.
    /// </summary>
    [Fact]
    public void RecordsComeAfterTheirBase()
    {
        var item = CreateSlaughtomatic();
        _fixture.ItemService.CreateEquipmentItem(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        AssertBasesComeFirst(["red"]);

        item.Appearances.Add("blue");
        _fixture.ItemService.CreateEquipmentItem(item);
        AssertBasesComeFirst(["red", "blue"]);

        File.WriteAllText(yamlFile,
            File.ReadAllText(yamlFile).Replace("quality: Quality.Legendary", "quality: Quality.Rare"));
        _fixture.ItemService.CreateEquipmentItem(item);
        Assert.Single(_prompts);
        AssertBasesComeFirst(["red", "blue"]);

        void AssertBasesComeFirst(string[] variants)
        {
            var records = YamlHelper.ReadYamlAsNodes(yamlFile)!.Children;
            var names = records.Keys.Select(key => key.ToString()).ToList();
            foreach (var variant in variants)
            {
                Assert.Contains($"Items.tester_test_weapon_{variant}", names);
            }

            foreach (var (name, record) in records)
            {
                if (((YamlMappingNode)record).Children.TryGetValue("$base", out var baseRecord) &&
                    names.Contains(baseRecord.ToString()))
                {
                    Assert.True(names.IndexOf(baseRecord.ToString()) < names.IndexOf(name.ToString()),
                        $"{name} comes before {baseRecord}");
                }
            }
        }
    }

    /// <summary>
    /// The slaughtomatic's receiver has no components. Its extra appearances must stay copies of the default one.
    /// </summary>
    [Fact]
    public void RegenerationDoesNotCopyExtraAppearances()
    {
        var item = CreateSlaughtomatic();
        _fixture.ItemService.CreateEquipmentItem(item);
        item.Appearances.Add("blue");
        _fixture.ItemService.CreateEquipmentItem(item);

        var path = Assert.Single(Directory.GetFiles(_project.ModDirectory, "rcv.app", SearchOption.AllDirectories));
        var app = Assert.IsType<appearanceAppearanceResource>(
            _fixture.Services.GetRequiredService<Cr2WTools>().ReadCr2W(path).RootChunk);
        Assert.Equal(["default", "red", "blue"],
            app.Appearances.Select(handle => handle.Chunk!.Name.GetResolvedText()));
    }

    /// <summary>
    /// Older versions named the extra appearances default_red. They must not get a duplicate.
    /// </summary>
    [Fact]
    public void RegenerationKeepsPrefixedAppearanceNames()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Cocktail",
            ItemName = "Test Weapon",
            IsMelee = true,
            Appearances = ["default", "red"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        var path = Path.Combine(_project.ModDirectory, item.AppFilePath);
        var file = _fixture.Cr2WTools.ReadCr2W(path);
        ((appearanceAppearanceResource)file.RootChunk).Appearances.First(a => a.Chunk!.Name == "red").Chunk!.Name = "default_red";
        Assert.True(_fixture.Cr2WTools.WriteCr2W(file, path));

        item.Appearances.Add("blue");
        _fixture.ItemService.CreateEquipmentItem(item);

        var app = (appearanceAppearanceResource)_fixture.Cr2WTools.ReadCr2W(path).RootChunk;
        Assert.Equal(["default", "default_red", "blue"],
            app.Appearances.Select(handle => handle.Chunk!.Name.GetResolvedText()));
    }

    /// <summary>
    /// The weapon must use its own receiver and magazines instead of the base weapon's
    /// </summary>
    [Fact]
    public void WeaponEquipsGeneratedParts()
    {
        _fixture.ItemService.CreateEquipmentItem(CreateSlaughtomatic());

        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var records = YamlHelper.ReadYamlAsNodes(yamlFile)!.Children;
        var presets = (YamlSequenceNode)((YamlMappingNode)records["Items.tester_test_weapon"]).Children["slotPartListPreset"];

        Assert.Equal(
            [
                "Items.Preset_Base_Slaughtomatic_inline0",
                "Items.Preset_Base_Slaughtomatic_inline2",
                "Items.Preset_Base_Slaughtomatic_inline3"
            ],
            presets.Children.OfType<YamlScalarNode>().Where(node => node.Tag.ToString() == "!remove")
                .Select(node => node.Value));

        var parts = presets.Children.OfType<YamlMappingNode>()
            .ToDictionary(node => node.Children["slot"].ToString(), node => node.Children["itemPartPreset"].ToString());
        Assert.Equal("Items.tester_test_weapon_rcv", parts["AttachmentSlots.Receiver"]);
        Assert.Equal("Items.tester_test_weapon_mag_std", parts["AttachmentSlots.Magazine"]);
        Assert.Equal("Items.tester_test_weapon_mag_stdr", parts["AttachmentSlots.MagazineEmpty"]);
        Assert.All(parts.Values, item => Assert.True(records.ContainsKey(item)));

        var partLists = (YamlSequenceNode)((YamlMappingNode)records["Items.tester_test_weapon"]).Children["slotPartList"];
        Assert.Equal(
            ["Items.Base_Slaughtomatic_inline2", "Items.Base_Slaughtomatic_inline6", "Items.Base_Slaughtomatic_inline8"],
            partLists.Children.OfType<YamlScalarNode>().Where(node => node.Tag.ToString() == "!remove")
                .Select(node => node.Value));
        foreach (var element in partLists.Children.OfType<YamlMappingNode>())
        {
            var allowed = Assert.Single(((YamlSequenceNode)element.Children["itemPartList"]).Children);
            Assert.Equal(parts[element.Children["slot"].ToString()], ((YamlMappingNode)allowed).Children["item"].ToString());
        }

        Assert.Equal(3, partLists.Children.OfType<YamlMappingNode>().Count());
    }

    /// <summary>
    /// A thrown weapon must look like the generated weapon. The game asks the projectile for the appearance
    /// that the weapon's .app file uses, so both files need the same appearance names.
    /// </summary>
    [Theory]
    [InlineData("Items.Preset_Knife_Default", "KnifeAttacks.KnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Knife_Stinger", "KnifeAttacks.KnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Knife_Kurtz_1", "KnifeAttacks.KurtKnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Butchers_Knife_Default", "KnifeAttacks.KnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Chefs_Knife_Default", "KnifeAttacks.ChefKnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Tanto_Saburo", "KnifeAttacks.TantoThrowAttackProjectile")]
    [InlineData("Items.Preset_Neurotoxin_Knife_Default", "KnifeAttacks.NeurotoxinKnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Punk_Knife_Iconic", "KnifeAttacks.PunkKnifeThrowAttackProjectile")]
    [InlineData("Items.Preset_Tomahawk_Default", "AxeAttacks.AxeThrowAttackProjectile")]
    [InlineData("Items.Preset_Fanged_Axe_Neon", "AxeAttacks.FangedAxeThrowAttackProjectile")]
    [InlineData("Items.Preset_VB_Axe", "AxeAttacks.VBAxeThrowAttackProjectile")]
    public void ThrowableWeaponGetsMatchingProjectile(string weaponBase, string baseAttack)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = weaponBase, ItemName = "Test Weapon", IsMelee = true, Appearances = ["default", "red"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        AssertProjectile();

        var entityPath = Path.Combine(_project.ModDirectory, item.ProjectileEntityPath);
        var appPath = Path.Combine(_project.ModDirectory, item.ProjectileAppPath);
        var entityBytes = File.ReadAllBytes(entityPath);
        var appBytes = File.ReadAllBytes(appPath);
        _fixture.ItemService.CreateEquipmentItem(item);
        Assert.Equal(entityBytes, File.ReadAllBytes(entityPath));
        Assert.Equal(appBytes, File.ReadAllBytes(appPath));

        item.Appearances.Add("blue");
        _fixture.ItemService.CreateEquipmentItem(item);
        AssertProjectile();
        Assert.Empty(_prompts);

        void AssertProjectile()
        {
            var weaponApp = Read<appearanceAppearanceResource>(item.AppFilePath);
            var app = Read<appearanceAppearanceResource>(item.ProjectileAppPath);
            var entity = Read<entEntityTemplate>(item.ProjectileEntityPath);

            var names = weaponApp.Appearances.Select(handle => handle.Chunk!.Name.GetResolvedText()).ToList();
            Assert.All(item.Appearances.Skip(1), name => Assert.Contains(name, names));
            Assert.Equal(item.Appearances[0], names[0]);
            Assert.Equal(names, app.Appearances.Select(handle => handle.Chunk!.Name.GetResolvedText()));
            Assert.Equal(names, entity.Appearances.Select(a => a.Name.GetResolvedText()));
            Assert.Equal(names, entity.Appearances.Select(a => a.AppearanceName.GetResolvedText()));
            Assert.All(entity.Appearances,
                a => Assert.Equal(item.ProjectileAppPath, a.AppearanceResource.DepotPath.GetResolvedText()));
            Assert.Contains(entity.DefaultAppearance.GetResolvedText(), names);

            Assert.IsType<MeleeProjectile>(entity.Entity.Chunk);
            Assert.Contains(entity.Components, component => component is gameprojectileComponent);
            Assert.DoesNotContain(entity.Components, component => component is IRedMeshComponent);

            foreach (var (weaponAppearance, appearance) in weaponApp.Appearances.Zip(app.Appearances))
            {
                var weaponMeshes = weaponAppearance.Chunk!.Components.OfType<IRedMeshComponent>()
                    .Select(mesh => (mesh.Mesh.DepotPath.GetResolvedText(), mesh.MeshAppearance.GetResolvedText()))
                    .ToList();
                var meshes = appearance.Chunk!.Components.OfType<IRedMeshComponent>().ToList();
                Assert.NotEmpty(meshes);
                Assert.Equal(weaponAppearance.Chunk.Components.OfType<entSkinnedMeshComponent>().First().Mesh.DepotPath,
                    meshes[0].Mesh.DepotPath);
                foreach (var mesh in meshes)
                {
                    AssertMeshPath(mesh.Mesh.DepotPath.GetResolvedText()!);
                    Assert.Contains((mesh.Mesh.DepotPath.GetResolvedText(), mesh.MeshAppearance.GetResolvedText()),
                        weaponMeshes);
                    Assert.NotNull(mesh.ParentTransform?.Chunk);
                }
            }

            const string projectileName = "tester_test_weapon_projectile";
            var factory = Read<C2dArray>(item.FactoryFilePath);
            var row = Assert.Single(factory.CompiledData, entry => entry[0].GetString() == projectileName);
            Assert.Equal(item.ProjectileEntityPath, row[1].GetString());

            var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
            var records = YamlHelper.ReadYamlAsNodes(yamlFile)!.Children;
            var weapon = Assert.IsType<YamlMappingNode>(records["Items.tester_test_weapon"]);
            Assert.Equal(projectileName, weapon.Children["projectileTemplateName"].ToString());
            Assert.Equal("true", weapon.Children["useProjectileAppearance"].ToString());
            var attack = Assert.Single(Assert.IsType<YamlSequenceNode>(weapon.Children["attacks"]).Children);
            Assert.Equal("!append-once", attack.Tag.ToString());
            Assert.Equal("Attacks.tester_test_weapon_projectile", attack.ToString());
            var attackRecord = Assert.IsType<YamlMappingNode>(records["Attacks.tester_test_weapon_projectile"]);
            Assert.Equal(baseAttack, attackRecord.Children["$base"].ToString());
            Assert.Equal(projectileName, attackRecord.Children["projectileTemplateName"].ToString());
        }

        T Read<T>(string path) where T : RedBaseClass =>
            Assert.IsType<T>(_fixture.Cr2WTools.ReadCr2W(Path.Combine(_project.ModDirectory, path)).RootChunk);
    }

    [Fact]
    public void OtherWeaponsGetNoProjectile()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default", ItemName = "Test Weapon", IsMelee = true
        };
        _fixture.ItemService.CreateEquipmentItem(item);

        Assert.False(File.Exists(Path.Combine(_project.ModDirectory, item.ProjectileEntityPath)));
        Assert.False(File.Exists(Path.Combine(_project.ModDirectory, item.ProjectileAppPath)));
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        Assert.DoesNotContain("rojectile", File.ReadAllText(yamlFile));
    }

    private static readonly string[] s_partSlots =
        ["AttachmentSlots.Receiver", "AttachmentSlots.Magazine", "AttachmentSlots.MagazineEmpty"];

    private static readonly string[] s_partSuffixes = ["_rcv", "_mag_std", "_mag_stdr"];

    private static ArchiveXLWeaponData CreateSlaughtomatic() => new()
    {
        WeaponBase = "Items.Preset_Base_Slaughtomatic",
        ItemName = "Test Weapon",
        Appearances = ["default", "red"]
    };

    [Theory]
    [InlineData("Items.Preset_Katana_Default", "Items.IconicMeleeWeaponModBase", "AttachmentSlots.IconicMeleeWeaponMod1")]
    [InlineData("Items.Preset_Overture_Default", "Items.IconicWeaponModBase", "AttachmentSlots.IconicWeaponModLegendary")]
    [InlineData("Items.Preset_Burya_Default", "Items.IconicWeaponModBase", "AttachmentSlots.IconicWeaponModLegendary")]
    [InlineData("Items.Preset_Burya_Comrade", "Items.IconicWeaponModBase", "AttachmentSlots.IconicWeaponModLegendary")]
    public void CreatesIconicModWithoutSelectedEffect(string weaponBase, string modBase, string slot)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = weaponBase,
            ItemName = "Test Weapon",
            IsMelee = modBase == "Items.IconicMeleeWeaponModBase"
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        _fixture.ItemService.CreateEquipmentItem(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon")]);
        Assert.Equal("Items.tester_test_weapon_blueprint", weapon.Children["blueprint"].ToString());
        var blueprint = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon_blueprint"]);
        Assert.Equal("ItemBlueprint", blueprint.Children["$type"].ToString());
        var root = Assert.IsType<YamlMappingNode>(blueprint.Children["rootElement"]);
        var sourceBlueprint = Assert.IsType<TweakDBID>(TweakDBService.GetFlat((TweakDBID)$"{weaponBase}.blueprint")).GetResolvedText();
        var sourceRoot = Assert.IsType<TweakDBID>(TweakDBService.GetFlat((TweakDBID)$"{sourceBlueprint}.rootElement"));
        var slots = new List<string>();
        CheckElement(sourceRoot, root);
        Assert.Equal(1, slots.Count(s => s == slot));

        void CheckElement(TweakDBID sourceId, YamlMappingNode generated)
        {
            var source = sourceId.GetResolvedText();
            var sourceSlot = Assert.IsType<TweakDBID>(TweakDBService.GetFlat((TweakDBID)$"{source}.slot")).GetResolvedText();
            Assert.Equal(sourceSlot, generated.Children["slot"].ToString());
            slots.Add(sourceSlot!);
            var sourceChildren = Assert.IsType<CArray<TweakDBID>>(TweakDBService.GetFlat((TweakDBID)$"{source}.childElements"));
            var generatedChildren = Assert.IsType<YamlSequenceNode>(generated.Children["childElements"]);
            Assert.True(generatedChildren.Children.Count >= sourceChildren.Count);
            for (var i = 0; i < sourceChildren.Count; i++)
            {
                CheckElement(sourceChildren[i], Assert.IsType<YamlMappingNode>(generatedChildren.Children[i]));
            }
            foreach (var extra in generatedChildren.Children.Skip(sourceChildren.Count))
            {
                var name = extra.ToString();
                slots.Add(Assert.IsType<TweakDBID>(TweakDBService.GetFlat((TweakDBID)$"{name}.slot")).GetResolvedText()!);
            }
            var prereq = Assert.IsType<TweakDBID>(TweakDBService.GetFlat((TweakDBID)$"{source}.prereqID"));
            if (prereq != TweakDBID.Empty)
            {
                Assert.Equal(prereq.GetResolvedText(), generated.Children["prereqID"].ToString());
            }
        }

        var parts = Assert.IsType<YamlSequenceNode>(weapon.Children[new YamlScalarNode("slotPartListPreset")]);
        var iconicPart = Assert.Single(parts.Children.OfType<YamlMappingNode>().Where(n =>
            n.Children.TryGetValue("slot", out var value) && value.ToString() == slot &&
            n.Children.TryGetValue("itemPartPreset", out var part) && part.ToString() == "Items.tester_test_weapon_iconic_mod"));
        Assert.Equal("!append-once", iconicPart.Tag.ToString());
        Assert.Equal("SlotItemPartPreset", iconicPart.Children["$type"].ToString());
        var mod = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_mod")]);
        Assert.Equal(modBase, mod.Children[new YamlScalarNode("$base")].ToString());
        AssertWeaponModifiers(mod);
        var attachments = Assert.IsType<YamlSequenceNode>(mod.Children[new YamlScalarNode("OnAttach")]);
        Assert.Equal("Items.tester_test_weapon_iconic_ability", Assert.Single(attachments.Children).ToString());
        var ability = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_ability")]);
        Assert.Equal("GameplayLogicPackage", ability.Children[new YamlScalarNode("$type")].ToString());
        var ui = Assert.IsType<YamlMappingNode>(ability.Children[new YamlScalarNode("UIData")]);
        Assert.Equal("ability_offensive", ui.Children[new YamlScalarNode("iconPath")].ToString());
        Assert.Equal("LocKey#tester_test_weapon_description", ui.Children[new YamlScalarNode("localizedDescription")].ToString());
    }

    [Theory]
    [InlineData("IconicMeleeWeaponModBase", 0)]
    [InlineData("IconicPunkKnifeWeaponMod", 1)]
    [InlineData("BrickSataraWeaponMod", 2)]
    public void ClonesDescriptionAbilityAndPreservesOtherAttachments(string mod, int variant)
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            ItemName = "Test Weapon",
            WeaponDescription = "Custom description",
            IconicMod = mod
        };
        _fixture.ItemService.CreateEquipmentItem(item);
        _fixture.ItemService.CreateEquipmentItem(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var modRecord = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_mod")]);
        var attachments = Assert.IsType<YamlSequenceNode>(modRecord.Children[new YamlScalarNode("OnAttach")]);
        Assert.Contains(attachments.Children, n => n.ToString() == "Items.tester_test_weapon_iconic_ability");
        if (variant == 1)
        {
            Assert.Contains(attachments.Children, n => n.ToString() == "Items.IconicPunkKnifeWeaponMod_inline0");
            Assert.Equal(2, attachments.Children.Count);
        }
        else
        {
            Assert.Single(attachments.Children);
        }
        var ability = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_ability")]);
        Assert.False(yaml.Children.ContainsKey("Items.tester_test_weapon_iconic_ui"));
        var ui = Assert.IsType<YamlMappingNode>(ability.Children[new YamlScalarNode("UIData")]);
        Assert.False(ui.Children.ContainsKey("$base"));
        Assert.False(ui.Children.ContainsKey("$type"));
        if (variant == 0)
        {
            Assert.Equal("GameplayLogicPackage", ability.Children[new YamlScalarNode("$type")].ToString());
        }
        Assert.Equal("LocKey#tester_test_weapon_description", ui.Children[new YamlScalarNode("localizedDescription")].ToString());
    }

    [Theory]
    [InlineData(@"base\weapons\firearms\rifle\meshes\part.mesh")]
    [InlineData(@"ep1\weapons\firearms\rifle\meshes\part.mesh")]
    public void ResourcePathsFlattenAndRejectCollisions(string source)
    {
        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        const string directory = @"tester\weapons\test_weapon";
        const string expected = @"tester\weapons\test_weapon\meshes\part.mesh";
        Assert.Equal(expected, ArchiveXlItemService.GetWeaponResourceTarget(directory, source, "meshes", sources));
        Assert.Equal(expected, ArchiveXlItemService.GetWeaponResourceTarget(directory, source, "meshes", sources));
        Assert.Throws<InvalidOperationException>(() => ArchiveXlItemService.GetWeaponResourceTarget(
            directory, @"base\another\part.mesh", "meshes", sources));
    }

    /// <summary>
    /// Every mesh has one appearance for each variant, in the same order. The first variant is the weapon itself.
    /// They look like the appearance that the base weapon uses.
    /// </summary>
    [Theory]
    [InlineData("Items.Preset_Katana_Cocktail", "default")]
    [InlineData("Items.Preset_Katana_Cocktail", "white")]
    [InlineData("Items.Preset_Overture_Default", "default")]
    [InlineData("Items.Preset_Overture_Default", "white")]
    [InlineData("Items.Preset_Knife_Stinger", "white")]
    // Several base game appearances match
    [InlineData("Items.Preset_Katana_Default", "white")]
    // No base game appearance matches
    [InlineData("Items.Preset_MA70_Pimp", "white")]
    public void MeshesHaveOneAppearancePerVariant(string weaponBase, string first)
    {
        var weapon = CreateWeapon(first, "red");
        _fixture.ItemService.CreateEquipmentItem(weapon);
        AssertMeshAppearances("red");
        AssertDefaultLook(weapon.AppearanceSource, weapon.AppFilePath);
        Assert.All(weapon.Parts, part => AssertDefaultLook(part.AppearanceSource, part.AppearancePath));

        // Adding a variant later also changes the existing meshes
        _fixture.ItemService.CreateEquipmentItem(CreateWeapon(first, "red", "blue"));
        AssertMeshAppearances("red", "blue");

        // The first variant has no item of its own
        var yaml = YamlHelper.ReadYamlAsNodes(Assert.Single(
            Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories)))!;
        Assert.DoesNotContain($"Items.tester_test_weapon_{first}", yaml.Children.Keys.Select(key => key.ToString()));
        Assert.Equal($"test_weapon_{first}",
            YamlHelper.FindNestedMapping(yaml, "Items.tester_test_weapon", "icon")!.Children["atlasPartName"].ToString());
        var inkatlas = (inkTextureAtlas)_fixture.Cr2WTools
            .ReadCr2W(Path.Combine(_project.ModDirectory, weapon.InkatlasPath)).RootChunk;
        Assert.Equal([$"test_weapon_{first}", "test_weapon_red"],
            inkatlas.Slots[0].Parts.Select(part => part.PartName.GetResolvedText()!).OrderByDescending(name => name.EndsWith(first)));
        return;

        ArchiveXLWeaponData CreateWeapon(params string[] appearances) => new()
        {
            ItemName = "Test Weapon",
            WeaponBase = weaponBase,
            IsMelee = !weaponBase.Contains("Overture") && !weaponBase.Contains("MA70"),
            Appearances = [.. appearances]
        };

        // Compares the materials with those of the base game's meshes
        void AssertDefaultLook(string sourcePath, string appPath)
        {
            var source = (appearanceAppearanceResource)_fixture.ArchiveManager.GetCR2WFile(sourcePath)!.RootChunk;
            var app = (appearanceAppearanceResource)_fixture.Cr2WTools
                .ReadCr2W(Path.Combine(_project.ModDirectory, appPath)).RootChunk;
            foreach (var appearance in app.Appearances.Select(a => a.Chunk!)
                         .Where(a => a.Name != "red"))
            {
                var original = source.Appearances.Select(a => a.Chunk!).First(a =>
                    a.VisualTags.Tags.Append("Default").ToHashSet().SetEquals(appearance.VisualTags.Tags));
                foreach (var (oldMesh, newMesh) in (original.Components ?? []).OfType<IRedMeshComponent>()
                             .Zip((appearance.Components ?? []).OfType<IRedMeshComponent>())
                             .Where(pair => pair.First.Mesh.DepotPath != ResourcePath.Empty))
                {
                    var gameMesh = (CMesh)_fixture.ArchiveManager
                        .GetCR2WFile(oldMesh.Mesh.DepotPath.GetResolvedText()!)!.RootChunk;
                    var expected = gameMesh.Appearances.FirstOrDefault(a => a.Chunk!.Name == oldMesh.MeshAppearance) ??
                                   gameMesh.Appearances.First(a => a.Chunk!.Name == "default");
                    var mesh = (CMesh)_fixture.Cr2WTools.ReadCr2W(Path.Combine(_project.ModDirectory,
                        newMesh.Mesh.DepotPath.GetResolvedText()!)).RootChunk;
                    Assert.Equal(expected.Chunk!.ChunkMaterials, mesh.Appearances[0].Chunk!.ChunkMaterials);
                }
            }
        }

        void AssertMeshAppearances(params string[] variants)
        {
            var used = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories))
            {
                var app = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(path).RootChunk);
                Assert.Equal([first, .. variants], app.Appearances.Select(a => a.Chunk!.Name.GetResolvedText()!));
                if (!path.EndsWith("projectile.app"))
                {
                    var tagged = Assert.Single(app.Appearances, a => a.Chunk!.VisualTags.Tags.Contains("Default"));
                    Assert.Equal(first, tagged.Chunk!.Name.GetResolvedText());
                }

                foreach (var appearance in app.Appearances.Select(a => a.Chunk!))
                {
                    var variant = variants.FirstOrDefault(v => appearance.Name == v);
                    foreach (var component in (appearance.Components ?? []).OfType<IRedMeshComponent>()
                                 .Where(c => c.Mesh.DepotPath != ResourcePath.Empty))
                    {
                        var name = component.MeshAppearance.GetResolvedText()!;
                        Assert.Equal(variant ?? first, name);

                        var meshPath = component.Mesh.DepotPath.GetResolvedText()!;
                        used.TryAdd(meshPath, []);
                        used[meshPath].Add(name);
                    }
                }
            }

            Assert.NotEmpty(used);
            Assert.All(used, pair =>
            {
                var mesh = Assert.IsType<CMesh>(
                    _fixture.Cr2WTools.ReadCr2W(Path.Combine(_project.ModDirectory, pair.Key)).RootChunk);
                var names = mesh.Appearances.Select(a => a.Chunk!.Name.GetResolvedText()!).ToList();
                Assert.Equal([first, .. variants], names);
                Assert.All(mesh.Appearances.Skip(1),
                    a => Assert.Equal(mesh.Appearances[0].Chunk!.ChunkMaterials, a.Chunk!.ChunkMaterials));
            });
        }
    }

    private void AssertMeshPath(string meshPath)
    {
        Assert.Equal(@"tester\weapons\test_weapon\meshes", Path.GetDirectoryName(meshPath));
        Assert.True(File.Exists(Path.Combine(_project.ModDirectory, meshPath)));
    }

    private static void AssertWeaponModifiers(YamlMappingNode mod)
    {
        var expected = new Dictionary<string, string>
        {
            ["BaseStats.DPS"] = "Multiplier",
            ["BaseStats.CritChance"] = "Multiplier",
            ["BaseStats.PhysicalDamage"] = "Multiplier",
            ["BaseStats.Accuracy"] = "Multiplier",
            ["BaseStats.ThermalDamage"] = "Additive",
            ["BaseStats.BurningApplicationRate"] = "Additive"
        };
        var modifiers = Assert.IsType<YamlSequenceNode>(mod.Children[new YamlScalarNode("statModifiers")]);
        Assert.Equal(expected.Count, modifiers.Children.Count);
        foreach (var (stat, modifierType) in expected)
        {
            var modifier = Assert.Single(modifiers.Children.OfType<YamlMappingNode>()
                .Where(m => m.Children["statType"].ToString() == stat));
            Assert.Equal("!append", modifier.Tag.ToString());
            Assert.Equal("ConstantStatModifier", modifier.Children["$type"].ToString());
            Assert.Equal(modifierType, modifier.Children["modifierType"].ToString());
            Assert.Equal("1.0", modifier.Children["value"].ToString());
        }
    }

    public void Dispose()
    {
        Interactions.ShowConfirmation = _showConfirmation;
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }
}
