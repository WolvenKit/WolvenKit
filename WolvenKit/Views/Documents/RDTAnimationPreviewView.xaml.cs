using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using WolvenKit.App.ViewModels.Documents;

namespace WolvenKit.Views.Documents
{
    /// <summary>
    /// The Animation Preview tab of an .anims file (see <see cref="RDTAnimationPreviewViewModel"/>).
    /// </summary>
    public partial class RDTAnimationPreviewView : UserControl
    {
        private RDTAnimationPreviewViewModel _viewModel;

        public RDTAnimationPreviewView()
        {
            InitializeComponent();
            gizmoToggle.IsVisibleChanged += (_, _) => TrackGizmo();
            gizmoToggle.Checked += (_, _) => TrackGizmo();
            gizmoToggle.Unchecked += (_, _) => TrackGizmo();
            Loaded += (_, _) => TrackGizmo();
            Unloaded += (_, _) => StopGizmo();
            DataContextChanged += (_, _) => Attach(DataContext as RDTAnimationPreviewViewModel);
            PreviewKeyDown += OnPreviewKeyDown;

            // the keys work after a click in the viewport too
            hxViewport.PreviewMouseDown += (_, _) => hxViewport.Focus();

            // a click (no drag: that turns the camera) picks the bone next to it, or lets the picked one go
            hxViewport.PreviewMouseLeftButtonDown += (_, e) => _clickStart = e.GetPosition(hxViewport);
            hxViewport.PreviewMouseLeftButtonUp += (_, e) =>
            {
                var at = e.GetPosition(hxViewport);
                if (_clickStart is { } start && (at - start).Length < 4)
                {
                    PickJoint(at);
                }

                _clickStart = null;
            };

            eventsCanvas.SizeChanged += (_, _) => RequestRedrawEvents();
            timeSlider.SizeChanged += (_, _) => RequestRedrawEvents();
            rangeCanvas.SizeChanged += (_, _) => RequestRedrawEvents();

            // the tab gives the focus to its first text box, the filter: Space, A / D... would type there. The viewport
            // takes it instead, so the keys work at once; a click in the filter still types there
            Loaded += (_, _) => FocusViewportIfFilterFocused();
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true)
                {
                    FocusViewportIfFilterFocused();
                }
            };
        }

        private void Attach(RDTAnimationPreviewViewModel viewModel)
        {
            if (_viewModel is not null)
            {
                _viewModel.FitRequested -= OnFitRequested;
                _viewModel.PropertyChanged -= OnViewModelChanged;
            }

            _viewModel = viewModel;
            if (_viewModel is not null)
            {
                _viewModel.FitRequested += OnFitRequested;
                _viewModel.PropertyChanged += OnViewModelChanged;
            }

            RequestRedrawEvents();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(RDTAnimationPreviewViewModel.ShownEvents) or nameof(RDTAnimationPreviewViewModel.ClipEvents)
                or nameof(RDTAnimationPreviewViewModel.Duration)
                or nameof(RDTAnimationPreviewViewModel.RangeStart) or nameof(RDTAnimationPreviewViewModel.RangeEnd))
            {
                RequestRedrawEvents();
            }
        }

        #region events on the timeline

        private const double LaneHeight = 7;
        private const double InstantWidth = 3;

        private static readonly Brush s_soundBrush = Frozen(Color.FromRgb(0x4F, 0xA3, 0xE0));
        private static readonly Brush s_effectBrush = Frozen(Color.FromRgb(0xE0, 0xA0, 0x40));
        private static readonly Brush s_footBrush = Frozen(Color.FromRgb(0x6C, 0xC0, 0x70));
        private static readonly Brush s_otherBrush = Frozen(Color.FromRgb(0xA0, 0xA0, 0xA0));

        private bool _redrawPending;

        // after the layout, when the slider's track has its size
        private void RequestRedrawEvents()
        {
            if (_redrawPending)
            {
                return;
            }

            _redrawPending = true;
            _ = Dispatcher.InvokeAsync(() =>
            {
                _redrawPending = false;
                RedrawEvents();
                RedrawRange();
            }, DispatcherPriority.Background);
        }

        /// <summary>
        /// One mark per event above the slider, where its thumb is at that time: a tick for an instant event, a bar for
        /// one with a duration; the tooltip tells what and when, a click goes there.
        /// </summary>
        private void RedrawEvents()
        {
            eventsCanvas.Children.Clear();
            var marks = _viewModel?.ShownEvents;
            var duration = _viewModel?.Duration ?? 0;
            // the kinds' bar stays while the clip has events, even with all of them hidden
            eventsBar.SetCurrentValue(VisibilityProperty,
                _viewModel?.ClipEvents is { Count: > 0 } && duration > 0 ? Visibility.Visible : Visibility.Collapsed);
            if (marks is not { Count: > 0 } || duration <= 0)
            {
                eventsCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
                return;
            }

            eventsCanvas.SetCurrentValue(VisibilityProperty, Visibility.Visible);

            eventsCanvas.SetCurrentValue(HeightProperty, (marks.Max(m => m.Lane) + 1) * LaneHeight);
            var (left, width) = TrackSpan();
            if (width <= 0)
            {
                return;
            }

            foreach (var mark in marks)
            {
                var x0 = left + width * Math.Clamp(mark.Start / duration, 0, 1);
                var x1 = left + width * Math.Clamp(mark.End / duration, 0, 1);
                var rect = new Rectangle
                {
                    Width = mark.IsInstant ? InstantWidth : Math.Max(InstantWidth, x1 - x0),
                    Height = LaneHeight - 2,
                    Fill = BrushOf(mark.Category),
                    ToolTip = mark.Details,
                    Cursor = Cursors.Hand,
                };
                ToolTipService.SetInitialShowDelay(rect, 100);
                rect.MouseLeftButtonDown += (_, e) =>
                {
                    if (_viewModel is null)
                    {
                        return;
                    }

                    _viewModel.IsPlaying = false;
                    _viewModel.Time = Math.Min(mark.Start, _viewModel.Duration);
                    e.Handled = true;
                };

                Canvas.SetLeft(rect, mark.IsInstant ? x0 - (InstantWidth / 2) : x0);
                Canvas.SetTop(rect, mark.Lane * LaneHeight);
                eventsCanvas.Children.Add(rect);
            }
        }

        /// <summary>The play range (I / O) as a bar under the events, where the thumb is at its ends.</summary>
        private void RedrawRange()
        {
            rangeCanvas.Children.Clear();
            var duration = _viewModel?.Duration ?? 0;
            if (_viewModel is not { HasRange: true } || duration <= 0)
            {
                rangeCanvas.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
                return;
            }

            rangeCanvas.SetCurrentValue(VisibilityProperty, Visibility.Visible);
            var (left, width) = TrackSpan(rangeCanvas);
            if (width <= 0)
            {
                return;
            }

            var x0 = left + width * Math.Clamp(_viewModel.PlayStart / duration, 0, 1);
            var x1 = left + width * Math.Clamp(_viewModel.PlayEnd / duration, 0, 1);
            var bar = new Rectangle
            {
                Width = Math.Max(2, x1 - x0),
                Height = rangeCanvas.Height,
                Fill = s_rangeBrush,
                ToolTip = "Play range: I / O set its start / end, Shift+I / O clear them",
            };
            Canvas.SetLeft(bar, x0);
            rangeCanvas.Children.Add(bar);
        }

        private static readonly Brush s_rangeBrush = Frozen(Color.FromRgb(0x3C, 0xC8, 0xB4));

        /// <summary>Where the thumb's center goes from the start to the end, in the canvas.</summary>
        private (double Left, double Width) TrackSpan(Canvas canvas = null)
        {
            canvas ??= eventsCanvas;
            if (timeSlider.Template?.FindName("PART_Track", timeSlider) is Track { ActualWidth: > 0 } track)
            {
                var half = (track.Thumb?.ActualWidth ?? 0) / 2;
                var origin = track.TranslatePoint(new Point(0, 0), canvas);
                return (origin.X + half, track.ActualWidth - (2 * half));
            }

            return (0, canvas.ActualWidth);
        }

        private static Brush BrushOf(AnimationEventCategory category)
        {
            if (category == AnimationEventCategory.Sound)
            {
                return s_soundBrush;
            }

            if (category == AnimationEventCategory.Effect)
            {
                return s_effectBrush;
            }

            return category == AnimationEventCategory.Foot ? s_footBrush : s_otherBrush;
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        #endregion

        // as in Blender: Space plays / pauses, A / D step a frame (or go to the previous / next pose), Shift + A / D jump
        // to the first / last frame, W / S go to the previous / next animation; not while typing in the filter
        private async void ApplyPhotoPose(object sender, RoutedEventArgs e)
        {
            try
            {
                await _viewModel.ApplyPhotoPoseAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Apply to animation", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_dragAxis >= 0)
            {
                if (e.Key == Key.Escape) FinishGizmo(true);
                e.Handled = true;
                return;
            }
            // Enter applies a text box that updates when it is left (the body meshes)
            if (e.Key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: false } box)
            {
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
                return;
            }

            var modifiers = Keyboard.Modifiers;
            if (_viewModel is null || e.OriginalSource is TextBoxBase || (modifiers & ~ModifierKeys.Shift) != ModifierKeys.None)
            {
                return;
            }

            var shift = modifiers == ModifierKeys.Shift;
            switch (e.Key)
            {
                case Key.Space when !shift:
                    _viewModel.TogglePlayCommand.Execute(null);
                    break;
                case Key.A when shift:
                    _viewModel.JumpToEnd(-1);
                    break;
                case Key.D when shift:
                    _viewModel.JumpToEnd(1);
                    break;
                case Key.A:
                    _viewModel.Step(-1);
                    break;
                case Key.D:
                    _viewModel.Step(1);
                    break;
                case Key.W when !shift:
                    _viewModel.SwitchClip(-1);
                    break;
                case Key.S when !shift:
                    _viewModel.SwitchClip(1);
                    break;
                case Key.I when shift:
                    _viewModel.ClearRangeStart();
                    break;
                case Key.O when shift:
                    _viewModel.ClearRangeEnd();
                    break;
                case Key.I:
                    _viewModel.SetRangeStart();
                    break;
                case Key.O:
                    _viewModel.SetRangeEnd();
                    break;
                case Key.Q when !shift:
                    _viewModel.JumpToEvent(-1);
                    break;
                case Key.E when !shift:
                    _viewModel.JumpToEvent(1);
                    break;
                case Key.F when !shift:
                    FrameCharacter();
                    break;
                case Key.Escape when !shift:
                    _viewModel.SelectJoint(-1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }

        // after the tab has given the focus to its first element
        private void FocusViewportIfFilterFocused() =>
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (filterBox.IsKeyboardFocusWithin && string.IsNullOrEmpty(filterBox.Text))
                {
                    hxViewport.Focus();
                }
            }, DispatcherPriority.Input);

        private void StandardView_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string view })
            {
                return;
            }

            // the preview's axes: Y up, the character facing -Z (the game's +Y)
            var up = new System.Windows.Media.Media3D.Vector3D(0, 1, 0);
            System.Windows.Media.Media3D.Vector3D? look;
            switch (view)
            {
                case "Front":
                    look = new(0, 0, 1);
                    break;
                case "Back":
                    look = new(0, 0, -1);
                    break;
                case "Left":
                    look = new(1, 0, 0);
                    break;
                case "Right":
                    look = new(-1, 0, 0);
                    break;
                case "Top":
                    look = new(0, -1, 0);
                    up = new(0, 0, -1);
                    break;
                case "ThreeQuarter":
                    // each click goes on around: front-right, front-left, back-left, back-right
                    var corner = _threeQuarterCorner;
                    _threeQuarterCorner = (corner + 1) % s_threeQuarterCorners.Length;
                    var (x, z, label) = s_threeQuarterCorners[corner];
                    look = new(x, -0.35, z);
                    if (sender is Button button)
                    {
                        _threeQuarterButton = button;
                        button.SetCurrentValue(ContentControl.ContentProperty, label);
                    }

                    break;
                default:
                    // Frame: from the current side
                    look = null;
                    up = default;
                    break;
            }

            if (view is not ("ThreeQuarter" or "Frame"))
            {
                _threeQuarterCorner = 0;
                _threeQuarterButton?.SetCurrentValue(ContentControl.ContentProperty, "3/4");
            }

            FrameCharacter(look, look is null ? null : up);
        }

        private int _threeQuarterCorner;
        private Button _threeQuarterButton;
        private Point? _clickStart;

        /// <summary>The joint drawn nearest the point, within a few pixels; none there lets the picked one go.</summary>
        private void PickJoint(Point at)
        {
            if (_viewModel is null)
            {
                return;
            }

            var best = -1;
            var bestDistance = 10.0;
            foreach (var (index, position) in _viewModel.PickableJoints())
            {
                var screen = HelixToolkit.Wpf.SharpDX.ViewportExtensions.Project(hxViewport, position);
                var distance = (screen - at).Length;
                if (distance < bestDistance)
                {
                    best = index;
                    bestDistance = distance;
                }
            }

            _viewModel.SelectJoint(best);
        }

        /// <summary>Look direction (x, z) and button label of the 3/4 views, in click order.</summary>
        private static readonly (double X, double Z, string Label)[] s_threeQuarterCorners =
        [
            (-0.6, 1, "3/4 FR"),
            (0.6, 1, "3/4 FL"),
            (0.6, -1, "3/4 BL"),
            (-0.6, -1, "3/4 BR"),
        ];

        /// <summary>
        /// The camera on the character as it stands now (body, else skeleton), from the given side or the current one,
        /// so its bounding sphere fills the view.
        /// </summary>
        private void FrameCharacter(
            System.Windows.Media.Media3D.Vector3D? direction = null,
            System.Windows.Media.Media3D.Vector3D? upDirection = null)
        {
            if (_viewModel?.Camera is not HelixToolkit.Wpf.SharpDX.ProjectionCamera camera)
            {
                return;
            }

            var bounds = _viewModel.CharacterBounds();
            if (bounds.IsEmpty || bounds.SizeX + bounds.SizeY + bounds.SizeZ <= 0)
            {
                hxViewport.ZoomExtents();
                return;
            }

            var center = new System.Windows.Media.Media3D.Point3D(
                bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
            var radius = 0.5 * Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ);

            var look = direction ?? camera.LookDirection;
            var up = upDirection ?? camera.UpDirection;
            if (look.LengthSquared < 1e-12)
            {
                return;
            }

            look.Normalize();
            var aspect = hxViewport.ActualWidth / Math.Max(1.0, hxViewport.ActualHeight);
            var distance = radius * 3;
            if (camera is HelixToolkit.Wpf.SharpDX.PerspectiveCamera perspective)
            {
                // Helix's FieldOfView is horizontal: the sphere fits the narrower of the two
                var halfH = perspective.FieldOfView * Math.PI / 360.0;
                var halfV = Math.Atan(Math.Tan(halfH) / aspect);
                distance = radius / Math.Sin(Math.Min(halfH, halfV));
            }

            // the camera and Helix's own copy of it, as the mesh preview places them
            var lookVector = look * distance;
            var position = center - lookVector;
            camera.AnimateTo(position, lookVector, up, 0);
            camera.CameraInternal.AnimateTo(
                new((float)position.X, (float)position.Y, (float)position.Z),
                new((float)lookVector.X, (float)lookVector.Y, (float)lookVector.Z),
                new((float)up.X, (float)up.Y, (float)up.Z),
                0);
        }

        // after the new geometry is in the viewport; a facial animation: the face from the front
        private void OnFitRequested(object sender, EventArgs e) =>
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (_viewModel?.IsFacial == true)
                {
                    FrameCharacter(new System.Windows.Media.Media3D.Vector3D(0, 0, 1),
                        new System.Windows.Media.Media3D.Vector3D(0, 1, 0));
                }
                else
                {
                    hxViewport.ZoomExtents();
                }
            }, DispatcherPriority.Background);
    }
}
