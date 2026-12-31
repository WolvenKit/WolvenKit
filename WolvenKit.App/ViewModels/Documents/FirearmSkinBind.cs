using System;
using System.Collections.Generic;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.RED4.Types;
using NMatrix = System.Numerics.Matrix4x4;
using NVector3 = System.Numerics.Vector3;
using NVector4 = System.Numerics.Vector4;

namespace WolvenKit.App.ViewModels.Documents;
internal static class FirearmSkinBind
{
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
