using System.Collections.Generic;
using System.Numerics;
using WolvenKit.App.ViewModels.Documents;
using WolvenKit.Modkit.RED4.GeneralStructs;
using WolvenKit.RED4.Types;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace WolvenKit.UnitTests.App.Helpers;

public class FirearmPropTests
{
    [Fact]
    public void CorrectsRoundsLocallyBeforeEitherHandPlacement()
    {
        var mesh = new CMesh();
        mesh.BoneNames.Add("mag_plug");
        mesh.BoneNames.Add("round");
        mesh.BoneRigMatrices.Add(new CMatrix());
        var inverseBind = new CMatrix();
        inverseBind.W.Y = -0.02f;
        mesh.BoneRigMatrices.Add(inverseBind);
        var bones = new Dictionary<string, Matrix4x4>
        {
            ["mag_plug"] = Matrix4x4.Identity,
            ["round"] = Matrix4x4.CreateTranslation(0, 0, -0.01f)
        };
        var corrections = RDTMeshViewModel.PropRestCorrections(mesh, bones);
        Assert.NotNull(corrections);
        var part = new RawMeshContainer
        {
            positions = [V3.Zero, new V3(0, 0, -0.02f), V3.Zero],
            boneindices = new ushort[,] { { 0, 0 }, { 1, 0 }, { 0, 1 } },
            weights = new float[,] { { 1, 0 }, { 1, 0 }, { 0.5f, 0.5f } },
            weightCount = 2
        };
        RDTMeshViewModel.ApplySkinBindCorrections(part, corrections);
        Assert.Equal(V3.Zero, part.positions[0]);
        Assert.True(V3.Distance(new V3(0, 0, -0.01f), part.positions[1]) < 1e-6f);
        Assert.True(V3.Distance(new V3(0, 0, 0.005f), part.positions[2]) < 1e-6f);
        foreach (var side in new[] { -1f, 1f })
        {
            var hand = Matrix4x4.CreateTranslation(side, 0, 0);
            Assert.True(V3.Distance(new V3(side, 0, -0.01f), V3.Transform(part.positions[1], hand)) < 1e-6f);
        }
    }

    [Fact]
    public void IgnoresMissingAndAlreadyAlignedBindings()
    {
        var bones = new Dictionary<string, Matrix4x4>();
        var mesh = new CMesh();
        mesh.BoneNames.Add("round");
        Assert.Null(RDTMeshViewModel.PropRestCorrections(mesh, bones));
        mesh.BoneRigMatrices.Add(new CMatrix());
        Assert.Null(RDTMeshViewModel.PropRestCorrections(mesh, bones));
        bones["round"] = Matrix4x4.Identity;
        Assert.Null(RDTMeshViewModel.PropRestCorrections(mesh, bones));
    }

    [Fact]
    public void NueMagazineNeedsBindCorrectionWhileGritIsAlreadyAligned()
    {
        // Exported mag_std transforms rounded to remove rotation noise.
        var mesh = new CMesh();
        mesh.BoneNames.Add("mag_std");
        var bind = new CMatrix();
        bind.X.X = -1;
        bind.Y.Y = bind.Z.Z = 0;
        bind.Y.Z = bind.Z.Y = 1;
        mesh.BoneRigMatrices.Add(bind);
        var bones = new Dictionary<string, Matrix4x4>
        {
            ["mag_std"] = new Matrix4x4(-1,0,0,0, 0,0,-1,0, 0,-1,0,0, 0,0,0,1)
        };
        Assert.Null(RDTMeshViewModel.PropRestCorrections(mesh, bones));

        bind.W.Y = -0.0602234f;
        bind.W.Z = -0.0195881f;
        var corrections = RDTMeshViewModel.PropRestCorrections(mesh, bones);
        Assert.NotNull(corrections);
        var slot = Matrix4x4.CreateTranslation(0, 0.020120f, -0.025273f);
        var origin = V3.Transform(V3.Zero, corrections[0] * slot);
        Assert.True(V3.Distance(origin, new V3(0, -0.0401034f, -0.0056849f)) < 1e-6f);
    }
}
