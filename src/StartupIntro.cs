using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace KristalLauncher
{
    internal sealed class StartupIntro
    {
        private readonly Window window;
        private readonly Border cover;
        private readonly TabControl navigation;
        private readonly Storyboard motion;

        internal StartupIntro(Window window, BitmapSource brandMask)
        {
            this.window = window;
            cover = (Border)window.FindName("StartupCover");
            navigation = (TabControl)window.FindName("Navigation");
            motion = ((Storyboard)cover.Resources["StartupMotion"]).Clone();
            ((Image)window.FindName("StartupLogo")).Source = brandMask;

            navigation.IsEnabled = false;
            window.ContentRendered += Start;
        }

        private void Start(object sender, EventArgs args)
        {
            window.ContentRendered -= Start;
            if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                motion.Completed += delegate
                {
                    Finish();
                    motion.Remove(window);
                };
                motion.Begin(window, true);
                return;
            }

            var logo = (Image)window.FindName("StartupLogo");
            logo.Opacity = 1;
            var hold = new DoubleAnimation(1, motion.Duration);
            hold.Completed += delegate { Finish(); };
            cover.BeginAnimation(UIElement.OpacityProperty, hold);
        }

        private void Finish()
        {
            cover.Visibility = Visibility.Collapsed;
            navigation.IsEnabled = true;
        }
    }
}
