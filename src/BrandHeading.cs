using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace KristalLauncher
{
    internal sealed class BrandHeading
    {
        private readonly FrameworkElement heading;
        private readonly SolidColorBrush ambient;
        private readonly LinearGradientBrush gradient;
        private Color[][] fillColors;
        private Color[] glowColors;
        private bool animating;

        internal BrandHeading(Window window, BitmapSource mask, SolidColorBrush ambient, ThemePanel themes)
        {
            this.ambient = ambient;
            heading = (FrameworkElement)window.FindName("HomeBrand");
            var name = (TextBlock)window.FindName("HomeBrandName");
            var logo = (Rectangle)window.FindName("HomeBrandLogo");

            gradient = new LinearGradientBrush
            {
                StartPoint = new Point(0.5, 0.03), EndPoint = new Point(0.5, 0.96),
                GradientStops = { new GradientStop(Colors.White, 0.04), new GradientStop(Colors.White, 0.46), new GradientStop(Colors.White, 1) }
            };

            name.Foreground = gradient;
            logo.Fill = gradient;
            logo.OpacityMask = new ImageBrush(mask);
            ApplyTheme(themes.SelectedPalette);
            themes.PaletteChanged += ApplyTheme;
            heading.Loaded += delegate { Update(); };
            heading.Unloaded += delegate { Update(); };
            heading.IsVisibleChanged += delegate { Update(); };
        }

        private void ApplyTheme(ThemePalette theme)
        {
            fillColors = new[]
            {
                new[] { theme.Highlight(0, 0.88), theme.Highlight(1, 0.72), theme.Highlight(0.5, 0.94) },
                new[] { theme.Highlight(0, 0.62), theme.Highlight(1, 0.57), theme.Highlight(0.5, 0.72) },
                new[] { theme.Highlight(1, 0.46), theme.Highlight(0.5, 0.55), theme.Highlight(0, 0.51) }
            };
            glowColors = new[] { theme.Highlight(0, 0.24), theme.Highlight(1, 0.32), theme.Highlight(0.5, 0.43) };
            Update(true);
        }

        private void Update(bool paletteChanged = false)
        {
            bool visible = heading.IsLoaded && heading.IsVisible;
            bool next = visible && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            if (!paletteChanged && next == animating)
                return;

            animating = next;
            for (int index = 0; index < gradient.GradientStops.Count; index++)
            {
                GradientStop stop = gradient.GradientStops[index];
                Color[] colors = fillColors[index];
                stop.Color = colors[0];
                stop.BeginAnimation(GradientStop.ColorProperty, animating ? StartButtonAnimation.CreateCycle(colors) : null);
            }

            ambient.Color = glowColors[0];
            ambient.BeginAnimation(SolidColorBrush.ColorProperty, animating ? StartButtonAnimation.CreateCycle(glowColors) : null);
        }

        internal static BitmapSource CreateLogoMask(BitmapSource brand)
        {
            var image = new FormatConvertedBitmap(brand, PixelFormats.Bgra32, null, 0);
            int stride = image.PixelWidth * 4;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            for (int index = 0; index < pixels.Length; index += 4)
            {
                int brightness = Math.Max(pixels[index], Math.Max(pixels[index + 1], pixels[index + 2]));
                pixels[index + 3] = (byte)(pixels[index + 3] * Math.Min(brightness, 240) / 240);
                pixels[index] = pixels[index + 1] = pixels[index + 2] = 255;
            }

            var mask = BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY,
                PixelFormats.Bgra32, null, pixels, stride);
            mask.Freeze();
            return mask;
        }
    }
}
