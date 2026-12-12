using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using DxVector3 = SharpDX.Vector3;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using Point3D = System.Windows.Media.Media3D.Point3D;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>A bone picked in the viewport: highlighted, with its name and transform on the current frame.</summary>
public partial class RDTAnimationPreviewViewModel
{
    private int _selectedJoint = -1;

    /// <summary>The picked bone's name, parent and transform now; empty with none picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedJoint))]
    private string _selectedJointInfo = "";

    /// <summary>A bone is picked.</summary>
    public bool HasSelectedJoint => SelectedJointInfo.Length > 0;

    /// <summary>The picked bone's joint, drawn over the skeleton.</summary>
    [ObservableProperty] private PointGeometry3D? _selectedJointPoint;

    /// <summary>The joints one can pick now (as the skeleton shows them): index and position in the preview's axes.</summary>
    public IEnumerable<(int Index, Point3D Position)> PickableJoints()
    {
        if (!ShowSkeleton)
        {
            yield break;
        }

        for (var i = 0; i < _joints.Length && i < _world.Length; i++)
        {
            var isBody = !_helpers[i] && !_roots[i];
            if (isBody || ShowHelperBones)
            {
                var t = _world[i].Translation;
                yield return (i, new Point3D(t.X, t.Y, t.Z));
            }
        }
    }

    /// <summary>Picks a bone (-1: none).</summary>
    public void SelectJoint(int index)
    {
        _selectedJoint = index >= 0 && index < _joints.Length ? index : -1;
        UpdateSelectedJoint();
    }

    /// <summary>After a pose: the picked bone's highlight and numbers follow it.</summary>
    private void UpdateSelectedJoint()
    {
        if (_selectedJoint < 0 || _selectedJoint >= _joints.Length || _selectedJoint >= _world.Length)
        {
            _selectedJoint = -1;
            SelectedJointPoint = null;
            SelectedJointInfo = "";
            return;
        }

        var i = _selectedJoint;
        var world = _world[i];
        var parent = _parents[i];
        var local = parent >= 0 && parent < _world.Length && NMatrix.Invert(_world[parent], out var parentInverse)
            ? world * parentInverse
            : world;

        SelectedJointPoint = new PointGeometry3D { Positions = new Vector3Collection { new DxVector3(world.Translation.X, world.Translation.Y, world.Translation.Z) } };

        // in the game's axes (Z up), as the rig and the animation keep them
        NMatrix.Decompose(local, out _, out var rotation, out var translation);
        var gameRotation = new NQuaternion(rotation.X, -rotation.Z, rotation.Y, rotation.W);
        var (pitch, yaw, roll) = EulerDegrees(gameRotation);
        var position = world.Translation;
        SelectedJointInfo = string.Join("\n",
            _joints[i].Name ?? $"bone {i}",
            "parent: " + (parent >= 0 ? _joints[parent].Name ?? $"bone {parent}" : "none"),
            $"local position: {Num(translation.X)}, {Num(-translation.Z)}, {Num(translation.Y)}",
            $"local rotation: {Num(pitch)}°, {Num(yaw)}°, {Num(roll)}° (X, Y, Z)",
            $"local quaternion: {Num(gameRotation.X)}, {Num(gameRotation.Y)}, {Num(gameRotation.Z)}, {Num(gameRotation.W)}",
            $"model position: {Num(position.X)}, {Num(-position.Z)}, {Num(position.Y)}");

        static string Num(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>A rotation as angles about X, Y and Z (applied in that order), in degrees.</summary>
    private static (float X, float Y, float Z) EulerDegrees(NQuaternion q)
    {
        const float toDegrees = 180f / MathF.PI;
        var sinX = 2f * ((q.W * q.X) + (q.Y * q.Z));
        var cosX = 1f - (2f * ((q.X * q.X) + (q.Y * q.Y)));
        var sinY = Math.Clamp(2f * ((q.W * q.Y) - (q.Z * q.X)), -1f, 1f);
        var sinZ = 2f * ((q.W * q.Z) + (q.X * q.Y));
        var cosZ = 1f - (2f * ((q.Y * q.Y) + (q.Z * q.Z)));
        return (MathF.Atan2(sinX, cosX) * toDegrees, MathF.Asin(sinY) * toDegrees, MathF.Atan2(sinZ, cosZ) * toDegrees);
    }
}
