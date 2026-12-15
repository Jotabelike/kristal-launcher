using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace KristalLauncher
{
    internal sealed class WindowBackdrop
    {
        private const int ImmersiveDarkMode = 20;
        private const int CornerPreference = 33;
        private const int SystemBackdropType = 38;
        private const int RoundedCorners = 2;
        private const int NoBackdrop = 1;
        private const int DesktopAcrylic = 3;

        private readonly Window window;
        private readonly Brush opaqueBackground;
        private readonly Color tint;
        private readonly WindowChrome chrome;
        private readonly Thickness originalFrame;
        private HwndSource source;
        private bool enabled;
        private int strength;
        private bool? requestedAcrylic;
        private bool acrylic;

        internal WindowBackdrop(Window window)
        {
            this.window = window;
            opaqueBackground = window.Background;
            var solid = opaqueBackground as SolidColorBrush;
            tint = solid == null ? Color.FromRgb(11, 21, 36) : solid.Color;
            chrome = WindowChrome.GetWindowChrome(window);
            originalFrame = chrome.GlassFrameThickness;
            window.SourceInitialized += delegate
            {
                source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                if (source == null)
                    return;

                if (!SystemParameters.HighContrast)
                {
                    SetAttribute(source.Handle, ImmersiveDarkMode, 1);
                    SetAttribute(source.Handle, CornerPreference, RoundedCorners);
                }
                Apply();
            };
        }

        internal void Update(bool glassEnabled, int blurStrength)
        {
            if (enabled == glassEnabled && strength == blurStrength)
                return;

            enabled = glassEnabled;
            strength = blurStrength;
            Apply();
        }

        private void Apply()
        {
            if (source == null || source.CompositionTarget == null)
                return;

            bool useAcrylic = enabled && strength > 0 && !SystemParameters.HighContrast;
            if (requestedAcrylic != useAcrylic)
            {
                requestedAcrylic = useAcrylic;
                acrylic = useAcrylic && SetAttribute(source.Handle, SystemBackdropType, DesktopAcrylic);
                if (!acrylic)
                    SetAttribute(source.Handle, SystemBackdropType, NoBackdrop);

                chrome.GlassFrameThickness = acrylic ? WindowChrome.GlassFrameCompleteThickness : originalFrame;
                source.CompositionTarget.BackgroundColor = acrylic ? Colors.Transparent : tint;
            }

            if (!acrylic)
            {
                window.Background = opaqueBackground;
                return;
            }

            byte opacity = (byte)Math.Round(255 * (1 - strength / 100.0));
            window.Background = opacity == 0 ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(opacity, tint.R, tint.G, tint.B));
        }

        private static bool SetAttribute(IntPtr window, int attribute, int value)
        {
            return DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)) >= 0;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
