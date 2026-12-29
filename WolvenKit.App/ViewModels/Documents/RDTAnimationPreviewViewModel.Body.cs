using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.SharpDX.Core;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.Modkit.RED4.Tools;
using animRig = WolvenKit.RED4.Types.animRig;
using CMesh = WolvenKit.RED4.Types.CMesh;
using DxColor4 = SharpDX.Color4;
using DxVector3 = SharpDX.Vector3;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using rendRenderMeshBlob = WolvenKit.RED4.Types.rendRenderMeshBlob;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// The body of the animation preview: a mesh skinned to the rig on the CPU (no shader changes, so it works for every
/// rig). The default mesh follows the rig (NPC or player body); any mesh can be entered instead.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    private const string PlayerWoman = @"base\characters\common\player_base_bodies\player_female_average\";
    private const string PlayerMan = @"base\characters\common\player_base_bodies\player_man_average\";

    // The female player's body has its feet shaped for heels. The flat feet are a separate mesh (l0_..cs_flat); while
    // it is shown, the body's own feet are hidden (see SkinnedBody.Build), so switching it off shows the heels' feet.
    private static readonly string[] s_playerWomanTpp =
    [
        PlayerWoman + @"t0_000_pwa_base__full.mesh",
        PlayerWoman + @"arms_hq\a0_000_pwa_base_hq__l.mesh",
        PlayerWoman + @"arms_hq\a0_000_pwa_base_hq__r.mesh",
        @"base\characters\head\player_base_heads\player_female_average\h0_000_pwa_c__basehead\h0_000_pwa_c__basehead.mesh",
    ];

    private static readonly string[] s_playerWomanFpp =
    [
        PlayerWoman + @"fpp\n0_000_pwa_fpp__neck.mesh",
        PlayerWoman + @"fpp\t0_000_pwa_fpp__torso.mesh",
        PlayerWoman + @"fpp\a0_000_pwa_fpp__full_l.mesh",
        PlayerWoman + @"fpp\a0_000_pwa_fpp__full_r.mesh",
    ];

    /// <summary>
    /// Bodies for the game's main rigs, by a part of the rig's file name (the first match wins). The player's body
    /// has no arms: third person adds the arms_hq ones, first person has its own torso, neck and arms
    /// (see the wiki's body cheat sheet).
    /// </summary>
    private static readonly (string RigName, BodyPreset[] Presets)[] s_defaultBodies =
    [
        ("player_woman", [
            new("Third person (TPP)", [.. s_playerWomanTpp, PlayerWoman + @"l0_000_pwa_base__cs_flat.mesh"]),
            new("First person (FPP)", [.. s_playerWomanFpp, PlayerWoman + @"fpp\l0_000_pwa_fpp__cs_flat.mesh"]),
        ]),
        ("player_man", [
            new("Third person (TPP)", [
                PlayerMan + @"t0_000_pma_base__full.mesh",
                PlayerMan + @"arms_hq\a0_000_pma_base_hq__l.mesh",
                PlayerMan + @"arms_hq\a0_000_pma_base_hq__r.mesh",
                @"base\characters\head\player_base_heads\player_man_average\h0_000_pma_c__basehead\h0_000_pma_c__basehead.mesh",
            ]),
            // the male player has no first person torso or arms of his own: only the neck, with the third person
            // body and arms (fpp\ holds just n0_000_pma_fpp__neck.mesh)
            new("First person (FPP)", [
                PlayerMan + @"fpp\n0_000_pma_fpp__neck.mesh",
                PlayerMan + @"t0_000_pma_base__full.mesh",
                PlayerMan + @"arms_hq\a0_000_pma_base_hq__l.mesh",
                PlayerMan + @"arms_hq\a0_000_pma_base_hq__r.mesh",
            ]),
        ]),
    ];

    private const string NpcBodies = @"base\characters\common\base_bodies\";

    /// <summary>
    /// The NPC bodies (paths from the game's base_bodies folders). All of them are offered for every rig that is not
    /// the player's, the one of the rig first: the rigs named after them, the woman ones checked before the man ones
    /// ("woman_base" contains "man_base"). Each with its type's base head.
    /// </summary>
    private static readonly (string[] RigNames, BodyPreset Preset)[] s_npcBodies =
    [
        (["woman_base", "woman_average"], new("NPC woman average (wa)",
            [NpcBodies + @"woman_average\t0_000_wa_base__full.mesh", NpcHead("wa"),
             NpcWomanFlatFeet, NpcWomanPlatformFlatFeet, NpcWomanFlatFeetHq])),
        // its meshes are in woman_average's _old_to_delete folder: left out where a game version no longer has them
        (["woman_fat"], new("NPC woman fat (waf)", [NpcWomanFatBody, NpcHead("waf")])),
        (["woman_small"], new("NPC woman small (ws)",
            [NpcBodies + @"woman_small\t0_000_ws_base__full.mesh", NpcHead("ws")])),
        (["woman_big"], new("NPC woman big (wba)",
            [NpcBodies + @"man_big\t0_000_wba_base__full.mesh", NpcHead("wba")])),
        (["man_base", "man_average"], new("NPC man average (ma)",
            [NpcBodies + @"man_average\t0_000_ma_base__full.mesh", NpcHead("ma")])),
        (["man_big"], new("NPC man big (mb)",
            [NpcBodies + @"man_big\t0_000_mb_base__full.mesh", NpcHead("mb")])),
        // mba's base head folder has only textures: one of its NPC heads instead
        ([], new("NPC man big, alt (mba)", [
            NpcBodies + @"man_big\t0_000_mba_base__full.mesh",
            @"base\characters\head\mba\h0_050_mba_c__middle\h0_050_mba_c__middle.mesh",
        ])),
        (["man_fat"], new("NPC man fat (mf)",
            [NpcBodies + @"man_fat\t0_000_mf_base__full.mesh", NpcHead("mf")])),
        // the massive body has its head in the same mesh
        (["man_massive"], new("NPC man massive (mm)", [NpcBodies + @"man_massive\t0_000_mm_base__full_head.mesh"])),
        (["man_child", "child"], new("NPC child (mc)",
            [NpcBodies + @"man_child\t0_000_mc_base__full.mesh", NpcHead("mc")])),
    ];

    /// <summary>
    /// The average NPC woman's flat feet: the body's feet are shaped for heels like V's, this mesh replaces its
    /// calves and feet submeshes (the same 260 / 396 / 848 vertices). The game keeps it in an _old_to_delete folder,
    /// so it is an optional part: off at first, left out where a game version no longer has it.
    /// </summary>
    // The flat feet are in woman_average's _old_to_delete folder, still used by the game: cs_platform_flat by the crowd
    // appearances (woman_average.app, citizen__*_wa.app), cs_flat_hql by close-ups (Panam's shower).
    private const string NpcWomanFlatFeet = NpcBodies + @"woman_average\_old_to_delete\l0_000_wa_base__cs_flat.mesh";
    private const string NpcWomanPlatformFlatFeet = NpcBodies + @"woman_average\_old_to_delete\l0_000_wa_base__cs_platform_flat.mesh";
    private const string NpcWomanFlatFeetHq = NpcBodies + @"woman_average\_old_to_delete\l0_000_wa_base__cs_flat_hql.mesh";

    private const string NpcWomanFatBody = NpcBodies + @"woman_average\_old_to_delete\t0_000_waf_base__full.mesh";

    /// <summary>Parts off at first (left out where missing).</summary>
    private static readonly HashSet<string> s_optionalParts = new(StringComparer.OrdinalIgnoreCase)
    {
        NpcWomanFlatFeet,
        NpcWomanPlatformFlatFeet,
        NpcWomanFlatFeetHq,
    };

    /// <summary>Parts left out where a game version no longer has them (shown otherwise).</summary>
    private static readonly HashSet<string> s_partsIfPresent = new(StringComparer.OrdinalIgnoreCase)
    {
        NpcWomanFatBody,
    };

    /// <summary>
    /// An NPC body type's base head: head\&lt;type&gt;\h0_000_&lt;type&gt;_c__basehead\h0_000_&lt;type&gt;_c__basehead.mesh. Some
    /// meshes are named without the "_c" (wa's h0_000_wa__basehead.mesh): <see cref="FindMesh"/> tries both.
    /// </summary>
    private static string NpcHead(string type) =>
        $@"base\characters\head\{type}\h0_000_{type}_c__basehead\h0_000_{type}_c__basehead.mesh";

    /// <summary>The mesh at the path; else, for a base head, the one named with or without "_c" before "__basehead".</summary>
    private (string Path, CMesh? Mesh) FindMesh(string path)
    {
        if (Parent.GetFileFromDepotPathOrCache(path)?.RootChunk is CMesh mesh)
        {
            return (path, mesh);
        }

        var name = Path.GetFileName(path);
        var other = name.Contains("_c__basehead", StringComparison.OrdinalIgnoreCase)
            ? name.Replace("_c__basehead", "__basehead", StringComparison.OrdinalIgnoreCase)
            : name.Replace("__basehead", "_c__basehead", StringComparison.OrdinalIgnoreCase);
        if (other != name)
        {
            var otherPath = Path.Combine(Path.GetDirectoryName(path) ?? "", other);
            if (Parent.GetFileFromDepotPathOrCache(otherPath)?.RootChunk is CMesh otherMesh)
            {
                return (otherPath, otherMesh);
            }
        }

        return (path, null);
    }

    /// <summary>One mesh of the body, shown or hidden.</summary>
    public sealed partial class BodyPart(string path, CMesh? mesh) : ObservableObject
    {
        public string Path { get; } = path;

        public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);

        public CMesh? Mesh { get; } = mesh;

        public bool IsFound => Mesh is not null;

        /// <summary>A legs / feet mesh: one of them is shown at a time, as each replaces the body's feet.</summary>
        public bool IsFeet { get; } = IsFeetMesh(path);

        public bool IsEnabled => IsFound && !IsLocked;

        [ObservableProperty] private bool _isVisible = true;

        /// <summary>Another legs / feet mesh is shown: uncheck it first.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsEnabled))]
        private bool _isLocked;
    }

    /// <summary>A set of meshes for a rig, as listed in the body choice.</summary>
    public sealed record BodyPreset(string Name, string[] Meshes)
    {
        public string Paths => string.Join("; ", Meshes);

        /// <summary>
        /// Where the meshes of rigid components sit (a vehicle's doors, wheels...): on a bone, by mesh path; a mesh
        /// can sit at several places (the same wheel left and right). Meshes without an entry are skinned.
        /// </summary>
        public IReadOnlyDictionary<string, MeshPlacement[]> Placements { get; init; } =
            new Dictionary<string, MeshPlacement[]>();

        public override string ToString() => Name;
    }

    /// <summary>The bodies known for this rig (empty for others: enter the meshes).</summary>
    [ObservableProperty] private IReadOnlyList<BodyPreset> _bodyPresets = [];

    [ObservableProperty] private BodyPreset? _selectedBodyPreset;

    partial void OnSelectedBodyPresetChanged(BodyPreset? value)
    {
        if (value is not null && value.Paths != BodyMeshPaths)
        {
            BodyMeshPaths = value.Paths;
        }
    }

    private SkinnedBody? _body;
    private bool _bodyPathFromRig;
    private string? _rigPath;

    private readonly HelixToolkit.Wpf.SharpDX.PhongMaterial _bodyOpaque = BodyMaterialOf(1f);
    private readonly HelixToolkit.Wpf.SharpDX.PhongMaterial _bodySeeThrough = BodyMaterialOf(0.45f);

    /// <summary>The skinned body; null while there is none.</summary>
    [ObservableProperty] private MeshGeometry3D? _bodyGeometry;

    [ObservableProperty] private bool _showBody = true;

    [ObservableProperty] private bool _showSkeleton = true;

    /// <summary>The muscle, roll and corrective bones moved by the deformation graph; off: they follow their joint.</summary>
    [ObservableProperty] private bool _showMuscles = true;

    /// <summary>
    /// The body has bones the deformation graph moves (humans with their deformation rig); without (vehicles, animals,
    /// rigs without a graph) the Muscles option is hidden.
    /// </summary>
    [ObservableProperty] private bool _hasMuscles;

    private DeformationEvaluator? _deformEvaluator;

    partial void OnShowMusclesChanged(bool value) => UpdatePose();

    /// <summary>The body's meshes (depot or project paths), separated by ";".</summary>
    [ObservableProperty] private string _bodyMeshPaths = "";

    [ObservableProperty] private string _bodyStatus = "";

    /// <summary>The body's status in full (meshes, vertices, bones), shown as its tooltip.</summary>
    [ObservableProperty] private string? _bodyDetails;

    /// <summary>The body's meshes, each one can be hidden.</summary>
    public System.Collections.ObjectModel.ObservableCollection<BodyPart> BodyParts { get; } = [];

    private int _bodyBuild;

    /// <summary>See-through while the skeleton is shown too, so the bones inside stay visible.</summary>
    public HelixToolkit.Wpf.SharpDX.PhongMaterial BodyMaterial => ShowSkeleton ? _bodySeeThrough : _bodyOpaque;

    public bool IsBodySeeThrough => ShowSkeleton;

    partial void OnShowSkeletonChanged(bool value)
    {
        OnPropertyChanged(nameof(BodyMaterial));
        OnPropertyChanged(nameof(IsBodySeeThrough));
    }

    /// <summary>What the skinned meshes are called: a head rig's are a head, a vehicle's or prop's a model.</summary>
    [ObservableProperty] private string _bodyLabel = "Body";

    partial void OnShowBodyChanged(bool value) => UpdatePose();

    partial void OnBodyMeshPathsChanged(string value)
    {
        if (_bodyPathFromRig || _joints.Length == 0)
        {
            return;
        }

        SelectedBodyPreset = BodyPresets.FirstOrDefault(p => p.Paths == value);

        // emptied: back to the rig's body
        if (string.IsNullOrWhiteSpace(value))
        {
            _body = null;
            SetDefaultBody(_rigPath);
            return;
        }

        _ = LoadBodyAsync();
    }

    private static HelixToolkit.Wpf.SharpDX.PhongMaterial BodyMaterialOf(float alpha) => new()
    {
        DiffuseColor = new DxColor4(0.62f, 0.62f, 0.62f, alpha),
        AmbientColor = new DxColor4(0.25f, 0.25f, 0.25f, 1f),
        SpecularColor = new DxColor4(0.15f, 0.15f, 0.15f, 1f),
        SpecularShininess = 20f,
    };

    /// <summary>
    /// The bodies for a rig: the player's (third / first person) for the player rigs; else every NPC body, the rig's
    /// own first.
    /// </summary>
    /// <summary>
    /// A head's rig (facial animations): base\characters\head\..\&lt;head&gt;\&lt;head&gt;_skeleton.rig, whose mesh is
    /// &lt;head&gt;\&lt;head&gt;.mesh beside it; null for other rigs.
    /// </summary>
    private static string? HeadMeshOf(string? rigPath)
    {
        if (rigPath is null || !IsHeadRig(rigPath) || Path.GetDirectoryName(rigPath) is not { } folder)
        {
            return null;
        }

        return Path.Combine(folder, Path.GetFileName(folder) + ".mesh");
    }

    /// <summary>
    /// The head's other meshes beside it, named like it with another prefix: he_ eyes, ht_ teeth (and tongue), heb_
    /// eyebrows, hh_ a main character's hair (h0_000_wa__basehead -> he_000_wa__basehead). Left out where a head has
    /// none.
    /// </summary>
    private static readonly string[] s_headExtras = ["he_", "ht_", "heb_", "hh_"];

    private static string HeadExtraOf(string head, string prefix)
    {
        var name = Path.GetFileName(head);
        return Path.Combine(Path.GetDirectoryName(head) ?? "", prefix + name[(name.IndexOf('_') + 1)..]);
    }

    private static bool IsHeadExtra(string path)
    {
        var name = Path.GetFileName(path);
        return IsInCharactersFolder(path) &&
               s_headExtras.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A head's rig: base\characters\..\h0_..\h0_.._skeleton.rig, a body type's base head (head\wa\h0_000_wa_c__basehead)
    /// or a main character's (main_npc\jackie_welles\h0_001_mb_c__jackie_welles).
    /// </summary>
    private static bool IsHeadRig(string? rigPath) =>
        rigPath is not null &&
        IsInCharactersFolder(rigPath) &&
        Path.GetFileName(Path.GetDirectoryName(rigPath) ?? "").StartsWith("h0_", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFileNameWithoutExtension(rigPath).EndsWith("_skeleton", StringComparison.OrdinalIgnoreCase);

    private static BodyPreset[] PresetsFor(string? rigPath)
    {
        if (HeadMeshOf(rigPath) is { } head)
        {
            return [new BodyPreset("Head", [head, .. s_headExtras.Select(prefix => HeadExtraOf(head, prefix))])];
        }

        if (IsVehicleRig(rigPath) || IsPropRig(rigPath))
        {
            return [];
        }

        var name = Path.GetFileNameWithoutExtension(rigPath ?? "");
        foreach (var (rigName, presets) in s_defaultBodies)
        {
            if (name.Contains(rigName, StringComparison.OrdinalIgnoreCase))
            {
                return presets;
            }
        }

        var own = s_npcBodies.FirstOrDefault(b => b.RigNames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))).Preset;
        return own is null
            ? [.. s_npcBodies.Select(b => b.Preset)]
            : [own, .. s_npcBodies.Select(b => b.Preset).Where(p => p != own)];
    }

    /// <summary>First person animations (the file or most of its animations named *fpp*) get the first person body.</summary>
    private BodyPreset? DefaultPreset(BodyPreset[] presets)
    {
        if (presets.Length == 0)
        {
            return null;
        }

        var fpp = RelativeFilePath.Contains("fpp", StringComparison.OrdinalIgnoreCase) ||
                  Clips.Count(c => c.Name.Contains("fpp", StringComparison.OrdinalIgnoreCase)) * 2 > Clips.Count;
        return (fpp ? presets.FirstOrDefault(p => p.Name.Contains("FPP", StringComparison.Ordinal)) : null) ?? presets[0];
    }

    /// <summary>Called once the rig is read: the rig's body, unless another one was entered.</summary>
    private void SetDefaultBody(string? rigPath)
    {
        _rigPath = rigPath;
        if (_body is not null)
        {
            return;
        }

        // Nibbles lives under mechanical, so match its rig before the generic prop lookup.
        const string cat = @"base\mechanical\ambient\amb_004__cyber_cat\amb_004__cyber_cat";
        if (string.Equals(rigPath?.Replace('/', '\\'), cat + "_skeleton.rig", StringComparison.OrdinalIgnoreCase))
        {
            // The transparent eye wetness layer would cover the eyes in the opaque preview.
            BodyLabel = "Model";
            ApplyPresets([new BodyPreset("Cat (Nibbles)", [cat + ".mesh", cat + "_eyes.mesh"])]);
            return;
        }

        // All four iguana entities use the same skinned parts, including the photo mode variant.
        const string iguana = @"base\characters\common\base_bodies\animals\iguana\";
        if (string.Equals(rigPath?.Replace('/', '\\'), iguana + "skeleton.rig", StringComparison.OrdinalIgnoreCase))
        {
            BodyLabel = "Model";
            ApplyPresets([new BodyPreset("Iguana",
            [
                iguana + "iguana.mesh",
                iguana + "teeth.mesh",
                iguana + "eye_right.mesh",
                iguana + "eye_left.mesh"
            ])]);
            return;
        }

        IsVehicle = IsVehicleRig(rigPath) || IsPropRig(rigPath);
        BodyLabel = IsVehicle ? "Model" : IsHeadRig(rigPath) ? "Head" : "Body";
        if (IsVehicle || IsHeadRig(rigPath))
        {
            // its entities' bodies (the resources database), else the folders'
            _ = SetEntityBodyAsync(rigPath!);
            return;
        }

        ApplyPresets(PresetsFor(rigPath));
    }

    /// <summary>The body choice; the default one, unless meshes were entered.</summary>
    private void ApplyPresets(BodyPreset[] presets)
    {
        BodyPresets = presets;
        if (string.IsNullOrWhiteSpace(BodyMeshPaths))
        {
            _bodyPathFromRig = true;
            SelectedBodyPreset = DefaultPreset(presets);
            BodyMeshPaths = SelectedBodyPreset?.Paths ?? "";
            _bodyPathFromRig = false;
        }

        _ = LoadBodyAsync();
    }

    private async Task LoadBodyAsync()
    {
        _body = null;
        BodyGeometry = null;
        foreach (var part in BodyParts)
        {
            part.PropertyChanged -= OnBodyPartChanged;
        }

        BodyParts.Clear();

        var paths = BodyMeshPaths
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (paths.Count == 0)
        {
            BodyStatus = "No body for this rig: enter its meshes under Parts";
            BodyDetails = null;
            return;
        }

        // the files on this thread (the document's lookup), the vertices in the background
        foreach (var path in paths)
        {
            var (found, mesh) = FindMesh(path);
            var optional = IsOptionalPart(found, mesh);
            if (mesh is null && (optional || s_partsIfPresent.Contains(path) || IsHeadExtra(path)))
            {
                continue;
            }

            var part = new BodyPart(found, mesh) { IsVisible = !optional };
            part.PropertyChanged += OnBodyPartChanged;
            BodyParts.Add(part);
        }

        LockOtherFeet();
        await BuildBodyAsync();
    }

    private void OnBodyPartChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BodyPart.IsVisible))
        {
            LockOtherFeet();
            _ = BuildBodyAsync();
        }
    }

    /// <summary>While a legs / feet mesh is shown, the other hidden ones can't be checked (they would be doubled).</summary>
    private void LockOtherFeet()
    {
        var anyShown = BodyParts.Any(p => p.IsFeet && p.IsVisible && p.IsFound);
        foreach (var part in BodyParts.Where(p => p.IsFeet))
        {
            part.IsLocked = anyShown && !part.IsVisible;
        }
    }

    /// <summary>
    /// The rig's joints by name: the exact name first, else one that differs only in case. A rig may have both (the
    /// Atlus AV's av_zetatech_atlus_02__basic_01.rig: Base, and base under it with the body turned), and a mesh bound to
    /// "base" must not get "Base".
    /// </summary>
    private sealed class JointIndex : IReadOnlyDictionary<string, int>
    {
        private readonly Dictionary<string, int> _exact = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _anyCase = new(StringComparer.OrdinalIgnoreCase);

        public JointIndex(IEnumerable<string?> names)
        {
            var i = 0;
            foreach (var name in names)
            {
                if (name is { Length: > 0 })
                {
                    _exact.TryAdd(name, i);
                    _anyCase.TryAdd(name, i);
                }

                i++;
            }
        }

        public int this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

        public IEnumerable<string> Keys => _exact.Keys;

        public IEnumerable<int> Values => _exact.Values;

        public int Count => _exact.Count;

        public bool ContainsKey(string key) => _exact.ContainsKey(key) || _anyCase.ContainsKey(key);

        public bool TryGetValue(string key, out int value) =>
            _exact.TryGetValue(key, out value) || _anyCase.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => _exact.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Skins the shown parts to the rig.</summary>
    private async Task BuildBodyAsync()
    {
        var build = ++_bodyBuild;
        var shownParts = BodyParts.Where(p => p.IsVisible && p.Mesh is not null).ToList();
        var missing = BodyParts.Where(p => p.Mesh is null).Select(p => p.Name).ToList();

        var jointIndices = new JointIndex(_joints.Select(j => j.Name));

        try
        {
            // where the rig's joints are at rest, for the mesh bones the rig does not have
            var restWorld = _joints.Select(j => j.WorldMatrix).ToArray();
            var bodyJoint = Enumerable.Range(0, _joints.Length).Select(i => !_helpers[i] && !_roots[i]).ToArray();
            var parents = _parents;
            var deformRig = DeformationRigs();
            var deformGraph = LoadDeformationGraph(deformRig);
            _deformEvaluator = null;
            if (deformGraph is not null && deformRig.Locals.Count > 0)
            {
                try
                {
                    _deformEvaluator = DeformationEvaluator.Create(deformGraph, deformRig, jointIndices, restWorld);
                }
                catch (Exception ex)
                {
                    _loggerService.Error(ex);
                }
            }

            var deformBones = _deformEvaluator?.Index;
            // a separate legs / feet or shoes mesh (l0_.., l1_..) replaces what it covers of the other meshes
            var placements = SelectedBodyPreset is { } preset && preset.Paths == BodyMeshPaths
                ? preset.Placements
                : new Dictionary<string, MeshPlacement[]>();
            var rootJoint = Math.Max(0, Array.IndexOf(_roots, true));
            var meshes = shownParts
                .Select(p => (p.Mesh!, IsFeet: IsFeetMesh(p.Path),
                    Placements: placements.TryGetValue(p.Path, out var at)
                        ? at.Select(a => (a.Bone is not null && jointIndices.TryGetValue(a.Bone, out var joint) ? joint : rootJoint, a.Local)).ToArray()
                        : []))
                .ToList();
            var (props, propGroups, missingProps, propCorrections) = PropMeshesFor(jointIndices);
            var firstProp = meshes.Count;
            meshes.AddRange(props);
            missing.AddRange(missingProps);
            var body = await Task.Run(() =>
                SkinnedBody.Build(meshes, jointIndices, restWorld, bodyJoint, parents, deformRig, deformBones, firstProp,
                    propGroups, propCorrections));
            if (_disposed || build != _bodyBuild)
            {
                return;
            }

            _body = body.VertexCount > 0 ? body : null;
            HasMuscles = _deformEvaluator is not null && body.GraphBones > 0;
            BodyGeometry = _body?.CreateGeometry();

            // short in the panel, the rest in the tooltip
            BodyStatus = missing.Count > 0
                ? $"Not found: {string.Join(", ", missing)}"
                : shownParts.Count == 0 ? "All parts hidden" : $"{body.VertexCount} vertices";
            var details = new List<string>
            {
                shownParts.Count == 0
                    ? "No part shown"
                    : $"{string.Join(", ", shownParts.Select(p => p.Name))} · {body.VertexCount} vertices",
            };
            if (missing.Count > 0)
            {
                details.Add($"Not found: {string.Join(", ", missing)}");
            }

            details.Add(deformRig.Parents.Count > 0
                ? $"Deformation rigs: {string.Join(", ", UsedDeformationRigs.Select(Path.GetFileName))}"
                : "No deformation rig found");
            if (_deformationRigPicked && !UsedDeformationRigs.Contains(DeformationRigPath.Trim()))
            {
                details.Add($"Picked deformation rig not found: {DeformationRigPath.Trim()}");
            }
            details.Add(deformGraph?.Summary ?? "No deformation graph found");
            if (_deformEvaluator is not null && body.GraphBones > 0)
            {
                details.Add($"Muscles: {body.GraphBones} mesh bones moved by the graph" +
                            (_deformEvaluator.SkippedNodeTypes.Count > 0
                                ? $" · not evaluated yet: {string.Join(", ", _deformEvaluator.SkippedNodeTypes.Order())}"
                                : ""));
            }
            if (body.ScaledBones > 0)
            {
                details.Add($"{body.ScaledBones} mesh bones scaled by the deformation rig (its own scale, e.g. the elbows', or a body mod's)");
            }
            if (body.PlacedMeshes > props.Count)
            {
                details.Add($"{body.PlacedMeshes - props.Count} meshes of rigid components placed on their bones (slots)");
            }

            if (props.Count > 0)
            {
                details.Add($"{props.Count} props placed on their bones");
            }

            if (body.HiddenParts > 0)
            {
                details.Add($"{body.HiddenParts} submeshes hidden: the legs / feet mesh replaces them");
            }

            if (body.UnmappedBones.Count > 0)
            {
                details.Add($"{body.UnmappedBones.Count} mesh bones not in the rig follow the nearest joint");
            }

            BodyDetails = string.Join("\n", details);

            UpdatePose();
        }
        catch (Exception ex)
        {
            BodyStatus = "Body could not be read (see the log)";
            BodyDetails = ex.Message;
            _loggerService.Error(ex);
        }
    }

    /// <summary>
    /// The deformation rigs' bones (the muscle, roll and corrective bones a body is skinned to): their parents and
    /// transforms, with the scale body mods change (the rig is read from the project first, like every file). From the
    /// rig's &lt;name&gt;_deformations.rig and &lt;name&gt;_breasts.rig, next to it or in its deformations_rigs /
    /// deformations_rig folder (man_base.rig -> deformations_rigs\man_base_deformations.rig). The player rigs have
    /// theirs in player\deformations_rigs_wa / _ma (the same bones as woman_base's / man_base's, whose breasts rigs
    /// they use too). Empty without any.
    /// </summary>
    private DeformationRig DeformationRigs()
    {
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var locals = new Dictionary<string, (NMatrix Unscaled, NMatrix Scaled)>(StringComparer.OrdinalIgnoreCase);
        var result = new DeformationRig(parents, locals);
        ShowDeformationRig = _hasBodySkeleton || _deformationRigPicked;
        if (string.IsNullOrEmpty(_rigPath))
        {
            return result;
        }

        // the rig picked for the preview first: its bones win, the body type's own rigs fill in the rest
        UsedDeformationRigs.Clear();
        if (_deformationRigPicked)
        {
            ReadDeformationRig(DeformationRigPath.Trim(), parents, locals);
        }

        foreach (var (sourceFolder, sourceRig, subfolders) in DeformationSources())
        {
            foreach (var suffix in s_deformationRigSuffixes)
            {
                foreach (var subfolder in subfolders)
                {
                    if (ReadDeformationRig(Path.Combine(sourceFolder, subfolder, sourceRig + suffix + ".rig"), parents, locals))
                    {
                        break;
                    }
                }
            }
        }

        if (UsedDeformationRigs.Count > 0)
        {
            ShowDeformationRig = true;
        }

        // not picked: the box shows the body type's own deformation rig, so it can be seen and changed
        if (!_deformationRigPicked)
        {
            _settingDeformationRigPath = true;
            DeformationRigPath = UsedDeformationRigs.FirstOrDefault(r => r.EndsWith("_deformations.rig", StringComparison.OrdinalIgnoreCase))
                                 ?? UsedDeformationRigs.FirstOrDefault() ?? "";
            _settingDeformationRigPath = false;
        }

        return result;
    }

    /// <summary>The deformation rigs read for the body, for its details.</summary>
    private List<string> UsedDeformationRigs { get; } = [];

    /// <summary>Adds a deformation rig's bones (parents and transforms) not added yet; false where there is none.</summary>
    private bool ReadDeformationRig(string path, Dictionary<string, string> parents,
        Dictionary<string, (NMatrix Unscaled, NMatrix Scaled)> locals)
    {
        try
        {
            if (Parent.GetFileFromDepotPathOrCache(path)?.RootChunk is not animRig rig)
            {
                return false;
            }

            for (var i = 0; i < rig.BoneNames.Count && i < rig.BoneParentIndexes.Count; i++)
            {
                var parent = (int)rig.BoneParentIndexes[i];
                if (parent >= 0 && parent < rig.BoneNames.Count &&
                    rig.BoneNames[i].GetResolvedText() is { } name &&
                    rig.BoneNames[parent].GetResolvedText() is { } parentName)
                {
                    parents.TryAdd(name, parentName);
                }

                if (i < rig.BoneTransforms.Count && rig.BoneNames[i].GetResolvedText() is { } boneName &&
                    rig.BoneTransforms[i] is { } t)
                {
                    locals.TryAdd(boneName, LocalTransforms(t));
                }
            }

            UsedDeformationRigs.Add(path);
            return true;
        }
        catch (Exception ex)
        {
            _loggerService.Error(ex);
            return false;
        }
    }

    /// <summary>
    /// The deformation rig: the body type's own (shown when none is picked), or one picked for the preview (a body
    /// mod's, from the project or the game). Its graph is the .animgraph of the same name beside it, if there is one.
    /// Emptied: back to the body type's own.
    /// </summary>
    [ObservableProperty] private string _deformationRigPath = "";

    [ObservableProperty] private bool _showDeformationRig;
    private bool _deformationRigPicked;
    private bool _settingDeformationRigPath;

    partial void OnDeformationRigPathChanged(string value)
    {
        if (_settingDeformationRigPath)
        {
            return;
        }

        _deformationRigPicked = !string.IsNullOrWhiteSpace(value);
        if (_joints.Length > 0)
        {
            _ = BuildBodyAsync();
        }
    }

    /// <summary>
    /// Where the rig's deformation rigs are: its own folder (deformations_rigs / deformations_rig subfolder or beside
    /// it); for the player rigs their deformations_rigs_wa / _ma folder, then woman_base's / man_base's.
    /// </summary>
    private List<(string Folder, string RigName, string[] Subfolders)> DeformationSources()
    {
        var sources = new List<(string Folder, string RigName, string[] Subfolders)>();
        if (string.IsNullOrEmpty(_rigPath))
        {
            return sources;
        }

        var rigName = Path.GetFileNameWithoutExtension(_rigPath);
        var folder = Path.GetDirectoryName(_rigPath) ?? "";
        if (rigName.Contains("player_woman", StringComparison.OrdinalIgnoreCase))
        {
            sources.Add((PlayerRigs, "player_woman_base", ["deformations_rigs_wa"]));
            sources.Add((PlayerRigs, "player_woman_fpp", ["deformations_rigs_wa"]));
            sources.Add((@"base\characters\base_entities\woman_base", "woman_base", s_deformationRigFolders));
        }
        else if (rigName.Contains("player_man", StringComparison.OrdinalIgnoreCase))
        {
            sources.Add((PlayerRigs, "player_man_base", ["deformations_rigs_ma"]));
            sources.Add((PlayerRigs, "player_man_fpp", ["deformations_rigs_ma"]));
            sources.Add((@"base\characters\base_entities\man_base", "man_base", s_deformationRigFolders));
        }
        else
        {
            sources.Add((folder, rigName, s_deformationRigFolders));
        }

        return sources;
    }

    /// <summary>The deformation rigs' bones: parent names, local transforms without and with their scale.</summary>
    private sealed record DeformationRig(
        Dictionary<string, string> Parents,
        Dictionary<string, (NMatrix Unscaled, NMatrix Scaled)> Locals);

    /// <summary>
    /// A rig bone's local transform in the preview's (glTF) axes, as the rig export converts it (Z-up -> Y-up), without
    /// and with its scale.
    /// </summary>
    private static (NMatrix Unscaled, NMatrix Scaled) LocalTransforms(WolvenKit.RED4.Types.QsTransform t)
    {
        var rotation = NQuaternion.Normalize(new NQuaternion(t.Rotation.I, t.Rotation.K, -t.Rotation.J, t.Rotation.R));
        var rest = NMatrix.CreateFromQuaternion(rotation) *
                   NMatrix.CreateTranslation(t.Translation.X, t.Translation.Z, -t.Translation.Y);
        var scale = new NVector3(t.Scale.X, t.Scale.Z, t.Scale.Y);
        return (rest, NMatrix.CreateScale(scale) * rest);
    }

    /// <summary>A feet or shoes mesh: its file name starts with l + digit + _ (l0_000_pwa_base__cs_flat.mesh).</summary>
    private static bool IsFeetMesh(string path) =>
        Regex.IsMatch(Path.GetFileName(path), @"^l\d_", RegexOptions.IgnoreCase);

    private static readonly string[] s_deformationRigSuffixes = ["_deformations", "_breasts"];

    private const string PlayerRigs = @"base\characters\entities\player";

    private static readonly string[] s_deformationRigFolders = ["deformations_rigs", "deformations_rig", ""];

    /// <summary>Moves the body's vertices to the current pose of the skeleton.</summary>
    private void SkinBody()
    {
        if (_body is null || BodyGeometry is not { } geometry || !ShowBody)
        {
            return;
        }

        var world = WorldForBody();
        NMatrix[]? deformed = null;
        if (ShowMuscles && _deformEvaluator is not null)
        {
            try
            {
                deformed = _deformEvaluator.Evaluate(world);
            }
            catch (Exception ex)
            {
                // once: without the graph from here on
                _deformEvaluator = null;
                HasMuscles = false;
                _loggerService.Error(ex);
            }
        }

        _body.Skin(world, deformed, PropWorldAt(Time, world), UsePhotoMode ? PhotoOffset.Matrix : NMatrix.Identity, out var positions, out var normals);
        geometry.Positions = positions;
        geometry.Normals = normals;
    }

    private static readonly string[] s_eyeJoints = ["LeftEye", "RightEye"];

    private NMatrix[] _bodyWorld = [];

    /// <summary>
    /// The joints' pose for the body: the animation's, but the eyes kept at their rest pose under the head. In the
    /// game the face rig moves the eyes, not the body's animation; poses made in Blender often carry eye joints
    /// turned about 120° (another bone orientation), which look fine in the game but would turn eyelids and brows
    /// inside out here.
    /// </summary>
    private NMatrix[] WorldForBody()
    {
        if (_bodyWorld.Length != _world.Length)
        {
            _bodyWorld = new NMatrix[_world.Length];
        }

        Array.Copy(_world, _bodyWorld, _world.Length);
        for (var j = 0; j < _joints.Length && j < _world.Length; j++)
        {
            var parent = j < _parents.Length ? _parents[j] : -1;
            if (parent < 0 || parent >= _world.Length ||
                !s_eyeJoints.Contains(_joints[j].Name ?? "", StringComparer.OrdinalIgnoreCase) ||
                !NMatrix.Invert(_joints[parent].WorldMatrix, out var parentRestInverse))
            {
                continue;
            }

            // rest relative to the parent, on the parent's animated pose
            _bodyWorld[j] = _joints[j].WorldMatrix * parentRestInverse * _bodyWorld[parent];
        }

        return _bodyWorld;
    }

    /// <summary>The vertices of one or more meshes with their bone weights, ready to be posed.</summary>
    private sealed class SkinnedBody
    {
        private const int Influences = 8;

        private NVector3[] _positions = [];
        private NVector3[] _normals = [];
        private int[] _indices = [];

        // per vertex, Influences slots: the body bone (index into _bones) and its weight
        private int[] _vertexBones = [];
        private float[] _vertexWeights = [];

        // the body's bones: the rig joint they follow and the inverse of their bind pose; with the deformation graph
        // the graph's transform (-1: none) and the inverse of the mesh's bind pose for it
        private readonly List<(int Joint, NMatrix InverseBind, int DeformBone, NMatrix DeformInverseBind)> _bones = [];

        /// <summary>Mesh bones the deformation graph moves.</summary>
        public int GraphBones { get; private set; }

        public int VertexCount => _positions.Length;

        public List<string> UnmappedBones { get; } = [];

        public int HiddenParts { get; private set; }

        /// <summary>The first bone of the props (the meshes entered under Props, placed last): hidden while not held.</summary>
        public int PropBoneStart { get; private set; } = int.MaxValue;

        /// <summary>The group of each prop bone (from <see cref="PropBoneStart"/> on): -1, or its equip slot's index.</summary>
        public List<int> PropGroups { get; } = [];

        /// <summary>Meshes of rigid components, placed on a bone.</summary>
        public int PlacedMeshes { get; private set; }

        /// <summary>
        /// Mesh bones a deformation rig scales: the game's own (the elbow bend muscles, about 4%: the meshes are bound
        /// without it) or a body mod's.
        /// </summary>
        public int ScaledBones { get; private set; }

        public static SkinnedBody Build(IReadOnlyList<(CMesh Mesh, bool IsFeet, (int Joint, NMatrix Local)[] Placements)> meshes,
            IReadOnlyDictionary<string, int> joints,
            NMatrix[] restWorld, bool[] bodyJoint, int[] parents, DeformationRig deformRig,
            IReadOnlyDictionary<string, int>? deformBones, int firstProp = int.MaxValue,
            IReadOnlyList<int>? propGroups = null, IReadOnlyList<NMatrix[]?>? propCorrections = null)
        {
            var body = new SkinnedBody();
            var meshIndex = -1;
            var positions = new List<NVector3>();
            var normals = new List<NVector3>();
            var indices = new List<int>();
            var vertexBones = new List<int>();
            var vertexWeights = new List<float>();

            // What a legs / feet mesh replaces of the other meshes. The game hides those submeshes with a chunk mask;
            // the replacement has the same submeshes, vertex for vertex (the female body's calves and feet for heels:
            // its last three submeshes, 260 / 396 / 848 vertices, are l0_..cs_flat's three). Without such matching
            // submeshes, the ones mostly on the bones the legs / feet mesh is skinned to.
            var (replaced, replacedSizes) = ReplacedParts(meshes.Where(m => m.IsFeet).Select(m => m.Mesh));

            foreach (var (mesh, isFeet, placements) in meshes)
            {
                if (++meshIndex == firstProp)
                {
                    body.PropBoneStart = body._bones.Count;
                }

                if (mesh.RenderResourceBlob.Chunk is not rendRenderMeshBlob blob)
                {
                    continue;
                }

                // a rigid component's mesh: all of it on one bone, once per place (its own bones are not used)
                if (placements.Length > 0)
                {
                    using var rigidStream = new MemoryStream(blob.RenderBuffer.Buffer.GetBytes());
                    var rigidParts = MeshTools.ContainRawMesh(rigidStream, MeshTools.GetMeshesinfo(blob, mesh), true).ToList();
                    // These decoded vertices belong to this build. Correct once, before instancing either hand.
                    if (meshIndex >= firstProp && propCorrections?[meshIndex - firstProp] is { } corrections)
                    {
                        foreach (var part in rigidParts)
                        {
                            RDTMeshViewModel.ApplySkinBindCorrections(part, corrections);
                        }
                    }
                    foreach (var (joint, local) in placements)
                    {
                        var offset = body._bones.Count;
                        body._bones.Add((joint, local, -1, NMatrix.Identity));
                        if (meshIndex >= firstProp)
                        {
                            // a prop's placement: its group, in the props' bone order
                            var group = propGroups is not null && meshIndex - firstProp < propGroups.Count
                                ? propGroups[meshIndex - firstProp]
                                : -1;
                            body.PropGroups.Add(group);
                        }

                        foreach (var part in rigidParts)
                        {
                            AddPart(part, offset, 1, positions, normals, indices, vertexBones, vertexWeights, rigid: true);
                        }
                    }

                    body.PlacedMeshes++;
                    continue;
                }

                // the mesh's bones. One the rig has follows its joint, from the mesh's own bind pose. One it does not have
                // (roll / twist and corrective bones of the deformation rig, face bones of a head) moves rigidly with a
                // joint: the one its name starts with before Roll / Twist / _ (LeftForeArmRoll -> LeftForeArm), else the
                // bone (joint -> child) it lies along at rest, or the last joint of a chain it ends (a finger tip). It uses that joint's bind pose from the same mesh when the mesh has the joint,
                // so both kinds of bones agree on where the body is at rest (else the rig's rest pose).
                var rig = MeshTools.GetOrphanRig(mesh);
                var boneOffset = body._bones.Count;
                var names = rig?.Names ?? [];
                var binds = new NMatrix[names.Length];
                var meshJointInverse = new Dictionary<int, NMatrix>();
                for (var b = 0; b < names.Length; b++)
                {
                    binds[b] = NMatrix.CreateFromQuaternion(NQuaternion.Normalize(rig!.LocalRot![b])) *
                               NMatrix.CreateTranslation(rig.LocalPosn![b]);
                    if (joints.TryGetValue(names[b], out var joint) && NMatrix.Invert(binds[b], out var inverse))
                    {
                        meshJointInverse.TryAdd(joint, inverse);
                    }
                }

                // The rig's joints where this mesh has them at rest: its own bind pose for the joints it has, the rig's
                // rest pose relative to the nearest such parent for the others. A mesh is often bound in another pose
                // than the rig's rest pose (the first person arms hang down, the rig's are straight out), so bones
                // are matched to joints in the mesh's pose, not the rig's.
                var meshRest = MeshRestPose(binds, names, joints, restWorld, parents);
                var torsoJoint = TorsoJoints(joints, bodyJoint);

                for (var b = 0; b < names.Length; b++)
                {
                    if (joints.TryGetValue(names[b], out var joint))
                    {
                        body._bones.Add((joint, meshJointInverse.TryGetValue(joint, out var own) ? own : NMatrix.Identity,
                            -1, NMatrix.Identity));
                        continue;
                    }

                    body.UnmappedBones.Add(names[b]);
                    // chest, back and neck muscles stay with the torso: by distance alone a breast bone went to the arm
                    var candidates = IsTorsoMuscle(names[b]) ? torsoJoint : bodyJoint;
                    var viaRig = JointThroughDeformationRig(names[b], joints, deformRig.Parents);
                    joint = viaRig
                            ?? JointByName(names[b], joints)
                            ?? BoneAlong(binds[b].Translation, meshRest, candidates, parents);
                    var inverseBind = NMatrix.Invert(meshRest[joint], out var restInverse) ? restInverse : NMatrix.Identity;
                    // a body mod's scale: where the bone is with its (and its deformation parents') scale instead of
                    // without, relative to the joint: inverse(joint) * inverse(chain) * scaled chain
                    if (viaRig is not null && ScaledChain(names[b], joints, deformRig) is { } scaledChain &&
                        NMatrix.Invert(scaledChain.Chain, out var chainInverse))
                    {
                        inverseBind = inverseBind * chainInverse * scaledChain.Scaled;
                        body.ScaledBones++;
                    }

                    // with the deformation graph: the bone where the graph puts it, from the mesh's own bind pose
                    var deformBone = -1;
                    var deformInverse = NMatrix.Identity;
                    if (deformBones is not null && deformBones.TryGetValue(names[b], out var graphBone) &&
                        NMatrix.Invert(binds[b], out var bindInverse))
                    {
                        deformBone = graphBone;
                        deformInverse = bindInverse;
                        body.GraphBones++;
                    }

                    body._bones.Add((joint, inverseBind, deformBone, deformInverse));
                }

                using var stream = new MemoryStream(blob.RenderBuffer.Buffer.GetBytes());
                var info = MeshTools.GetMeshesinfo(blob, mesh);
                var parts = MeshTools.ContainRawMesh(stream, info, true).ToList();
                var sizes = new List<int>(replacedSizes);
                var bySize = !isFeet && parts.Any(p => sizes.Contains(p.positions?.Length ?? -1));
                foreach (var part in parts)
                {
                    var hide = !isFeet && (bySize
                        ? sizes.Remove(part.positions?.Length ?? -1)
                        : replaced.Count > 0 && IsReplacedPart(part, names, replaced));
                    if (hide)
                    {
                        body.HiddenParts++;
                        continue;
                    }

                    AddPart(part, boneOffset, names.Length, positions, normals, indices, vertexBones, vertexWeights);
                }
            }

            body._positions = [.. positions];
            body._normals = [.. normals];
            body._indices = [.. indices];
            body._vertexBones = [.. vertexBones];
            body._vertexWeights = [.. vertexWeights];
            return body;
        }

        /// <summary>
        /// The bone's transform relative to its first parent the animation rig has, from the deformation rig's local
        /// transforms without and with their scale; null where no bone on the way is scaled.
        /// </summary>
        private static (NMatrix Chain, NMatrix Scaled)? ScaledChain(string bone, IReadOnlyDictionary<string, int> joints,
            DeformationRig deformRig)
        {
            var chain = NMatrix.Identity;
            var scaled = NMatrix.Identity;
            var isScaled = false;
            var name = bone;
            for (var depth = 0; depth < 64 && !joints.ContainsKey(name); depth++)
            {
                if (!deformRig.Locals.TryGetValue(name, out var local) ||
                    !deformRig.Parents.TryGetValue(name, out var parent))
                {
                    return null;
                }

                chain *= local.Unscaled;
                scaled *= local.Scaled;
                isScaled |= !IsNearlyEqual(local.Unscaled, local.Scaled);
                name = parent;
            }

            return isScaled ? (chain, scaled) : null;
        }

        private static bool IsNearlyEqual(NMatrix a, NMatrix b)
        {
            var d = a - b;
            return Math.Abs(d.M11) + Math.Abs(d.M12) + Math.Abs(d.M13) + Math.Abs(d.M21) + Math.Abs(d.M22) +
                   Math.Abs(d.M23) + Math.Abs(d.M31) + Math.Abs(d.M32) + Math.Abs(d.M33) < 1e-3f;
        }

        /// <summary>The first parent of the bone in the deformation rig that the animation rig has.</summary>
        private static int? JointThroughDeformationRig(string bone, IReadOnlyDictionary<string, int> joints,
            IReadOnlyDictionary<string, string> deformParents)
        {
            var name = bone;
            for (var depth = 0; depth < 64 && deformParents.TryGetValue(name, out var parent); depth++)
            {
                if (joints.TryGetValue(parent, out var joint))
                {
                    return joint;
                }

                name = parent;
            }

            return null;
        }

        private static readonly string[] s_torsoMuscles =
            ["chest", "breast", "scapula", "latissimus", "trapezius", "butterfly", "sternocleidomastoid", "pectoral"];

        private static readonly string[] s_torsoJoints = ["Hips", "Spine", "Neck", "Shoulder"];

        private static bool IsTorsoMuscle(string bone) =>
            s_torsoMuscles.Any(m => bone.Contains(m, StringComparison.OrdinalIgnoreCase));

        /// <summary>The body's torso joints (hips, spine, neck, shoulders); all body joints for a rig without them.</summary>
        private static bool[] TorsoJoints(IReadOnlyDictionary<string, int> joints, bool[] bodyJoint)
        {
            var torso = new bool[bodyJoint.Length];
            foreach (var (name, joint) in joints)
            {
                if (joint < torso.Length && bodyJoint[joint] &&
                    s_torsoJoints.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    torso[joint] = true;
                }
            }

            return torso.Any(t => t) ? torso : bodyJoint;
        }

        private static NMatrix[] MeshRestPose(NMatrix[] binds, string[] names, IReadOnlyDictionary<string, int> joints,
            NMatrix[] restWorld, int[] parents)
        {
            var own = new Dictionary<int, NMatrix>();
            for (var b = 0; b < names.Length; b++)
            {
                if (joints.TryGetValue(names[b], out var joint))
                {
                    own.TryAdd(joint, binds[b]);
                }
            }

            var result = new NMatrix[restWorld.Length];
            var done = new bool[restWorld.Length];

            NMatrix Pose(int j)
            {
                if (done[j])
                {
                    return result[j];
                }

                var parent = j < parents.Length ? parents[j] : -1;
                if (own.TryGetValue(j, out var bind))
                {
                    result[j] = bind;
                }
                else if (parent >= 0 && NMatrix.Invert(restWorld[parent], out var parentInverse))
                {
                    // the rig's local transform, under where the mesh has the parent
                    result[j] = restWorld[j] * parentInverse * Pose(parent);
                }
                else
                {
                    result[j] = restWorld[j];
                }

                done[j] = true;
                return result[j];
            }

            for (var j = 0; j < result.Length; j++)
            {
                Pose(j);
            }

            return result;
        }

        /// <summary>
        /// The rig joint whose name begins the bone's, followed by Roll, Twist or _ (LeftForeArmRoll -> LeftForeArm).
        /// Only those: LeftHandIndex4 must not fall back to LeftHand.
        /// </summary>
        private static int? JointByName(string bone, IReadOnlyDictionary<string, int> joints)
        {
            for (var length = bone.Length - 1; length >= 4; length--)
            {
                var rest = bone[length..];
                if (!rest.StartsWith("Roll", StringComparison.OrdinalIgnoreCase) &&
                    !rest.StartsWith("Twist", StringComparison.OrdinalIgnoreCase) &&
                    !rest.StartsWith('_'))
                {
                    continue;
                }

                if (joints.TryGetValue(bone[..length], out var joint))
                {
                    return joint;
                }
            }

            return null;
        }

        /// <summary>
        /// The joint whose bone (from the joint to one of its children, at rest) passes nearest to the position; the
        /// nearest joint for a rig without such bones.
        /// </summary>
        private static int BoneAlong(NVector3 position, NMatrix[] restWorld, bool[] bodyJoint, int[] parents)
        {
            var best = -1;
            var bestDistance = float.MaxValue;
            for (var child = 0; child < restWorld.Length; child++)
            {
                var joint = child < parents.Length ? parents[child] : -1;
                if (!bodyJoint[child] || joint < 0 || !bodyJoint[joint])
                {
                    continue;
                }

                var a = restWorld[joint].Translation;
                var segment = restWorld[child].Translation - a;
                var length = segment.LengthSquared();
                var t = length > 0f ? Math.Clamp(NVector3.Dot(position - a, segment) / length, 0f, 1f) : 0f;
                var distance = NVector3.DistanceSquared(a + (segment * t), position);
                if (distance < bestDistance)
                {
                    best = joint;
                    bestDistance = distance;
                }
            }

            // the last joint of a chain (a finger, the head): a bone past it, such as a finger tip, follows it
            var hasChild = new bool[restWorld.Length];
            for (var child = 0; child < parents.Length && child < restWorld.Length; child++)
            {
                if (parents[child] >= 0 && bodyJoint[child])
                {
                    hasChild[parents[child]] = true;
                }
            }

            for (var j = 0; j < restWorld.Length; j++)
            {
                if (!bodyJoint[j] || hasChild[j])
                {
                    continue;
                }

                var distance = NVector3.DistanceSquared(restWorld[j].Translation, position);
                if (distance <= bestDistance)
                {
                    best = j;
                    bestDistance = distance;
                }
            }

            if (best >= 0)
            {
                return best;
            }

            for (var j = 0; j < restWorld.Length; j++)
            {
                var distance = NVector3.DistanceSquared(restWorld[j].Translation, position);
                if (bodyJoint[j] && distance < bestDistance)
                {
                    best = j;
                    bestDistance = distance;
                }
            }

            return Math.Max(best, 0);
        }

        /// <summary>
        /// The meshes' submesh sizes (vertex counts), and the bones that at least 5% of their vertices follow most (a
        /// few seam vertices do not count).
        /// </summary>
        private static (HashSet<string> Bones, List<int> Sizes) ReplacedParts(IEnumerable<CMesh> meshes)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sizes = new List<int>();
            var total = 0;
            foreach (var mesh in meshes)
            {
                if (mesh.RenderResourceBlob.Chunk is not rendRenderMeshBlob blob ||
                    MeshTools.GetOrphanRig(mesh)?.Names is not { } names)
                {
                    continue;
                }

                using var stream = new MemoryStream(blob.RenderBuffer.Buffer.GetBytes());
                foreach (var part in MeshTools.ContainRawMesh(stream, MeshTools.GetMeshesinfo(blob, mesh), true))
                {
                    sizes.Add(part.positions?.Length ?? 0);
                    foreach (var bone in DominantBones(part, names))
                    {
                        total++;
                        if (bone is not null)
                        {
                            counts[bone] = counts.GetValueOrDefault(bone) + 1;
                        }
                    }
                }
            }

            return (counts.Where(c => c.Value >= total * 0.05).Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase), sizes);
        }

        /// <summary>A submesh whose vertices (nearly all) follow the replaced bones most.</summary>
        private static bool IsReplacedPart(RawMeshContainer part, string[] names, HashSet<string> replaced)
        {
            var count = 0;
            var inside = 0;
            foreach (var bone in DominantBones(part, names))
            {
                count++;
                if (bone is not null && replaced.Contains(bone))
                {
                    inside++;
                }
            }

            return count > 0 && inside >= count * 0.8;
        }

        /// <summary>Per vertex, the name of the bone it follows most (null without weights).</summary>
        private static IEnumerable<string?> DominantBones(RawMeshContainer part, string[] names)
        {
            if (part.positions is not { Length: > 0 } positions || part.weights is null || part.boneindices is null)
            {
                yield break;
            }

            var weightCount = (int)Math.Min(part.weightCount, (uint)part.weights.GetLength(1));
            for (var i = 0; i < positions.Length; i++)
            {
                var best = -1;
                var bestWeight = 0f;
                for (var k = 0; k < weightCount; k++)
                {
                    if (part.weights[i, k] > bestWeight)
                    {
                        bestWeight = part.weights[i, k];
                        best = part.boneindices[i, k];
                    }
                }

                yield return best >= 0 && best < names.Length ? names[best] : null;
            }
        }

        private static void AddPart(RawMeshContainer part, int boneOffset, int boneCount, List<NVector3> positions,
            List<NVector3> normals, List<int> indices, List<int> vertexBones, List<float> vertexWeights, bool rigid = false)
        {
            if (part.positions is not { Length: > 0 } partPositions || part.indices is null)
            {
                return;
            }

            var first = positions.Count;
            positions.AddRange(partPositions);
            for (var i = 0; i < partPositions.Length; i++)
            {
                normals.Add(part.normals is { } n && i < n.Length ? n[i] : NVector3.UnitY);
            }

            foreach (var index in part.indices)
            {
                indices.Add(first + (int)index);
            }

            if (rigid)
            {
                for (var i = 0; i < partPositions.Length; i++)
                {
                    for (var k = 0; k < Influences; k++)
                    {
                        vertexBones.Add(boneOffset);
                        vertexWeights.Add(k == 0 ? 1f : 0f);
                    }
                }

                return;
            }

            var weightCount = part.weights is null ? 0 : (int)Math.Min(part.weightCount, (uint)Influences);
            for (var i = 0; i < partPositions.Length; i++)
            {
                for (var k = 0; k < Influences; k++)
                {
                    var bone = k < weightCount ? part.boneindices![i, k] : 0;
                    var weight = k < weightCount ? part.weights![i, k] : 0f;
                    if (bone >= boneCount)
                    {
                        weight = 0f;
                    }

                    vertexBones.Add(boneOffset + Math.Min((int)bone, Math.Max(boneCount - 1, 0)));
                    vertexWeights.Add(weight);
                }
            }
        }

        public MeshGeometry3D CreateGeometry()
        {
            var positions = new Vector3Collection(_positions.Length);
            var normals = new Vector3Collection(_normals.Length);
            for (var i = 0; i < _positions.Length; i++)
            {
                positions.Add(ToDx(_positions[i]));
                normals.Add(ToDx(_normals[i]));
            }

            var indices = new IntCollection(_indices.Length);
            foreach (var index in _indices)
            {
                indices.Add(index);
            }

            return new MeshGeometry3D
            {
                Positions = positions,
                Normals = normals,
                Indices = indices,
            };
        }

        /// <summary>Linear blend skinning with the joints' world matrices of the current pose.</summary>
        public void Skin(NMatrix[] world, NMatrix[]? deformed, Func<int, int, NMatrix?> propWorld, NMatrix photoOffset, out Vector3Collection positions,
            out Vector3Collection normals)
        {
            var skin = new NMatrix[_bones.Count];
            for (var b = 0; b < _bones.Count; b++)
            {
                var (joint, inverseBind, deformBone, deformInverseBind) = _bones[b];
                if (b >= PropBoneStart)
                {
                    var index = b - PropBoneStart;
                    if (PropGroups[index] == PhotoGroup) inverseBind *= photoOffset;
                    skin[b] = propWorld(index, joint) is { } placement
                        ? inverseBind * placement : NMatrix.CreateScale(0f);
                    continue;
                }

                skin[b] = deformed is not null && deformBone >= 0 && deformBone < deformed.Length
                    ? deformInverseBind * deformed[deformBone]
                    : joint < world.Length ? inverseBind * world[joint] : NMatrix.Identity;
            }

            var posed = new NVector3[_positions.Length];
            var posedNormals = new NVector3[_positions.Length];
            Parallel.For(0, _positions.Length, i =>
            {
                var p = NVector3.Zero;
                var n = NVector3.Zero;
                var total = 0f;
                for (var k = 0; k < Influences; k++)
                {
                    var weight = _vertexWeights[(i * Influences) + k];
                    if (weight <= 0f || _bones.Count == 0)
                    {
                        continue;
                    }

                    var m = skin[_vertexBones[(i * Influences) + k]];
                    p += NVector3.Transform(_positions[i], m) * weight;
                    n += NVector3.TransformNormal(_normals[i], m) * weight;
                    total += weight;
                }

                posed[i] = total > 0f ? p / total : _positions[i];
                posedNormals[i] = total > 0f && n.LengthSquared() > 0f ? NVector3.Normalize(n) : _normals[i];

                // a broken pose (a bad decode, a zero scale) must not reach the renderer, it rejects NaN / infinity
                if (!float.IsFinite(posed[i].X + posed[i].Y + posed[i].Z))
                {
                    posed[i] = _positions[i];
                }

                if (!float.IsFinite(posedNormals[i].X + posedNormals[i].Y + posedNormals[i].Z))
                {
                    posedNormals[i] = _normals[i];
                }
            });

            positions = new Vector3Collection(posed.Length);
            normals = new Vector3Collection(posed.Length);
            for (var i = 0; i < posed.Length; i++)
            {
                positions.Add(ToDx(posed[i]));
                normals.Add(ToDx(posedNormals[i]));
            }
        }

        private static DxVector3 ToDx(NVector3 v) => new(v.X, v.Y, v.Z);
    }
}
