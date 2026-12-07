using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Media3D;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models;
using WolvenKit.App.Services;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;
using MeshGeometry3D = HelixToolkit.SharpDX.Core.MeshGeometry3D;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// Static decals of a sector (worldStaticDecalNode, and worldCookedStaticDecalNode's inner nodes since game 2.5): a
/// plane through the middle of the projection box, as the Blender add-on's plane mode does. Until Generate Materials
/// they are see-through amber planes (a sector has hundreds); then they show their diffuse texture. Not baked into
/// the surfaces under them yet: a decal whose surface is above or below the middle of its box shows floating or hidden.
/// </summary>
public partial class RDTMeshViewModel
{
    /// <summary>A decal with no diffuse texture found: a faint magenta plane, so its place still shows.</summary>
    private static readonly SharpDX.Color4 s_decalFallbackColor = new(1f, 0f, 1f, 0.35f);

    /// <summary>Decals before Generate Materials: see-through amber planes.</summary>
    private static readonly SharpDX.Color4 s_decalUntexturedColor = new(1f, 0.6f, 0.1f, 0.4f);

    /// <summary>A decal texture's PNG being written, by texture: one write per texture, however many decals use it.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, Task<string?>> s_decalPngs = new();

    /// <summary>One plane for all decals: game space X/Y from -0.5 to 0.5 at Z 0, in preview axes.</summary>
    private static MeshGeometry3D? s_decalPlane;

    private static MeshGeometry3D DecalPlane(bool horizontalFlip, bool verticalFlip)
    {
        // game (x, y, z) -> preview (x, z, -y); texture V runs down from the top of the image
        static SharpDX.Vector3 Preview(float x, float y) => new(x, 0f, -y);

        var positions = new Vector3Collection
        {
            Preview(-0.5f, -0.5f), Preview(0.5f, -0.5f), Preview(0.5f, 0.5f), Preview(-0.5f, 0.5f),
        };

        var uvs = new Vector2Collection();
        foreach (var (x, y) in new[] { (-0.5f, -0.5f), (0.5f, -0.5f), (0.5f, 0.5f), (-0.5f, 0.5f) })
        {
            var u = x + 0.5f;
            var v = y + 0.5f;
            if (horizontalFlip)
            {
                u = 1f - u;
            }

            if (verticalFlip)
            {
                v = 1f - v;
            }

            uvs.Add(new SharpDX.Vector2(u, 1f - v));
        }

        var normal = new SharpDX.Vector3(0f, 1f, 0f);
        return new MeshGeometry3D
        {
            Positions = positions,
            TextureCoordinates = uvs,
            Normals = new Vector3Collection { normal, normal, normal, normal },
            Indices = new IntCollection { 0, 2, 1, 0, 3, 2 },
        };
    }

    /// <summary>What one decal draws: its material, the alpha and color scale over it, and its flips.</summary>
    private sealed record SectorDecal(ResourcePath Material, float Alpha, (float Red, float Green, float Blue) ColorScale,
        bool HorizontalFlip, bool VerticalFlip);

    /// <summary>worldStaticDecalNode: one decal, placed by each of the node's nodeData entries.</summary>
    private void AddSectorDecal(List<Element3D> groups, string name, string typeStr, ulong handleIndex,
        worldNodeDataBuffer buffer, IReadOnlyList<ICompiledNodeInstanceSetupInfo> transforms, worldStaticDecalNode node)
    {
        var scale = node.DiffuseColorScale;
        var decal = new SectorDecal(node.Material.DepotPath, (float)node.Alpha,
            ((float)scale.Red, (float)scale.Green, (float)scale.Blue), (bool)node.HorizontalFlip, (bool)node.VerticalFlip);
        AddSectorDecalGroup(groups, name, typeStr, handleIndex, decal,
            transforms.Select(t => (buffer.IndexOf(t), SectorNodeMatrix(t))).ToList());
    }

    /// <summary>
    /// worldCookedStaticDecalNode (game 2.5): one node holds many decals (its inner nodes); a nodeData entry places
    /// the inner node its instanceIndex picks. The color scale is one of the buffer's, by index.
    /// </summary>
    private void AddCookedSectorDecals(List<Element3D> groups, string name, string typeStr, ulong handleIndex,
        worldNodeDataBuffer buffer, IReadOnlyList<ICompiledNodeInstanceSetupInfo> transforms, worldCookedStaticDecalNode node)
    {
        if (node.Buffer.Data is not worldCookedStaticDecalNodeBuffer decals)
        {
            return;
        }

        var byInner = new SortedDictionary<int, List<(int, Matrix3D)>>();
        foreach (var info in transforms)
        {
            var inner = (int)GetInstanceIndex(info);
            if (inner < 0 || inner >= decals.InnerNodes.Count)
            {
                continue;
            }

            if (!byInner.TryGetValue(inner, out var placements))
            {
                placements = [];
                byInner[inner] = placements;
            }

            placements.Add((buffer.IndexOf(info), SectorNodeMatrix(info)));
        }

        foreach (var (inner, placements) in byInner)
        {
            var entry = decals.InnerNodes[inner];
            var flags = (Enums.CookedStaticDecalNodeEntryData_EMiscFlags)entry.Flags;
            var colorIndex = (ushort)entry.DiffuseColorScaleIndex;
            var scale = colorIndex < decals.DiffuseColorScales.Count
                ? ((float)decals.DiffuseColorScales[colorIndex].Red, (float)decals.DiffuseColorScales[colorIndex].Green,
                    (float)decals.DiffuseColorScales[colorIndex].Blue)
                : (1f, 1f, 1f);
            var decal = new SectorDecal(entry.Material.DepotPath, (float)entry.Alpha, scale,
                flags.HasFlag(Enums.CookedStaticDecalNodeEntryData_EMiscFlags.HorizontalFlip),
                flags.HasFlag(Enums.CookedStaticDecalNodeEntryData_EMiscFlags.VerticalFlip));
            var rowName = byInner.Count > 1 ? $"{name}_{inner}" : name;
            AddSectorDecalGroup(groups, rowName, typeStr, handleIndex, decal, placements);
        }
    }

    private void AddSectorDecalGroup(List<Element3D> groups, string name, string typeStr, ulong handleIndex,
        SectorDecal decal, IReadOnlyList<(int NodeDataIndex, Matrix3D Matrix)> placements)
    {
        var flipped = decal.HorizontalFlip || decal.VerticalFlip;
        var geometry = flipped ? DecalPlane(decal.HorizontalFlip, decal.VerticalFlip) : s_decalPlane ??= DecalPlane(false, false);

        var look = DecalLook(decal.Material);
        var alpha = Math.Clamp(decal.Alpha * look.Alpha, 0f, 1f);
        var color = look.Texture == ResourcePath.Empty
            ? s_decalFallbackColor
            : new SharpDX.Color4(look.Color.Red * decal.ColorScale.Red, look.Color.Green * decal.ColorScale.Green,
                look.Color.Blue * decal.ColorScale.Blue, alpha);

        // one material per decal look, shared by its instances
        var materialName = $"sectordecal_{decal.Material.GetRedHash():x16}_{color.GetHashCode():x8}";
        var material = SetupPBRMaterial(materialName);
        material.AlbedoColor = _materialsGenerated ? color : s_decalUntexturedColor;
        material.RoughnessFactor = 1f;
        material.MetallicFactor = 0f;
        RegisterSectorDecalMaterial(material, look.Texture, color);
        if (_materialsGenerated && look.Texture != ResourcePath.Empty)
        {
            LoadSectorDecalTexture(material, look.Texture);
        }

        var group = new MeshComponent()
        {
            Name = name,
            Text = name,
            WorldNodeIndex = $"{handleIndex}",
            WorldNodeType = typeStr,
            WorldNodeDataIndices = string.Join(", ", placements.Select(p => p.NodeDataIndex)),
            DepotPath = decal.Material,
        };

        // node -> instance -> plane, as for meshes: a click on the plane picks the node (its grandparent)
        for (var i = 0; i < placements.Count; i++)
        {
            var instance = new MeshComponent()
            {
                Name = name + $"_instance_{i:D2}",
                Text = name + $"_instance_{i:D2}",
                DepotPath = decal.Material,
                Transform = new MatrixTransform3D(placements[i].Matrix),
            };
            instance.Children.Add(new SubmeshComponent()
            {
                Name = name + "_decal",
                Text = name + "_decal",
                MaterialName = decal.Material.GetResolvedText() ?? "decal",
                Geometry = geometry,
                Material = material,
                IsTransparent = true,
                CullMode = SharpDX.Direct3D11.CullMode.None,
            });
            group.Children.Add(instance);
            RegisterSectorPlacement(instance, placements[i].NodeDataIndex);
        }

        if (group.WorldNodeIndex == SelectedNodeIndex)
        {
            SelectedItem = group;
        }

        RegisterSectorDecal(group); // "Show decals"
        groups.Add(group);
    }

    /// <summary>Generate Materials: the decals of the sectors shown get their color and diffuse texture.</summary>
    private void ShowSectorDecalTextures()
    {
        var sectors = new List<SectorGroup>();
        if (_soloSector != null)
        {
            sectors.Add(_soloSector);
        }

        foreach (var sector in Sectors)
        {
            if (sector.Element != null)
            {
                sectors.Add(sector.Element);
            }
        }

        var shown = new HashSet<PBRMaterial>();
        foreach (var sector in sectors)
        {
            foreach (var (material, texture, color) in sector.DecalMaterials)
            {
                if (!shown.Add(material))
                {
                    continue;
                }

                material.AlbedoColor = color;
                if (texture != ResourcePath.Empty)
                {
                    LoadSectorDecalTexture(material, texture);
                }
            }
        }
    }

    /// <summary>What a decal material shows: its diffuse texture, color and alpha, from the .mi and the ones it is based on.</summary>
    private (ResourcePath Texture, (float Red, float Green, float Blue) Color, float Alpha) DecalLook(ResourcePath materialPath)
    {
        ResourcePath texture = ResourcePath.Empty;
        (float, float, float)? color = null;
        float? alpha = null;

        var current = materialPath == ResourcePath.Empty ? null : GetProjectOrDepotFile(materialPath)?.RootChunk as CMaterialInstance;
        var visited = new HashSet<ResourcePath> { materialPath };
        for (var depth = 0; current != null && depth < 8; depth++)
        {
            foreach (var pair in current.Values)
            {
                switch (pair.Key.GetResolvedText())
                {
                    case "DiffuseTexture" or "BaseColor" or "Diffuse" when texture == ResourcePath.Empty &&
                        pair.Value is IRedRef { DepotPath: var path } && path != ResourcePath.Empty:
                        texture = path;
                        break;
                    case "DiffuseColor" when color == null && pair.Value is CColor c:
                        color = ((byte)c.Red / 255f, (byte)c.Green / 255f, (byte)c.Blue / 255f);
                        break;
                    case "DiffuseAlpha" when alpha == null:
                        alpha = ReadFloat(pair.Value);
                        break;
                }
            }

            var next = current.BaseMaterial.DepotPath;
            current = next == ResourcePath.Empty || !visited.Add(next)
                ? null
                : GetProjectOrDepotFile(next)?.RootChunk as CMaterialInstance;
        }

        return (texture, color ?? (1f, 1f, 1f), alpha ?? 1f);
    }

    /// <summary>The decal's diffuse texture, read in the background and put on its material when ready.</summary>
    private void LoadSectorDecalTexture(PBRMaterial material, ResourcePath texture)
    {
        var png = Path.Combine(ISettingsManager.GetTemp_OBJPath(), $"sectordecal_{texture.GetRedHash():x16}_d.png");
        if (File.Exists(png))
        {
            ShowDecalTexture(material, png);
            return;
        }

        // Many decals share a texture: it is written once, the others wait for it (writing one file from
        // several threads at once made GDI+ fail).
        var write = s_decalPngs.GetOrAdd(texture.GetRedHash(), key => Task.Run<string?>(async () =>
        {
            try
            {
                using var bmp = await LoadTextureAsBitmap(texture);
                if (bmp == null)
                {
                    return null;
                }

                var temp = png + $".{Guid.NewGuid():N}.tmp";
                bmp.Save(temp, ImageFormat.Png);
                File.Move(temp, png, true);
                return png;
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Sector decal: texture {texture.GetResolvedText() ?? texture.ToString()} not shown: {ex.Message}");
                return null;
            }
            finally
            {
                s_decalPngs.TryRemove(key, out _);
            }
        }));

        _ = write.ContinueWith(t =>
        {
            if (t.Result is { } written)
            {
                DispatcherHelper.RunOnMainThread(() => ShowDecalTexture(material, written));
            }
        }, TaskScheduler.Default);
    }

    private void ShowDecalTexture(PBRMaterial material, string png)
    {
        material.AlbedoMap = GetOrCreateTexture(png);
        material.RenderAlbedoMap = true;
    }
}
