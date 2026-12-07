using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.SharpDX.Core;
using WolvenKit.App.Models;
using WolvenKit.Modkit.RED4;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>One morph target slider: every shown mesh with a target of this name follows it (as in character creation).</summary>
public sealed partial class PreviewMorphSlider : ObservableObject
{
    private readonly Action _changed;

    public PreviewMorphSlider(string name, string sources, Action changed)
    {
        Name = name;
        Sources = sources;
        _changed = changed;
    }

    public string Name { get; }

    /// <summary>The meshes this target moves, for the tooltip.</summary>
    public string Sources { get; set; }

    [ObservableProperty] private double _weight;

    partial void OnWeightChanged(double value) => _changed();
}

/// <summary>
/// Morph targets in mesh and entity previews: a mesh shown (the body under the clothes, the clothes) with a .morphtarget
/// next to it (same name) gets its targets as sliders. A slider moves the vertices of all meshes having a target of that
/// name, so a body and clothes made for it can be checked together (big breasts in character creation, for one).
/// </summary>
public partial class RDTMeshViewModel
{
    public ObservableCollection<PreviewMorphSlider> PreviewMorphs { get; } = [];

    public bool HasPreviewMorphs => PreviewMorphs.Count > 0;

    /// <summary>Which .morphtarget files were found, and which did not fit their mesh.</summary>
    [ObservableProperty] private string? _previewMorphStatus;

    /// <summary>A submesh some target moves: its own geometry (maybe shared with other parts) and the deltas.</summary>
    private sealed record MorphedSubmesh(SubmeshComponent Submesh, MeshGeometry3D Original,
        List<(string Target, ushort[] Map, TargetVec3[] Deltas)> Targets);

    private readonly List<MorphedSubmesh> _morphedSubmeshes = [];

    private readonly Dictionary<string, (List<(string Name, string Region, RawTargetContainer[] Chunks)> Targets, uint[] Counts)?>
        _morphTargetCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Looks for the morph targets of the meshes shown now and offers their sliders (weights kept by name).</summary>
    private void RefreshPreviewMorphs()
    {
        RestorePreviewMorphs();
        _morphedSubmeshes.Clear();

        var groups = new List<(MeshComponent Group, string Path)>();
        if (_previewBodyGroup is not null)
        {
            CollectMorphGroups(_previewBodyGroup, groups);
        }

        if (SelectedAppearance?.ModelGroup is { } modelGroup)
        {
            foreach (var element in modelGroup)
            {
                if (!ReferenceEquals(element, _previewBodyGroup))
                {
                    CollectMorphGroups(element, groups);
                }
            }
        }

        var sources = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var mismatched = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (group, meshPath) in groups)
        {
            var morphPath = Path.ChangeExtension(meshPath, ".morphtarget");
            if (ReadPreviewMorphTargets(morphPath) is not { } morph)
            {
                continue;
            }

            var morphName = Path.GetFileName(morphPath);
            found.Add(morphName);

            // the targets' chunks are the mesh's LOD 1 submeshes, in order
            var lodOne = group.Children.OfType<SubmeshComponent>()
                .Select(s => (Submesh: s, Index: SubmeshIndex(s)))
                .Where(s => s.Submesh.LOD == 1 && s.Index >= 0)
                .OrderBy(s => s.Index)
                .Select(s => s.Submesh)
                .ToList();

            for (var chunk = 0; chunk < lodOne.Count && chunk < morph.Counts.Length; chunk++)
            {
                var submesh = lodOne[chunk];
                if (submesh.Geometry is not MeshGeometry3D geometry || geometry.Positions is null)
                {
                    continue;
                }

                if (geometry.Positions.Count != morph.Counts[chunk])
                {
                    mismatched.Add(morphName);
                    continue;
                }

                var targets = new List<(string, ushort[], TargetVec3[])>();
                foreach (var (name, _, chunks) in morph.Targets)
                {
                    if (chunk < chunks.Length && chunks[chunk] is { diffsCount: > 0, vertexMapping: { } map, vertexDelta: { } deltas })
                    {
                        targets.Add((name, map, deltas));
                        if (!sources.TryGetValue(name, out var meshes))
                        {
                            meshes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                            sources[name] = meshes;
                        }

                        meshes.Add(Path.GetFileNameWithoutExtension(meshPath));
                    }
                }

                if (targets.Count > 0)
                {
                    _morphedSubmeshes.Add(new MorphedSubmesh(submesh, geometry, targets));
                }
            }
        }

        // the sliders: same names keep their weights
        var weights = PreviewMorphs.ToDictionary(s => s.Name, s => s.Weight, StringComparer.OrdinalIgnoreCase);
        PreviewMorphs.Clear();
        foreach (var (name, meshes) in sources)
        {
            var slider = new PreviewMorphSlider(name, $"Moves: {string.Join(", ", meshes)}", ApplyPreviewMorphs);
            if (weights.TryGetValue(name, out var weight))
            {
                slider.SetCurrentWeight(weight);
            }

            PreviewMorphs.Add(slider);
        }

        OnPropertyChanged(nameof(HasPreviewMorphs));

        var status = new List<string>();
        if (found.Count > 0)
        {
            status.Add($"Morph targets: {string.Join(", ", found)}");
        }

        if (mismatched.Count > 0)
        {
            status.Add($"Not matching their mesh (other vertices): {string.Join(", ", mismatched)}");
            foreach (var name in mismatched)
            {
                _loggerService.Info($"Preview morphs: {name} doesn't match its mesh's vertices, some of its parts are left out");
            }
        }

        PreviewMorphStatus = status.Count > 0 ? string.Join("\n", status) : null;
        ApplyPreviewMorphs();
    }

    /// <summary>Mesh groups of the shown meshes, with their depot path (a mesh document: its own path).</summary>
    private void CollectMorphGroups(object element, List<(MeshComponent, string)> groups)
    {
        if (element is MeshComponent mesh)
        {
            var path = mesh.DepotPath.GetResolvedText();
            if (string.IsNullOrEmpty(path) && _data is CMesh && mesh.Children.OfType<SubmeshComponent>().Any())
            {
                path = GetDocumentDepotPath();
            }

            if (!string.IsNullOrEmpty(path) && mesh.Children.OfType<SubmeshComponent>().Any())
            {
                groups.Add((mesh, path));
            }
        }

        if (element is HelixToolkit.Wpf.SharpDX.GroupElement3D group)
        {
            foreach (var child in group.Children)
            {
                CollectMorphGroups(child, groups);
            }
        }
    }

    /// <summary>The chunk index in a submesh's name (submesh_03_LOD_01), -1 if there is none.</summary>
    private static int SubmeshIndex(SubmeshComponent submesh)
    {
        var name = submesh.Name ?? string.Empty;
        if (name.StartsWith("submesh_", StringComparison.Ordinal) && name.Length >= 10 &&
            int.TryParse(name.AsSpan(8, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            return index;
        }

        return -1;
    }

    private (List<(string Name, string Region, RawTargetContainer[] Chunks)> Targets, uint[] Counts)? ReadPreviewMorphTargets(string morphPath)
    {
        if (_morphTargetCache.TryGetValue(morphPath, out var cached))
        {
            return cached;
        }

        (List<(string, string, RawTargetContainer[])>, uint[])? result = null;
        try
        {
            if (GetProjectOrDepotFile((ResourcePath)morphPath)?.RootChunk is MorphTargetMesh morph)
            {
                var targets = ModTools.ReadMorphTargets(morph, out var counts, _loggerService);
                if (targets.Count > 0)
                {
                    result = (targets, counts);
                }
            }
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Preview morphs: {morphPath} could not be read: {ex.Message}");
        }

        _morphTargetCache[morphPath] = result;
        return result;
    }

    /// <summary>The sliders' weights on the meshes: original positions plus each target's deltas times its weight.</summary>
    private void ApplyPreviewMorphs()
    {
        var weights = PreviewMorphs.Where(s => s.Weight != 0).ToDictionary(s => s.Name, s => (float)s.Weight, StringComparer.OrdinalIgnoreCase);

        foreach (var morphed in _morphedSubmeshes)
        {
            var active = morphed.Targets.Where(t => weights.ContainsKey(t.Target)).ToList();
            if (active.Count == 0)
            {
                morphed.Submesh.Geometry = morphed.Original;
                continue;
            }

            var original = morphed.Original;
            var positions = new Vector3Collection(original.Positions);
            foreach (var (target, map, deltas) in active)
            {
                var weight = weights[target];
                var count = Math.Min(map.Length, deltas.Length);
                for (var i = 0; i < count; i++)
                {
                    var vertex = map[i];
                    if (vertex < positions.Count)
                    {
                        var p = positions[vertex];
                        positions[vertex] = new SharpDX.Vector3(p.X + (deltas[i].X * weight), p.Y + (deltas[i].Y * weight), p.Z + (deltas[i].Z * weight));
                    }
                }
            }

            // a geometry of its own: the original may be shared with other parts using the same mesh
            morphed.Submesh.Geometry = new MeshGeometry3D()
            {
                Positions = positions,
                Indices = original.Indices,
                Normals = original.Normals,
                TextureCoordinates = original.TextureCoordinates,
                Tangents = original.Tangents,
                BiTangents = original.BiTangents,
            };
        }
    }

    /// <summary>The morphed submeshes back to their own geometry (before their meshes are looked up again).</summary>
    private void RestorePreviewMorphs()
    {
        foreach (var morphed in _morphedSubmeshes)
        {
            morphed.Submesh.Geometry = morphed.Original;
        }
    }
}

public sealed partial class PreviewMorphSlider
{
    /// <summary>A weight carried over from the previous sliders, without applying it yet.</summary>
    internal void SetCurrentWeight(double weight)
    {
#pragma warning disable MVVMTK0034 // the field directly: no change notification needed before the slider is shown
        _weight = weight;
#pragma warning restore MVVMTK0034
    }
}
