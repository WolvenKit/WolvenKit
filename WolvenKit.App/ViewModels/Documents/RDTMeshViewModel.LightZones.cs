using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using WolvenKit.RED4.Types;
using static WolvenKit.RED4.Types.Enums;
using Material = WolvenKit.App.Models.Material;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// Light zones (vehicle_lights.mt, lights_interactive.mt: headlights, tail lights, a car's neon rims, device screens):
/// the vertex color's red picks one of four zones (floor(R * 4)), the light components bound to the mesh give each
/// zone its color and strength, Zone{N}EmissiveEV its brightness, and the Emissive map's red masks where it glows
/// (Blender add-on: material_types/vehiclelights.py, light_zone_emission). Drawn by the plain PBR shader from the
/// zone colors in <see cref="Multilayer.SurfaceExtras.LightZones"/>.
/// </summary>
public partial class RDTMeshViewModel
{
    /// <summary>What a light component sets on one zone of its mesh: color (0..1) and strength, lit or not.</summary>
    private sealed record ZoneLight(float R, float G, float B, float Strength, bool On);

    /// <summary>The DebugLightsColor{N} defaults of vehicle_lights.mt (red, green, blue, white).</summary>
    private static readonly (float R, float G, float B)[] s_defaultZoneColors =
    [
        (1f, 0f, 0f),
        (0f, 1f, 0f),
        (0f, 30f / 255f, 1f),
        (1f, 1f, 1f),
    ];

    /// <summary>Mesh components by name: their mesh's depot path (for the lights bound to them).</summary>
    private readonly Dictionary<string, string> _lightZoneMeshes = new(StringComparer.Ordinal);

    /// <summary>The zones the light components set, by the name of the mesh component they are bound to.</summary>
    private readonly Dictionary<string, ZoneLight?[]> _lightZonesByParent = new(StringComparer.Ordinal);

    /// <summary>
    /// The zones the lights set on the mesh each material was made for (material names are unique per mesh), kept
    /// when the mesh is built: the materials are made later, after other entities of a sector were read.
    /// </summary>
    private readonly ConcurrentDictionary<string, ZoneLight?[]> _materialZoneLights = new(StringComparer.Ordinal);

    private bool IsLightZoneMaterial(Material? material) =>
        material != null && GetTemplateFileName(material) is "vehicle_lights" or "lights_interactive";

    private bool IsLightZoneMaterial(string? materialName) =>
        !string.IsNullOrEmpty(materialName) && TryGetRawMaterial(materialName, out var raw) && IsLightZoneMaterial(raw);

    private void ClearLightZones()
    {
        _lightZoneMeshes.Clear();
        _lightZonesByParent.Clear();
    }

    /// <summary>Keeps the zones the entity's lights set on a mesh for its material (when the mesh is built).</summary>
    private void KeepLightZones(string materialName, string? meshPath)
    {
        if (LightZonesOfMesh(meshPath) is { } zones)
        {
            _materialZoneLights[materialName] = zones;
        }
        else
        {
            _materialZoneLights.TryRemove(materialName, out _);
        }
    }

    /// <summary>
    /// The mesh components and the light components bound to them (gameLightComponent, vehicleLightComponent), from
    /// the .ent and from an appearance's own components. A zone several lights of one mesh name takes the last one.
    /// </summary>
    private void CollectLightZones(IList<RedBaseClass> chunks)
    {
        foreach (var chunk in chunks)
        {
            switch (chunk)
            {
                case entMeshComponent mesh when mesh.Mesh.DepotPath.GetResolvedText() is { Length: > 0 } path:
                    _lightZoneMeshes[mesh.Name.GetResolvedText() ?? ""] = path;
                    break;
                case entSkinnedMeshComponent skinned when skinned.Mesh.DepotPath.GetResolvedText() is { Length: > 0 } path:
                    _lightZoneMeshes[skinned.Name.GetResolvedText() ?? ""] = path;
                    break;
                case gameLightComponent light when (bool)light.IsEnabled &&
                                                   light.ParentTransform?.GetValue() is entHardTransformBinding binding &&
                                                   binding.BindName.GetResolvedText() is { Length: > 0 } parent:
                {
                    var zone = (int)(gameEMaterialZone)light.MaterialZone;
                    if (zone is < 0 or > 3)
                    {
                        break;
                    }

                    // a vehicle light may glow in another color than it lights with
                    var color = light is vehicleLightComponent vehicle && vehicle.AllowSeparateEmissiveColor &&
                                (vehicle.EmissiveColor.Red > 0 || vehicle.EmissiveColor.Green > 0 || vehicle.EmissiveColor.Blue > 0)
                        ? vehicle.EmissiveColor
                        : light.Color;

                    // a vehicle's lights are shown on (in the game they follow the vehicle: head, brake...); a device's
                    // as it starts
                    var on = light is vehicleLightComponent || (bool)light.TurnOnByDefault;

                    if (!_lightZonesByParent.TryGetValue(parent, out var zones))
                    {
                        zones = new ZoneLight?[4];
                        _lightZonesByParent[parent] = zones;
                    }

                    zones[zone] = new ZoneLight(color.Red / 255f, color.Green / 255f, color.Blue / 255f,
                        Math.Max(0f, (float)light.OnStrength), on);
                    break;
                }
            }
        }
    }

    /// <summary>The zones the lights of the entity set on a mesh (null for none: a mesh alone, or no light bound to it).</summary>
    private ZoneLight?[]? LightZonesOfMesh(string? meshPath)
    {
        if (string.IsNullOrEmpty(meshPath) || _lightZonesByParent.Count == 0)
        {
            return null;
        }

        ZoneLight?[]? merged = null;
        foreach (var (component, path) in _lightZoneMeshes)
        {
            if (!path.Equals(meshPath, StringComparison.OrdinalIgnoreCase) ||
                !_lightZonesByParent.TryGetValue(component, out var zones))
            {
                continue;
            }

            merged ??= new ZoneLight?[4];
            for (var i = 0; i < 4; i++)
            {
                merged[i] = zones[i] ?? merged[i];
            }
        }

        return merged;
    }

    /// <summary>
    /// The four zones' glow (rgb: color times strength) of a light-zone material. With DebugLightsIntensity set the
    /// material's debug colors and levels, as the game; else the lights bound to the mesh; a zone no light sets
    /// (or a mesh opened alone) shows its DebugLightsColor, the artist's color for it.
    /// </summary>
    private SharpDX.Vector4[] LightZoneGlow(string materialName, Material material)
    {
        _materialZoneLights.TryGetValue(materialName, out var lights);

        var debugLevels = FindMaterialValue(material, "DebugLightsIntensity") is Vector4 debug
            ? new[] { (float)debug.X, (float)debug.Y, (float)debug.Z, (float)debug.W }
            : null;
        if (debugLevels != null && debugLevels.All(level => Math.Abs(level) < 1e-6f))
        {
            debugLevels = null;
        }

        var glow = new SharpDX.Vector4[4];
        for (var zone = 0; zone < 4; zone++)
        {
            var (r, g, b) = DebugZoneColor(material, zone);
            float level;
            if (debugLevels != null)
            {
                level = debugLevels[zone];
            }
            else if (lights?[zone] is { } light)
            {
                (r, g, b) = (light.R, light.G, light.B);
                level = light.On ? light.Strength : 0f;
            }
            else
            {
                level = 1f;
            }

            var ev = FindMaterialFloat(material, $"Zone{zone}EmissiveEV") ?? 5f;
            // the same brightness as the EmissiveEV materials (2^EV, kept in the preview's range)
            var intensity = level > 0f && ev * level > 0.01f ? Math.Clamp(MathF.Pow(2f, ev * level) * 0.04f, 0.2f, 4f) : 0f;
            glow[zone] = new SharpDX.Vector4(r * intensity, g * intensity, b * intensity, 0f);
        }

        return glow;
    }

    private (float R, float G, float B) DebugZoneColor(Material material, int zone) =>
        FindMaterialValue(material, $"DebugLightsColor{zone}") switch
        {
            CColor color => (color.Red / 255f, color.Green / 255f, color.Blue / 255f),
            Vector4 vector => ((float)vector.X, (float)vector.Y, (float)vector.Z),
            _ => s_defaultZoneColors[zone],
        };
}
