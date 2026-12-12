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
        private readonly ScaleTransform stretch = new ScaleTransform();
        private readonly TranslateTransform slide = new TranslateTransform();
        private readonly RectangleGeometry railBounds = new RectangleGeometry();
        private readonly RectangleGeometry glassOpening = new RectangleGeometry();
        private readonly TranslateTransform openingOffset = new TranslateTransform();
        private Border railTint;
        private Border capsule;

        internal NavigationCapsule(TabControl navigation)
        {
            this.navigation = navigation;
            navigation.Loaded += OnLoaded;
            navigation.SelectionChanged += OnSelectionChanged;
            navigation.LayoutUpdated += OnLayoutUpdated;
        }

        private void OnLoaded(object sender, RoutedEventArgs args)
        {
            capsule = (Border)navigation.Template.FindName("SelectionCapsule", navigation);
            railTint = (Border)navigation.Template.FindName("NavigationTint", navigation);
            capsule.RenderTransform = new TransformGroup { Children = { stretch, slide } };
            glassOpening.Transform = new TransformGroup { Children = { stretch, slide, openingOffset } };
            railTint.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, railBounds, glassOpening);
            MoveToSelection(false);
            UpdateGlassOpening();
        }

        private void OnLayoutUpdated(object sender, EventArgs args)
        {
            if (capsule == null)
                return;

            MoveToSelection(false, layoutOnly: true);
            UpdateGlassOpening();
        }

        private void UpdateGlassOpening()
        {
            railBounds.Rect = new Rect(railTint.RenderSize);
            if (capsule.Visibility != Visibility.Visible)
            {
                glassOpening.Rect = Rect.Empty;
                return;
            }

            Size size = capsule.RenderSize;
            Vector offset = VisualTreeHelper.GetOffset(capsule);
            Point origin = ((UIElement)capsule.Parent).TranslatePoint(new Point(offset.X, offset.Y), railTint);
            openingOffset.X = origin.X;
            openingOffset.Y = origin.Y;
            stretch.CenterX = size.Width / 2;
            stretch.CenterY = size.Height / 2;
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

            var surface = (FrameworkElement)selected.Template.FindName("NavigationSurface", selected);
            double inset = (surface.ActualHeight - capsule.ActualHeight) / 2;
            double destination = surface.TranslatePoint(new Point(0, inset), (UIElement)capsule.Parent).Y;
            if (layoutOnly && Math.Abs(destination - (double)slide.GetAnimationBaseValue(TranslateTransform.YProperty)) < 0.5)
                return;

            double previousY = slide.Y;
            double previousWidth = stretch.ScaleX;
            double previousHeight = stretch.ScaleY;
            double distance = destination - previousY;
            slide.Y = destination;
            stretch.ScaleX = 1;
            stretch.ScaleY = 1;
            capsule.Visibility = Visibility.Visible;

            if (!animate || Math.Abs(distance) < 0.5)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                stretch.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                stretch.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                return;
            }

            double deformation = Math.Min(1, Math.Abs(distance) / capsule.ActualHeight);
            slide.BeginAnimation(TranslateTransform.YProperty,
                SelectionMotion(previousY, previousY + distance * 0.56, destination + Math.Sign(distance) * 1.5 * deformation, destination));
            stretch.BeginAnimation(ScaleTransform.ScaleXProperty,
                SelectionMotion(previousWidth, 1 - 0.07 * deformation, 1 + 0.025 * deformation, 1));
            stretch.BeginAnimation(ScaleTransform.ScaleYProperty,
                SelectionMotion(previousHeight, 1 + 0.16 * deformation, 1 - 0.035 * deformation, 1));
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
