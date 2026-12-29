using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.RED4.Types;
using WolvenKit.App.Helpers;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A workspot item event of a clip: an equip (held, on the slot's bone with the action's custom offset) or an unequip.
/// </summary>
public sealed record AnimationPropChange(double Time, bool Held, string? Bone, NMatrix Offset, string? ItemId = null,
    string? ItemRecord = null);

/// <summary>
/// Props held or carried in the animation (a weapon, a bottle, a phone...), entered as "path @ bone rot X Y Z pos X Y Z".
/// The path is a mesh, or a prop's .ent: its meshes where its components put them (its slots, on its own rig's bones at
/// rest). The prop's root goes on the bone, as a scene attaches a prop to a performer's slot (AttachPropToPerformer:
/// WeaponRight / WeaponLeft, the slot on the bone of the same name); rot (degrees) and pos (meters) are a custom offset in
/// the game's axes, as the scene's customOffsetRot / customOffsetPos. Without a bone, where the clip's own equip
/// actions put the item (their slot's bone, with their custom offset; a copy per slot, shown while that slot holds it),
/// else the right hand's weapon slot. Kept for the other animations and bodies of the tab.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>The bones a prop goes on without one entered, the first the rig has.</summary>
    private static readonly string[] s_propBones = ["WeaponRight", "RightHand", "r_hand", "Hand_R"];

    /// <summary>"path @ bone rot X Y Z pos X Y Z; path; ..."</summary>
    [ObservableProperty] private string _propMeshes = "";

    partial void OnPropMeshesChanged(string value)
    {
        RefreshCaptureBake();
        // an entered prop takes the found ones' place on its bone
        UpdatePropsSource();
        _ = BuildBodyAsync();
    }

    /// <summary>The slots the body's props were placed for (the clip's equip slots then), to build again on a change.</summary>
    private string _builtPropSlots = "";

    /// <summary>The clip's equip slots: bone and offset, each once, in their order in the clip.</summary>
    private static List<(string Bone, NMatrix Offset)> PropSlotsOf(AnimationPreviewClip? clip)
    {
        var slots = new List<(string Bone, NMatrix Offset)>();
        foreach (var change in clip?.PropChanges ?? [])
        {
            if (change is { Held: true, Bone: { } bone } && !slots.Any(s => s.Bone == bone && s.Offset.Equals(change.Offset)))
            {
                slots.Add((bone, change.Offset));
            }
        }

        return slots;
    }

    private static string KeyOf(List<(string Bone, NMatrix Offset)> slots) =>
        string.Join("|", slots.Select(s => $"{s.Bone}:{s.Offset}"));

    /// <summary>Another clip: the props built again when it equips them on other slots.</summary>
    private void UpdatePropSlots()
    {
        UpdatePropsSource();
        if (PropsKey() != _builtPropSlots)
        {
            _ = BuildBodyAsync();
        }
    }

    /// <summary>What the props were built for: the clip's equip slots and the found props held in it.</summary>
    private string PropsKey() =>
        (UsePhotoMode ? "photo:" : "") + KeyOf(PropSlotsOf(SelectedClip)) + "#" + string.Join("|", FoundPropsFor(SelectedClip).Select(p => p.Entry)) +
        // timed props (found, or entered in their place): their windows are the clip's own
        (_foundProps.Any(p => p.Windows is not null) ? "#" + SelectedClip?.Name : "");

    /// <summary>The entered props' meshes, placed on their bones, and the entries that could not be used.</summary>
    private (List<(CMesh Mesh, bool IsFeet, (int Joint, NMatrix Local)[] Placements)> Props, List<int> Groups, List<string> Missing, List<NMatrix[]?> Corrections)
        PropMeshesFor(IReadOnlyDictionary<string, int> jointIndices)
    {
        var props = new List<(CMesh, bool, (int, NMatrix)[])>();
        var groups = new List<int>();
        var corrections = new List<NMatrix[]?>();
        var missing = new List<string>();
        var defaultBone = s_propBones.FirstOrDefault(jointIndices.ContainsKey);
        var slots = UsePhotoMode ? [] : PropSlotsOf(SelectedClip);
        _builtPropSlots = PropsKey();

        // the ones entered, then the ones found for this animation (with when they are held in it, if known)
        var clipName = SelectedClip?.Name ?? "";
        var tracksOf = new Dictionary<string, List<AnimationPropTrack>>(StringComparer.OrdinalIgnoreCase);
        foreach (var found in FoundPropsFor(SelectedClip))
        {
            if (found.Windows == null || !found.Windows.TryGetValue(clipName, out var windows)) continue;
            if (!tracksOf.TryGetValue(found.Entry, out var tracks)) tracksOf[found.Entry] = tracks = [];
            tracks.Add(new(windows, found.Motion));
        }

        // an entered prop that stands in for found ones (one's own bottle for a scene's can) is held when they were
        var entered = PropMeshes.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var entry in entered)
        {
            var replaced = FoundPropsReplacedBy(entry, SelectedClip).ToList();
            if (replaced.Count > 0 && replaced.All(r => r.Windows?.ContainsKey(clipName) == true))
            {
                tracksOf.TryAdd(entry, [.. replaced.Select(r => new AnimationPropTrack(r.Windows![clipName], r.Motion))]);
            }
        }

        var entries = entered
            .Concat(FoundPropsFor(SelectedClip).Select(p => p.Entry))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        _propWindows = [];
        foreach (var entry in entries)
        {
            if (!TryParseProp(entry, null, out var path, out var bone, out var offset))
            {
                missing.Add($"{entry} (rot / pos take three numbers)");
                continue;
            }

            if (path.Length == 0)
            {
                continue;
            }

            // where it goes: the bone entered; else each of the clip's equip slots; else the default bone
            var name = System.IO.Path.GetFileName(path);
            var targets = new List<(int Joint, NMatrix Offset, int Group)>();
            if (tracksOf.TryGetValue(entry, out var synced) && synced.All(t => t.Motion is { Attached: false }))
            {
                targets.Add((0, offset, -1));
            }
            else if (bone is not null)
            {
                if (jointIndices.TryGetValue(bone, out var joint))
                {
                    targets.Add((joint, offset, -1));
                }
            }
            else if (slots.Count > 0)
            {
                for (var i = 0; i < slots.Count; i++)
                {
                    if (jointIndices.TryGetValue(slots[i].Bone, out var joint))
                    {
                        targets.Add((joint, offset * slots[i].Offset, i));
                    }
                }
            }
            else if (defaultBone is not null && jointIndices.TryGetValue(defaultBone, out var joint))
            {
                targets.Add((joint, offset, -1));
            }

            if (targets.Count == 0)
            {
                var wanted = bone ?? (slots.Count > 0 ? string.Join(" / ", slots.Select(s => s.Bone)) : defaultBone);
                missing.Add($"{name} (no bone {wanted ?? "for it"})");
                continue;
            }

            List<(CMesh Mesh, MeshPlacement[] Locals, NMatrix[]? Corrections)> placed;
            var (file, look) = SplitLook(path);
            if (file.EndsWith(".ent", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                placed = file.EndsWith(".ent", StringComparison.OrdinalIgnoreCase)
                    ? PropEntityMeshes(file, look)
                    : PropAppearanceMeshes(file, look);
                if (placed.Count == 0)
                {
                    missing.Add($"{name} (no meshes found in it)");
                }
            }
            else if (FindMesh(path).Mesh is { } single)
            {
                placed = [(single, [new MeshPlacement(null, NMatrix.Identity)], null)];
            }
            else
            {
                missing.Add(name);
                continue;
            }

            // timed in this animation (a scene's attach / detach): its own group, shown in its windows
            if (tracksOf.TryGetValue(entry, out var tracks))
            {
                var first = TimedGroup + _propWindows.Count;
                _propWindows.AddRange(tracks);
                targets = [.. targets.SelectMany(t => tracks.Select((_, i) => (t.Joint, t.Offset, first + i)))];
            }

            foreach (var (joint, at, group) in targets)
            {
                foreach (var (mesh, locals, bind) in placed)
                {
                    var timed = group >= TimedGroup ? _propWindows[group - TimedGroup] : null;
                    foreach (var parts in locals.GroupBy(l => timed?.Motion == null ? null : l.Bone))
                    {
                        var partGroup = group;
                        if (timed != null && parts.Key != null)
                        {
                            partGroup = TimedGroup + _propWindows.Count;
                            _propWindows.Add(timed with { Bone = parts.Key });
                        }
                        props.Add((mesh, false, parts.Select(l => (joint, l.Local * at)).ToArray()));
                        corrections.Add(bind);
                        groups.Add(UsePhotoMode && entry == _photoProp?.Entry ? PhotoGroup : partGroup);
                    }
                }
            }
        }

        return (props, groups, missing, corrections);
    }

    /// <summary>"path @ bone rot X Y Z pos X Y Z" (all but the path optional); false for a malformed rot / pos.</summary>
    private static bool TryParseProp(string entry, string? defaultBone, out string path, out string? bone, out NMatrix offset)
    {
        offset = NMatrix.Identity;

        // the path, then the rest: after '@', or from " rot " / " pos " when no bone is written
        var at = entry.LastIndexOf('@');
        string head;
        string tail;
        if (at >= 0)
        {
            head = entry[..at];
            tail = entry[(at + 1)..];
        }
        else
        {
            var start = new[] { " rot ", " pos " }
                .Select(k => entry.IndexOf(k, StringComparison.OrdinalIgnoreCase))
                .Where(i => i >= 0)
                .DefaultIfEmpty(entry.Length)
                .Min();
            head = entry[..start];
            tail = entry[start..];
        }

        path = head.Trim().Trim('"');
        var tokens = tail.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        bone = defaultBone;
        if (tokens.Length > 0 && !IsKeyword(tokens[0]))
        {
            bone = tokens[0];
            index = 1;
        }

        var rotation = NVector3.Zero;
        var position = NVector3.Zero;
        while (index < tokens.Length)
        {
            if (!IsKeyword(tokens[index]) || index + 3 >= tokens.Length ||
                !TryNumber(tokens[index + 1], out var x) || !TryNumber(tokens[index + 2], out var y) ||
                !TryNumber(tokens[index + 3], out var z))
            {
                return false;
            }

            if (tokens[index].Equals("rot", StringComparison.OrdinalIgnoreCase))
            {
                rotation = new NVector3(x, y, z);
            }
            else
            {
                position = new NVector3(x, y, z);
            }

            index += 4;
        }

        offset = new WolvenKit.App.Helpers.PhotoPropTransform(position, rotation).Matrix;
        return true;

        static bool IsKeyword(string token) =>
            token.Equals("rot", StringComparison.OrdinalIgnoreCase) || token.Equals("pos", StringComparison.OrdinalIgnoreCase);

        static bool TryNumber(string token, out float value) =>
            float.TryParse(token.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>"path#look": the file and the appearance asked for (a weapon's .app: w_..._grad.app#panam).</summary>
    private static (string File, string? Look) SplitLook(string path)
    {
        var hash = path.LastIndexOf('#');
        return hash > 0 && hash < path.Length - 1 ? (path[..hash], path[(hash + 1)..]) : (path.TrimEnd('#'), null);
    }

    /// <summary>A prop .ent's meshes, each where its components put it relative to the entity's root.</summary>
    private List<(CMesh Mesh, MeshPlacement[] Locals, NMatrix[]? Corrections)> PropEntityMeshes(string entityPath, string? look = null)
    {
        if (ReadEntity(entityPath) is not { } entity)
        {
            return [];
        }

        // its own components, and its appearance's (an item's mesh is in its .app)
        var components = EntityComponents(entity);
        components.AddRange(DefaultAppearanceComponents(entity, look));
        return PropMeshesOf(components, EntitySlotComponents(entity));
    }

    /// <summary>
    /// A look of an .app (a weapon's: every part of it already in each appearance, the receiver, barrel, magazine and
    /// scope on their own rigs), else its default one.
    /// </summary>
    private List<(CMesh Mesh, MeshPlacement[] Locals, NMatrix[]? Corrections)> PropAppearanceMeshes(string appPath, string? look)
    {
        if (Parent.GetFileFromDepotPathOrCache(appPath)?.RootChunk is not appearanceAppearanceResource app ||
            AppearanceNamed(app, look) is not { } definition)
        {
            return [];
        }

        return PropMeshesOf(AppearanceComponents(definition, new Dictionary<string, List<entIComponent>>(StringComparer.OrdinalIgnoreCase)), []);
    }

    /// <summary>
    /// An .app's appearance of that name, or (tag:Panam_Grad) with one of those visual tags, as an item's visualTags pick
    /// it; else its default one, else its first.
    /// </summary>
    private static appearanceAppearanceDefinition? AppearanceNamed(appearanceAppearanceResource app, string? name)
    {
        var definitions = app.Appearances.Select(h => h.Chunk).OfType<appearanceAppearanceDefinition>().ToList();
        return (TagsOf(name) is { } tags ? definitions.FirstOrDefault(d => HasTag(d, tags)) : null) ??
               definitions.FirstOrDefault(d => string.Equals(d.Name.GetResolvedText(), name, StringComparison.OrdinalIgnoreCase)) ??
               definitions.FirstOrDefault(d => d.Name.GetResolvedText() == "default") ??
               definitions.FirstOrDefault();
    }

    /// <summary>The visual tags of a look written tag:A+B, else null (a look by name).</summary>
    private static string[]? TagsOf(string? look) =>
        look is not null && look.StartsWith("tag:", StringComparison.OrdinalIgnoreCase)
            ? look[4..].Split('+', StringSplitOptions.RemoveEmptyEntries)
            : null;

    private static bool HasTag(appearanceAppearanceDefinition definition, string[] tags) =>
        definition.VisualTags.Tags.Any(t => tags.Contains(t.GetResolvedText(), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The meshes of a prop's components, each where they put it relative to its root; without the shadow casters
    /// (..._shadow.mesh) and the meshes hidden by default (a weapon's spare magazine: its visibility parameter
    /// showMagazineReload is 0 until a reload).
    /// </summary>
    private List<(CMesh Mesh, MeshPlacement[] Locals, NMatrix[]? Corrections)> PropMeshesOf(List<entIComponent> components, List<entIComponent> slots)
    {
        var result = new List<(CMesh, MeshPlacement[], NMatrix[]?)>();
        var hiddenParameters = components.OfType<entAnimatedComponent>()
            .SelectMany(a => a.AnimParameters)
            .Where(p => (float)p.DefaultValue == 0f)
            .Select(p => p.ParameterName.GetResolvedText())
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        components = components
            .Where(c => !(c is IRedMeshComponent meshComponent &&
                          meshComponent.Mesh.DepotPath.GetResolvedText() is { } meshPath &&
                          meshPath.EndsWith("_shadow.mesh", StringComparison.OrdinalIgnoreCase)) &&
                        !(c is entSkinnedMeshComponent skinned &&
                          skinned.VisibilityAnimationParam.GetResolvedText() is { Length: > 0 } parameter &&
                          hiddenParameters.Contains(parameter)))
            .ToList();

        var rest = new Dictionary<string, NMatrix>(StringComparer.OrdinalIgnoreCase);
        var rigs = new Dictionary<string, (string? Root, Dictionary<string, NMatrix> Bones)>(StringComparer.OrdinalIgnoreCase);
        foreach (var animated in components.OfType<entAnimatedComponent>())
        {
            if (Parent.GetFileFromDepotPathOrCache(animated.Rig.DepotPath)?.RootChunk is animRig rig)
            {
                var bones = new Dictionary<string, NMatrix>(StringComparer.OrdinalIgnoreCase);
                AddRestBones(rig, bones);
                foreach (var (bone, transform) in bones)
                {
                    rest.TryAdd(bone, transform);
                }
                if (animated.Name.GetResolvedText() is { Length: > 0 } name)
                {
                    var root = rig.BoneNames.Count > 0 ? rig.BoneNames[0].GetResolvedText() : null;
                    rigs.TryAdd(name, (root, bones));
                }
            }
        }

        var partOffsets = PartOffsets(components, rigs);
        var skinnedAt = new Dictionary<string, (NMatrix Offset, string Part)>(StringComparer.OrdinalIgnoreCase);
        foreach (var skinned in components.OfType<entSkinnedMeshComponent>())
        {
            if (skinned.Mesh.DepotPath.GetResolvedText() is { } meshPath &&
                skinned.Skinning?.Chunk?.BindName.GetResolvedText() is { } part &&
                partOffsets.TryGetValue(part, out var offset))
            {
                skinnedAt.TryAdd(meshPath, (offset, part));
            }
        }

        var (meshes, placements) = AppearanceMeshes(components, slots, [], rest);
        foreach (var path in meshes)
        {
            if (FindMesh(path).Mesh is { } mesh)
            {
                if (placements.TryGetValue(path, out var at))
                {
                    result.Add((mesh, at, null));
                    continue;
                }

                var local = NMatrix.Identity;
                NMatrix[]? bind = null;
                if (skinnedAt.TryGetValue(path, out var placement))
                {
                    local = placement.Offset;
                    // Skin the part in its own rig space before attaching it to the weapon.
                    // Shared bone names across parts cannot use the merged rest dictionary.
                    if (path.Contains(@"\weapons\firearms\", StringComparison.OrdinalIgnoreCase) &&
                        rigs.TryGetValue(placement.Part, out var rig))
                    {
                        bind = RDTMeshViewModel.PropRestCorrections(mesh, rig.Bones);
                    }
                }
                result.Add((mesh, [new MeshPlacement(null, local)], bind));
            }
        }

        return result;
    }

    /// <summary>
    /// Where each animated component (a part of a weapon: Receiver, Barrel, Magazine, Scope) is put, relative to the
    /// entity's root: a part's rig starts at its plug bone (mag_plug), which goes on the slot bone of that name in the
    /// rig of the part it is bound to (the barrel's mag_slot), as the parts' meshes sit around their own rig's root.
    /// </summary>
    private static Dictionary<string, NMatrix> PartOffsets(List<entIComponent> components,
        IReadOnlyDictionary<string, (string? Root, Dictionary<string, NMatrix> Bones)> rigs)
    {
        var animated = new Dictionary<string, entAnimatedComponent>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in components.OfType<entAnimatedComponent>())
        {
            if (component.Name.GetResolvedText() is { Length: > 0 } name)
            {
                animated.TryAdd(name, component);
            }
        }

        var offsets = new Dictionary<string, NMatrix>(StringComparer.OrdinalIgnoreCase);
        NMatrix OffsetOf(entAnimatedComponent component, int depth)
        {
            var name = component.Name.GetResolvedText() ?? "";
            if (offsets.TryGetValue(name, out var known))
            {
                return known;
            }

            var offset = NMatrix.Identity;
            if (depth < 16 &&
                component.ParentTransform?.Chunk is entHardTransformBinding binding &&
                binding.BindName.GetResolvedText() is { } parentName &&
                animated.TryGetValue(parentName, out var parent) &&
                !ReferenceEquals(parent, component))
            {
                var onSlot = NMatrix.Identity;
                if (rigs.TryGetValue(name, out var partRig) && partRig.Root is { } root &&
                    root.EndsWith("_plug", StringComparison.OrdinalIgnoreCase) &&
                    rigs.TryGetValue(parentName, out var parentRig) &&
                    parentRig.Bones.TryGetValue(root[..^"_plug".Length] + "_slot", out var slot))
                {
                    onSlot = slot;
                }

                offset = onSlot * OffsetOf(parent, depth + 1);
            }

            offsets[name] = offset;
            return offset;
        }

        foreach (var component in animated.Values)
        {
            OffsetOf(component, 0);
        }

        return offsets;
    }

    /// <summary>The components of the entity's appearance asked for, else its default one (else its first), from its .app.</summary>
    private List<entIComponent> DefaultAppearanceComponents(entEntityTemplate entity, string? look = null)
    {
        appearanceAppearanceDefinition? Definition(entTemplateAppearance appearance) =>
            Parent.GetFileFromDepotPathOrCache(appearance.AppearanceResource.DepotPath)?.RootChunk is appearanceAppearanceResource app
                ? AppearanceNamed(app, appearance.AppearanceName.GetResolvedText())
                : null;

        // the look asked for: (tag:...) the appearance whose .app definition has the tag, or one of that name;
        // else the default one, else the first
        appearanceAppearanceDefinition? definition = null;
        if (TagsOf(look) is { } tags)
        {
            definition = entity.Appearances.Select(Definition).FirstOrDefault(d => d is not null && HasTag(d, tags));
        }

        if (definition is null)
        {
            var appearance = entity.Appearances.FirstOrDefault(a => string.Equals(a.Name.GetResolvedText(), look, StringComparison.OrdinalIgnoreCase)) ??
                             entity.Appearances.FirstOrDefault(a => a.Name.GetResolvedText() == entity.DefaultAppearance.GetResolvedText()) ??
                             entity.Appearances.FirstOrDefault();
            definition = appearance is null ? null : Definition(appearance);
        }

        return definition is null
            ? []
            : AppearanceComponents(definition, new Dictionary<string, List<entIComponent>>(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// When the clip's workspot item events (animAnimEvent_WorkspotItem) equip or unequip an item.
    /// </summary>
    private static IReadOnlyList<AnimationPropChange> PropChangesOf(animEventsContainer? container)
    {
        if (container is null)
        {
            return [];
        }

        var changes = new List<AnimationPropChange>();
        foreach (var item in container.Events.Select(h => h.Chunk).OfType<animAnimEvent_WorkspotItem>())
        {
            var time = (uint)item.StartFrame / FramesPerSecond;
            foreach (var action in item.Actions.Select(h => h.Chunk))
            {
                var change = action switch
                {
                    workEquipPropToSlotAction a => new AnimationPropChange(time, true, SlotBone(a.ItemSlot),
                        (Enums.workPropAttachMethod)a.AttachMethod == Enums.workPropAttachMethod.Custom
                            ? OffsetOf(a.CustomOffsetPos, a.CustomOffsetRot)
                            : NMatrix.Identity,
                        a.ItemId.GetResolvedText()),
                    workEquipItemToSlotAction a => new AnimationPropChange(time, true, SlotBone(a.ItemSlot), NMatrix.Identity,
                        ItemRecord: Record(a.Item)),
                    workEquipInventoryWeaponAction a => new AnimationPropChange(time, true, SlotBone(a.FallbackSlot), NMatrix.Identity,
                        ItemRecord: Record(a.FallbackItem)),
                    workUnequipPropAction or workUnequipItemAction or workUnequipFromSlotAction =>
                        new AnimationPropChange(time, false, null, NMatrix.Identity),
                    _ => null,
                };
                if (change is not null)
                {
                    changes.Add(change);
                }
            }
        }

        return [.. changes.OrderBy(c => c.Time)];
    }

    private static string? Record(TweakDBID record) => record.GetResolvedText() is { Length: > 0 } text && text != "None" ? text : null;

    /// <summary>A slot's bone: AttachmentSlots.WeaponRight -> WeaponRight (a character's slots sit on bones so named).</summary>
    private static string? SlotBone(TweakDBID slot) => SlotBone(slot.GetResolvedText());

    /// <summary>A slot's bone from its name (a TweakDB slot, or a scene's slot name).</summary>
    private static string? SlotBone(string? text)
    {
        if (string.IsNullOrEmpty(text) || text == "None")
        {
            return null;
        }

        var dot = text.LastIndexOf('.');
        return dot >= 0 ? text[(dot + 1)..] : text;
    }

    /// <summary>A custom offset (the game's axes) as a local transform in the preview's.</summary>
    private static NMatrix OffsetOf(Vector3 position, Quaternion rotation)
    {
        var q = new NQuaternion(rotation.I, rotation.K, -rotation.J, rotation.R);
        q = q.LengthSquared() > 1e-8f ? NQuaternion.Normalize(q) : NQuaternion.Identity;
        return NMatrix.CreateFromQuaternion(q) * NMatrix.CreateTranslation(position.X, position.Z, -position.Y);
    }

    [ObservableProperty] private bool _showPropsBeforePickup;
    [ObservableProperty] private bool _keepReleasedPropsVisible;

    partial void OnShowPropsBeforePickupChanged(bool value) => SkinBody();
    partial void OnKeepReleasedPropsVisibleChanged(bool value) => SkinBody();

    private const int TimedGroup = 1000;
    private List<AnimationPropTrack> _propWindows = [];

    private IEnumerable<(double From, double To, int Slot)> EquipWindows()
    {
        if (SelectedClip is not { PropChanges: { Count: > 0 } changes })
        {
            yield return (0, double.PositiveInfinity, 0);
            yield break;
        }

        var slots = PropSlotsOf(SelectedClip);
        double? start = changes[0].Held ? null : 0;
        var slot = 0;
        foreach (var change in changes)
        {
            if (start.HasValue) yield return (start.Value, change.Time, slot);
            start = change.Held ? change.Time : null;
            if (change is { Held: true, Bone: { } bone })
            {
                slot = Math.Max(0, slots.FindIndex(s => s.Bone == bone && s.Offset.Equals(change.Offset)));
            }
        }
        if (start.HasValue) yield return (start.Value, double.PositiveInfinity, slot);
    }

    private Func<int, int, NMatrix?> PropWorldAt(double time, NMatrix[] current)
    {
        if (UsePhotoMode) return (_, joint) => current[joint];

        var equip = AnimationPropTimeline.At(EquipWindows(), time, FramesPerSecond,
            ShowPropsBeforePickup, KeepReleasedPropsVisible);
        IReadOnlyList<int> groups = _body?.PropGroups ?? [];
        // Share boundary poses across mesh components for this render only. Seeking, changing
        // clips or editing a hand never reuses a pose sampled from a previous render.
        Dictionary<double, (NMatrix[] World, bool[] Done)>? samples = null;
        NMatrix Sample(int joint, double at)
        {
            samples ??= new();
            if (!samples.TryGetValue(at, out var frame))
            {
                frame = (new NMatrix[current.Length], new bool[current.Length]);
                samples.Add(at, frame);
                if (_rigGraph != null && ShowRigGraph)
                {
                    for (var i = 0; i < current.Length; i++)
                        World(i, (float)at, frame.World, frame.Done);
                    ApplyRigGraph(frame.World);
                }
            }
            return World(joint, (float)at, frame.World, frame.Done);
        }

        return (index, joint) =>
        {
            if ((uint)joint >= current.Length) return null;
            var group = index < groups.Count ? groups[index] : -1;
            var sample = equip;
            if (group >= TimedGroup)
            {
                if (group - TimedGroup >= _propWindows.Count) return null;
                var track = _propWindows[group - TimedGroup];
                sample = AnimationPropTimeline.At(track.Windows.Select(w => (w.From, w.To, 0)),
                    time, FramesPerSecond, ShowPropsBeforePickup, KeepReleasedPropsVisible);
                if (track.Motion is { } motion && sample is { } point)
                {
                    var holder = !motion.Attached ? NMatrix.Identity :
                        point.Time == time ? current[joint] : Sample(joint, point.Time);
                    return motion.Sample(track.Bone, point.Time, holder);
                }
            }
            else if (group >= 0 && group != equip?.Slot) return null;

            if (sample is not { } pose) return null;
            if (pose.Time == time) return current[joint];
            return Sample(joint, pose.Time);
        };
    }

    /// <summary>Where a rig's bones are at rest, relative to its root, in the preview's axes.</summary>
    private static void AddRestBones(animRig rig, Dictionary<string, NMatrix> rest)
    {
        var world = new NMatrix[rig.BoneTransforms.Count];
        for (var i = 0; i < world.Length; i++)
        {
            var t = rig.BoneTransforms[i];
            var q = new NQuaternion(t.Rotation.I, t.Rotation.K, -t.Rotation.J, t.Rotation.R);
            q = q.LengthSquared() > 1e-8f ? NQuaternion.Normalize(q) : NQuaternion.Identity;
            var local = NMatrix.CreateFromQuaternion(q) *
                        NMatrix.CreateTranslation(t.Translation.X, t.Translation.Z, -t.Translation.Y);
            var parent = i < rig.BoneParentIndexes.Count ? (int)rig.BoneParentIndexes[i] : -1;
            world[i] = parent >= 0 && parent < i ? local * world[parent] : local;
            if (i < rig.BoneNames.Count && rig.BoneNames[i].GetResolvedText() is { Length: > 0 } name)
            {
                rest.TryAdd(name, world[i]);
            }
        }
    }
}
