using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VideoTrimmer.Controls
{
    /// <summary>
    /// Timeline with a playhead and two trim handles. Click/drag the track to scrub, drag the gold handles to trim.
    /// Hold Shift while dragging for 10x finer control. All values are in seconds and snap to whole frames.
    /// </summary>
    public sealed class TrimTimeline : FrameworkElement
    {
        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty SelectionStartProperty = DependencyProperty.Register(nameof(SelectionStart), typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
        public static readonly DependencyProperty SelectionEndProperty = DependencyProperty.Register(nameof(SelectionEnd), typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
        public static readonly DependencyProperty FrameDurationProperty = DependencyProperty.Register(nameof(FrameDuration), typeof(double), typeof(TrimTimeline), new FrameworkPropertyMetadata(1.0 / 30, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double SelectionStart { get => (double)GetValue(SelectionStartProperty); set => SetValue(SelectionStartProperty, value); }
        public double SelectionEnd { get => (double)GetValue(SelectionEndProperty); set => SetValue(SelectionEndProperty, value); }
        public double FrameDuration { get => (double)GetValue(FrameDurationProperty); set => SetValue(FrameDurationProperty, value); }

        /// <summary>Raised whenever the user moves the playhead or a handle. The argument is the time (seconds) to show in the preview.</summary>
        public event EventHandler<double>? ScrubRequested;
        public event EventHandler? ScrubStarted;
        public event EventHandler? ScrubCompleted;

        public bool IsDragging => _drag != DragTarget.None;

        private enum DragTarget { None, Playhead, Start, End }

        private const double Pad = 14, HandleWidth = 10, TrackTop = 20, TrackHeight = 28, ControlHeight = 56, MinLabelSpacing = 70, FineFactor = 0.1;

        private static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)));
        private static readonly Brush ExcludedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)));
        private static readonly Brush SelectionBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xB0, 0x2D, 0x7F, 0xF9)));
        private static readonly Pen SelectionPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xF5, 0xB4, 0x00)), 2));
        private static readonly Brush HandleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF5, 0xB4, 0x00)));
        private static readonly Brush HandleHoverBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xD2, 0x4D)));
        private static readonly Pen GripPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x5A, 0x40, 0x00)), 1));
        private static readonly Brush PlayheadBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)));
        private static readonly Pen PlayheadPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23)), 2));
        private static readonly Pen TickPen = Freeze(new Pen(SystemColors.GrayTextBrush, 1));
        private static readonly Typeface LabelTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private DragTarget _drag, _hover;
        private double _raw, _lastX, _grabOffset;
        private bool _wasFine;

        public TrimTimeline()
        {
            Focusable = true;
            FocusVisualStyle = null;
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
        }

        protected override Size MeasureOverride(Size available) => new(double.IsInfinity(available.Width) ? 400 : available.Width, ControlHeight);

        private double TrackWidth => Math.Max(1, ActualWidth - 2 * Pad);
        private double SecondsPerPixel => Maximum > 0 ? Maximum / TrackWidth : 0;
        private double Gap => FrameDuration > 0 ? FrameDuration : 0.01;
        private double ToX(double seconds) => Maximum > 0 ? Pad + seconds / Maximum * TrackWidth : Pad;
        private double ToSeconds(double x) => Maximum > 0 ? (x - Pad) / TrackWidth * Maximum : 0;

        // Handles sit just outside the selection, so they can never overlap each other.
        private Rect StartHandleRect => new(ToX(SelectionStart) - HandleWidth, TrackTop - 4, HandleWidth, TrackHeight + 8);
        private Rect EndHandleRect => new(ToX(SelectionEnd), TrackTop - 4, HandleWidth, TrackHeight + 8);

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ControlHeight)); // makes the whole area clickable
            dc.DrawRoundedRectangle(TrackBrush, null, new Rect(Pad, TrackTop, TrackWidth, TrackHeight), 3, 3);
            if (Maximum <= 0) return;

            DrawTicks(dc);

            double xs = ToX(SelectionStart), xe = ToX(SelectionEnd);
            dc.DrawRectangle(ExcludedBrush, null, new Rect(Pad, TrackTop, Math.Max(0, xs - Pad), TrackHeight));
            dc.DrawRectangle(ExcludedBrush, null, new Rect(xe, TrackTop, Math.Max(0, Pad + TrackWidth - xe), TrackHeight));
            dc.DrawRectangle(SelectionBrush, null, new Rect(xs, TrackTop, Math.Max(0, xe - xs), TrackHeight));
            dc.DrawLine(SelectionPen, new Point(xs, TrackTop), new Point(xe, TrackTop));
            dc.DrawLine(SelectionPen, new Point(xs, TrackTop + TrackHeight), new Point(xe, TrackTop + TrackHeight));

            DrawHandle(dc, StartHandleRect, _hover == DragTarget.Start || _drag == DragTarget.Start);
            DrawHandle(dc, EndHandleRect, _hover == DragTarget.End || _drag == DragTarget.End);

            double xp = ToX(Math.Clamp(Value, 0, Maximum));
            dc.DrawLine(PlayheadPen, new Point(xp, TrackTop - 2), new Point(xp, TrackTop + TrackHeight + 6));
            var head = new StreamGeometry();
            using (StreamGeometryContext g = head.Open())
            {
                g.BeginFigure(new Point(xp - 6, TrackTop - 9), true, true);
                g.LineTo(new Point(xp + 6, TrackTop - 9), true, false);
                g.LineTo(new Point(xp, TrackTop - 1), true, false);
            }
            head.Freeze();
            dc.DrawGeometry(PlayheadBrush, null, head);
        }

        private static void DrawHandle(DrawingContext dc, Rect r, bool highlighted)
        {
            dc.DrawRoundedRectangle(highlighted ? HandleHoverBrush : HandleBrush, null, r, 2, 2);
            double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            dc.DrawLine(GripPen, new Point(cx - 2, cy - 6), new Point(cx - 2, cy + 6));
            dc.DrawLine(GripPen, new Point(cx + 2, cy - 6), new Point(cx + 2, cy + 6));
        }

        private void DrawTicks(DrawingContext dc)
        {
            double[] steps = { 0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200 };
            double step = steps[^1];
            foreach (double s in steps) { if (s / SecondsPerPixel >= MinLabelSpacing) { step = s; break; } }

            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            for (int i = 0; i < 2000; i++)
            {
                double t = i * step;
                if (t > Maximum + 1e-9) break;

                double x = ToX(t);
                dc.DrawLine(TickPen, new Point(x, TrackTop - 5), new Point(x, TrackTop));
                var text = new FormattedText(FormatTick(t, step), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelTypeface, 10, SystemColors.GrayTextBrush, pixelsPerDip);
                dc.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width)), 0));
            }
        }

        private string FormatTick(double seconds, double step)
        {
            TimeSpan t = TimeSpan.FromSeconds(seconds);
            if (Maximum >= 3600) return t.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture);
            return t.ToString(step < 1 ? @"m\:ss\.ff" : @"m\:ss", CultureInfo.InvariantCulture);
        }

        private DragTarget HitTestHandle(Point p)
        {
            Rect s = StartHandleRect, e = EndHandleRect;
            s.Inflate(3, 2);
            e.Inflate(3, 2);
            bool onStart = s.Contains(p), onEnd = e.Contains(p);
            if (onStart && onEnd) return Math.Abs(p.X - s.Right) <= Math.Abs(p.X - e.Left) ? DragTarget.Start : DragTarget.End;
            if (onStart) return DragTarget.Start;
            if (onEnd) return DragTarget.End;
            return DragTarget.None;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (Maximum <= 0) return;

            Focus();
            Point p = e.GetPosition(this);
            _drag = HitTestHandle(p);

            if (_drag == DragTarget.None)
            {
                _drag = DragTarget.Playhead;
                _grabOffset = 0;
                _raw = ToSeconds(p.X);
            }
            else
            {
                _raw = _drag == DragTarget.Start ? SelectionStart : SelectionEnd;
                _grabOffset = p.X - ToX(_raw);
            }

            _lastX = p.X;
            _wasFine = false;
            CaptureMouse();
            ScrubStarted?.Invoke(this, EventArgs.Empty);
            if (_drag == DragTarget.Playhead) ApplyDrag();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point p = e.GetPosition(this);

            if (_drag == DragTarget.None)
            {
                DragTarget hover = Maximum > 0 ? HitTestHandle(p) : DragTarget.None;
                if (hover != _hover) { _hover = hover; InvalidateVisual(); }
                Cursor = hover == DragTarget.None ? Cursors.Hand : Cursors.SizeWE;
                return;
            }

            bool fine = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (fine)
            {
                _raw += (p.X - _lastX) * SecondsPerPixel * FineFactor;
            }
            else
            {
                if (_wasFine) _grabOffset = p.X - ToX(_raw); // leaving fine mode: no jump
                _raw = ToSeconds(p.X - _grabOffset);
            }

            _wasFine = fine;
            _lastX = p.X;
            ApplyDrag();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (_drag == DragTarget.None) return;

            _drag = DragTarget.None;
            InvalidateVisual();
            ScrubCompleted?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover != DragTarget.None) { _hover = DragTarget.None; InvalidateVisual(); }
        }

        private void ApplyDrag()
        {
            _raw = Math.Clamp(_raw, 0, Maximum);
            double t = Snap(_raw);

            switch (_drag)
            {
                case DragTarget.Start:
                    t = Math.Clamp(t, 0, Math.Max(0, SelectionEnd - Gap));
                    SetCurrentValue(SelectionStartProperty, t);
                    break;
                case DragTarget.End:
                    t = Math.Clamp(t, Math.Min(Maximum, SelectionStart + Gap), Maximum);
                    SetCurrentValue(SelectionEndProperty, t);
                    break;
                case DragTarget.Playhead:
                    t = Math.Clamp(t, SelectionStart, Math.Max(SelectionStart, SelectionEnd));
                    break;
                default:
                    return;
            }

            SetCurrentValue(ValueProperty, t);
            ScrubRequested?.Invoke(this, t);
        }

        private double Snap(double seconds)
        {
            double fd = FrameDuration;
            if (fd <= 0) return seconds;
            if (seconds >= Maximum - fd / 2) return Maximum;
            return Math.Round(seconds / fd) * fd;
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
