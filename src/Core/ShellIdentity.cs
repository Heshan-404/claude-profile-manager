using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// Gives a window and a Start menu shortcut the same Windows "app identity",
    /// so a profile gets its own taskbar button with its own icon and name.
    /// </summary>
    internal static class ShellIdentity
    {
        private static readonly Guid AppModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        private const uint RelaunchCommand = 2, RelaunchIcon = 3, RelaunchName = 4, AppId = 5;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        internal struct PropertyKey
        {
            public Guid Format;
            public uint Id;
            public PropertyKey(Guid format, uint id) { Format = format; Id = id; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct PropVariant
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public IntPtr Pointer;
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            void GetCount(out uint count);
            void GetAt(uint index, out PropertyKey key);
            void GetValue(ref PropertyKey key, out PropVariant value);
            void SetValue(ref PropertyKey key, ref PropVariant value);
            void Commit();
        }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, uint flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkObject { }

        [DllImport("shell32.dll")]
        private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out IPropertyStore store);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private static void Set(IPropertyStore store, uint id, string value)
        {
            var key = new PropertyKey(AppModel, id);
            var v = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(value) }; // 31 = VT_LPWSTR
            try { store.SetValue(ref key, ref v); }
            finally { Marshal.FreeCoTaskMem(v.Pointer); }
        }

        private static string Get(IPropertyStore store, uint id)
        {
            var key = new PropertyKey(AppModel, id);
            PropVariant v;
            store.GetValue(ref key, out v);
            return v.Type == 31 && v.Pointer != IntPtr.Zero ? Marshal.PtrToStringUni(v.Pointer) : null;
        }

        /// <summary>Tells the taskbar that this window belongs to its own app.</summary>
        public static bool TagWindow(IntPtr window, string appId, string name, string command, string icon)
        {
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0 || store == null) return false;
            try
            {
                string id = Get(store, AppId), look = Get(store, RelaunchIcon);
                if (id == appId && look == icon && Get(store, RelaunchName) == name) return true;
                Set(store, RelaunchCommand, command);
                Set(store, RelaunchName, name);
                Set(store, RelaunchIcon, icon);
                if (id == appId && look != icon)
                {
                    // The taskbar reads an icon only when a window joins its group. So the window leaves and comes back.
                    Set(store, AppId, appId + ".moving");
                    Thread.Sleep(500);
                }
                Set(store, AppId, appId);
                return Get(store, AppId) == appId;
            }
            catch (COMException) { return false; }
            finally { Marshal.ReleaseComObject(store); }
        }

        public static string ReadWindowAppId(IntPtr window)
        {
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0 || store == null) return null;
            try { return Get(store, AppId); }
            finally { Marshal.ReleaseComObject(store); }
        }

        public static void SaveShortcut(string file, string target, string arguments, string workingDirectory, string icon, string description, string appId)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var link = (IShellLinkW)new ShellLinkObject();
            try
            {
                link.SetPath(target);
                link.SetArguments(arguments ?? "");
                link.SetWorkingDirectory(workingDirectory ?? "");
                link.SetIconLocation(icon, 0);
                link.SetDescription(description ?? "");
                if (appId != null)
                {
                    var store = (IPropertyStore)link;
                    Set(store, AppId, appId);
                    store.Commit();
                }
                ((IPersistFile)link).Save(file, true);
            }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>Reads where a shortcut points to. False when the file is not a readable shortcut.</summary>
        public static bool ReadShortcut(string file, out string target, out string arguments)
        {
            target = arguments = "";
            var link = (IShellLinkW)new ShellLinkObject();
            try
            {
                ((IPersistFile)link).Load(file, 0);
                var sb = new StringBuilder(2048);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 4); // 4 = as written in the shortcut
                target = sb.ToString();
                sb.Length = 0;
                link.GetArguments(sb, sb.Capacity);
                arguments = sb.ToString();
                return true;
            }
            catch (COMException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally { Marshal.ReleaseComObject(link); }
        }

        /// <summary>Asks Windows to read icons again after one of them changed.</summary>
        public static void RefreshIcons()
        {
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED
        }
    }
}
