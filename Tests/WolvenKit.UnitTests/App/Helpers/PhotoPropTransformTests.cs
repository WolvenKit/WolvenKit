using System;
using System.Numerics;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class PhotoPropTransformTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void HandleAndFieldUseTheSameLocalAxis(int axis)
    {
        var pose = new PhotoPropTransform(new(0.03f, -0.01f, 0.02f), new(37, -51, 64));
        var moved = pose.Set(axis, pose.Get(axis) + 0.01f);
        Assert.True(Vector3.Distance(moved.Matrix.Translation,
            pose.Matrix.Translation + pose.Axis(axis, false) * 0.01f) < 1e-6f);

        var rotated = pose.Set(axis + 3, pose.Get(axis + 3) + 15);
        var delta = Quaternion.CreateFromAxisAngle(pose.Axis(axis, true), MathF.PI / 12);
        foreach (var basis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var expected = Vector3.Transform(Vector3.TransformNormal(basis, pose.Matrix), delta);
            Assert.True(Vector3.Distance(expected, Vector3.TransformNormal(basis, rotated.Matrix)) < 1e-5f);
        }
        Assert.Equal(pose.Matrix.Translation, rotated.Matrix.Translation);
    }

    [Fact]
    public void ResetAndInvalidFieldsAreSafe()
    {
        var pose = new PhotoPropTransform();
        Assert.Equal(Matrix4x4.Identity, pose.Matrix);
        Assert.Equal(pose, pose.Set(1, float.NaN));
        Assert.Equal(pose, pose.Set(3, float.PositiveInfinity));
        Assert.Equal(new Vector3(1, 3, -2), pose.Set(0, 1).Set(1, 2).Set(2, 3).Matrix.Translation);
    }
}
