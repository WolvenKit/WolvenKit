using System;
using System.Collections.Generic;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.RED4.Types;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// Skinned meshes whose bind pose is not their rig's rest pose. The game skins every vertex to the rig, so such a part
/// shows where the rig puts it; the preview draws the vertices as stored, which leaves it somewhere else. The Atlus AV's
/// decals (av_zetatech_atlus__ext01_body_decals_ncpd.mesh) were stored with "base" at (0, -1.07, -1.21), 1.6 m away from
/// the rig's: they hung under the hull. Such meshes are moved to the rig's rest pose, as the game shows them.
/// Characters' rigs are left alone: their meshes are bound as their rigs stand.
/// </summary>
public partial class RDTMeshViewModel
{
    /// <summary>
    /// A rig component's bones at rest. One bound to another rig component (a weapon's magazine rig on its base rig)
    /// takes the bones that rig also has from it, and its root "&lt;part&gt;_plug" sits on that rig's "&lt;part&gt;_slot",
    /// as the game puts a weapon's parts together: the shared w_handgun__mag_std.rig (root mag_plug, its meshes made
    /// around the origin) goes onto the Lexington's mag_slot. In the model's space (game axes), by bone name.
    /// </summary>
    private sealed class RigRestPose
    {
        private readonly string[] _names;
        private readonly int[] _parents;
        private readonly NMatrix[] _locals;
        private Dictionary<string, NMatrix>? _exact;
        private Dictionary<string, NMatrix>? _anyCase;
        private bool _resolving;

        public RigRestPose(string rigPath, string? parentRig, string[] names, int[] parents, NMatrix[] locals)
        {
            RigPath = rigPath;
            ParentRig = parentRig;
            _names = names;
            _parents = parents;
            _locals = locals;
        }

        public string RigPath { get; }

        /// <summary>The rig component this one is bound to, if any.</summary>
        public string? ParentRig { get; }

        /// <summary>The exact name first: a rig may have "Base" and "base" (av_zetatech_atlus_02__basic_01.rig).</summary>
        public bool TryGet(string name, IReadOnlyDictionary<string, RigRestPose> rigs, out NMatrix world)
        {
            Resolve(rigs);
            world = default;
            return (_exact?.TryGetValue(name, out world) ?? false) || (_anyCase?.TryGetValue(name, out world) ?? false);
        }

        /// <summary>A key for the shared geometry: this rig and, when bound to one, its parent's.</summary>
        public string Key(IReadOnlyDictionary<string, RigRestPose> rigs) =>
            ParentRig is { } parent && rigs.TryGetValue(parent, out var parentPose) && parentPose != this
                ? RigPath + ">" + parentPose.Key(rigs)
                : RigPath;

        private void Resolve(IReadOnlyDictionary<string, RigRestPose> rigs)
        {
            if (_exact != null || _resolving)
            {
                return;
            }

            _resolving = true;
            try
            {
                var parentPose = ParentRig is { } parentName && rigs.TryGetValue(parentName, out var p) && p != this ? p : null;
                var world = new NMatrix[_names.Length];
                var exact = new Dictionary<string, NMatrix>(StringComparer.Ordinal);
                var anyCase = new Dictionary<string, NMatrix>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < _names.Length; i++)
                {
                    var parent = _parents[i];
                    if (parentPose != null && _names[i].Length > 0 && parentPose.TryGet(_names[i], rigs, out var synced))
                    {
                        world[i] = synced;
                    }
                    else if (parent >= 0 && parent < i)
                    {
                        world[i] = _locals[i] * world[parent];
                    }
                    else if (parentPose != null &&
                             _names[i].EndsWith("_plug", StringComparison.OrdinalIgnoreCase) &&
                             parentPose.TryGet(_names[i][..^"_plug".Length] + "_slot", rigs, out var slot))
                    {
                        world[i] = _locals[i] * slot;
                    }
                    else
                    {
                        world[i] = _locals[i];
                    }
                    if (_names[i].Length > 0)
                    {
                        exact.TryAdd(_names[i], world[i]);
                        anyCase.TryAdd(_names[i], world[i]);
                    }
                }

                _anyCase = anyCase;
                _exact = exact;
            }
            finally
            {
                _resolving = false;
            }
        }
    }

    /// <summary>The rest poses of the rig components, by component name (vehicles', props': not characters').</summary>
    private readonly Dictionary<string, RigRestPose> _rigRestPoses = new();

    /// <summary>The preview's axes (Y up) to the game's (Z up), row vectors: (x, y, z) -> (x, -z, y).</summary>
    private static readonly NMatrix s_previewToGame = new(
        1, 0, 0, 0,
        0, 0, 1, 0,
        0, -1, 0, 0,
        0, 0, 0, 1);

    /// <summary>The game's axes to the preview's: (x, y, z) -> (x, z, -y).</summary>
    private static readonly NMatrix s_gameToPreview = new(
        1, 0, 0, 0,
        0, 0, -1, 0,
        0, 1, 0, 0,
        0, 0, 0, 1);

    private static bool IsCharacterRig(string rigPath) =>
        rigPath.StartsWith(@"base\characters\", StringComparison.OrdinalIgnoreCase) ||
        rigPath.StartsWith(@"ep1\characters\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Keeps a rig component's rest pose (and the rig component it is bound to), for the meshes skinned to it.</summary>
    private void CollectRigRestPose(string componentName, animRig rig, string? rigPath, string? bindName)
    {
        if (string.IsNullOrEmpty(rigPath) || IsCharacterRig(rigPath))
        {
            _rigRestPoses.Remove(componentName);
            return;
        }

        var count = Math.Min(rig.BoneNames.Count, Math.Min(rig.BoneTransforms.Count, rig.BoneParentIndexes.Count));
        var names = new string[count];
        var parents = new int[count];
        var locals = new NMatrix[count];
        for (var i = 0; i < count; i++)
        {
            var t = rig.BoneTransforms[i];
            locals[i] =
                NMatrix.CreateScale((float)t.Scale.X, (float)t.Scale.Y, (float)t.Scale.Z) *
                NMatrix.CreateFromQuaternion(NQuaternion.Normalize(new NQuaternion(
                    (float)t.Rotation.I, (float)t.Rotation.J, (float)t.Rotation.K, (float)t.Rotation.R))) *
                NMatrix.CreateTranslation((float)t.Translation.X, (float)t.Translation.Y, (float)t.Translation.Z);
            parents[i] = (int)rig.BoneParentIndexes[i];
            names[i] = rig.BoneNames[i].GetResolvedText() ?? "";
        }

        var parentRig = string.IsNullOrEmpty(bindName) || bindName == componentName ? null : bindName;
        _rigRestPoses[componentName] = new RigRestPose(rigPath, parentRig, names, parents, locals);
    }

    /// <summary>
    /// What moves each of a mesh's bones from its bind pose to its rig's rest pose (in the preview's axes), and the rig
    /// it is for (part of the shared geometry's key); null where the mesh is bound as its rig stands, or has no rig.
    /// </summary>
    private (NMatrix[] Corrections, string Rig)? SkinBindCorrections(CMesh mesh, string? skinName)
    {
        if (skinName is null || !_rigRestPoses.TryGetValue(skinName, out var rest))
        {
            return null;
        }

        var corrections = RestCorrections(mesh, name => rest.TryGet(name, _rigRestPoses, out var world) ? world : null);
        return corrections is null ? null : (corrections, rest.Key(_rigRestPoses));
    }

    // The lookup supplies bone transforms in game space, relative to the mesh placement.
    internal static NMatrix[]? RestCorrections(CMesh mesh, Func<string, NMatrix?> lookup)
    {
        if (mesh.BoneNames.Count == 0 || mesh.BoneRigMatrices.Count < mesh.BoneNames.Count)
        {
            return null;
        }

        var corrections = new NMatrix[mesh.BoneNames.Count];
        var moved = false;
        for (var b = 0; b < corrections.Length; b++)
        {
            corrections[b] = NMatrix.Identity;
            if (mesh.BoneNames[b].GetResolvedText() is not { Length: > 0 } name || lookup(name) is not { } world)
            {
                continue;
            }

            // the bind matrix takes a vertex from the mesh's space to the bone's, the rest pose from there to the model's
            var correction = ToNMatrix(mesh.BoneRigMatrices[b]) * world;
            if (IsNearIdentity(correction))
            {
                continue;
            }

            corrections[b] = s_previewToGame * correction * s_gameToPreview;
            moved = true;
        }

        return moved ? corrections : null;
    }

    internal static NMatrix[]? PropRestCorrections(CMesh mesh, IReadOnlyDictionary<string, NMatrix> bones) =>
        RestCorrections(mesh, name => bones.TryGetValue(name, out var local)
            ? s_gameToPreview * local * s_previewToGame : null);

    private static NMatrix ToNMatrix(CMatrix m) => new(
        m.X.X, m.X.Y, m.X.Z, m.X.W,
        m.Y.X, m.Y.Y, m.Y.Z, m.Y.W,
        m.Z.X, m.Z.Y, m.Z.Z, m.Z.W,
        m.W.X, m.W.Y, m.W.Z, m.W.W);

    /// <summary>Within a millimeter and a thousandth of the identity (rounding of the stored matrices).</summary>
    private static bool IsNearIdentity(NMatrix m)
    {
        var d = m - NMatrix.Identity;
        return Math.Abs(d.M11) < 1e-3f && Math.Abs(d.M12) < 1e-3f && Math.Abs(d.M13) < 1e-3f &&
               Math.Abs(d.M21) < 1e-3f && Math.Abs(d.M22) < 1e-3f && Math.Abs(d.M23) < 1e-3f &&
               Math.Abs(d.M31) < 1e-3f && Math.Abs(d.M32) < 1e-3f && Math.Abs(d.M33) < 1e-3f &&
               Math.Abs(d.M41) < 1e-3f && Math.Abs(d.M42) < 1e-3f && Math.Abs(d.M43) < 1e-3f;
    }

    /// <summary>Moves a submesh's vertices by their bones' corrections, weighted (positions, normals, tangents).</summary>
    internal static void ApplySkinBindCorrections(RawMeshContainer mesh, NMatrix[] corrections)
    {
        if (mesh.positions is not { } positions || mesh.boneindices is not { } bones || mesh.weights is not { } weights ||
            mesh.weightCount == 0)
        {
            return;
        }

        var influences = (int)Math.Min(mesh.weightCount, (uint)Math.Min(bones.GetLength(1), weights.GetLength(1)));
        var count = Math.Min(positions.Length, bones.GetLength(0));
        for (var i = 0; i < count; i++)
        {
            var blend = new NMatrix();
            var total = 0f;
            for (var k = 0; k < influences; k++)
            {
                var weight = weights[i, k];
                if (weight <= 0)
                {
                    continue;
                }

                var bone = bones[i, k];
                blend += (bone < corrections.Length ? corrections[bone] : NMatrix.Identity) * weight;
                total += weight;
            }

            if (total <= 0)
            {
                continue;
            }

            blend *= 1f / total;
            positions[i] = NVector3.Transform(positions[i], blend);
            if (mesh.normals is { } normals && i < normals.Length)
            {
                normals[i] = NVector3.Normalize(NVector3.TransformNormal(normals[i], blend));
            }

            if (mesh.tangents is { } tangents && i < tangents.Length)
            {
                var t = tangents[i];
                var direction = NVector3.Normalize(NVector3.TransformNormal(new NVector3(t.X, t.Y, t.Z), blend));
                tangents[i] = new NVector4(direction, t.W);
            }
        }
    }
}
