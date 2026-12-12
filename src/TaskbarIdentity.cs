using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace KristalLauncher
{
    internal sealed class TaskbarIdentity
    {
        internal const string AppId = "KristalLauncher.Desktop";
        internal const string DisplayName = "Kristal Launcher";
        private const ushort Empty = 0;
        private const ushort UnicodeString = 31;
        private static readonly Guid AppModelFormat = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        private static readonly Guid StoreInterface = typeof(IPropertyStore).GUID;
        private static readonly string Executable = Assembly.GetExecutingAssembly().Location;
        private static readonly string[] Values =
        {
            "\"" + Executable + "\"",
            Executable + ",-32512",
            DisplayName,
            AppId
        };

        private readonly IntPtr handle;
        private readonly string[] original = new string[Values.Length];
        private int applied;

        private TaskbarIdentity(IntPtr handle)
        {
            this.handle = handle;
        }

        internal static void IdentifyProcess()
        {
            SetCurrentProcessExplicitAppUserModelID(AppId);
        }

        internal static TaskbarIdentity TryApply(IntPtr handle)
        {
            IPropertyStore store;
            if (!OpenStore(handle, out store))
                return null;

            var identity = new TaskbarIdentity(handle);
            try
            {
                for (int index = 0; index < Values.Length; index++)
                {
                    var key = AppModelKey(index);
                    if (!ReadString(store, ref key, out identity.original[index]) ||
                        !WriteString(store, ref key, Values[index]))
                    {
                        identity.Restore(store);
                        return null;
                    }

                    identity.applied++;
                }
                return identity;
            }
            finally { Marshal.ReleaseComObject(store); }
        }

        internal void Restore()
        {
            IPropertyStore store;
            if (applied == 0 || !OpenStore(handle, out store))
                return;

            try { Restore(store); }
            finally { Marshal.ReleaseComObject(store); }
        }

        private void Restore(IPropertyStore store)
        {
            for (int index = 0; index < applied; index++)
            {
                var key = AppModelKey(index);
                WriteString(store, ref key, original[index]);
            }
            applied = 0;
        }

        private static PropertyKey AppModelKey(int index)
        {
            return new PropertyKey { Format = AppModelFormat, Id = (uint)(index + 2) };
        }

        private static bool OpenStore(IntPtr handle, out IPropertyStore store)
        {
            Guid iid = StoreInterface;
            return SHGetPropertyStoreForWindow(handle, ref iid, out store) >= 0 && store != null;
        }

        private static bool ReadString(IPropertyStore store, ref PropertyKey key, out string text)
        {
            text = null;
            PropVariant value;
            if (store.GetValue(ref key, out value) < 0)
                return false;

            try
            {
                if (value.Type == UnicodeString)
                    text = Marshal.PtrToStringUni(value.Pointer);
                return value.Type == Empty || value.Type == UnicodeString;
            }
            finally { PropVariantClear(ref value); }
        }

        private static bool WriteString(IPropertyStore store, ref PropertyKey key, string text)
        {
            var value = new PropVariant();
            if (text != null)
            {
                value.Type = UnicodeString;
                value.Pointer = Marshal.StringToCoTaskMemUni(text);
            }

            try { return store.SetValue(ref key, ref value) >= 0; }
            finally { PropVariantClear(ref value); }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PropertyKey
        {
            internal Guid Format;
            internal uint Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropVariant
        {
            internal ushort Type;
            private ushort reserved1, reserved2, reserved3;
            internal IntPtr Pointer;
            private IntPtr vectorPointer;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
            [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore store);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PropVariant value);
    }
}
