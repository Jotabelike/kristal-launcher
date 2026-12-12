using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace KristalLauncher
{
    internal static class WindowSizing
    {
        private const int GetMinMaxInfo = 0x0024;
        private static readonly HwndSourceHook FitMaximizedWindow = HandleMessage;

        internal static void Apply(IntPtr handle)
        {
            var source = HwndSource.FromHwnd(handle);
            if (source != null)
                source.AddHook(FitMaximizedWindow);
        }

        private static IntPtr HandleMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            WindowMonitor monitor;
            if (message != GetMinMaxInfo || lParam == IntPtr.Zero || !WindowMonitor.TryGet(handle, out monitor))
                return IntPtr.Zero;

            var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            limits.MaxPosition.X = monitor.WorkArea.Left - monitor.Bounds.Left;
            limits.MaxPosition.Y = monitor.WorkArea.Top - monitor.Bounds.Top;
            limits.MaxSize.X = monitor.WorkArea.Width;
            limits.MaxSize.Y = monitor.WorkArea.Height;
            Marshal.StructureToPtr(limits, lParam, false);

            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            internal int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            internal NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowRectangle
    {
        internal int Left, Top, Right, Bottom;
        internal int Width { get { return Right - Left; } }
        internal int Height { get { return Bottom - Top; } }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowMonitor
    {
        private const uint NearestMonitor = 2;
        private int size;
        internal WindowRectangle Bounds, WorkArea;
        private uint flags;

        internal static bool TryGet(IntPtr window, out WindowMonitor monitor)
        {
            monitor = new WindowMonitor { size = Marshal.SizeOf(typeof(WindowMonitor)) };
            return GetMonitorInfo(MonitorFromWindow(window, NearestMonitor), ref monitor);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref WindowMonitor info);
    }
}
