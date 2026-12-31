using System.Linq;
using System.Numerics;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class AnimationPropTimelineTests
{
    [Fact]
    public void SceneInstancesKeepIndependentBoundaryFramesWhenSeekingBackwards()
    {
        AnimationPropTrack[] tracks =
        [
            new([(0, 1.806)]),
            new([(0, 18.667)]),
            new([(8.867, 13.719)])
        ];
        double Frame(int prop, int frame) => AnimationPropTimeline.At(
            tracks[prop].Windows.Select(w => (w.From, w.To, 0)), frame / 30d, 30, true, true)!.Value.Time * 30;

        Assert.Equal(411, Frame(2, 458), 6);
        Assert.Equal(458, Frame(1, 458), 6);
        Assert.Equal(54, Frame(0, 458), 6);
        Assert.Equal(266.01, Frame(2, 0), 6);
        Assert.Equal(54, Frame(0, 131), 6);
        Assert.Equal(131, Frame(1, 131), 6);
        Assert.Equal(300, Frame(2, 300), 6);
        Assert.Equal(0, Frame(0, 0), 6);
    }

    [Fact]
    public void SynchronizedTrackUsesBothClipOffsetsAndStretches()
    {
        Assert.Equal(3, AnimationPropTrack.SynchronizedTime(5, 1, 1, 1, 2, 10));
        Assert.Equal(0, AnimationPropTrack.SynchronizedTime(0, 1, 1, 0, 2, 10));
        Assert.Equal(10, AnimationPropTrack.SynchronizedTime(12, 0, 1, 0, 1, 10));
        Assert.Equal(5, AnimationPropTrack.SynchronizedTime(5, 0, 0, 0, 0, 10));
    }

    [Fact]
    public void IdenticalTemplatesWithDistinctIdsCanUseOneHandInSequence()
    {
        var a = new AnimationPropCandidate("glass.ent", "glass A", "scene", [(0, 2)], 8);
        var b = a with { Instance = 2, Windows = [(3, 4)] };
        Assert.False(AnimationPropCandidate.Ambiguous([a, b]));
        Assert.True(AnimationPropCandidate.Ambiguous([a, b with { Windows = [(1, 3)] }]));
    }

    [Fact]
    public void SynchronizedMotionReplacesRestOnceAndPreservesTheSlot()
    {
        var rest = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(new Quaternion(0, 1, -1, 0)));
        var slot = Matrix4x4.CreateTranslation(0.1f, 0, 0) * rest;
        var placed = slot * rest;
        var upright = rest * Matrix4x4.CreateTranslation(1, 2, 3);
        var motion = AnimationPropTrack.FromRest(rest, t => t == 0 ? Matrix4x4.Identity : upright)!;
        var onTable = placed * motion(1);
        Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitY, onTable)) < 1e-5f);
        Assert.True(Vector3.Distance(new Vector3(1.1f, 2, 3), onTable.Translation) < 1e-5f);
        Assert.True(Vector3.Distance(-Vector3.UnitZ, Vector3.TransformNormal(Vector3.UnitY, placed * motion(0))) < 1e-5f);
        Assert.Null(AnimationPropTrack.FromRest(default, _ => upright));
    }

    [Fact]
    public void MovingLidSharesTheHandAndOffsetButDoesNotRotateTheCase()
    {
        var hinge = Matrix4x4.CreateTranslation(-0.048f, 0, 0);
        var offset = Matrix4x4.CreateTranslation(0.02f, 0, 0);
        var hand = Matrix4x4.CreateTranslation(1, 2, 3);
        var bones = new System.Collections.Generic.Dictionary<string, System.Func<double, Matrix4x4>>
        {
            ["base"] = _ => Matrix4x4.Identity,
            ["lid"] = AnimationPropTrack.FromRest(hinge, t => Matrix4x4.CreateRotationZ((float)t) * hinge)!
        };
        var track = new AnimationPropMotion(bones, true, offset);
        var opened = hinge * track.Sample("lid", 1, hand);
        Assert.Equal(offset * hand, track.Sample("base", 1, hand));
        Assert.True(Vector3.Distance((hinge * offset * hand).Translation, opened.Translation) < 1e-5f);
        Assert.True(opened.M12 > 0.8f);
        Assert.Equal(hinge * offset * hand, hinge * track.Sample("lid", 0, hand));
        Assert.Equal(Matrix4x4.Identity, (track with { Attached = false }).Sample("base", 1, hand));
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, false)]
    public void BaseTrajectoryAndSceneAttachmentDeterminePlacement(bool baseMoves, bool rootMoves,
        bool hasAttachment, bool expected) =>
        Assert.Equal(expected, AnimationPropMotion.UseHolder(baseMoves, rootMoves, hasAttachment));

    [Fact]
    public void AttachedPartKeepsItsHingeButDoesNotApplyExtractedMotionTwice()
    {
        var hand = Matrix4x4.CreateTranslation(0.2f, 1.3f, 0.4f);
        var root = Matrix4x4.CreateRotationY(0.6f) * Matrix4x4.CreateTranslation(0.32f, 0.3f, 0.98f);
        var rest = Matrix4x4.CreateRotationX(0.5f);
        var hinge = Matrix4x4.CreateRotationZ(1.56f) * Matrix4x4.CreateTranslation(-0.048f, 0, 0);
        var actual = AnimationPropMotion.RelativeToHolder(hinge * root, root, rest) * hand;
        var expected = hinge * rest * hand;
        Assert.True(Vector3.Distance(expected.Translation, actual.Translation) < 1e-5f);
        Assert.True(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, expected),
            Vector3.TransformNormal(Vector3.UnitX, actual)) < 1e-5f);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void IndependentOptionsAndSlotChanges(bool before, bool after)
    {
        AnimationPropSample? At(double time) => AnimationPropTimeline.At(
            [(4, 5, 1), (1, 2, 0)], time, 30, before, after);
        Assert.Equal(before ? new AnimationPropSample(0, 1) : (AnimationPropSample?)null, At(0));
        Assert.Equal(new AnimationPropSample(0, 1.5), At(1.5));
        Assert.Equal(after ? new AnimationPropSample(0, 59d / 30) : (AnimationPropSample?)null, At(3));
        Assert.Equal(new AnimationPropSample(1, 4), At(4));
        Assert.Equal(after ? new AnimationPropSample(1, 149d / 30) : (AnimationPropSample?)null, At(5));
    }

    [Fact]
    public void ShortAndOverlappingWindowsUseTheLastActualContact()
    {
        Assert.Null(AnimationPropTimeline.At([], 3, 30, true, true));
        Assert.Equal(new AnimationPropSample(0, 1.001),
            AnimationPropTimeline.At([(1.001, 1.002, 0)], 3, 30, true, true));
        Assert.Equal(new AnimationPropSample(0, 3.5),
            AnimationPropTimeline.At([(1, 4, 0), (2, 3, 0)], 3.5, 30, true, true));
    }
}
