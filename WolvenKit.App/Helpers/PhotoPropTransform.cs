using System;
using System.Numerics;

namespace WolvenKit.App.Helpers;

// Fields use game axes and degrees. Preview uses Y up and row vectors.
public readonly record struct PhotoPropTransform(Vector3 Position, Vector3 Degrees)
{
    private const float Radians = MathF.PI / 180;
    private Quaternion X => Quaternion.CreateFromAxisAngle(Vector3.UnitX, Degrees.X * Radians);
    private Quaternion XY => X * Quaternion.CreateFromAxisAngle(-Vector3.UnitZ, Degrees.Y * Radians);

    public Matrix4x4 Matrix => Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(
        XY * Quaternion.CreateFromAxisAngle(Vector3.UnitY, Degrees.Z * Radians))) *
        Matrix4x4.CreateTranslation(Position.X, Position.Z, -Position.Y);

    // The rotation handles follow the Euler axes of the numeric fields.
    public Vector3 Axis(int index, bool rotate) => index switch
    {
        0 => Vector3.UnitX,
        1 => rotate ? Vector3.Transform(-Vector3.UnitZ, X) : -Vector3.UnitZ,
        2 => rotate ? Vector3.Transform(Vector3.UnitY, XY) : Vector3.UnitY,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public float Get(int index) => index < 3 ? Position[index] : Degrees[index - 3];

    public PhotoPropTransform Set(int index, float value)
    {
        if (!float.IsFinite(value)) return this;
        var vector = index < 3 ? Position : Degrees;
        vector[index % 3] = value;
        return index < 3 ? this with { Position = vector } : this with { Degrees = vector };
    }
}
