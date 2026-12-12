using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace KristalLauncher
{
    internal static class WindowBackdrop
    {
        private const int ImmersiveDarkMode = 20;
        private const int CornerPreference = 33;
        private const int SystemBackdropType = 38;
        private const int RoundedCorners = 2;
        private const int DesktopAcrylic = 3;

        internal static void Apply(Window window)
        {
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            if (source == null || source.CompositionTarget == null || SystemParameters.HighContrast)
                return;

            SetAttribute(source.Handle, ImmersiveDarkMode, 1);
            SetAttribute(source.Handle, CornerPreference, RoundedCorners);
            if (!SetAttribute(source.Handle, SystemBackdropType, DesktopAcrylic))
                return;

            WindowChrome.GetWindowChrome(window).GlassFrameThickness = WindowChrome.GlassFrameCompleteThickness;
            window.Background = Brushes.Transparent;
            source.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        private static bool SetAttribute(IntPtr window, int attribute, int value)
        {
            return DwmSetWindowAttribute(window, attribute, ref value, sizeof(int)) >= 0;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    }
}
