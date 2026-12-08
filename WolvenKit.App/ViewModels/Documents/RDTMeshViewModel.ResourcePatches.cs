using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using WolvenKit.App.Helpers;
=======
using WolvenKit.App.Models;
using WolvenKit.RED4.Types;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// ArchiveXL resource patches (resource: patch: in the project's .xl files) in mesh and entity previews, applied as
/// ArchiveXL does when it loads a mesh (ResourcePatch extension, OnMeshResourceLoad): the patch mesh's appearances
/// are added to the target (one of the same name replaces it if that one is empty or the patch one has materials),
/// and their materials come from the patch mesh. Render blob patches (geometry) are not applied.
/// Nothing happens when the preview opens: the first Generate Materials that finds patches for a shown mesh turns
/// them on and builds the preview again; the mesh files are never changed.
/// </summary>
public partial class RDTMeshViewModel
{
    /// <summary>One patch: its mesh, the meshes it patches, its order (lower first).</summary>
    private sealed record ProjectPatch(string Source, int Order, HashSet<string> Targets);

    /// <summary>A patched appearance's patch mesh, where its materials come from.</summary>
    private sealed record PatchSource(CMesh Mesh, string Path);

    /// <summary>A mesh's appearances with the patches merged, and which of them came from which patch mesh.</summary>
    private sealed class PatchedAppearances
    {
        public string Key = string.Empty;
        public CMesh View = new();
        public Dictionary<meshMeshAppearance, PatchSource> Sources = new(ReferenceEqualityComparer.Instance);
    }

    private const string ResourcePatchTag = "ResourcePatch";

    /// <summary>The project's patches, once a Generate Materials found some for a shown mesh.</summary>
    private List<ProjectPatch>? _resourcePatches;

    private string _resourcePatchesKey = string.Empty;

    private readonly ConditionalWeakTable<CMesh, PatchedAppearances> _patchedAppearances = new();

    /// <summary>
    /// Called by Generate Materials: reads the project's patches and, when they patch a mesh shown (or changed since),
    /// builds the preview again with them. True if it rebuilt.
    /// </summary>
    private bool ApplyResourcePatchesIfAny()
    {
        if (_data is not (CMesh or entEntityTemplate))
        {
            return false;
        }

        var patches = ReadProjectPatches();
        var shown = ShownMeshPaths();
        var applying = patches.Where(p => p.Targets.Overlaps(shown)).ToList();
        var key = string.Join(";", applying.Select(p => $"{p.Source}>{string.Join(",", p.Targets.Order())}"));

        if (key == _resourcePatchesKey)
        {
            return false;
        }

        var wasOn = _resourcePatches is not null;
        _resourcePatchesKey = key;
        _resourcePatches = applying.Count > 0 ? patches : null;
        if (applying.Count == 0 && !wasOn)
        {
            return false;
        }

        foreach (var patch in applying)
        {
            _loggerService.Info($"[Preview] Resource patch {patch.Source} applied to " +
                                string.Join(", ", patch.Targets.Where(shown.Contains).Select(t => Path.GetFileName(t))));
        }

        RebuildPreviewWithPatches();
        return true;
    }

    /// <summary>The meshes the preview shows (the document's own, or the entity's components').</summary>
    private HashSet<string> ShownMeshPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_data is CMesh && GetDocumentDepotPath() is { Length: > 0 } own)
        {
            paths.Add(NormalizePatchPath(own));
        }

        foreach (var model in Appearances.SelectMany(a => a.Models))
        {
            if (model.DepotPath.GetResolvedText() is { Length: > 0 } path)
            {
                paths.Add(NormalizePatchPath(path));
            }
        }

        return paths;
    }

    private void RebuildPreviewWithPatches()
    {
        var selected = SelectedAppearance?.Name;
        // built meshes keep their material names: built again
        _sectorMeshTemplates.Clear();

        if (_data is CMesh)
        {
            RollbackGeneratedData();
            Appearances = new();
            IsRendered = false;
            RenderMesh();
            OnPropertyChanged(nameof(Appearances));
        }
        else
        {
            Appearances = new();
            Rigs.Clear();
            _slotSets.Clear();
            _rigRestPoses.Clear();
            IsRendered = false;
            RenderEntitySolo();
            // a new list: the same one raised again does not refresh the Appearance box
            Appearances = [.. Appearances];
        }

        if (selected != null && Appearances.FirstOrDefault(a => a.Name == selected) is { } same)
        {
            SelectedAppearance = same;
        }
    }

    private static string NormalizePatchPath(string path) =>
        path.Trim().Trim('"', '\'').Replace('/', '\\').ToLowerInvariant();

    /// <summary>The resource patches of the project's .xl files (resources and archive folders); unreadable ones are skipped.</summary>
    private List<ProjectPatch> ReadProjectPatches()
    {
        var result = new List<ProjectPatch>();
        if (Parent?.GetActiveProject() is not { } project)
        {
            return result;
        }

        var files = new[] { project.ResourcesDirectory, project.ModDirectory }
            .Where(Directory.Exists)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.xl", SearchOption.AllDirectories))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var conditions = ArchiveXlConditions.Installed(_settingsManager.CP77ExecutablePath);
        foreach (var file in files)
        {
            try
            {
                var yaml = new YamlStream();
                using (var reader = new StreamReader(file))
                {
                    yaml.Load(reader);
                }

                foreach (var document in yaml.Documents)
                {
                    if (document.RootNode is YamlMappingNode root && conditions.Apply(root) &&
                        Child(root, "resource") is YamlMappingNode resource &&
                        Child(resource, "patch") is { } patchNode)
                    {
                        ReadPatches(patchNode, result);
                    }
                }
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"[Preview] Resource patches: {Path.GetFileName(file)} could not be read, skipped ({ex.Message})");
            }
        }

        if (conditions.ContextMissing)
        {
            _loggerService.Warning($"[Preview] Skipped ArchiveXL sections with unknown game or DLC requirements ({conditions}).");
        }

        // ArchiveXL applies them by their order (stable: file order otherwise)
        return result.Select((patch, index) => (patch, index))
            .OrderBy(p => p.patch.Order).ThenBy(p => p.index)
            .Select(p => p.patch)
            .ToList();
    }

    private static YamlNode? Child(YamlMappingNode map, string name) =>
        map.Children.TryGetValue(new YamlScalarNode(name), out var node) ? node : null;

    /// <summary>resource.patch as ArchiveXL reads it: a map of patch: targets (path, list, or {targets, props, order}), or a list of {source, ...}.</summary>
    private static void ReadPatches(YamlNode patchNode, List<ProjectPatch> result)
    {
        if (patchNode is YamlMappingNode map)
        {
            foreach (var (key, definition) in map.Children)
            {
                if (key is YamlScalarNode { Value: { Length: > 0 } source })
                {
                    AddPatch(source, definition, result);
                }
            }
        }
        else if (patchNode is YamlSequenceNode list)
        {
            foreach (var entry in list.Children.OfType<YamlMappingNode>())
            {
                if (Child(entry, "source") is YamlScalarNode { Value: { Length: > 0 } source })
                {
                    AddPatch(source, entry, result);
                }
            }
        }
    }

    private static void AddPatch(string source, YamlNode definition, List<ProjectPatch> result)
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = 0;

        // excluded targets only: nothing is patched
        if (definition.Tag.ToString() == "!exclude")
        {
            return;
        }

        switch (definition)
        {
            case YamlScalarNode { Value: { Length: > 0 } target }:
                targets.Add(NormalizePatchPath(target));
                break;
            case YamlSequenceNode list:
                targets.UnionWith(list.Children.OfType<YamlScalarNode>()
                    .Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => NormalizePatchPath(t.Value!)));
                break;
            case YamlMappingNode map:
                // props: only a patch of the appearances matters here
                if (Child(map, "props") is YamlSequenceNode props && props.Children.Count > 0 &&
                    !props.Children.OfType<YamlScalarNode>().Any(p => p.Value == "appearances"))
                {
                    return;
                }

                if (Child(map, "targets") is YamlSequenceNode targetList)
                {
                    targets.UnionWith(targetList.Children.OfType<YamlScalarNode>()
                        .Where(t => !string.IsNullOrEmpty(t.Value)).Select(t => NormalizePatchPath(t.Value!)));
                }

                if (Child(map, "order") is YamlScalarNode { Value: { } orderText })
                {
                    _ = int.TryParse(orderText, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out order);
                }

                break;
        }

        if (targets.Count > 0)
        {
            result.Add(new ProjectPatch(NormalizePatchPath(source), order, targets));
        }
    }

    /// <summary>
    /// The mesh the preview reads appearances from: the mesh itself, or (patches on) a stand-in holding its
    /// appearances with the patches merged and its material entries.
    /// </summary>
    private CMesh AppearanceSource(CMesh mesh, string? meshPath)
    {
        if (_resourcePatches is not { Count: > 0 } patches)
        {
            return mesh;
        }

        meshPath ??= ReferenceEquals(mesh, _data) ? GetDocumentDepotPath() : null;
        if (string.IsNullOrEmpty(meshPath))
        {
            return mesh;
        }

        var target = NormalizePatchPath(meshPath);
        var applying = patches.Where(p => p.Targets.Contains(target)).ToList();
        if (applying.Count == 0)
        {
            return mesh;
        }

        var key = MeshStructure(mesh, null, null) + "|" + string.Join(";", applying.Select(p => p.Source));
        var patched = _patchedAppearances.GetValue(mesh, _ => new PatchedAppearances());
        lock (patched)
        {
            if (patched.Key != key)
            {
                BuildPatchedAppearances(mesh, applying, patched);
                patched.Key = key;
            }

            return patched.View;
        }
    }

    private void BuildPatchedAppearances(CMesh mesh, List<ProjectPatch> applying, PatchedAppearances patched)
    {
        var appearances = (CArray<CHandle<meshMeshAppearance>>)mesh.Appearances.DeepCopy();
        patched.Sources.Clear();

        foreach (var patch in applying)
        {
            if (GetProjectOrDepotFile((ResourcePath)patch.Source)?.RootChunk is not CMesh patchMesh)
            {
                _loggerService.Warning($"[Preview] Resource patch {patch.Source}: not found (or not a mesh), skipped");
                continue;
            }

            var source = new PatchSource(patchMesh, patch.Source);
            var expansionTag = CName.Empty;

            foreach (var patchAppearance in patchMesh.Appearances.Select(h => h?.Chunk).OfType<meshMeshAppearance>())
            {
                // as ArchiveXL: the last single tag carries over to the following appearances of the patch
                if (patchAppearance.Tags.Count == 1)
                {
                    expansionTag = patchAppearance.Tags[0];
                }

                var clone = new meshMeshAppearance { Name = patchAppearance.Name };
                foreach (var chunkMaterial in patchAppearance.ChunkMaterials)
                {
                    clone.ChunkMaterials.Add(chunkMaterial);
                }

                // as ArchiveXL tags them: marker, expansion tag, source
                clone.Tags.Add(ResourcePatchTag);
                clone.Tags.Add(expansionTag);
                clone.Tags.Add(patch.Source);

                var index = appearances.ToList().FindIndex(h => h?.Chunk?.Name == clone.Name);
                if (index < 0)
                {
                    appearances.Add(new CHandle<meshMeshAppearance>(clone));
                    patched.Sources[clone] = source;
                }
                else if (appearances[index].Chunk is not { } existing ||
                         existing.ChunkMaterials.Count == 0 || clone.ChunkMaterials.Count > 0)
                {
                    appearances[index] = new CHandle<meshMeshAppearance>(clone);
                    patched.Sources[clone] = source;
                }
            }
        }

        patched.View = new CMesh { Appearances = appearances, MaterialEntries = mesh.MaterialEntries };
    }

    /// <summary>
    /// The material of a chunk of an appearance: a patched appearance's come from its patch mesh (when that mesh has
    /// the material), named as the target's so the target's submeshes find them.
    /// </summary>
    private Material AppearanceChunkMaterial(Dictionary<string, Material> materials, string chunkName, CMesh mesh,
        string? meshPath, CMesh appearanceSource, meshMeshAppearance appearance,
        Dictionary<CMesh, Dictionary<string, Material>> patchMaterials)
    {
        if (ReferenceEquals(appearanceSource, mesh) ||
            !_patchedAppearances.TryGetValue(mesh, out var patched) ||
            !patched.Sources.TryGetValue(appearance, out var source) ||
            !HasMaterial(source.Mesh, chunkName))
        {
            return ChunkMaterial(materials, chunkName, mesh, meshPath);
        }

        if (!patchMaterials.TryGetValue(source.Mesh, out var fromPatch))
        {
            fromPatch = GetMaterialsFromMesh(source.Mesh, meshPath);
            patchMaterials[source.Mesh] = fromPatch;
        }

        return ChunkMaterial(fromPatch, chunkName, source.Mesh, meshPath);
    }

    /// <summary>Whether a mesh has a chunk's material: an entry of that name, or the dynamic one (@name) it uses.</summary>
    private static bool HasMaterial(CMesh mesh, string chunkName)
    {
        var at = chunkName.IndexOf('@');
        var dynamicName = at >= 0 ? chunkName[at..] : null;
        return mesh.MaterialEntries.Any(e => e.Name.GetResolvedText() is { } name &&
                                             (name == chunkName || (dynamicName != null && name == dynamicName)));
    }
}
