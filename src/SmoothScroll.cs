using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace KristalLauncher
{
    internal sealed class SmoothScroll
    {
        private const double Duration = 210;
        private const double LineHeight = 24;
        private static readonly ConditionalWeakTable<ScrollViewer, SmoothScroll> motions = new ConditionalWeakTable<ScrollViewer, SmoothScroll>();
        private readonly ScrollViewer view;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch elapsed = new Stopwatch();
        private bool horizontal;
        private double start;
        private double target;

        private SmoothScroll(ScrollViewer view)
        {
            this.view = view;
            timer = new DispatcherTimer(DispatcherPriority.Render, view.Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += delegate { Animate(); };
            view.Unloaded += delegate { Stop(); };
            view.IsVisibleChanged += delegate { if (!view.IsVisible) Stop(); };
        }

        internal static void Enable(Window window)
        {
            var glass = window.Resources["GlassScrollViewer"];
            window.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs args)
            {
                foreach (var view in AncestorScrolls(args.OriginalSource as DependencyObject))
                {
                    bool gradient = view.Name == "GradientScroll";
                    bool horizontal = gradient && (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                    if ((gradient && !horizontal) || (!gradient && !ReferenceEquals(view.Style, glass))) continue;

                    double extent = horizontal ? view.ScrollableWidth : view.ScrollableHeight;
                    if (extent <= 0) continue;
                    double viewport = horizontal ? view.ViewportWidth : view.ViewportHeight;
                    int lines = SystemParameters.WheelScrollLines;
                    double step = lines < 0 ? viewport * 0.9 : lines * LineHeight;
                    Move(view, -args.Delta / 120.0 * step, horizontal);
                    args.Handled = true;
                    return;
                }
            };
            window.PreviewMouseDown += delegate(object sender, MouseButtonEventArgs args) { CancelAncestors(args.OriginalSource); };
            window.PreviewTouchDown += delegate(object sender, TouchEventArgs args) { CancelAncestors(args.OriginalSource); };
            window.PreviewKeyDown += delegate(object sender, KeyEventArgs args) { CancelAncestors(args.OriginalSource); };
            window.AddHandler(CommandManager.PreviewExecutedEvent, new ExecutedRoutedEventHandler(delegate(object sender, ExecutedRoutedEventArgs args)
            {
                if (args.Command != ScrollBar.PageUpCommand && args.Command != ScrollBar.PageDownCommand) return;
                foreach (var view in AncestorScrolls(args.OriginalSource as DependencyObject))
                {
                    if (!ReferenceEquals(view.Style, glass)) continue;
                    Move(view, view.ViewportHeight * (args.Command == ScrollBar.PageUpCommand ? -1 : 1));
                    args.Handled = true;
                    return;
                }
            }));
        }

        private static IEnumerable<ScrollViewer> AncestorScrolls(DependencyObject source)
        {
            for (var element = source; element != null; element = Parent(element))
            {
                var scroll = element as ScrollViewer;
                if (scroll != null) yield return scroll;
            }
        }

        private static DependencyObject Parent(DependencyObject element)
        {
            var content = element as ContentElement;
            if (content != null)
            {
                var logical = content as FrameworkContentElement;
                return ContentOperations.GetParent(content) ?? (logical == null ? null : logical.Parent);
            }
            return element is Visual || element is Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        private static void CancelAncestors(object source)
        {
            foreach (var view in AncestorScrolls(source as DependencyObject)) Cancel(view);
        }

        internal static void Move(ScrollViewer view, double distance, bool horizontal = false)
        {
            if (distance == 0) return;
            motions.GetValue(view, key => new SmoothScroll(key)).Begin(distance, horizontal);
        }

        internal static void Cancel(ScrollViewer view)
        {
            SmoothScroll motion;
            if (motions.TryGetValue(view, out motion)) motion.Stop();
        }

        internal static void ResetTop(ScrollViewer view)
        {
            Cancel(view);
            view.ScrollToTop();
        }

        private double Offset { get { return horizontal ? view.HorizontalOffset : view.VerticalOffset; } }
        private double Limit { get { return horizontal ? view.ScrollableWidth : view.ScrollableHeight; } }

        private void Begin(double distance, bool horizontal)
        {
            bool continuing = timer.IsEnabled && this.horizontal == horizontal;
            this.horizontal = horizontal;
            start = Offset;
            double remaining = continuing ? target - start : 0;
            double origin = distance * remaining > 0 ? target : start;
            target = Clamp(origin + distance);
            if (Math.Abs(target - start) < 0.1 || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                Stop();
                ScrollTo(target);
                return;
            }
            elapsed.Restart();
            timer.Start();
        }

        private void Animate()
        {
            target = Clamp(target);
            double progress = Math.Min(1, elapsed.Elapsed.TotalMilliseconds / Duration);
            double eased = 1 - Math.Pow(1 - progress, 3);
            ScrollTo(Clamp(start + (target - start) * eased));
            if (progress >= 1) Stop();
        }

        private double Clamp(double offset) { return Math.Max(0, Math.Min(Limit, offset)); }

        private void ScrollTo(double offset)
        {
            if (horizontal) view.ScrollToHorizontalOffset(offset);
            else view.ScrollToVerticalOffset(offset);
        }

        private void Stop()
        {
            timer.Stop();
            elapsed.Reset();
        }
    }
}
