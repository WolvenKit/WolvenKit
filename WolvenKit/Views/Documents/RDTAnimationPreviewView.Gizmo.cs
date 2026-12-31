using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using WolvenKit.App.Helpers;
using V = System.Numerics.Vector3;
using Projection = HelixToolkit.Wpf.SharpDX.ViewportExtensions;

namespace WolvenKit.Views.Documents;

public partial class RDTAnimationPreviewView
{
    private readonly Vector[] _directions = new Vector[3];
    private readonly Vector[] _circleX = new Vector[3];
    private readonly Vector[] _circleY = new Vector[3];
    private Point _pivot;
    private (Point Pivot, Vector X, Vector Y, Vector Z, V Degrees, bool Rotate, int Drag)? _lastProjection;
    private int _dragAxis = -1;
    private Vector _dragDirection;
    private Point _previous;
    private PhotoPropTransform _beforeDrag;
    private object _dragClip;
    private double _delta;

    private void StopGizmo()
    {
        CompositionTarget.Rendering -= DrawGizmo;
        FinishGizmo(false);
        gizmoCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
    }

    private void TrackGizmo()
    {
        StopGizmo();
        if (IsLoaded && gizmoToggle.IsVisible && gizmoToggle.IsChecked == true)
            CompositionTarget.Rendering += DrawGizmo;
    }

    private void DrawGizmo(object sender, EventArgs args)
    {
        if (_viewModel == null || !_viewModel.TryGetGizmoFrame(out var frame) ||
            hxViewport.ActualWidth <= 0 || hxViewport.ActualHeight <= 0 ||
            hxViewport.Camera is not HelixToolkit.Wpf.SharpDX.ProjectionCamera camera)
        {
            FinishGizmo(false);
            gizmoCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            return;
        }

        var offset = _viewModel.PhotoOffset;
        var origin = V.Transform(offset.Matrix.Translation, frame);
        var center = new Point3D(origin.X, origin.Y, origin.Z);
        if (Vector3D.DotProduct(center - camera.Position, camera.LookDirection) <= 0)
        {
            gizmoCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            return;
        }

        // Project the local basis, keeping the handle radius constant while zooming.
        var pivot = Projection.Project(hxViewport, center);
        Vector Project(V axis)
        {
            var d = V.TransformNormal(axis, frame) * 0.005f;
            var step = new Vector3D(d.X, d.Y, d.Z);
            return (Projection.Project(hxViewport, center + step) -
                    Projection.Project(hxViewport, center - step)) * 100;
        }
        var x = Project(V.UnitX);
        var y = Project(V.UnitY);
        var z = Project(V.UnitZ);
        var size = Math.Sqrt((x.LengthSquared + y.LengthSquared + z.LengthSquared) / 2);
        if (!double.IsFinite(size + pivot.X + pivot.Y) || size < 1e-5)
        {
            gizmoCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            return;
        }

        Vector Screen(V a) => (x * a.X + y * a.Y + z * a.Z) * (74 / size);
        gizmoCanvas.SetCurrentValue(VisibilityProperty, Visibility.Visible);
        var projection = (pivot, x, y, z, offset.Degrees, _viewModel.RotateGizmo, _dragAxis);
        if (_lastProjection is { } last && last.Equals(projection)) return;
        _lastProjection = projection;
        _pivot = pivot;
        for (var i = 0; i < 3; i++)
        {
            var shape = (Path)gizmoCanvas.Children[i];
            var rotate = _viewModel.RotateGizmo;
            var axis = offset.Axis(i, rotate);
            _directions[i] = x * axis.X + y * axis.Y + z * axis.Z;
            var end = Screen(axis);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                if (rotate)
                {
                    var u = V.Normalize(V.Cross(axis, Math.Abs(axis.X) < .8f ? V.UnitX : V.UnitY));
                    var a = _circleX[i] = Screen(u);
                    var b = _circleY[i] = Screen(V.Cross(axis, u));
                    g.BeginFigure(pivot + a, false, true);
                    for (var j = 1; j < 80; j++)
                    {
                        var angle = j * Math.PI / 40;
                        g.LineTo(pivot + a * Math.Cos(angle) + b * Math.Sin(angle), true, true);
                    }
                }
                else if (end.Length > 10)
                {
                    var tip = pivot + end;
                    var unit = end / end.Length;
                    var side = new Vector(-unit.Y, unit.X) * 6;
                    g.BeginFigure(pivot + unit * 5, false, false);
                    g.LineTo(tip, true, false);
                    g.BeginFigure(tip - unit * 12 + side, false, false);
                    g.LineTo(tip, true, false);
                    g.LineTo(tip - unit * 12 - side, true, false);
                }
            }
            geometry.Freeze();
            shape.Data = geometry;
            shape.Opacity = _dragAxis < 0 || _dragAxis % 3 == i ? 1 : .4;
        }
    }

    private void BeginGizmo(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not Path { Tag: string tag } || !int.TryParse(tag, out var axis)) return;
        e.Handled = true;
        _previous = e.GetPosition(gizmoCanvas);
        _dragDirection = _directions[axis];
        if (_viewModel.RotateGizmo)
        {
            // Tangent at the picked point in pixels per degree. Works for oblique rings too.
            var a = _circleX[axis];
            var b = _circleY[axis];
            var best = double.PositiveInfinity;
            for (var i = 0; i < 360; i++)
            {
                var angle = i * Math.PI / 180;
                var distance = (_pivot + a * Math.Cos(angle) + b * Math.Sin(angle) - _previous).LengthSquared;
                if (distance >= best) continue;
                best = distance;
                _dragDirection = (b * Math.Cos(angle) - a * Math.Sin(angle)) * (Math.PI / 180);
            }
            axis += 3;
        }
        if (_dragDirection.Length < .15 || !gizmoCanvas.CaptureMouse()) return;
        hxViewport.Focus();
        _viewModel.IsPlaying = false;
        _dragClip = _viewModel.SelectedClip;
        _beforeDrag = _viewModel.PhotoOffset;
        _dragAxis = axis;
        _delta = 0;
    }

    private void DragGizmo(object sender, MouseEventArgs e)
    {
        if (_dragAxis < 0) return;
        if (_viewModel?.SelectedClip != _dragClip || e.LeftButton != MouseButtonState.Pressed)
        {
            FinishGizmo(false);
            return;
        }
        var point = e.GetPosition(gizmoCanvas);
        var precision = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : 1;
        var change = Vector.Multiply(point - _previous, _dragDirection) / _dragDirection.LengthSquared;
        if (_dragAxis >= 3)
        {
            var a = _circleX[_dragAxis - 3];
            var b = _circleY[_dragAxis - 3];
            var determinant = Vector.CrossProduct(a, b);
            // Undo the screen projection before measuring angles. Nearly edge-on
            // rings have no stable inverse, so use the initial tangent there.
            if (Math.Abs(determinant) > 600)
            {
                Vector OnCircle(Vector v) => new(Vector.CrossProduct(v, b) / determinant,
                                                 Vector.CrossProduct(a, v) / determinant);
                var from = OnCircle(_previous - _pivot);
                var to = OnCircle(point - _pivot);
                change = from.Length > .15 && to.Length > .15 ? Vector.AngleBetween(from, to) : 0;
            }
        }
        _delta += change * precision;
        _previous = point;
        _viewModel.PhotoOffset = _beforeDrag.Set(_dragAxis, _beforeDrag.Get(_dragAxis) + (float)_delta);
        e.Handled = true;
    }

    private void EndGizmo(object sender, MouseButtonEventArgs e) => FinishGizmo(false);
    private void LoseGizmo(object sender, MouseEventArgs e) => FinishGizmo(false);

    private void FinishGizmo(bool cancel)
    {
        if (_dragAxis < 0) return;
        _dragAxis = -1;
        if (cancel && _viewModel?.SelectedClip == _dragClip) _viewModel.PhotoOffset = _beforeDrag;
        _dragClip = null;
        if (gizmoCanvas.IsMouseCaptured) gizmoCanvas.ReleaseMouseCapture();
    }
}
