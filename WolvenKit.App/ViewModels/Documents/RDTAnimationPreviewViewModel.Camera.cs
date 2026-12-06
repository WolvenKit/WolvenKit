using System;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using Point3D = System.Windows.Media.Media3D.Point3D;
using Rect3D = System.Windows.Media.Media3D.Rect3D;
using Vector3D = System.Windows.Media.Media3D.Vector3D;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>The camera: framing the character from a side, and following it as root motion carries it away.</summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>The camera moves along with the character (its trajectory / root joint) on the ground.</summary>
    [ObservableProperty] private bool _followCharacter;

    private Point3D? _followAnchor;
    private int _followJoint = -2;

    partial void OnFollowCharacterChanged(bool value) => _followAnchor = null;

    /// <summary>A facial animation (a head's rig): the camera frames the face, not the whole skeleton.</summary>
    public bool IsFacial => _isFacial;

    /// <summary>
    /// The character as it stands now: the body's vertices when the body is shown, else the skeleton's joints (not the
    /// ground grid, which frames far too wide). For a facial animation, the head: its mesh, else the Head joint and the
    /// face joints under it (a head's rig also has the spine down to the ground, which would frame a tiny face).
    /// </summary>
    public Rect3D CharacterBounds()
    {
        var positions = ShowBody && BodyGeometry?.Positions is { Count: > 0 } body
            ? body
            : _isFacial && HeadJointPoints() is { Count: > 0 } head ? head : JointPoints?.Positions;
        if (positions is null || positions.Count == 0)
        {
            return Rect3D.Empty;
        }

        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        foreach (var p in positions)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
            maxZ = Math.Max(maxZ, p.Z);
        }

        return new Rect3D(minX, minY, minZ, maxX - minX, maxY - minY, maxZ - minZ);
    }

    /// <summary>Where the Head joint and the joints under it are now; none when the rig has no Head joint.</summary>
    private Vector3Collection? HeadJointPoints()
    {
        var head = Array.FindIndex(_joints, j => string.Equals(j.Name, "Head", StringComparison.Ordinal));
        if (head < 0)
        {
            head = Array.FindIndex(_joints, j => string.Equals(j.Name, "Head", StringComparison.OrdinalIgnoreCase));
        }

        if (head < 0 || _world.Length != _joints.Length || _parents.Length != _joints.Length)
        {
            return null;
        }

        var points = new Vector3Collection();
        for (var i = 0; i < _joints.Length; i++)
        {
            var joint = i;
            while (joint >= 0 && joint != head)
            {
                joint = _parents[joint];
            }

            if (joint == head)
            {
                var t = _world[i].Translation;
                points.Add(new SharpDX.Vector3(t.X, t.Y, t.Z));
            }
        }

        return points;
    }

    /// <summary>After a pose: the camera moves by what the character moved on the ground since the last one.</summary>
    private void FollowCamera()
    {
        if (!FollowCharacter || Camera is not ProjectionCamera camera || FollowPoint() is not { } point)
        {
            _followAnchor = null;
            return;
        }

        if (_followAnchor is { } last)
        {
            // on the ground only: a jump or a crouch doesn't shake the view
            var moved = new Vector3D(point.X - last.X, 0, point.Z - last.Z);
            if (moved.LengthSquared > 1e-12)
            {
                camera.Position += moved;
            }
        }

        _followAnchor = point;
    }

    /// <summary>
    /// Where the character is: its trajectory joint (moved by root motion, steady otherwise), else the rig's root; not
    /// the hips, whose sway would rock the camera.
    /// </summary>
    private Point3D? FollowPoint()
    {
        if (_followJoint == -2 || _followJoint >= _joints.Length)
        {
            _followJoint = Array.FindIndex(_joints, j => IsTrajectory(j.Name));
            if (_followJoint < 0)
            {
                _followJoint = Array.IndexOf(_roots, true);
            }
        }

        if (_followJoint < 0 || _followJoint >= _world.Length)
        {
            return null;
        }

        var t = _world[_followJoint].Translation;
        return new Point3D(t.X, t.Y, t.Z);
    }
}
