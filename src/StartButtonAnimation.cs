using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KristalLauncher
{
    internal sealed class StartButtonAnimation
    {
        private static readonly uint[,] Pastels =
        {
            { 0xC6EFFF, 0xD5D9FF, 0xF1C9EC },
            { 0xDCD5FF, 0xF9D6EA, 0xFFDDBD },
            { 0xF9D0E2, 0xFFF0CF, 0xD8F0D2 },
            { 0xFFEAC1, 0xDDF4D8, 0xCBE5FA },
            { 0xD2F4DF, 0xC8EAF9, 0xDDD0F8 }
        };

        private readonly Button button;
        private readonly SolidColorBrush ambient;
        private LinearGradientBrush activeGradient;

        internal StartButtonAnimation(Button button, SolidColorBrush ambient)
        {
            this.button = button;
            this.ambient = ambient;
            button.Loaded += delegate { Update(); };
            button.Unloaded += delegate { Stop(); };
            button.IsVisibleChanged += delegate { Update(); };
            button.IsEnabledChanged += delegate { Update(); };
        }

        private void Update()
        {
            if (!button.IsLoaded || !button.IsVisible || !button.IsEnabled ||
                !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                Stop();
                return;
            }

            var surface = button.Template.FindName("Surface", button) as Border;
            var gradient = surface == null ? null : surface.Background as LinearGradientBrush;
            if (gradient == null || gradient == activeGradient || gradient.GradientStops.Count != Pastels.GetLength(1))
                return;

            Stop();
            activeGradient = gradient.Clone();
            surface.SetCurrentValue(Border.BackgroundProperty, activeGradient);
            for (int stop = 0; stop < activeGradient.GradientStops.Count; stop++)
            {
                GradientStop gradientStop = activeGradient.GradientStops[stop];
                gradientStop.BeginAnimation(GradientStop.ColorProperty, CreateCycle(stop, gradientStop.Color.A));
            }
            ambient.BeginAnimation(SolidColorBrush.ColorProperty, CreateCycle(0, ambient.Color.A));
        }

        private static ColorAnimationUsingKeyFrames CreateCycle(int stop, byte alpha)
        {
            var easing = new SineEase { EasingMode = EasingMode.EaseInOut };
            var colorCycle = new ColorAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            int paletteCount = Pastels.GetLength(0);
            for (int step = 0; step <= paletteCount; step++)
            {
                uint color = Pastels[step % paletteCount, stop];
                var pastel = Color.FromArgb(alpha, (byte)(color >> 16), (byte)(color >> 8), (byte)color);
                colorCycle.KeyFrames.Add(new EasingColorKeyFrame(pastel, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(step * 3)), easing));
            }
            return colorCycle;
        }

        private void Stop()
        {
            if (activeGradient == null)
                return;

            foreach (GradientStop stop in activeGradient.GradientStops)
                stop.BeginAnimation(GradientStop.ColorProperty, null);
            ambient.BeginAnimation(SolidColorBrush.ColorProperty, null);
            activeGradient = null;
        }
    }
}
