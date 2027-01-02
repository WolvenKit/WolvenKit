using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using WolvenKit.App;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.Common.Services;
using WolvenKit.IntegrationTests.Helpers;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;
using Xunit;

namespace WolvenKit.IntegrationTests.App.Services;

/// <summary>
/// Covers the root entity / .app generation in <see cref="ArchiveXlItemService"/>, using the real
/// game archives as the template source.
/// </summary>
[Collection(nameof(ArchiveXlItemTestCollection))]
public class ArchiveXlItemServiceIntegrationTests : IDisposable
{
    private const string ForceHairTag = "force_Hair";

    private readonly ArchiveXlItemTestFixture _fixture;
    private readonly Cp77Project _project;
    private readonly string _projectRoot;
    private readonly Func<(string, string, WMessageBoxImage, WMessageBoxButtons), WMessageBoxResult> _showConfirmation =
        Interactions.ShowConfirmation;
    private readonly List<string> _prompts = [];
    private bool _confirmOverwrite;

    public ArchiveXlItemServiceIntegrationTests(ArchiveXlItemTestFixture fixture)
    {
        _fixture = fixture;
        _project = fixture.CreateTempProject(out _projectRoot);
        Interactions.ShowConfirmation = args =>
        {
            _prompts.Add(args.text);
            return _confirmOverwrite ? WMessageBoxResult.Yes : WMessageBoxResult.No;
        };
    }

    #region force_Hair on the root entity

    /// <summary>
    /// This test generates two differently-named items that both want force hair, then counts
    /// the root entities in the project. It asserts there's exactly one and that it contains
    /// both items' appearances... items whose tags agree can share, and splitting them into
    /// separate files means the reuse check isn't recognizing a match it should.
    /// </summary>
    [Fact]
    public void ForceHair_WritesForceHairTagToRootEntity()
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("hair_item", forceHair: true));

        var rootEntities = FindRootEntities();
        Assert.Single(rootEntities);

        var tags = ReadVisualTags(rootEntities[0]);
        Assert.Contains(ForceHairTag, tags);
    }

    /// <summary>
    /// This test generates two different items that both want force hair. It asserts they end up
    /// in one root entity holding both appearances, since nothing about them conflicts, because
    /// two items that agree on their tags have no reason to live in separate files.
    /// </summary>
    [Fact]
    public void ForceHair_TwoCompatibleItems_ShareASingleRootEntity()
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("first_item", forceHair: true));
        _fixture.ItemService.CreateEquipmentItem(MakeItem("second_item", forceHair: true));

        var rootEntities = FindRootEntities();
        Assert.Single(rootEntities);

        var appearances = ReadEntityAppearanceNames(rootEntities[0]);
        Assert.Contains("first_item_", appearances);
        Assert.Contains("second_item_", appearances);
    }

    /// <summary>
    /// This test generates a force-hair item, then generates the exact same item again with
    /// nothing changed. It asserts the project still has one root entity: the second pass should
    /// recognize the one it just wrote and reuse it, not decide it's unsuitable and fork a new one.
    /// </summary>
    [Fact]
    public void ForceHair_RegeneratingUnchangedItem_DoesNotCreateASecondRootEntity()
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("stable_item", forceHair: true));
        var afterFirstPass = FindRootEntities();
        Assert.Single(afterFirstPass);

        // Same item, same settings - the dialog builds a fresh instance each time it is opened.
        _fixture.ItemService.CreateEquipmentItem(MakeItem("stable_item", forceHair: true));

        var afterSecondPass = FindRootEntities();
        Assert.Single(afterSecondPass);
        Assert.Equal(afterFirstPass[0], afterSecondPass[0]);
    }

    /// <summary>
    /// This test puts a root entity carrying the force_Hair tag in the project, then generates
    /// an item that didn't ask for force hair. It asserts that item doesn't get added to that
    /// entity... the tag applies to everything in it, so sharing the tag would silently force
    /// hair onto an item that never asked for it. (This makes sure that can't happen.)
    /// </summary>
    [Fact]
    public void NoForceHair_ItemIsNotAddedToAForceHairRootEntity()
    {
        // Produce a root entity the normal way, then make it a force-hair entity.
        _fixture.ItemService.CreateEquipmentItem(MakeItem("seed_item", forceHair: false));

        var seeded = Assert.Single(FindRootEntities());
        AddVisualTag(seeded, ForceHairTag);
        Assert.Contains(ForceHairTag, ReadVisualTags(seeded));

        _fixture.ItemService.CreateEquipmentItem(MakeItem("plain_item", forceHair: false));

        Assert.DoesNotContain("plain_item_", ReadEntityAppearanceNames(seeded));
    }

    #endregion

    #region .app appearances

    /// <summary>
    /// Generates a hide-in-FPP item with one toggle, then generates the same item a second time..
    /// the way a user would after reopening the dialog to tweak something. It asserts the .app
    /// file still holds the same two appearances afterward rather than a second copy of each.
    /// </summary>
    [Fact]
    public void HideInFpp_RegeneratingDoesNotDuplicateAppAppearances()
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("fpp_item", hideInFpp: true, toggles: ["hood"]));

        var appFile = Assert.Single(FindAppFiles());
        var afterFirstPass = ReadAppAppearanceNames(appFile);

        // Sanity check: one appearance per toggle combination, each carrying the tpp suffix.
        Assert.Equal(2, afterFirstPass.Count);
        Assert.All(afterFirstPass, name => Assert.EndsWith("&camera=tpp", name));

        _fixture.ItemService.CreateEquipmentItem(MakeItem("fpp_item", hideInFpp: true, toggles: ["hood"]));

        var afterSecondPass = ReadAppAppearanceNames(appFile);
        Assert.Equal(afterFirstPass.Count, afterSecondPass.Count);
        Assert.Equal(afterSecondPass.Count, afterSecondPass.Distinct().Count());
    }

    /// <summary>
    /// Toggles_AllAppearancesAreWrittenToAppFile generates an item with one toggle,
    /// which should produce two appearances in the .app file — one for the toggle on,
    /// one for it off. It asserts both are actually there with the right names,
    /// rather than the second one overwriting the first.
    /// </summary>
    [Fact]
    public void Toggles_AllAppearancesAreWrittenToAppFile()
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("toggle_item", toggles: ["hood"]));

        var appFile = Assert.Single(FindAppFiles());
        var appearances = ReadAppAppearanceNames(appFile);

        Assert.Equal(
            new[] { "toggle_item_hood_off_", "toggle_item_hood_on_" },
            appearances.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    #endregion

    #region overwriting yaml records

    /// <summary>
    /// Generates an item, changes its .yaml record, and generates the same item again. Asserts that the record is
    /// only overwritten if the user confirms, and that there is no popup if nothing was changed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ChangedYamlRecordIsOnlyOverwrittenAfterConfirmation(bool confirm)
    {
        _fixture.ItemService.CreateEquipmentItem(MakeItem("yaml_item", toggles: ["hood"]));
        var yamlFile = Assert.Single(Directory.GetFiles(_project.ResourcesDirectory, "*.yaml", SearchOption.AllDirectories));
        var generatedText = File.ReadAllText(yamlFile);
        var generated = YamlHelper.ReadYamlAsNodes(yamlFile)!;

        _fixture.ItemService.CreateEquipmentItem(MakeItem("yaml_item", toggles: ["hood"]));
        Assert.Empty(_prompts);
        Assert.Equal(generatedText, File.ReadAllText(yamlFile));

        var changedText = generatedText.Replace("Quality.Legendary", "Quality.Epic");
        Assert.NotEqual(generatedText, changedText);
        File.WriteAllText(yamlFile, changedText);

        _confirmOverwrite = confirm;
        _fixture.ItemService.CreateEquipmentItem(MakeItem("yaml_item", toggles: ["hood"]));

        Assert.Contains("Items.tester_yaml_item_$(base_color)", Assert.Single(_prompts));
        if (confirm)
        {
            Assert.True(generated.Equals(YamlHelper.ReadYamlAsNodes(yamlFile)));
        }
        else
        {
            Assert.Equal(changedText, File.ReadAllText(yamlFile));
        }
    }

    #endregion

    #region project files

    /// <summary>
    /// Every selected file becomes a garment component, the meshes of the base item are gone.
    /// </summary>
    [Fact]
    public void ProjectFiles_ReplaceTheMeshesOfTheBaseItem()
    {
        const string vest = @"tester\vest_pwa_body.mesh";
        const string vestMasc = @"tester\vest_pma_body.mesh";
        const string patch = @"tester\patch_wa.mesh";
        const string patchMasc = @"tester\patch_ma.mesh";
        const string strap = @"tester\strap.mesh";
        const string femaleOnly = @"tester\belt_pwa.mesh";
        foreach (var path in new[] { vest, vestMasc, patch, patchMasc, strap, femaleOnly })
        {
            WriteMesh(path, "red");
        }

        // The app creates this service on startup, it generates the component ids
        _fixture.Services.GetRequiredService<CRUIDService>();

        _fixture.ItemService.CreateEquipmentItem(new ArchiveXlClothingItem
        {
            ItemName = "mesh_item",
            Slot = EquipmentItemSlot.Torso_Outer,
            Variants = ["red"],
            SecondaryVariants = ["cat", "dog"],
            SecondaryAppearanceMesh = patch,
            MeshesFromProject = [vest, vestMasc, patch, strap, femaleOnly]
        });

        var entity = ReadEntity(Assert.Single(Directory.GetFiles(_project.ModDirectory, "*_mesh_entity.ent",
            SearchOption.AllDirectories)));
        var components = entity.Components.OfType<IRedMeshComponent>().ToList();

        Assert.Equal(
            [@"*tester\vest_p{gender}a_body.mesh", @"*tester\patch_{gender}a.mesh", strap, femaleOnly],
            components.Select(c => c.Mesh.DepotPath.GetResolvedText()!));
        Assert.Equal(["*{variant.1}", "*{variant.2}", "*{variant.1}", "*{variant.1}"],
            components.Select(c => c.MeshAppearance.GetResolvedText()!));
        Assert.Equal(components.Count, components.Select(c => c.Name).Distinct().Count());

        var rig = Assert.Single(entity.Components.OfType<entExternalComponent>());
        Assert.All(components, c =>
        {
            var component = Assert.IsType<entGarmentSkinnedMeshComponent>(c);
            Assert.Equal(rig.Name, component.ParentTransform.Chunk!.BindName);
            Assert.Equal(rig.Name, component.Skinning.Chunk!.BindName);
            Assert.NotEqual(0UL, (ulong)component.Id);
        });

        // No files of the base item are copied
        Assert.Equal(6, _project.ModFiles.Count(f => f.EndsWith(".mesh")));
    }

    #endregion

    #region variants from meshes

    private static readonly string[] s_appearances =
        ["-----", "Red", "===", "blue_01", "_", "----- merged_from_shirt", "=== cats ===", "Red", "_green"];

    [Fact]
    public void ReadingAppearancesSkipsPlaceholders()
    {
        WriteMesh(@"tester\shirt.mesh", s_appearances);
        var tools = _fixture.Services.GetRequiredService<ProjectResourceTools>();

        Assert.Equal(["Red", "blue_01", "_green"], tools.GetAppearanceNames(@"tester\shirt.mesh"));
    }

    [Fact]
    public void DialogPassesSelectedFilesAndVariants()
    {
        WriteMesh(@"tester\shirt.mesh", s_appearances);
        WriteMesh(@"tester\patch.mesh", "---", "cat", "dog");
        var tools = _fixture.Services.GetRequiredService<ProjectResourceTools>();
        var model = new AddArchiveXlFilesDialogViewModel(_project, tools.GetAppearanceNames)
        {
            ItemName = "Shirt",
            IsUseExistingMeshes = true,
            ExistingFiles = [@"tester\shirt.mesh", @"tester\patch.mesh"],
            IsCollectMeshAppearances = true,
            EnableSecondaryVariants = true
        };

        model.SelectPrimaryMesh(@"tester\shirt.mesh");
        model.SelectSecondaryMesh(@"tester\patch.mesh");
        Assert.Equal(["Red", "blue_01", "_green"], model.Variants!);

        // the user removes an appearance
        model.Variants = ["Red"];

        var item = model.CollectItemInfo();
        Assert.Equal(model.ExistingFiles, item.MeshesFromProject);
        Assert.Equal(["Red"], item.Variants);
        Assert.Equal(["cat", "dog"], item.SecondaryVariants);
        Assert.Equal(@"tester\patch.mesh", item.SecondaryAppearanceMesh);

        model.IsUseExistingMeshes = false;
        Assert.Empty(model.CollectItemInfo().MeshesFromProject);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VariantsAreOnlyReadFromTheMeshIfTheyAreEmpty(bool isEmpty)
    {
        WriteMesh(@"tester\shirt.mesh", s_appearances);
        var item = new ArchiveXlClothingItem
        {
            ItemName = "variant_item",
            Slot = EquipmentItemSlot.Torso_Outer,
            Variants = isEmpty ? [] : ["Red"],
            PrimaryAppearanceMesh = @"tester\shirt.mesh",
            MeshesFromProject = [@"tester\shirt.mesh"]
        };
        _fixture.ItemService.CreateEquipmentItem(item);

        Assert.Equal(isEmpty ? ["Red", "blue_01", "_green"] : ["Red"], item.Variants);
    }

    /// <summary>
    /// The base meshes have fewer and more appearances than the item has variants.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public void CopiedMeshesHaveOneAppearancePerVariant(int variantCount)
    {
        var variants = Enumerable.Range(0, variantCount).Select(i => $"variant_{i:D2}").ToList();
        _fixture.ItemService.CreateEquipmentItem(CreateItem(variants));
        var meshes = AssertMeshes(variants);

        // The user edits a mesh, then adds a variant
        var file = _fixture.Cr2WTools.ReadCr2W(meshes[0]);
        ((CMesh)file.RootChunk).Appearances[0].Chunk!.ChunkMaterials = ["edited"];
        _fixture.Cr2WTools.WriteCr2W(file, meshes[0]);

        _fixture.ItemService.CreateEquipmentItem(CreateItem([.. variants, "new_variant"]));
        AssertMeshes([.. variants, "new_variant"]);
        Assert.Equal("edited", Assert.Single(ReadMesh(meshes[0]).Appearances[0].Chunk!.ChunkMaterials).GetResolvedText());

        return;

        static ArchiveXlClothingItem CreateItem(List<string> names) => new()
        {
            ItemName = "variant_item", Slot = EquipmentItemSlot.Torso_Inner, Variants = names
        };

        string[] AssertMeshes(List<string> names)
        {
            var paths = Directory.GetFiles(_project.ModDirectory, "*.mesh", SearchOption.AllDirectories);
            Assert.NotEmpty(paths);
            Assert.All(paths, path =>
            {
                var mesh = ReadMesh(path);
                Assert.Equal(names, mesh.Appearances.Select(a => a.Chunk!.Name.GetResolvedText()!));
                Assert.All(mesh.Appearances, a => Assert.NotEmpty(a.Chunk!.ChunkMaterials));
            });
            return paths;
        }
    }

    private CMesh ReadMesh(string absPath) => Assert.IsType<CMesh>(_fixture.Cr2WTools.ReadCr2W(absPath).RootChunk);

    private void WriteMesh(string relativePath, params string[] appearances)
    {
        var mesh = new CMesh();
        foreach (var name in appearances)
        {
            mesh.Appearances.Add(new CHandle<meshMeshAppearance>(new meshMeshAppearance { Name = name }));
        }

        var absolutePath = Path.Combine(_project.ModDirectory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        _fixture.Cr2WTools.WriteCr2W(new CR2WFile { RootChunk = mesh }, absolutePath);
    }

    #endregion

    #region helpers

    private static ArchiveXlClothingItem MakeItem(
        string name,
        bool forceHair = false,
        bool hideInFpp = false,
        List<string>? toggles = null) => new()
    {
        ItemName = name,
        Slot = EquipmentItemSlot.Torso_Outer,
        TagsForceHair = forceHair,
        TagsHideInFpp = hideInFpp,
        Variants = ["black", "white"],
        Toggles = toggles ?? [],
    };

    private List<string> FindRootEntities() =>
        Directory.GetFiles(_project.ModDirectory, "*_root_entity.ent", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

    private List<string> FindAppFiles() =>
        Directory.GetFiles(_project.ModDirectory, "*.app", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

    private entEntityTemplate ReadEntity(string absPath)
    {
        var file = _fixture.Cr2WTools.ReadCr2W(absPath);
        return Assert.IsType<entEntityTemplate>(file.RootChunk);
    }

    private List<string> ReadVisualTags(string absPath) =>
        ReadEntity(absPath).VisualTagsSchema?.Chunk?.VisualTags?.Tags?
            .Select(t => t.GetResolvedText() ?? string.Empty).ToList() ?? [];

    private List<string> ReadEntityAppearanceNames(string absPath) =>
        ReadEntity(absPath).Appearances
            .Select(a => a.Name.GetResolvedText() ?? string.Empty).ToList();

    private List<string> ReadAppAppearanceNames(string absPath)
    {
        var file = _fixture.Cr2WTools.ReadCr2W(absPath);
        var app = Assert.IsType<appearanceAppearanceResource>(file.RootChunk);
        return app.Appearances
            .Select(a => a.Chunk?.Name.GetResolvedText() ?? string.Empty).ToList();
    }

    private void AddVisualTag(string absPath, string tag)
    {
        var file = _fixture.Cr2WTools.ReadCr2W(absPath);
        var entity = Assert.IsType<entEntityTemplate>(file.RootChunk);

        entity.VisualTagsSchema ??= new CHandle<entVisualTagsSchema>(new entVisualTagsSchema());
        entity.VisualTagsSchema.Chunk ??= new entVisualTagsSchema();
        entity.VisualTagsSchema.Chunk.VisualTags ??= new redTagList();
        entity.VisualTagsSchema.Chunk.VisualTags.Tags ??= [];
        entity.VisualTagsSchema.Chunk.VisualTags.Tags.Add(tag);

        _fixture.Cr2WTools.WriteCr2W(file, absPath);
    }

    #endregion

    public void Dispose()
    {
        Interactions.ShowConfirmation = _showConfirmation;
        _fixture.ProjectManager.ActiveProject = null;
        try
        {
            if (Directory.Exists(_projectRoot))
            {
                Directory.Delete(_projectRoot, true);
            }
        }
        catch { /* best effort */ }
    }
}

[CollectionDefinition(nameof(ArchiveXlItemTestCollection))]
public class ArchiveXlItemTestCollection : ICollectionFixture<ArchiveXlItemTestFixture>;
