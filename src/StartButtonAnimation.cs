using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KristalLauncher
{
    internal sealed class StartButtonAnimation
    {
        private readonly Button button;
        private readonly SolidColorBrush ambient;
        private readonly LinearGradientBrush gradient;
        private Color[] fillColors;
        private Color[] glowColors;
        private bool animating;

        internal StartButtonAnimation(Button button, SolidColorBrush ambient, ThemePanel themes)
        {
            this.button = button;
            this.ambient = ambient;
            gradient = ((LinearGradientBrush)button.Background).Clone();
            button.SetCurrentValue(Control.BackgroundProperty, gradient);

            ApplyTheme(themes.SelectedPalette);
            themes.PaletteChanged += ApplyTheme;
            button.Loaded += delegate { Update(); };
            button.Unloaded += delegate { Update(); };
            button.IsVisibleChanged += delegate { Update(); };
            button.IsEnabledChanged += delegate { Update(); };
        }

        private void ApplyTheme(ThemePalette theme)
        {
            fillColors = new[]
            {
                theme.Highlight(0, 0.66), theme.Highlight(0.45, 0.82), theme.Highlight(1, 0.68),
                theme.Highlight(0.75, 0.76), theme.Highlight(0.2, 0.86)
            };
            glowColors = new[]
            {
                theme.Highlight(0, 0.28), theme.Highlight(0.45, 0.44), theme.Highlight(1, 0.3),
                theme.Highlight(0.75, 0.38), theme.Highlight(0.2, 0.46)
            };
            Update(true);
        }

        private void Update(bool paletteChanged = false)
        {
            bool next = button.IsLoaded && button.IsVisible && button.IsEnabled &&
                SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            if (!paletteChanged && next == animating)
                return;

            animating = next;
            for (int index = 0; index < gradient.GradientStops.Count; index++)
            {
                GradientStop stop = gradient.GradientStops[index];
                Color fill = fillColors[index];
                fill.A = stop.Color.A;
                stop.Color = fill;
                stop.BeginAnimation(GradientStop.ColorProperty, animating ? CreateCycle(fillColors, index, fill.A) : null);
            }

            ambient.Color = glowColors[0];
            ambient.BeginAnimation(SolidColorBrush.ColorProperty, animating ? CreateCycle(glowColors) : null);
        }

        internal static ColorAnimationUsingKeyFrames CreateCycle(Color[] colors, int phase = 0, byte alpha = 255)
        {
            var easing = new SineEase { EasingMode = EasingMode.EaseInOut };
            var colorCycle = new ColorAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
            for (int step = 0; step <= colors.Length; step++)
            {
                Color color = colors[(step + phase) % colors.Length];
                color.A = alpha;
                colorCycle.KeyFrames.Add(new EasingColorKeyFrame(color, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(step * 3)), easing));
            }
            return colorCycle;
        }
    }
}
