using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using WolvenKit.App.Helpers;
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

    public ArchiveXlWeaponServiceIntegrationTests(ArchiveXlItemTestFixture fixture)
    {
        _fixture = fixture;
        _project = fixture.CreateTempProject(out _root);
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
            WeaponName = "Test Weapon",
            IsMelee = melee,
            Appearances = ["default", "red", "blue"]
        };
        _fixture.ItemService.CreateWeapon(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var initialYaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var red = Assert.IsType<YamlMappingNode>(initialYaml.Children["Items.tester_test_weapon_red"]);
        red.Children["customValue"] = new YamlScalarNode("Keep my changes");
        YamlHelper.WriteYaml(yamlFile, initialYaml);
        item.Appearances.Add("green");
        _fixture.ItemService.CreateWeapon(item);
        _fixture.ItemService.CreateWeapon(item);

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
            var sourceName = source.Chunk!.Name.GetResolvedText()!;
            foreach (var name in new[] { "red", "blue", "green" })
            {
                var variant = Assert.Single(app.Appearances.Where(handle => handle.Chunk!.Name.GetResolvedText() == $"{sourceName}_{name}")).Chunk!;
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
            WeaponName = "Test Weapon",
            IsMelee = true,
            Appearances = ["default", appearance]
        };
        Assert.Throws<InvalidOperationException>(() => _fixture.ItemService.CreateWeapon(item));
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
        _fixture.ItemService.CreateWeapon(model.CollectItemInfo());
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
        }
        _fixture.ItemService.CreateWeapon(model.CollectItemInfo());
        _fixture.ItemService.CreateWeapon(model.CollectItemInfo());

        var appPath = Assert.Single(Directory.GetFiles(_project.ModDirectory, "weapon.app", SearchOption.AllDirectories));
        var app = Assert.IsType<appearanceAppearanceResource>(_fixture.Cr2WTools.ReadCr2W(appPath).RootChunk);
        if (type == "ItemType.Wea_Katana")
        {
            Assert.Equal(3, app.Appearances.Count);
            Assert.All(app.Appearances, handle => Assert.Contains(handle.Chunk!.VisualTags.Tags,
                tag => tag.GetResolvedText() == "Default"));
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
        Assert.Equal(type == "ItemType.Wea_Revolver" ? "custom_icon" : "ability_offensive",
            ui.Children[new YamlScalarNode("iconPath")].ToString());
        if (type == "ItemType.Wea_Revolver")
        {
            Assert.Equal("User UI settings", ui.Children[new YamlScalarNode("customValue")].ToString());
        }
        Assert.Equal("LocKey#tester_test_weapon_description", ui.Children[new YamlScalarNode("localizedDescription")].ToString());
        var vanillaEntries = Assert.IsType<CArray<TweakDBID>>(
            TweakDBService.GetFlat((TweakDBID)$"{baseRecord}.slotPartListPreset"));
        var removedEntries = vanillaEntries.Where(entry =>
            TweakDBService.GetFlat((TweakDBID)$"{entry.GetResolvedText()}.slot") is TweakDBID entrySlot &&
            entrySlot.GetResolvedText() == slot).Select(entry => entry.GetResolvedText()).ToList();
        Assert.Equal(removedEntries.Count + 1, parts.Children.Count);
        Assert.All(removedEntries, name => Assert.Contains(parts.Children.OfType<YamlScalarNode>(),
            node => node.Value == name && node.Tag.ToString() == "!remove"));
        if (type == "ItemType.Wea_Revolver")
        {
            Assert.Equal("Don't change: this", record.Children[new YamlScalarNode("customValue")].ToString());
            Assert.Equal("User mod settings", iconicMod.Children[new YamlScalarNode("customValue")].ToString());
            var customList = Assert.IsType<YamlSequenceNode>(record.Children[new YamlScalarNode("customList")]);
            var customEntry = Assert.IsType<YamlMappingNode>(Assert.Single(customList.Children));
            Assert.Equal("!append", customEntry.Tag.ToString());
            Assert.Equal("Don't change: this either", customEntry.Children[new YamlScalarNode("name")].ToString());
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
            WeaponName = "Test Weapon",
            WeaponDescription = "Custom description",
            IsMelee = true
        };
        _fixture.ItemService.CreateWeapon(item);
        _fixture.ItemService.CreateWeapon(item);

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
            WeaponName = "Test Weapon"
        };
        _fixture.ItemService.CreateWeapon(item);
        _fixture.ItemService.CreateWeapon(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        var parts = Assert.IsType<YamlSequenceNode>(weapon.Children["slotPartListPreset"]);
        var removal = Assert.Single(parts.Children.OfType<YamlScalarNode>());
        Assert.Equal("!remove", removal.Tag.ToString());
        Assert.Equal("Items.Preset_Burya_Comrade_inline8", removal.Value);
        var mod = Assert.Single(parts.Children.OfType<YamlMappingNode>());
        Assert.Equal("!append-once", mod.Tag.ToString());
        Assert.Equal("AttachmentSlots.IconicWeaponModLegendary", mod.Children["slot"].ToString());
        Assert.Equal("Items.tester_test_weapon_iconic_mod", mod.Children["itemPartPreset"].ToString());
    }

    [Fact]
    public void Ep1WeaponMeshesUseFlatCustomPaths()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Osprey_Default",
            WeaponName = "Test Weapon"
        };
        _fixture.ItemService.CreateWeapon(item);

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
        var item = new ArchiveXLWeaponData { WeaponBase = weaponBase, WeaponName = "Test Weapon", IsMelee = isMelee };
        _fixture.ItemService.CreateWeapon(item);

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
        var item = new ArchiveXLWeaponData { WeaponBase = "Items.Preset_Overture_Default", WeaponName = "Test Weapon" };
        _fixture.ItemService.CreateWeapon(item);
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
        }
        YamlHelper.RemoveInExistingFileAndAppend(yamlFile, "Items.tester_test_weapon",
            new YamlMappingNode { { "Items.tester_test_weapon", weapon } }, preserveQuotes: true);

        // Use a valid existing mod base so this test isolates root entity regeneration.
        var mod = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon_iconic_mod"]);
        mod.Children[new YamlScalarNode("$base")] = new YamlScalarNode("Items.IconicWeaponModBase");
        YamlHelper.RemoveInExistingFileAndAppend(yamlFile, "Items.tester_test_weapon_iconic_mod",
            new YamlMappingNode { { "Items.tester_test_weapon_iconic_mod", mod } }, preserveQuotes: true);

        _fixture.ItemService.CreateWeapon(item);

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

    [Fact]
    public void ConflictingIconicModCloneIsNotOverwritten()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            WeaponName = "Test Weapon",
            IsMelee = true,
            IconicMod = "E3KatanaWeaponMod"
        };
        _fixture.ItemService.CreateWeapon(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = File.ReadAllText(yamlFile).Replace("$base: Items.IconicMeleeWeaponModBase", "$base: Items.DoomDoomWeaponMod");
        File.WriteAllText(yamlFile, yaml);
        var error = Assert.Throws<InvalidOperationException>(() => _fixture.ItemService.CreateWeapon(item));
        Assert.Contains("Items.tester_test_weapon_iconic_mod", error.Message);
        Assert.Equal(yaml, File.ReadAllText(yamlFile));
    }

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
            WeaponName = "Test Weapon",
            IsMelee = modBase == "Items.IconicMeleeWeaponModBase"
        };
        _fixture.ItemService.CreateWeapon(item);
        _fixture.ItemService.CreateWeapon(item);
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

    [Fact]
    public void RegenerationAddsBlueprintAndPreservesEdits()
    {
        var item = new ArchiveXLWeaponData { WeaponBase = "Items.Preset_Burya_Default", WeaponName = "Test Weapon" };
        _fixture.ItemService.CreateWeapon(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        weapon.Children.Remove(new YamlScalarNode("blueprint"));
        YamlHelper.RemoveInExistingFileAndAppend(path, "Items.tester_test_weapon",
            new YamlMappingNode { { "Items.tester_test_weapon", weapon } }, preserveQuotes: true);
        var blueprint = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon_blueprint"]);
        var root = Assert.IsType<YamlMappingNode>(blueprint.Children["rootElement"]);
        root.Children["prereqID"] = new YamlScalarNode("Items.CustomPrerequisite");
        YamlHelper.RemoveInExistingFileAndAppend(path, "Items.tester_test_weapon_blueprint",
            new YamlMappingNode { { "Items.tester_test_weapon_blueprint", blueprint } }, preserveQuotes: true);

        _fixture.ItemService.CreateWeapon(item);

        yaml = YamlHelper.ReadYamlAsNodes(path)!;
        weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        Assert.Equal("Items.tester_test_weapon_blueprint", weapon.Children["blueprint"].ToString());
        blueprint = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon_blueprint"]);
        root = Assert.IsType<YamlMappingNode>(blueprint.Children["rootElement"]);
        Assert.Equal("Items.CustomPrerequisite", root.Children["prereqID"].ToString());
    }

    [Fact]
    public void RegenerationRejectsCustomBlueprintReference()
    {
        var item = new ArchiveXLWeaponData { WeaponBase = "Items.Preset_Burya_Default", WeaponName = "Test Weapon" };
        _fixture.ItemService.CreateWeapon(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var weapon = Assert.IsType<YamlMappingNode>(yaml.Children["Items.tester_test_weapon"]);
        weapon.Children["blueprint"] = new YamlScalarNode("Items.CustomBlueprint");
        YamlHelper.RemoveInExistingFileAndAppend(path, "Items.tester_test_weapon",
            new YamlMappingNode { { "Items.tester_test_weapon", weapon } }, preserveQuotes: true);
        var before = File.ReadAllText(path);

        Assert.Contains("blueprint", Assert.Throws<InvalidOperationException>(() => _fixture.ItemService.CreateWeapon(item)).Message);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void RegenerationPreservesEditedStatModifiers()
    {
        var item = new ArchiveXLWeaponData { WeaponBase = "Items.Preset_Katana_Default", WeaponName = "Test Weapon" };
        _fixture.ItemService.CreateWeapon(item);
        var path = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(path)!;
        var mod = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_mod")]);
        var modifiers = Assert.IsType<YamlSequenceNode>(mod.Children[new YamlScalarNode("statModifiers")]);
        var dps = Assert.IsType<YamlMappingNode>(modifiers.Children[0]);
        dps.Children[new YamlScalarNode("value")] = new YamlScalarNode("2.5");
        YamlHelper.RemoveInExistingFileAndAppend(path, "Items.tester_test_weapon_iconic_mod",
            new YamlMappingNode { { "Items.tester_test_weapon_iconic_mod", mod } }, preserveQuotes: true);
        _fixture.ItemService.CreateWeapon(item);
        yaml = YamlHelper.ReadYamlAsNodes(path)!;
        mod = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_mod")]);
        modifiers = Assert.IsType<YamlSequenceNode>(mod.Children[new YamlScalarNode("statModifiers")]);
        Assert.Equal(6, modifiers.Children.Count);
        dps = Assert.Single(modifiers.Children.OfType<YamlMappingNode>()
            .Where(m => m.Children["statType"].ToString() == "BaseStats.DPS"));
        Assert.Equal("2.5", dps.Children["value"].ToString());
        Assert.Equal("!append", dps.Tag.ToString());
    }

    [Fact]
    public void RegenerationPreservesInlineUiDataAndRejectsCustomUiReference()
    {
        var item = new ArchiveXLWeaponData
        {
            WeaponBase = "Items.Preset_Katana_Default",
            WeaponName = "Test Weapon",
            IconicMod = "E3KatanaWeaponMod"
        };
        _fixture.ItemService.CreateWeapon(item);
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        var ability = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_ability")]);
        var ui = Assert.IsType<YamlMappingNode>(ability.Children[new YamlScalarNode("UIData")]);
        ui.Children[new YamlScalarNode("iconPath")] = new YamlScalarNode("custom_icon");
        YamlHelper.WriteYaml(yamlFile, yaml);

        _fixture.ItemService.CreateWeapon(item);
        yaml = YamlHelper.ReadYamlAsNodes(yamlFile)!;
        ability = Assert.IsType<YamlMappingNode>(yaml.Children[new YamlScalarNode("Items.tester_test_weapon_iconic_ability")]);
        ui = Assert.IsType<YamlMappingNode>(ability.Children[new YamlScalarNode("UIData")]);
        Assert.Equal("custom_icon", ui.Children[new YamlScalarNode("iconPath")].ToString());

        ability.Children[new YamlScalarNode("UIData")] = new YamlScalarNode("Items.some_custom_ui");
        YamlHelper.WriteYaml(yamlFile, yaml);
        var before = File.ReadAllText(yamlFile);
        var error = Assert.Throws<InvalidOperationException>(() => _fixture.ItemService.CreateWeapon(item));
        Assert.Contains(".UIData has a custom value", error.Message);
        Assert.Equal(before, File.ReadAllText(yamlFile));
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
            WeaponName = "Test Weapon",
            WeaponDescription = "Custom description",
            IconicMod = mod
        };
        _fixture.ItemService.CreateWeapon(item);
        _fixture.ItemService.CreateWeapon(item);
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
        if (variant == 1)
        {
            var values = Assert.IsType<YamlSequenceNode>(ui.Children[new YamlScalarNode("intValues")]);
            Assert.Equal("200", Assert.Single(values.Children).ToString());
            Assert.Equal("ability_offensive", ui.Children[new YamlScalarNode("iconPath")].ToString());
        }
        if (variant == 2)
        {
            var values = Assert.IsType<YamlSequenceNode>(ui.Children[new YamlScalarNode("floatValues")]);
            Assert.Equal("66", Assert.Single(values.Children).ToString());
        }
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
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }
}
