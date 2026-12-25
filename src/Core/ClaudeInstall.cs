using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace ClaudeProfileManager.Core
{
    /// <summary>Finds the Claude that is installed on this PC and starts it.</summary>
    internal sealed class ClaudeInstall
    {
        // The two package names that Claude itself uses: its own installer and the Microsoft Store.
        private static readonly string[] Families = { "Claude_pzs8sxrjxfjjc", "AnthropicPBC.Claude_fnn82j28hfe8t" };

        /// <summary>The file to start. Null when only Windows' app activation can start it.</summary>
        public string Launcher { get; private set; }
        /// <summary>Claude's real program file. It changes with every update.</summary>
        public string Exe { get; private set; }
        public string AppUserModelId { get; private set; }
        public string Version { get { return VersionOf(Exe); } }

        public static ClaudeInstall Find()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string apps = Path.Combine(local, "Microsoft", "WindowsApps");

            // 1. The normal Windows app, through its official start file.
            foreach (string alias in new[] { Path.Combine(apps, "claude-desktop.exe") }.Concat(Families.Select(f => Path.Combine(apps, f, "claude-desktop.exe"))))
            {
                string[] target = ReadAlias(alias);
                if (target != null && Families.Contains(target[0], StringComparer.OrdinalIgnoreCase))
                    return new ClaudeInstall { Launcher = alias, AppUserModelId = target[1], Exe = target[2] };
            }

            // 2. The same app when somebody has switched off its start file in Windows Settings.
            foreach (string family in Families)
            {
                string folder = PackageFolder(family);
                string exe = folder == null ? null : Path.Combine(folder, "app", "Claude.exe");
                if (exe != null && File.Exists(exe)) return new ClaudeInstall { AppUserModelId = family + "!Claude", Exe = exe };
            }

            // 3. The older installer.
            string old = Path.Combine(local, "AnthropicClaude");
            string stub = Path.Combine(old, "claude.exe");
            if (File.Exists(stub))
            {
                string newest = Directory.GetDirectories(old, "app-*").Select(d => Path.Combine(d, "claude.exe")).Where(File.Exists)
                    .OrderByDescending(f => { Version v; return System.Version.TryParse(VersionOf(f), out v) ? v : new Version(0, 0); }).FirstOrDefault();
                return new ClaudeInstall { Launcher = stub, Exe = newest ?? stub };
            }
            return null;
        }

        /// <summary>"20.3155.1" from the program's folder, or from the file itself.</summary>
        public static string VersionOf(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return "";
            Match m = Regex.Match(exe, @"\\(?:[\w.]*Claude_|app-)(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase);
            string v = m.Success ? m.Groups[1].Value : null;
            if (v == null)
            {
                try { v = FileVersionInfo.GetVersionInfo(exe).FileVersion; }
                catch (FileNotFoundException) { }
            }
            if (v == null) return "";
            string[] parts = v.Split('.');
            return parts.Length == 4 && parts[3] == "0" ? string.Join(".", parts.Take(3)) : v;
        }

        /// <summary>Starts Claude for one data folder. With the same folder a second time, the running Claude comes to the front.</summary>
        public Process Start(string dataFolder, string link) { return Start(dataFolder, link, false); }

        /// <summary>Quiet: a Claude that is open takes the link without bringing its window to the front.</summary>
        public Process Start(string dataFolder, string link, bool quiet)
        {
            string args = Arguments(dataFolder, link, quiet);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Launcher != null)
                return Process.Start(new ProcessStartInfo(Launcher, args) { UseShellExecute = false, WorkingDirectory = home });

            uint pid;
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            Marshal.ThrowExceptionForHR(manager.ActivateApplication(AppUserModelId, args, 0, out pid));
            try { return Process.GetProcessById((int)pid); }
            catch (ArgumentException) { return null; }
        }

        public static string Arguments(string dataFolder, string link, bool quiet)
        {
            string args = dataFolder == null ? "" : "--user-data-dir=\"" + dataFolder + "\"";
            if (quiet) args += " --startup";
            if (link != null) args += " -- \"" + link + "\"";
            return args.Trim();
        }

        [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint pid);
        }

        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
        private class ApplicationActivationManager { }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inSize, byte[] output, int outSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr[] names, ref uint length, char[] buffer);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPackagePathByFullName(string fullName, ref uint length, StringBuilder path);

        /// <summary>A Windows app start file points to its package: family, app id and the real program.</summary>
        private static string[] ReadAlias(string file)
        {
            const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000, OpenExisting = 3, GetReparsePoint = 0x000900A8, AppExecLink = 0x8000001B;
            using (SafeFileHandle h = CreateFile(file, 0, 7, IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var data = new byte[16384];
                int size;
                if (!DeviceIoControl(h, GetReparsePoint, IntPtr.Zero, 0, data, data.Length, out size, IntPtr.Zero) || size < 16) return null;
                if (BitConverter.ToUInt32(data, 0) != AppExecLink) return null;
                string[] parts = Encoding.Unicode.GetString(data, 12, size - 12).Split('\0');
                return parts.Length >= 3 && File.Exists(parts[2]) ? parts : null;
            }
        }

        private static string PackageFolder(string family)
        {
            uint count = 0, length = 0;
            GetPackagesByPackageFamily(family, ref count, null, ref length, null);
            if (count == 0 || length == 0) return null;
            var names = new IntPtr[count];
            var buffer = new char[length];
            GCHandle pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0) return null;
                string full = Marshal.PtrToStringUni(names[count - 1]);
                uint size = 0;
                GetPackagePathByFullName(full, ref size, null);
                if (size == 0) return null;
                var path = new StringBuilder((int)size);
                return GetPackagePathByFullName(full, ref size, path) == 0 ? path.ToString() : null;
            }
            finally { pin.Free(); }
        }
    }
}
