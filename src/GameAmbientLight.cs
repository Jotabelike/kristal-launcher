using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class GameAmbientLight
    {
        private static readonly Color DefaultNews = Color.FromRgb(112, 187, 245);
        private readonly SolidColorBrush newsColor;
        private Color newsTarget;

        internal SolidColorBrush BrandColor { get; private set; }
        internal SolidColorBrush StartColor { get; private set; }

        internal GameAmbientLight(Canvas backdrop, FrameworkElement title, FrameworkElement news, FrameworkElement start)
        {
            backdrop.Visibility = SystemParameters.HighContrast ? Visibility.Collapsed : Visibility.Visible;
            var mask = CreateMask();
            BrandColor = AddGlow(backdrop, mask, "LogoGlow", title, Color.FromRgb(140, 194, 244), 1.7, 3.2, 0.20, 0.33);
            newsColor = AddGlow(backdrop, mask, "NewsGlow", news, DefaultNews, 1.65, 1.9, 0.24, 0.36);
            newsTarget = DefaultNews;
            StartColor = AddGlow(backdrop, mask, "StartGlow", start, Color.FromRgb(198, 239, 255), 1.9, 2.7, 0.18, 0.29);
        }

        internal void SetNewsImage(BitmapSource image)
        {
            Color next = image == null ? DefaultNews : ImageColor(image);
            if (next == newsTarget)
                return;

            newsTarget = next;
            Color from = newsColor.Color;
            newsColor.Color = next;
            if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                newsColor.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from, next, TimeSpan.FromMilliseconds(620))
                {
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    FillBehavior = FillBehavior.Stop
                });
            }
        }

        private static SolidColorBrush AddGlow(Canvas backdrop, Brush mask, string name, FrameworkElement anchor,
            Color tint, double widthScale, double heightScale, double resting, double focused)
        {
            var light = new SolidColorBrush(tint);
            var glow = new Border { Name = name, Background = light, OpacityMask = mask, Opacity = resting };
            backdrop.Children.Add(glow);
            Rect bounds = Rect.Empty;

            backdrop.LayoutUpdated += delegate
            {
                if (!backdrop.IsVisible || !anchor.IsVisible || anchor.ActualWidth <= 0 || anchor.ActualHeight <= 0)
                    return;

                Point center = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2), backdrop);
                double width = anchor.ActualWidth * widthScale;
                double height = anchor.ActualHeight * heightScale;
                var next = new Rect(center.X - width / 2, center.Y - height / 2, width, height);
                if (next == bounds)
                    return;

                bounds = next;
                Canvas.SetLeft(glow, bounds.X);
                Canvas.SetTop(glow, bounds.Y);
                glow.Width = bounds.Width;
                glow.Height = bounds.Height;
            };

            Action react = delegate
            {
                double target = anchor.IsMouseOver || anchor.IsKeyboardFocusWithin ? focused : resting;
                double from = glow.Opacity;
                glow.Opacity = target;
                if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
                {
                    glow.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(260))
                    {
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut },
                        FillBehavior = FillBehavior.Stop
                    });
                }
            };
            anchor.MouseEnter += delegate { react(); };
            anchor.MouseLeave += delegate { react(); };
            anchor.IsKeyboardFocusWithinChanged += delegate { react(); };
            return light;
        }

        private static RadialGradientBrush CreateMask()
        {
            var mask = new RadialGradientBrush();
            mask.GradientStops.Add(new GradientStop(Colors.White, 0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(130, 255, 255, 255), 0.36));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(35, 255, 255, 255), 0.68));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            mask.Freeze();
            return mask;
        }

        private static Color ImageColor(BitmapSource image)
        {
            double scale = Math.Min(1, 24.0 / Math.Max(image.PixelWidth, image.PixelHeight));
            double x = Math.Max(1, image.PixelWidth * scale) / image.PixelWidth;
            double y = Math.Max(1, image.PixelHeight * scale) / image.PixelHeight;
            var small = new TransformedBitmap(image, new ScaleTransform(x, y));
            var bitmap = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int stride = bitmap.PixelWidth * 4;
            var bytes = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(bytes, stride, 0);

            const int hues = 12;
            var colors = new double[hues, 4];
            for (int index = 0; index < bytes.Length; index += 4)
            {
                int blue = bytes[index], green = bytes[index + 1], red = bytes[index + 2];
                int high = Math.Max(red, Math.Max(green, blue));
                int range = high - Math.Min(red, Math.Min(green, blue));
                if (bytes[index + 3] < 80 || high < 55 || range < 26)
                    continue;

                double hue = (high == red ? (green - blue) / (double)range :
                    high == green ? 2 + (blue - red) / (double)range : 4 + (red - green) / (double)range);
                int bin = (int)((hue + 6) % 6 * 2);
                double weight = range * bytes[index + 3];
                colors[bin, 0] += weight;
                colors[bin, 1] += weight * red;
                colors[bin, 2] += weight * green;
                colors[bin, 3] += weight * blue;
            }

            int best = 0;
            for (int bin = 1; bin < hues; bin++)
                if (colors[bin, 0] > colors[best, 0])
                    best = bin;

            double peak = Math.Max(colors[best, 1], Math.Max(colors[best, 2], colors[best, 3]));
            if (peak == 0)
                return DefaultNews;

            return Color.FromRgb((byte)(34 + 215 * colors[best, 1] / peak),
                (byte)(34 + 215 * colors[best, 2] / peak), (byte)(34 + 215 * colors[best, 3] / peak));
        }
    }
}
