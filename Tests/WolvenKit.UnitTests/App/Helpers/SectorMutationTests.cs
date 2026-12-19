using System;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;
using Xunit;

namespace Wolvenkit.Test.App.Helpers;

public class SectorMutationTests
{
    private static SectorObject Row(worldNode node, worldCompiledNodeInstanceSetupInfo? entry = null)
    {
        var (kind, elements) = SectorObjectList.Elements(node, 0, entry ?? new());
        return new SectorObject
        {
            NodeDataIndex = 0, NodeIndex = 0, InnerIndex = 0, ClassName = node.GetType().Name,
            Group = "Test", Name = "test", Variant = 0, VariantName = "Persistent",
            ElementKind = kind, Elements = elements
        };
    }

    [Fact]
    public void ShapeRemovalRoundTripsWithoutRemovingItsActor()
    {
        var actor = new CollisionActor();
        actor.Shapes.Add(new CollisionShapeSimple());
        var node = new worldCollisionNode
        {
            NumActors = 1,
            CompiledData = new DataBuffer { Data = new CollisionBuffer { Actors = { actor } } }
        };
        var row = Row(node);
        row.Elements[0].Shapes[0].IsChecked = true;
        var yaml = SectorObjectList.BuildXlRemoval("test.streamingsector", 1, [row]);
        Assert.Contains("actorDeletions: [[0, 0]]", yaml);
        var valid = SectorXlCheck.Check(SectorXlCheck.Parse(yaml)[0], [row]);
        Assert.Empty(valid.Problems);
        Assert.Empty(valid.Valid[0].Elements);
        Assert.Equal((0, 0), Assert.Single(valid.Valid[0].Shapes!));
        var invalid = SectorXlCheck.Parse(yaml.Replace("[0, 0]", "[0, 5]"))[0];
        Assert.NotEmpty(SectorXlCheck.Check(invalid, [row]).Problems);
    }

    [Fact]
    public void ExportsEditableOverridesAndPositiveProxyDelta()
    {
        var row = new SectorObject
        {
            NodeDataIndex = 0, NodeIndex = 0, InnerIndex = 0,
            ClassName = nameof(worldCookedGenericProxyMeshNode), Group = "Test",
            Name = "Proxy", Variant = 0, VariantName = "Persistent",
            Resource = @"base	est.mesh", Appearance = "author's appearance"
        };
        var yaml = SectorObjectList.BuildXlMutation("test.streamingsector", 1, [row],
            includeResource: true, includeAppearance: true, proxyNodesDelta: 2);
        Assert.Contains("resource: 'base", yaml);
        Assert.Contains("appearance: 'author''s appearance'", yaml);
        Assert.Contains("nbNodesUnderProxyDiff: 2", yaml);
        Assert.Empty(SectorXlCheck.Check(SectorXlCheck.Parse(yaml)[0], [row]).Problems);
        var invalid = SectorXlCheck.Parse(yaml.Replace("nbNodesUnderProxyDiff: 2", "nbNodesUnderProxyDiff: 0"))[0];
        Assert.NotEmpty(SectorXlCheck.Check(invalid, [row]).Problems);
    }

    private static SectorObject Mesh(ushort count = 3)
    {
        static RenderProxyTransform Instance(float x) => new()
        {
            Transform = new WorldTransform
            {
                Position = new WorldPosition { X = x, Y = 989, Z = 30.5f },
                Orientation = new Quaternion { I = 0, J = 1, K = 0, R = 0 }
            },
            Scale = new Vector3 { X = 1, Y = 2, Z = 3 }
        };

        return Row(new worldInstancedMeshNode
        {
            Buffer = new DataBuffer { Data = new worldInstancedMeshNodeBuffer
            {
                TransformRanges = { new TransformRange { TransformIndex = 1, TransformCount = count } }
            } },
            CookedWorldTransformsBuffer = new DataBuffer { Data = new WorldTransformsBuffer
            {
                Transforms = { Instance(999), Instance(-784.75f), Instance(12), Instance(23) }
            } }
        });
    }

    [Fact]
    public void MeshUsesWorldTransformsFromItsRangeWithLocalIndices()
    {
        var row = Mesh();
        var yaml = SectorObjectList.BuildXlMutation("x", 1, [row]);
        var mutation = Assert.Single(Assert.Single(SectorXlCheck.Parse(yaml)).Mutations);
        Assert.Null(mutation.ParseProblem);
        Assert.Equal(new[] { 0, 1, 2 }, mutation.Elements);
        Assert.Contains("expectedInstances: 3", yaml);
        Assert.Contains("position: [-784.75, 989.0, 30.5, 0.0]", yaml);
        Assert.Contains("orientation: [0.0, 1.0, 0.0, 0.0]", yaml);
        Assert.Contains("scale: [1.0, 2.0, 3.0]", yaml);
        Assert.DoesNotContain("999.0", yaml);
        Assert.DoesNotContain("position: [0.0", yaml);
    }

    [Fact]
    public void CheckedInstancesKeepOriginalIndicesAndFullCount()
    {
        var row = Mesh();
        row.Elements[0].IsChecked = row.Elements[2].IsChecked = true;
        var yaml = SectorObjectList.BuildXlMutation("x", 1, [row]);
        Assert.Equal(new[] { 0, 2 }, Assert.Single(Assert.Single(SectorXlCheck.Parse(yaml)).Mutations).Elements);
        Assert.Contains("expectedInstances: 3", yaml);
        Assert.DoesNotContain("position: [12.0", yaml);
        Assert.EndsWith(SectorObjectList.BuildXlMutation("x", 1, [row], entriesOnly: true), yaml);
    }

    [Fact]
    public void MissingTransformCannotSilentlyBecomeOrigin()
    {
        var row = Mesh(4);
        Assert.Throws<InvalidOperationException>(() => SectorObjectList.BuildXlMutation("x", 1, [row]));
        row.Elements[1].IsChecked = true;
        Assert.Contains("position: [12.0", SectorObjectList.BuildXlMutation("x", 1, [row]));
    }

    [Fact]
    public void DestructibleInstanceUsesEntryRotationAndTranslationWithoutScale()
    {
        var entry = new worldCompiledNodeInstanceSetupInfo
        {
            Transform = new Transform { Position = new Vector4 { X = 10 }, Orientation = new Quaternion { K = 1, R = 0 } },
            Scale = new Vector3 { X = 3, Y = 3, Z = 3 }
        };
        var row = Row(new worldInstancedDestructibleMeshNode
        {
            InstanceTransforms = { new Transform { Position = new Vector4 { X = 2 }, Orientation = new Quaternion { I = 1, R = 0 } } }
        }, entry);
        Assert.DoesNotContain("instanceMutations", SectorObjectList.BuildXlMutation("x", 1, [row]));
        row.Elements[0].IsChecked = true;
        var yaml = SectorObjectList.BuildXlMutation("x", 1, [row]);
        Assert.Contains("position: [8.0, 0.0, 0.0, 0.0]", yaml);
        Assert.Contains("orientation: [0.0, 1.0, 0.0, 0.0]", yaml);
        Assert.DoesNotContain("scale:", yaml);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyCheckedActorsGetIndividualTransforms(bool cooked)
    {
        var position = new WorldPosition { X = -42 };
        var row = cooked ? Row(new worldCookedCollisionNode
        {
            Buffer = new DataBuffer { Data = new worldCookedCollisionInfoBuffer
            {
                CollisionNodeInfos = { new worldCookedCollisionNodeInfo { NumActors = 2 } }
            } },
            CompiledData = new DataBuffer { Data = new worldCookedCollisionNodeBuffer
            {
                CollisionNodes = { new worldCookedCollisionInnerNode
                {
                    Actors = { new worldCookedCollisionActor(), new worldCookedCollisionActor { Transform = new WorldTransform { Position = position } } }
                } }
            } }
        }) : Row(new worldCollisionNode
        {
            NumActors = 2,
            CompiledData = new DataBuffer { Data = new CollisionBuffer
            {
                Actors = { new CollisionActor(), new CollisionActor { Position = position } }
            } }
        });
        Assert.DoesNotContain("actorMutations", SectorObjectList.BuildXlMutation("x", 1, [row]));
        row.Elements[1].IsChecked = true;
        var yaml = SectorObjectList.BuildXlMutation("x", 1, [row]);
        Assert.Contains("expectedActors: 2", yaml);
        Assert.Contains("position: [-42.0", yaml);
        Assert.DoesNotContain("scale:", yaml);
        Assert.Equal(new[] { 1 }, Assert.Single(Assert.Single(SectorXlCheck.Parse(yaml)).Mutations).Elements);
    }
}
