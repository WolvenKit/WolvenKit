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
            DataContextChanged += (_, _) => Attach(DataContext as RDTAnimationPreviewViewModel);
            PreviewKeyDown += OnPreviewKeyDown;

            // the keys work after a click in the viewport too
            hxViewport.PreviewMouseDown += (_, _) => hxViewport.Focus();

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
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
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

        // after the new geometry is in the viewport
        private void OnFitRequested(object sender, EventArgs e) =>
            _ = Dispatcher.InvokeAsync(() => hxViewport.ZoomExtents(), DispatcherPriority.Background);
    }
}
