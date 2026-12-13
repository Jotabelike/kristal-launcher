using System;
using System.Windows;
using System.Windows.Input;

namespace KristalLauncher
{
    internal sealed class HorizontalDrag
    {
        private readonly FrameworkElement surface;
        private readonly Func<bool> canDrag;
        private readonly bool focusOnDown;
        private readonly double rightInset;
        private readonly Action started;
        private readonly Action<double> dragged;
        private readonly Action<double> ended;
        private Point? origin;
        private TouchDevice touch;
        private bool dragging;

        internal bool IsTracking { get { return origin.HasValue; } }

        internal HorizontalDrag(FrameworkElement surface, Func<bool> canDrag, Action started, Action<double> dragged,
            Action<double> ended = null, bool focusOnDown = false, double rightInset = 0)
        {
            this.surface = surface;
            this.canDrag = canDrag;
            this.focusOnDown = focusOnDown;
            this.rightInset = rightInset;
            this.started = started;
            this.dragged = dragged;
            this.ended = ended;
            surface.PreviewMouseLeftButtonDown += MouseDown;
            surface.PreviewMouseMove += MouseMove;
            surface.PreviewMouseLeftButtonUp += MouseUp;
            surface.MouseLeave += delegate { if (touch == null && !dragging) origin = null; };
            surface.LostMouseCapture += delegate(object sender, MouseEventArgs args)
            {
                if (args.OriginalSource == surface && touch == null)
                    Finish(0);
            };
            surface.PreviewTouchDown += TouchDown;
            surface.PreviewTouchMove += TouchMove;
            surface.PreviewTouchUp += TouchUp;
            surface.TouchLeave += delegate(object sender, TouchEventArgs args)
            {
                if (touch == args.TouchDevice && !dragging)
                    Finish(0);
            };
            surface.LostTouchCapture += delegate(object sender, TouchEventArgs args)
            {
                if (args.OriginalSource == surface && touch == args.TouchDevice)
                    Finish(0);
            };
        }

        private void MouseDown(object sender, MouseButtonEventArgs args)
        {
            if (touch == null && Begin(args.GetPosition(surface)) && focusOnDown)
                surface.Focus();
        }

        private void MouseMove(object sender, MouseEventArgs args)
        {
            if (touch == null && args.LeftButton == MouseButtonState.Pressed &&
                Track(args.GetPosition(surface), () => surface.CaptureMouse()))
                args.Handled = true;
        }

        private void MouseUp(object sender, MouseButtonEventArgs args)
        {
            if (touch != null)
                return;

            double distance = origin.HasValue ? args.GetPosition(surface).X - origin.Value.X : 0;
            if (Finish(distance))
            {
                surface.ReleaseMouseCapture();
                args.Handled = true;
            }
        }

        private void TouchDown(object sender, TouchEventArgs args)
        {
            if (touch == null && Begin(args.GetTouchPoint(surface).Position))
                touch = args.TouchDevice;
        }

        private void TouchMove(object sender, TouchEventArgs args)
        {
            if (touch == args.TouchDevice && Track(args.GetTouchPoint(surface).Position, () => args.TouchDevice.Capture(surface)))
                args.Handled = true;
        }

        private void TouchUp(object sender, TouchEventArgs args)
        {
            if (touch != args.TouchDevice)
                return;

            double distance = origin.HasValue ? args.GetTouchPoint(surface).Position.X - origin.Value.X : 0;
            if (Finish(distance))
            {
                surface.ReleaseTouchCapture(args.TouchDevice);
                args.Handled = true;
            }
        }

        private bool Begin(Point point)
        {
            if (!canDrag() || point.X > surface.ActualWidth - rightInset)
                return false;

            origin = point;
            return true;
        }

        private bool Track(Point point, Func<bool> capture)
        {
            if (!origin.HasValue)
                return false;

            Vector delta = point - origin.Value;
            if (!dragging)
            {
                if (Math.Abs(delta.Y) >= 10 && Math.Abs(delta.Y) >= Math.Abs(delta.X))
                {
                    Finish(0);
                    return false;
                }
                if (Math.Abs(delta.X) < 10 || Math.Abs(delta.X) < Math.Abs(delta.Y) * 1.2 || !capture())
                    return false;

                dragging = true;
                started();
            }

            dragged(delta.X);
            return true;
        }

        private bool Finish(double distance)
        {
            bool wasDragging = dragging;
            origin = null;
            touch = null;
            dragging = false;
            if (wasDragging && ended != null)
                ended(distance);
            return wasDragging;
        }
    }
}
