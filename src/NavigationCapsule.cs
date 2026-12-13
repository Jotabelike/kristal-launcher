using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KristalLauncher
{
    internal sealed class NavigationCapsule
    {
        private readonly TabControl navigation;
        private readonly bool matchHeaderHeight;
        private readonly ScaleTransform stretch = new ScaleTransform();
        private readonly TranslateTransform slide = new TranslateTransform();
        private readonly RectangleGeometry railBounds = new RectangleGeometry();
        private readonly RectangleGeometry glassOpening = new RectangleGeometry();
        private readonly TranslateTransform openingOffset = new TranslateTransform();
        private Border railTint;
        private Border capsule;

        internal NavigationCapsule(TabControl navigation, bool matchHeaderHeight = false)
        {
            this.navigation = navigation;
            this.matchHeaderHeight = matchHeaderHeight;
            navigation.Loaded += OnLoaded;
            navigation.SelectionChanged += OnSelectionChanged;
            navigation.LayoutUpdated += OnLayoutUpdated;
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            navigation.ApplyTemplate();
            if (!AttachTemplate())
                return;

            MoveToSelection(false);
            UpdateGlassOpening();
        }

        private bool AttachTemplate()
        {
            if (navigation.Template == null)
                return false;

            capsule = (Border)navigation.Template.FindName("SelectionCapsule", navigation);
            if (capsule == null)
                return false;

            railTint = (Border)navigation.Template.FindName("NavigationTint", navigation);
            capsule.RenderTransform = new TransformGroup { Children = { stretch, slide } };
            if (railTint != null)
            {
                glassOpening.Transform = new TransformGroup { Children = { stretch, slide, openingOffset } };
                railTint.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, railBounds, glassOpening);
            }
            return true;
        }

        private void OnLayoutUpdated(object sender, EventArgs args)
        {
            if (!navigation.IsVisible || (capsule == null && !AttachTemplate()))
                return;

            MoveToSelection(false, layoutOnly: true);
            UpdateGlassOpening();
        }

        private void UpdateGlassOpening()
        {
            Size size = capsule.RenderSize;
            stretch.CenterX = size.Width / 2;
            stretch.CenterY = size.Height / 2;
            if (railTint == null)
                return;

            railBounds.Rect = new Rect(railTint.RenderSize);
            if (capsule.Visibility != Visibility.Visible)
            {
                glassOpening.Rect = Rect.Empty;
                return;
            }

            Vector offset = VisualTreeHelper.GetOffset(capsule);
            Point origin = ((UIElement)capsule.Parent).TranslatePoint(new Point(offset.X, offset.Y), railTint);
            openingOffset.X = origin.X;
            openingOffset.Y = origin.Y;
            glassOpening.Rect = new Rect(new Point(), size);
            glassOpening.RadiusX = capsule.CornerRadius.TopLeft;
            glassOpening.RadiusY = capsule.CornerRadius.TopLeft;
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
        {
            if (capsule != null && navigation.IsLoaded && args.Source == navigation)
            {
                MoveToSelection(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast);
                UpdateGlassOpening();
            }
        }

        private void MoveToSelection(bool animate, bool layoutOnly = false)
        {
            var selected = navigation.SelectedItem as TabItem;
            if (selected == null)
            {
                capsule.Visibility = Visibility.Hidden;
                return;
            }

            var surface = selected.Template == null ? null : (FrameworkElement)selected.Template.FindName("NavigationSurface", selected);
            if (surface == null || surface.ActualWidth <= 0 || surface.ActualHeight <= 0 || capsule.ActualHeight <= 0)
                return;

            bool horizontal = navigation.TabStripPlacement == Dock.Top || navigation.TabStripPlacement == Dock.Bottom;
            if (horizontal)
                capsule.Width = surface.ActualWidth;
            if (matchHeaderHeight)
                capsule.Height = surface.ActualHeight;
            double inset = horizontal || matchHeaderHeight ? 0 : (surface.ActualHeight - capsule.ActualHeight) / 2;
            Point position = surface.TranslatePoint(new Point(0, inset), (UIElement)capsule.Parent);
            double destination = horizontal ? position.X : position.Y;
            DependencyProperty offsetProperty = horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty;
            DependencyProperty longScale = horizontal ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty;
            DependencyProperty shortScale = horizontal ? ScaleTransform.ScaleYProperty : ScaleTransform.ScaleXProperty;
            if (layoutOnly && capsule.Visibility == Visibility.Visible &&
                Math.Abs(destination - (double)slide.GetAnimationBaseValue(offsetProperty)) < 0.5)
                return;

            double oldOffset = (double)slide.GetValue(offsetProperty);
            double oldLongScale = (double)stretch.GetValue(longScale);
            double oldShortScale = (double)stretch.GetValue(shortScale);
            double distance = destination - oldOffset;
            slide.SetValue(offsetProperty, destination);
            stretch.ScaleX = 1;
            stretch.ScaleY = 1;
            capsule.Visibility = Visibility.Visible;

            if (!animate || Math.Abs(distance) < 0.5)
            {
                slide.BeginAnimation(offsetProperty, null);
                stretch.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                stretch.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                return;
            }

            double span = horizontal ? surface.ActualWidth : capsule.ActualHeight;
            double deformation = Math.Min(1, Math.Abs(distance) / span);
            slide.BeginAnimation(offsetProperty,
                SelectionMotion(oldOffset, oldOffset + distance * 0.56, destination + Math.Sign(distance) * 1.5 * deformation, destination));
            stretch.BeginAnimation(shortScale,
                SelectionMotion(oldShortScale, 1 - 0.07 * deformation, 1 + 0.025 * deformation, 1));
            stretch.BeginAnimation(longScale,
                SelectionMotion(oldLongScale, 1 + 0.16 * deformation, 1 - 0.035 * deformation, 1));
        }

        private static DoubleAnimationUsingKeyFrames SelectionMotion(double start, double extended, double rebound, double destination)
        {
            return new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(360),
                FillBehavior = FillBehavior.Stop,
                KeyFrames =
                {
                    new DiscreteDoubleKeyFrame(start, KeyTime.FromPercent(0)),
                    new SplineDoubleKeyFrame(extended, KeyTime.FromPercent(0.43), new KeySpline(0.3, 0.08, 0.38, 0.95)),
                    new SplineDoubleKeyFrame(rebound, KeyTime.FromPercent(0.78), new KeySpline(0.23, 0.36, 0.46, 1)),
                    new SplineDoubleKeyFrame(destination, KeyTime.FromPercent(1), new KeySpline(0.27, 0.54, 0.42, 1))
                }
            };
        }
    }
}
