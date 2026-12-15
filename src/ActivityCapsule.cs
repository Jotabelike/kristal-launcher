using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class ActivityCapsuleGroup
    {
        private readonly List<ActivityCapsule> capsules = new List<ActivityCapsule>();
        private ActivityCapsule expanded;

        internal void Register(ActivityCapsule capsule) { capsules.Add(capsule); }

        internal bool HasOtherExpanded(ActivityCapsule capsule) { return expanded != null && expanded != capsule; }

        internal void Select(ActivityCapsule capsule)
        {
            var previous = expanded;
            expanded = capsule;
            if (previous != null && previous != capsule)
                previous.Collapse();
            RefreshOthers(capsule);
        }

        internal void Release(ActivityCapsule capsule)
        {
            if (expanded == capsule)
            {
                expanded = null;
                RefreshOthers(capsule);
            }
        }

        private void RefreshOthers(ActivityCapsule changed)
        {
            foreach (var capsule in capsules)
                if (capsule != changed) capsule.RefreshHeader();
        }
    }

    internal sealed class ActivityCapsule
    {
        private readonly Border surface;
        private readonly ToggleButton toggle;
        private readonly Grid controls;
        private readonly FrameworkElement summary;
        private readonly RotateTransform arrow;
        private readonly ScaleTransform entrance;
        private readonly ActivityCapsuleGroup group;
        private readonly double compactWidth;
        private readonly double compactHeight;
        private readonly double expandedWidth;
        private readonly double expandedHeight;
        private readonly string openLabel;
        private readonly string closeLabel;
        private readonly Thickness headerPadding;
        private readonly DispatcherTimer idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        private int transition;
        private int headerTransition;
        private int visibilityTransition;
        private bool preferIconOnly;
        private bool iconOnly;
        private bool dismissing;

        internal event Action ExpansionChanged;
        internal bool IsExpanded { get { return toggle.IsChecked == true; } }
        internal bool IsShown { get { return surface.Visibility == Visibility.Visible; } }

        internal ActivityCapsule(Window window, ActivityCapsuleGroup group, string name, double expandedWidth, double expandedHeight,
            string openLabel, string closeLabel)
        {
            this.group = group;
            this.expandedWidth = expandedWidth;
            this.expandedHeight = expandedHeight;
            this.openLabel = openLabel;
            this.closeLabel = closeLabel;
            surface = (Border)window.FindName(name);
            compactWidth = surface.Width;
            compactHeight = surface.Height;
            toggle = (ToggleButton)window.FindName(name + "Toggle");
            headerPadding = toggle.Padding;
            controls = (Grid)window.FindName(name + "Controls");
            summary = (FrameworkElement)window.FindName(name + "Summary");
            arrow = (RotateTransform)((Path)window.FindName(name + "Arrow")).RenderTransform;
            entrance = new ScaleTransform();
            surface.RenderTransform = entrance;
            surface.RenderTransformOrigin = new Point(0.5, 0.5);
            group.Register(this);

            toggle.Checked += delegate { SetExpanded(true); };
            toggle.Unchecked += delegate { SetExpanded(false); };
            surface.MouseMove += delegate { KeepOpen(); };
            idle.Tick += delegate
            {
                if (!surface.IsMouseCaptureWithin) Collapse();
            };
            window.PreviewMouseDown += delegate
            {
                if (IsExpanded && !surface.IsMouseOver) Collapse();
            };
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (!IsExpanded) return;
                if (args.Key == Key.Escape)
                {
                    Collapse();
                    args.Handled = true;
                }
                else if (surface.IsKeyboardFocusWithin)
                    KeepOpen();
            };
            window.Deactivated += delegate { Collapse(); };
            window.Closed += delegate { idle.Stop(); };
        }

        internal void Show(bool show)
        {
            if (show == IsShown && !dismissing)
                return;
            visibilityTransition++;
            dismissing = false;
            entrance.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            entrance.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            surface.BeginAnimation(UIElement.OpacityProperty, null);
            surface.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            surface.IsHitTestVisible = show;
            toggle.IsEnabled = show;
            if (!show)
                Collapse();
            else if (ShouldAnimate())
            {
                entrance.BeginAnimation(ScaleTransform.ScaleXProperty, Motion(0.18, 1, 235));
                surface.BeginAnimation(UIElement.OpacityProperty, Motion(0.25, 1, 155));
            }
        }

        internal void Open()
        {
            toggle.IsChecked = true;
            KeepOpen();
        }

        internal void Collapse()
        {
            toggle.IsChecked = false;
        }

        internal void PreferIconOnly(bool value)
        {
            preferIconOnly = value;
            RefreshHeader();
        }

        internal void Dismiss()
        {
            if (!IsShown || dismissing)
                return;

            PreferIconOnly(true);
            Collapse();
            if (!ShouldAnimate() || !surface.IsVisible)
            {
                Show(false);
                return;
            }

            dismissing = true;
            surface.IsHitTestVisible = false;
            toggle.IsEnabled = false;
            int revision = ++visibilityTransition;
            var delay = TimeSpan.FromMilliseconds(195);
            var fade = Motion(surface.Opacity, 0, 170);
            var shrink = Motion(1, 0.62, 170);
            fade.BeginTime = shrink.BeginTime = delay;
            fade.Completed += delegate { if (revision == visibilityTransition) Show(false); };
            entrance.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            entrance.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
            surface.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        internal void KeepOpen()
        {
            if (!IsExpanded) return;
            idle.Stop();
            idle.Start();
        }

        private void SetExpanded(bool expanded)
        {
            int revision = ++transition;
            bool animate = ShouldAnimate() && surface.IsVisible;
            if (!expanded && controls.IsKeyboardFocusWithin && surface.IsVisible)
                toggle.Focus();
            controls.IsEnabled = expanded;
            string label = expanded ? closeLabel : openLabel;
            toggle.ToolTip = label;
            AutomationProperties.SetName(toggle, label);

            if (expanded) group.Select(this);
            else group.Release(this);

            RefreshHeader();
            Animate(surface, FrameworkElement.HeightProperty, expanded ? expandedHeight : compactHeight, 240, animate);
            Animate(arrow, RotateTransform.AngleProperty, expanded ? 180 : 0, 210, animate);
            if (expanded)
            {
                controls.Visibility = Visibility.Visible;
                Animate(controls, UIElement.OpacityProperty, 1, 195, animate);
                KeepOpen();
            }
            else
            {
                idle.Stop();
                Animate(controls, UIElement.OpacityProperty, 0, 125, animate, delegate
                {
                    if (revision == transition) controls.Visibility = Visibility.Collapsed;
                });
            }
            var changed = ExpansionChanged;
            if (changed != null) changed();
        }

        internal void RefreshHeader()
        {
            bool useIconOnly = !IsExpanded && (preferIconOnly || group.HasOtherExpanded(this));
            bool animate = ShouldAnimate() && surface.IsVisible;
            double width = IsExpanded ? expandedWidth : useIconOnly ? compactHeight : compactWidth;
            if (!Equals(surface.GetAnimationBaseValue(FrameworkElement.WidthProperty), width))
                Animate(surface, FrameworkElement.WidthProperty, width, 230, animate);

            if (iconOnly == useIconOnly)
                return;
            iconOnly = useIconOnly;
            int revision = ++headerTransition;
            toggle.Padding = iconOnly ? new Thickness(4.5, 0, 4.5, 0) : headerPadding;
            if (!iconOnly) summary.Visibility = Visibility.Visible;
            Animate(summary, UIElement.OpacityProperty, iconOnly ? 0 : 1, 145, animate, delegate
            {
                if (revision == headerTransition && iconOnly) summary.Visibility = Visibility.Collapsed;
            });
        }

        internal static bool ShouldAnimate()
        {
            return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        }

        internal static DoubleAnimation Motion(double from, double to, int milliseconds)
        {
            return new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
        }

        private static void Animate(IAnimatable target, DependencyProperty property, double destination,
            int milliseconds, bool animate, EventHandler completed = null)
        {
            var owner = (DependencyObject)target;
            double origin = (double)owner.GetValue(property);
            owner.SetValue(property, destination);
            if (!animate)
            {
                target.BeginAnimation(property, null);
                if (completed != null) completed(target, EventArgs.Empty);
                return;
            }

            var motion = Motion(origin, destination, milliseconds);
            if (completed != null) motion.Completed += completed;
            target.BeginAnimation(property, motion);
        }
    }
}
