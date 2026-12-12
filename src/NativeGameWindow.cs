using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace KristalLauncher
{
    internal sealed class NativeGameWindow : IDisposable
    {
        private const string LauncherTitle = TaskbarIdentity.DisplayName;
        private const uint SetTextMessage = 0x000C;
        private const uint SetIconMessage = 0x0080;
        private const uint AbortIfHungOrClosed = 0x0023;
        private const uint MessageTimeout = 150;
        private const int WindowStyleIndex = -16;
        private const int CaptionStyle = 0x00C00000;
        private const uint NoSizeOrActivation = 0x0015;
        private const uint WindowOwner = 4;
        private const int RestoreWindow = 9;
        private static readonly IntPtr SmallIconType = IntPtr.Zero;
        private static readonly IntPtr LargeIconType = new IntPtr(1);

        private readonly IntPtr handle;
        private readonly int processId;
        private readonly string originalTitle;
        private TaskbarIdentity taskbar;
        private IntPtr smallIcon;
        private IntPtr largeIcon;
        private IntPtr originalSmallIcon;
        private IntPtr originalLargeIcon;
        private bool titleChanged;
        private bool smallIconChanged;
        private bool largeIconChanged;

        private NativeGameWindow(IntPtr handle, int processId)
        {
            this.handle = handle;
            this.processId = processId;
            originalTitle = ReadTitle(handle);
            WindowClass = ReadClass(handle);
        }

        private bool IsOpen { get { return BelongsToProcess(handle, processId); } }
        internal bool IsVisible { get { return IsOpen && IsWindowVisible(handle); } }
        internal string WindowClass { get; private set; }

        internal bool Matches(IntPtr window, int ownerId)
        {
            return window == handle && ownerId == processId;
        }

        internal static IntPtr FindVisible(int processId, string previousClass)
        {
            IntPtr result = IntPtr.Zero;
            IntPtr sameClass = IntPtr.Zero;
            EnumWindows(delegate (IntPtr window, IntPtr data)
            {
                if (!IsCandidate(window, processId))
                    return true;

                if (HasGameTitle(window))
                {
                    result = window;
                    return false;
                }

                if (sameClass == IntPtr.Zero && !string.IsNullOrEmpty(previousClass) && ReadClass(window) == previousClass)
                    sameClass = window;
                return true;
            }, IntPtr.Zero);
            return result != IntPtr.Zero ? result : sameClass;
        }

        internal static bool IsReady(IntPtr handle, int processId)
        {
            return IsCandidate(handle, processId) && HasGameTitle(handle);
        }

        private static bool IsCandidate(IntPtr handle, int processId)
        {
            return BelongsToProcess(handle, processId) && IsWindowVisible(handle) && GetWindow(handle, WindowOwner) == IntPtr.Zero;
        }

        private static bool HasGameTitle(IntPtr handle)
        {
            string title = ReadTitle(handle);
            return title.IndexOf("Geometry Dash", StringComparison.OrdinalIgnoreCase) >= 0 || title == LauncherTitle;
        }

        internal static NativeGameWindow TryBrand(IntPtr handle, int processId)
        {
            if (!IsCandidate(handle, processId))
                return null;

            var window = new NativeGameWindow(handle, processId);
            window.ApplyBrand();
            if (window.IsVisible)
                return window;

            window.Dispose();
            return null;
        }

        private void ApplyBrand()
        {
            taskbar = TaskbarIdentity.TryApply(handle);
            KeepTitle();
            ExtractIconEx(Assembly.GetExecutingAssembly().Location, 0, out largeIcon, out smallIcon, 1);
            if (smallIcon != IntPtr.Zero)
                smallIconChanged = WriteIcon(SmallIconType, smallIcon, out originalSmallIcon);
            if (largeIcon != IntPtr.Zero)
                largeIconChanged = WriteIcon(LargeIconType, largeIcon, out originalLargeIcon);
        }

        internal void KeepTitle()
        {
            if (ReadTitle(handle) != LauncherTitle && WriteTitle(LauncherTitle))
                titleChanged = true;
        }

        internal void AlignWith(Window launcher)
        {
            if (IsIconic(handle) || IsZoomed(handle) ||
                (GetWindowLong(handle, WindowStyleIndex) & CaptionStyle) != CaptionStyle)
                return;

            IntPtr launcherHandle = new WindowInteropHelper(launcher).Handle;
            WindowMonitor monitor;
            WindowRectangle gameBounds;
            WindowRectangle launcherBounds;
            if (!GetWindowRect(handle, out gameBounds) || !GetWindowRect(launcherHandle, out launcherBounds) ||
                !WindowMonitor.TryGet(launcherHandle, out monitor))
                return;

            int x = launcherBounds.Left + (launcherBounds.Width - gameBounds.Width) / 2;
            int y = launcherBounds.Top + (launcherBounds.Height - gameBounds.Height) / 2;
            x = Math.Max(monitor.WorkArea.Left, Math.Min(x, monitor.WorkArea.Right - gameBounds.Width));
            y = Math.Max(monitor.WorkArea.Top, Math.Min(y, monitor.WorkArea.Bottom - gameBounds.Height));
            SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, NoSizeOrActivation);
        }

        internal void Activate()
        {
            if (IsIconic(handle))
                ShowWindowAsync(handle, RestoreWindow);
            SetForegroundWindow(handle);
        }

        public void Dispose()
        {
            if (IsOpen)
            {
                IntPtr ignored;
                if (taskbar != null) taskbar.Restore();
                if (titleChanged && ReadTitle(handle) == LauncherTitle)
                    WriteTitle(originalTitle);
                if (smallIconChanged && !WriteIcon(SmallIconType, originalSmallIcon, out ignored))
                    smallIcon = IntPtr.Zero;
                if (largeIconChanged && !WriteIcon(LargeIconType, originalLargeIcon, out ignored))
                    largeIcon = IntPtr.Zero;
            }

            if (smallIcon != IntPtr.Zero) DestroyIcon(smallIcon);
            if (largeIcon != IntPtr.Zero && largeIcon != smallIcon) DestroyIcon(largeIcon);
            smallIcon = IntPtr.Zero;
            largeIcon = IntPtr.Zero;
        }

        private bool WriteTitle(string title)
        {
            IntPtr accepted;
            return SendText(handle, SetTextMessage, IntPtr.Zero, title, AbortIfHungOrClosed, MessageTimeout, out accepted) != IntPtr.Zero &&
                accepted != IntPtr.Zero;
        }

        private bool WriteIcon(IntPtr type, IntPtr icon, out IntPtr previous)
        {
            return SendHandle(handle, SetIconMessage, type, icon, AbortIfHungOrClosed, MessageTimeout, out previous) != IntPtr.Zero;
        }

        private static string ReadTitle(IntPtr window)
        {
            var title = new StringBuilder(GetWindowTextLength(window) + 1);
            GetWindowText(window, title, title.Capacity);
            return title.ToString();
        }

        private static string ReadClass(IntPtr window)
        {
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            return name.ToString();
        }

        private static bool BelongsToProcess(IntPtr window, int processId)
        {
            uint owner;
            return window != IntPtr.Zero && GetWindowThreadProcessId(window, out owner) != 0 && owner == (uint)processId;
        }

        private delegate bool EnumWindowCallback(IntPtr window, IntPtr data);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendText(IntPtr window, uint message, IntPtr parameter, string text,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
        private static extern IntPtr SendHandle(IntPtr window, uint message, IntPtr parameter, IntPtr value,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr window);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr window, int index);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out WindowRectangle rectangle);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
    }
}
