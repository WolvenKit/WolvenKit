using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using ArchiveManagerScope = WolvenKit.Common.ArchiveManagerScope;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using RedPackage = WolvenKit.RED4.Archive.Buffer.RedPackage;
using Types = WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>Where a rigid component's mesh sits: on a rig bone (null: the root), at a transform relative to it.</summary>
public sealed record MeshPlacement(string? Bone, NMatrix Local);

/// <summary>
/// Vehicles' animations (doors, engines, guns, wheels...): their meshes are skinned to the vehicle's rig like a body, so
/// the same skinning shows them. The bodies are the appearances of the vehicle's .app files: for its own rig
/// (base\vehicles\special\av_zetatech_atlus\rig\..rig), the ones in base\vehicles\appearances named after it
/// (special\zetatech_atlus.app, zetatech_bombus__basic.app for av_zetatech_bombus) or in its own folder. A shared rig
/// (base_rig\..) has no vehicle of its own: its meshes are entered under Parts.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>The game's vehicles: the base game's and Phantom Liberty's (ep1\vehicles\special\av_spaceforce1).</summary>
    private static readonly string[] s_vehiclesFolders = [@"base\vehicles\", @"ep1\vehicles\"];

    private static readonly string[] s_vehicleAppearancesFolders = [@"base\vehicles\appearances\", @"ep1\vehicles\appearances\"];

    private static bool IsInVehiclesFolder(string? path) =>
        path is not null && s_vehiclesFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>The game's characters: the base game's and Phantom Liberty's (ep1\characters\main_npc\dawn).</summary>
    private static readonly string[] s_charactersFolders = [@"base\characters\", @"ep1\characters\"];

    private static bool IsInCharactersFolder(string? path) =>
        path is not null && s_charactersFolders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>.app files read at most for one vehicle (each appearance is a body).</summary>
    private const int MaxVehicleApps = 4;

    /// <summary>Mesh names off at first on a vehicle: helpers the game does not show (shadow casters, proxies, cut-outs).</summary>
    private static readonly string[] s_vehicleHelpers = ["proxy", "shadow", "cutout", "collider", "_fx", "fx_"];

    /// <summary>
    /// Mesh names off at first on a vehicle when its materials can't be read: overlays the preview has no shading for
    /// (decals, stickers, light lenses), which would cover the body as flat gray.
    /// </summary>
    private static readonly string[] s_vehicleOverlays = ["decal", "sticker", "light", "siren"];

    /// <summary>A vehicle's or a prop's rig (bodies from its entity): no deformation rig nor muscles.</summary>
    [ObservableProperty] private bool _isVehicle;

    /// <summary>
    /// A prop's rig (an item, a quest object: base\items\quest\q302__old_phone\q302__old_phone_skeleton.rig): not a
    /// character's nor a vehicle's. Its body is the mesh components of the entity that uses it.
    /// </summary>
    private static bool IsPropRig(string? rigPath) =>
        rigPath is { Length: > 0 } &&
        !IsVehicleRig(rigPath) &&
        !IsInCharactersFolder(rigPath);

    private static bool IsVehicleRig(string? rigPath) => IsInVehiclesFolder(rigPath);

    /// <summary>The vehicle of its own rig (base\vehicles\..\&lt;vehicle&gt;\rig\..rig -> base\vehicles\..\&lt;vehicle&gt;), else null.</summary>
    private static string? VehicleFolderOf(string rigPath)
    {
        var rigFolder = Path.GetDirectoryName(rigPath);
        return rigFolder is not null && Path.GetFileName(rigFolder).Equals("rig", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(rigFolder)
            : null;
    }

    /// <summary>
    /// A part off at first: the flat feet variants, a vehicle's helpers (by name) and overlays: by its materials'
    /// templates (vehicle_mesh_decal, mesh_decal..., vehicle_lights), else by its name.
    /// </summary>
    private bool IsOptionalPart(string path, Types.CMesh? mesh)
    {
        if (s_optionalParts.Contains(path))
        {
            return true;
        }

        if (!IsInVehiclesFolder(path))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        if (s_vehicleHelpers.Any(e => name.Contains(e, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (mesh is not null && MaterialTemplatesOf(mesh) is { Count: > 0 } templates)
        {
            // every material an overlay: a sticker sheet, a light's lenses; a body part with a decal on it stays on
            return templates.All(IsOverlayTemplate);
        }

        // a body part named after the lights it replaces (v_kaukaz_z71_aras__ext01_body_01_lightreplacement), the
        // Aldecaldos' parts (not decals)
        name = name.Replace("lightreplacement", "", StringComparison.OrdinalIgnoreCase)
            .Replace("aldecaldo", "", StringComparison.OrdinalIgnoreCase);
        return s_vehicleOverlays.Any(e => name.Contains(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Templates drawn over the body that the preview has no shading for: decals and light lenses.</summary>
    private static bool IsOverlayTemplate(string template) =>
        template.Contains("decal", StringComparison.OrdinalIgnoreCase) ||
        template.StartsWith("vehicle_lights", StringComparison.OrdinalIgnoreCase) ||
        template.Equals("invisible", StringComparison.OrdinalIgnoreCase);

    /// <summary>The templates (file names without extension) of a mesh's materials, as far as they can be read.</summary>
    private HashSet<string> MaterialTemplatesOf(Types.CMesh mesh)
    {
        var templates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bases = mesh.PreloadLocalMaterialInstances.Select(h => h?.GetValue()).OfType<Types.CMaterialInstance>()
            .Concat(mesh.LocalMaterialBuffer?.Materials.OfType<Types.CMaterialInstance>() ?? [])
            .Select(m => m.BaseMaterial.DepotPath)
            .Concat(mesh.ExternalMaterials.Select(m => m.DepotPath))
            .Concat(mesh.PreloadExternalMaterials.Select(m => m.DepotPath));
        foreach (var path in bases)
        {
            if (TemplateOf(path) is { } template)
            {
                templates.Add(template);
            }
        }

        return templates;
    }

    /// <summary>The template a material leads to (.mi after .mi), else null.</summary>
    private string? TemplateOf(Types.ResourcePath path)
    {
        for (var depth = 0; depth < 8 && path != Types.ResourcePath.Empty; depth++)
        {
            var text = path.GetResolvedText() ?? "";
            if (text.EndsWith(".mt", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".remt", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFileNameWithoutExtension(text);
            }

            try
            {
                if (Parent.GetFileFromDepotPathOrCache(path)?.RootChunk is not Types.CMaterialInstance instance)
                {
                    return null;
                }

                path = instance.BaseMaterial.DepotPath;
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The vehicle's appearances as bodies (searched in the background, read here like every file).</summary>
    private async Task SetVehicleBodyAsync(string rigPath)
    {
        var folder = VehicleFolderOf(rigPath);
        var appPaths = new List<string>();
        string? entityPath = null;
        if (IsPropRig(rigPath))
        {
            BodyStatus = "Looking for the entity that uses this rig...";
            try
            {
                var candidates = await Task.Run(() => PropEntityPaths(rigPath));
                if (_disposed || _rigPath != rigPath)
                {
                    return;
                }

                entityPath = PropEntityPath(candidates, rigPath);
            }
            catch (Exception ex)
            {
                _loggerService.Error(ex);
            }
        }
        else if (folder is not null)
        {
            BodyStatus = "Looking for the vehicle's appearances...";
            try
            {
                (appPaths, entityPath) = await Task.Run(() => (VehicleAppPaths(folder), VehicleEntityPath(folder, rigPath)));
            }
            catch (Exception ex)
            {
                _loggerService.Error(ex);
            }
        }

        if (_disposed || _rigPath != rigPath || _body is not null)
        {
            return;
        }

        BodyPreset[] presets;
        try
        {
            presets = VehiclePresets(appPaths, entityPath);
        }
        catch (Exception ex)
        {
            _loggerService.Error(ex);
            presets = [];
        }

        ApplyPresets(presets);
    }

    /// <summary>
    /// The vehicle's .app files (game, mods): in base\vehicles\appearances, the ones named after it (the vehicle's name
    /// without its type prefix, up to "__": av_zetatech_atlus -> zetatech_atlus.app, zetatech_atlus__basic.app), then
    /// the ones in its own folder.
    /// </summary>
    private List<string> VehicleAppPaths(string folder)
    {
        var prefix = folder.TrimEnd('\\') + @"\";
        var vehicle = Path.GetFileName(folder.TrimEnd('\\'));

        var named = s_vehicleAppearancesFolders.SelectMany(AppsIn)
            .Where(n => IsNamedAfter(vehicle, n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        var own = AppsIn(prefix).OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
        return named.Concat(own)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxVehicleApps)
            .ToList();

        IEnumerable<string> AppsIn(string path) =>
            _archiveManager.Search(path.ToLowerInvariant(), ArchiveManagerScope.Everywhere)
                .Select(f => f.FileName)
                .Where(n => n.StartsWith(path, StringComparison.OrdinalIgnoreCase) &&
                            n.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The vehicle's .ent, beside its folder: named like its rig (standard\v_standard2_thorton_galena_01__basic_01.ent
    /// for rig\v_standard2_thorton_galena_01__basic_01.rig), else a basic one named after the vehicle
    /// (v_sportbike1_yaiba_kusanagi_basic_01.ent), else the first one; null without. Its appearances name the vehicle's
    /// .app files, its slot components (vehicle_slots) on which bone each slot is.
    /// </summary>
    private string? VehicleEntityPath(string folder, string rigPath)
    {
        var category = Path.GetDirectoryName(folder.TrimEnd('\\'));
        if (category is null)
        {
            return null;
        }

        var prefix = category + @"\";
        var vehicle = Path.GetFileName(folder.TrimEnd('\\'));
        var entities = _archiveManager.Search((prefix + vehicle).ToLowerInvariant(), ArchiveManagerScope.Everywhere)
            .Select(f => f.FileName)
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        n.EndsWith(".ent", StringComparison.OrdinalIgnoreCase) &&
                        Path.GetDirectoryName(n)!.Equals(category, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var own = prefix + Path.GetFileNameWithoutExtension(rigPath) + ".ent";
        return entities.FirstOrDefault(n => n.Equals(own, StringComparison.OrdinalIgnoreCase))
               ?? entities.FirstOrDefault(n => Path.GetFileName(n).Contains("_basic", StringComparison.OrdinalIgnoreCase))
               ?? entities.FirstOrDefault();
    }

    private Types.entEntityTemplate? ReadEntity(string? entityPath)
    {
        try
        {
            return entityPath is null ? null : Parent.GetFileFromDepotPathOrCache(entityPath)?.RootChunk as Types.entEntityTemplate;
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: {entityPath} could not be read ({ex.Message})");
            return null;
        }
    }

    /// <summary>The slot components of the vehicle's .ent (empty without it).</summary>
    private static List<Types.entIComponent> EntitySlotComponents(Types.entEntityTemplate? template)
    {
        if (template is null)
        {
            return [];
        }

        var components = template.Components.OfType<Types.entSlotComponent>().Cast<Types.entIComponent>().ToList();
        if (template.CompiledData.Data is RedPackage package)
        {
            components.AddRange(package.Chunks.OfType<Types.entSlotComponent>().Where(c => !components.Contains(c)).ToList());
        }

        return components;
    }

    /// <summary>zetatech_atlus.app or zetatech_atlus__basic.app for av_zetatech_atlus (the name, or its end after "_").</summary>
    private static bool IsNamedAfter(string vehicle, string appPath)
    {
        var name = Path.GetFileNameWithoutExtension(appPath);
        var cut = name.IndexOf("__", StringComparison.Ordinal);
        if (cut > 0)
        {
            name = name[..cut];
        }

        return name.Length > 0 &&
               (vehicle.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                vehicle.EndsWith("_" + name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// One body per appearance: the meshes of its components and of its parts (partsValues: a car's body, doors, hood,
    /// wheels... are .ent files of their own). The appearance named "default" first.
    /// </summary>
    private BodyPreset[] VehiclePresets(IReadOnlyList<string> foundAppPaths, string? entityPath, string? prefix = null,
        bool onlyEntityAppearances = false)
    {
        var bones = _joints.Select(j => j.Name).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entity = ReadEntity(entityPath);
        var entitySlots = EntitySlotComponents(entity);

        // the .app files the vehicle's .ent uses first (yaiba_kusanagi_basic.app for v_sportbike1_yaiba_kusanagi)
        var appPaths = ((IEnumerable<Types.entTemplateAppearance>?)entity?.Appearances ?? [])
            .Select(a => a.AppearanceResource.DepotPath.GetResolvedText())
            .OfType<string>()
            .Where(n => n.Length > 0)
            .Concat(onlyEntityAppearances ? [] : foundAppPaths)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxVehicleApps)
            .ToList();

        // an entity found by its rig: only the appearances it names, per .app
        var entityAppearances = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (onlyEntityAppearances && entity is not null)
        {
            foreach (var appearance in entity.Appearances)
            {
                if (appearance.AppearanceResource.DepotPath.GetResolvedText() is { Length: > 0 } app &&
                    appearance.AppearanceName.GetResolvedText() is { Length: > 0 } name)
                {
                    if (!entityAppearances.TryGetValue(app, out var names))
                    {
                        entityAppearances[app] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    }

                    names.Add(name);
                }
            }
        }
        var presets = new List<BodyPreset>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var partComponents = new Dictionary<string, List<Types.entIComponent>>(StringComparer.OrdinalIgnoreCase);

        // the entity's own components: in the game they come with every appearance (mws_pac_06_trauma_av_3's front
        // police lights); on their own only for an entity without appearances
        List<Types.entIComponent> ownComponents = entity is not null ? EntityComponents(entity) : [];
        foreach (var appPath in appPaths)
        {
            if (Parent.GetFileFromDepotPathOrCache(appPath)?.RootChunk is not Types.appearanceAppearanceResource app)
            {
                continue;
            }

            foreach (var handle in app.Appearances)
            {
                if (handle.Chunk is not { } definition ||
                    (entityAppearances.TryGetValue(appPath, out var named) &&
                     !named.Contains(definition.Name.GetResolvedText() ?? "")))
                {
                    continue;
                }

                var (meshes, placements) = AppearanceMeshes(
                    [.. ownComponents, .. AppearanceComponents(definition, partComponents)], entitySlots, bones);
                if (meshes.Length == 0)
                {
                    continue;
                }

                var appearanceName = appPaths.Count > 1
                    ? $"{Path.GetFileNameWithoutExtension(appPath)}: {definition.Name.GetResolvedText()}"
                    : definition.Name.GetResolvedText() ?? "?";
                var preset = new BodyPreset(prefix is null ? appearanceName : $"{prefix}: {appearanceName}", meshes)
                {
                    Placements = placements,
                };

                // the same meshes as another appearance: one entry is enough
                if (seen.Add(preset.Paths))
                {
                    presets.Add(preset);
                }
            }
        }

        // an entity without appearances (a prop): its own meshes, unless they are only effects (q115_av_smasher_temp:
        // a spotlight beam, no vehicle)
        if (presets.Count == 0 && entity is not null && entityPath is not null)
        {
            var (ownMeshes, ownPlacements) = AppearanceMeshes(ownComponents, entitySlots, bones);
            if (ownMeshes.Length > 0 && !ownMeshes.All(m => m.Contains(@"\fx\", StringComparison.OrdinalIgnoreCase)))
            {
                presets.Add(new BodyPreset(prefix ?? Path.GetFileNameWithoutExtension(entityPath), ownMeshes) { Placements = ownPlacements });
            }
        }

        return
        [
            .. presets.Where(p => p.Name.EndsWith("default", StringComparison.OrdinalIgnoreCase)),
            .. presets.Where(p => !p.Name.EndsWith("default", StringComparison.OrdinalIgnoreCase)),
        ];
    }

    /// <summary>An appearance's components, then its parts' (each part read once).</summary>
    private List<Types.entIComponent> AppearanceComponents(Types.appearanceAppearanceDefinition definition,
        Dictionary<string, List<Types.entIComponent>> partComponents)
    {
        var components = new List<Types.entIComponent>();
        if (definition.CompiledData?.Data is RedPackage package)
        {
            components.AddRange(package.Chunks.OfType<Types.entIComponent>());
        }

        foreach (var part in definition.PartsValues)
        {
            if (part.Resource.DepotPath.GetResolvedText() is not { Length: > 0 } partPath)
            {
                continue;
            }

            if (!partComponents.TryGetValue(partPath, out var ofPart))
            {
                ofPart = [];
                try
                {
                    if (Parent.GetFileFromDepotPathOrCache(partPath)?.RootChunk is Types.entEntityTemplate template)
                    {
                        ofPart.AddRange(template.Components);
                        if (template.CompiledData.Data is RedPackage partPackage)
                        {
                            ofPart.AddRange(partPackage.Chunks.OfType<Types.entIComponent>().Where(c => !ofPart.Contains(c)).ToList());
                        }
                    }
                }
                catch (Exception ex)
                {
                    _loggerService.Warning($"Animation preview: the part {partPath} could not be read ({ex.Message})");
                }

                partComponents[partPath] = ofPart;
            }

            components.AddRange(ofPart);
        }

        return components;
    }

    /// <summary>
    /// The meshes of the mesh components, without the appearance's proxy (a low detail copy of the whole vehicle).
    /// A skinned component's mesh follows the rig's bones; a rigid one's sits where its parent puts it.
    /// </summary>
    private static (string[] Meshes, Dictionary<string, MeshPlacement[]> Placements) AppearanceMeshes(
        List<Types.entIComponent> components, List<Types.entIComponent> entitySlots, HashSet<string> bones,
        IReadOnlyDictionary<string, NMatrix>? rest = null)
    {
        // the appearance's components, then the vehicle's own slots (vehicle_slots: bumper_front -> bumper_front_b)
        var byName = new Dictionary<string, Types.entIComponent>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in components.Concat(entitySlots))
        {
            if (component.Name.GetResolvedText() is { Length: > 0 } name)
            {
                byName.TryAdd(name, component);
            }
        }

        var meshes = new List<string>();
        var placements = new Dictionary<string, List<MeshPlacement>>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in components)
        {
            if (component is not Types.IRedMeshComponent meshComponent ||
                component is Types.entAppearanceProxyMeshComponent ||
                IsDisabled(component) ||
                meshComponent.Mesh.DepotPath.GetResolvedText() is not { } path ||
                !path.EndsWith(".mesh", StringComparison.OrdinalIgnoreCase) ||
                path.Contains(@"\proxy\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!meshes.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                meshes.Add(path);
            }

            if (component is Types.entSkinnedMeshComponent)
            {
                continue;
            }

            if (!placements.TryGetValue(path, out var at))
            {
                placements[path] = at = [];
            }

            at.Add(PlacementOf(component, byName, bones, 0, rest));
        }

        return ([.. meshes], placements.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Where a component sits: its local transform, on what its parent transform binds it to: a slot (a bone of the
    /// rig, at the slot's offset), a bone of the rig by name, or another component (a door's window, stickers and
    /// shadow follow the door). A parent that is not among the appearance's components (the vehicle's own vehicle_slots,
    /// in its .ent) is taken as a slot named like the bone.
    /// </summary>
    /// <remarks>
    /// <paramref name="rest"/>: where the bones of the entity's own rig are at rest (a prop's), for slots and bones
    /// that are not in <paramref name="bones"/>: placed relative to the entity's root then.
    /// </remarks>
    private static MeshPlacement PlacementOf(Types.entIComponent component,
        Dictionary<string, Types.entIComponent> byName, HashSet<string> bones, int depth,
        IReadOnlyDictionary<string, NMatrix>? rest = null)
    {
        var local = component is Types.entIPlacedComponent placed ? MatrixOf(placed.LocalTransform) : NMatrix.Identity;
        if (depth > 16 || component is not Types.entIPlacedComponent { ParentTransform.Chunk: Types.entHardTransformBinding binding })
        {
            return new MeshPlacement(null, local);
        }

        var slot = binding.SlotName.GetResolvedText();
        if (slot is null or "" or "None")
        {
            slot = null;
        }

        var parentName = binding.BindName.GetResolvedText() ?? "";
        if (!byName.TryGetValue(parentName, out var parent))
        {
            return new MeshPlacement(slot is not null && bones.Contains(slot) ? slot : null, local);
        }

        if (parent is Types.entSlotComponent slots && slot is not null &&
            slots.Slots.FirstOrDefault(s => s.SlotName.GetResolvedText() == slot) is { } entSlot)
        {
            var offset = MatrixOf(entSlot.RelativeRotation, entSlot.RelativePosition.X, entSlot.RelativePosition.Y,
                entSlot.RelativePosition.Z);
            var bone = entSlot.BoneName.GetResolvedText();
            if (bone is not null && bones.Contains(bone))
            {
                return new MeshPlacement(bone, local * offset);
            }

            var onSlots = PlacementOf(slots, byName, bones, depth + 1, rest);
            if (bone is not null && rest is not null && rest.TryGetValue(bone, out var boneRest))
            {
                // A prop keeps its rest placement and the joint whose animation replaces it.
                return new MeshPlacement(bone, local * offset * boneRest * onSlots.Local);
            }

            return onSlots with { Local = local * offset * onSlots.Local };
        }

        // an animated component: a bone of the vehicle's rig by name, else where the component itself sits
        if (parent is Types.entAnimatedComponent && slot is not null && bones.Contains(slot))
        {
            return new MeshPlacement(slot, local);
        }

        var onParent = PlacementOf(parent, byName, bones, depth + 1, rest);
        if (parent is Types.entAnimatedComponent && slot is not null && rest is not null && rest.TryGetValue(slot, out var slotBone))
        {
            return new MeshPlacement(slot, local * slotBone * onParent.Local);
        }

        return onParent with { Local = local * onParent.Local };
    }

    /// <summary>A transform in the game's axes (Z up) as a matrix in the preview's (Y up), as the rig export converts it.</summary>
    private static NMatrix MatrixOf(Types.WorldTransform transform) =>
        MatrixOf(transform.Orientation, transform.Position.X, transform.Position.Y, transform.Position.Z);

    private static NMatrix MatrixOf(Types.Quaternion rotation, float x, float y, float z)
    {
        var q = new NQuaternion(rotation.I, rotation.K, -rotation.J, rotation.R);
        q = q.LengthSquared() > 1e-8f ? NQuaternion.Normalize(q) : NQuaternion.Identity;
        return NMatrix.CreateFromQuaternion(q) * NMatrix.CreateTranslation(x, z, -y);
    }

    /// <summary>A component turned off in the entity (isEnabled = false): not shown in the game either.</summary>
    private static bool IsDisabled(Types.entIComponent component) =>
        component.GetType().GetProperty("IsEnabled")?.GetValue(component) is Types.CBool enabled && !enabled;

    /// <summary>All the entity's components: its own and the compiled ones.</summary>
    private static List<Types.entIComponent> EntityComponents(Types.entEntityTemplate template)
    {
        var components = template.Components.ToList();
        if (template.CompiledData.Data is RedPackage package)
        {
            components.AddRange(package.Chunks.OfType<Types.entIComponent>().Where(c => !components.Contains(c)).ToList());
        }

        return components;
    }

    /// <summary>
    /// The .ent files that may use a prop's rig: beside its folder and named like it
    /// (base\items\quest\q302__old_phone.ent for q302__old_phone\q302__old_phone_skeleton.rig), then the ones the
    /// resources database has using the rig, then the ones in its folder.
    /// </summary>
    private List<string> PropEntityPaths(string rigPath)
    {
        var folder = Path.GetDirectoryName(rigPath);
        var parent = folder is null ? null : Path.GetDirectoryName(folder);
        if (folder is null || parent is null)
        {
            return [];
        }

        var name = Path.GetFileName(folder);
        var beside = parent + @"\" + name;
        List<string> users;
        try
        {
            users = DbUsers(rigPath)?.Where(n => n.EndsWith(".ent", StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: the resources database could not be searched ({ex.Message})");
            users = [];
        }

        var nearby = _archiveManager.Search(beside.ToLowerInvariant(), ArchiveManagerScope.Everywhere)
            .Select(f => f.FileName)
            .Where(n => n.EndsWith(".ent", StringComparison.OrdinalIgnoreCase) &&
                        (n.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase) ||
                         (n.StartsWith(beside, StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(Path.GetDirectoryName(n), parent, StringComparison.OrdinalIgnoreCase))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return nearby.Where(n => n.Equals(beside + ".ent", StringComparison.OrdinalIgnoreCase))
            .Concat(users)
            .Concat(nearby)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    /// <summary>The first of these entities whose animated component has this rig.</summary>
    private string? PropEntityPath(IEnumerable<string> candidates, string rigPath)
    {
        foreach (var path in candidates)
        {
            if (ReadEntity(path) is { } entity &&
                EntityComponents(entity).OfType<Types.entAnimatedComponent>()
                    .Any(a => string.Equals(a.Rig.DepotPath.GetResolvedText(), rigPath, StringComparison.OrdinalIgnoreCase)))
            {
                return path;
            }
        }

        return null;
    }
}
