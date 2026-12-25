using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeProfileManager.Core
{
    /// <summary>One running Claude: its main process and the data folder it uses.</summary>
    internal sealed class RunningClaude
    {
        public uint Pid;
        public string Folder;
        public string Exe;
        private IntPtr mailbox; // the hidden window through which a second start gives its link to this one
        public string Version { get { return ClaudeInstall.VersionOf(Exe); } }

        /// <summary>
        /// Every running Claude keeps one hidden window whose title is its data folder.
        /// Claude uses it to find itself when it is started a second time, so it is always right.
        /// </summary>
        public static List<RunningClaude> All()
        {
            var found = new List<RunningClaude>();
            IntPtr h = IntPtr.Zero;
            var title = new StringBuilder(2048);
            for (int guard = 0; guard < 2000; guard++)
            {
                h = Native.FindWindowEx(Native.MessageOnly, h, "Chrome_MessageWindow", null);
                if (h == IntPtr.Zero) break;
                title.Length = 0;
                if (Native.GetWindowText(h, title, title.Capacity) == 0) continue;
#if DEVTOOLS
                if (ProfileStore.TestOnly && !title.ToString().StartsWith(ProfileStore.Root, StringComparison.OrdinalIgnoreCase)) continue;
#endif
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                string exe = Native.ProgramOf(pid);
                if (exe == null || !string.Equals(Path.GetFileName(exe), "claude.exe", StringComparison.OrdinalIgnoreCase)) continue;
                found.Add(new RunningClaude { Pid = pid, Folder = title.ToString(), Exe = exe, mailbox = h });
            }
            return found;
        }

        public static RunningClaude Of(ProfileStore store, Profile profile)
        {
            return All().FirstOrDefault(r => { Profile p = store.Match(r.Folder); return p != null && p.Id == profile.Id; });
        }

        /// <summary>The normal windows of a process, the most recently used one first.</summary>
        public static List<IntPtr> Windows(uint pid, bool onlyVisible)
        {
            var list = new List<IntPtr>();
            IntPtr h = IntPtr.Zero;
            for (int guard = 0; guard < 5000; guard++)
            {
                h = Native.FindWindowEx(IntPtr.Zero, h, "Chrome_WidgetWin_1", null);
                if (h == IntPtr.Zero) break;
                uint owner;
                Native.GetWindowThreadProcessId(h, out owner);
                if (owner == pid && (!onlyVisible || Native.IsWindowVisible(h))) list.Add(h);
            }
            return list;
        }

        /// <summary>The Claude whose window was used last. A sign-in in the browser was most likely started from there.</summary>
        public static RunningClaude LastUsed(List<RunningClaude> running)
        {
            IntPtr h = IntPtr.Zero;
            for (int guard = 0; guard < 5000; guard++)
            {
                h = Native.FindWindowEx(IntPtr.Zero, h, "Chrome_WidgetWin_1", null);
                if (h == IntPtr.Zero) return null;
                if (!Native.IsWindowVisible(h)) continue;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                RunningClaude r = running.FirstOrDefault(x => x.Pid == pid);
                if (r != null) return r;
            }
            return null;
        }

        // ---- links ---------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData { public IntPtr Kind; public int Size; public IntPtr Text; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr from, ref CopyData data, uint flags, uint ms, out IntPtr result);

        /// <summary>
        /// Gives this Claude a link without bringing its window to the front. It is the message that Claude sends itself when it
        /// is started a second time; sending it from here saves starting a whole Claude for one link. False when it was not taken.
        /// </summary>
        public bool GiveQuietly(string link)
        {
            string text = "START\0" + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\0\"" + Exe + "\" " + ClaudeInstall.Arguments(Folder, link, true) + "\0";
            IntPtr memory = Marshal.StringToHGlobalUni(text), result;
#if DEVTOOLS
            if (ProfileStore.TestOnly) Log.Write("Gives " + link);
#endif
            try
            {
                var data = new CopyData { Size = (text.Length + 1) * 2, Text = memory };
                return SendMessageTimeout(mailbox, 0x004A, IntPtr.Zero, ref data, 2, 6000, out result) != IntPtr.Zero && result != IntPtr.Zero;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }

        /// <summary>The titles of its windows.</summary>
        public List<string> Titles()
        {
            var list = new List<string>();
            var text = new StringBuilder(512);
            foreach (IntPtr w in Windows(Pid, false))
            {
                text.Length = 0;
                if (Native.GetWindowText(w, text, text.Capacity) > 0) list.Add(text.ToString());
            }
            return list;
        }

        // ---- closing -------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct UniqueProcess
        {
            public int Pid;
            public System.Runtime.InteropServices.ComTypes.FILETIME Start;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint session);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint apps, [In] UniqueProcess[] processes, uint services, string[] serviceNames);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmShutdown(uint session, uint flags, IntPtr progress);
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out System.Runtime.InteropServices.ComTypes.FILETIME created, out System.Runtime.InteropServices.ComTypes.FILETIME exited, out System.Runtime.InteropServices.ComTypes.FILETIME kernel, out System.Runtime.InteropServices.ComTypes.FILETIME user);

        /// <summary>Asks Claude to close the way Windows does at shutdown, so it saves its state. It is never forced.</summary>
        public static bool Close(uint pid, int waitMs)
        {
            Process p;
            try { p = Process.GetProcessById((int)pid); }
            catch (ArgumentException) { return true; }
            using (p)
            {
                uint session;
                int code = RmStartSession(out session, 0, new StringBuilder(64));
                if (code != 0) { Log.Write("Close: no session, code " + code); return false; }
                try
                {
                    IntPtr h = Native.OpenProcess(Native.QueryLimited, false, pid);
                    if (h == IntPtr.Zero) return true;
                    var unique = new UniqueProcess { Pid = (int)pid };
                    System.Runtime.InteropServices.ComTypes.FILETIME a, b, c;
                    GetProcessTimes(h, out unique.Start, out a, out b, out c);
                    Native.CloseHandle(h);
                    code = RmRegisterResources(session, 0, null, 1, new[] { unique }, 0, null);
                    if (code == 0) code = RmShutdown(session, 0, IntPtr.Zero);
                    Log.Write("Close " + pid + ": code " + code);
                }
                finally { RmEndSession(session); }
                try { return p.WaitForExit(waitMs); }
                catch (Win32Exception) { return !All().Any(r => r.Pid == pid); }
            }
        }

        // ---- what a profile uses ------------------------------------------

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct ProcessEntry
        {
            public uint Size, Usage, Pid;
            public IntPtr Heap;
            public uint Module, Threads, Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Memory
        {
            public uint Size, PageFaults;
            public UIntPtr PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile, Private, PrivateWorkingSet;
            public ulong SharedCommit;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("psapi.dll")]
        private static extern bool GetProcessMemoryInfo(IntPtr process, ref Memory memory, uint size);

        /// <summary>Memory of each given Claude with everything it started, in bytes. Zero when Windows cannot say.</summary>
        public static Dictionary<uint, long> MemoryUse(IEnumerable<uint> mains)
        {
            var children = new Dictionary<uint, List<uint>>();
            foreach (ProcessEntry e in Snapshot())
            {
                List<uint> l;
                if (!children.TryGetValue(e.Parent, out l)) children[e.Parent] = l = new List<uint>();
                l.Add(e.Pid);
            }
            var result = new Dictionary<uint, long>();
            foreach (uint main in mains)
            {
                long total = 0;
                var seen = new HashSet<uint>();
                var todo = new Stack<uint>();
                todo.Push(main);
                while (todo.Count > 0)
                {
                    uint pid = todo.Pop();
                    if (pid == 0 || !seen.Add(pid)) continue;
                    total += PrivateMemory(pid);
                    List<uint> kids;
                    if (children.TryGetValue(pid, out kids)) foreach (uint k in kids) todo.Push(k);
                }
                result[main] = total;
            }
            return result;
        }

        private static long PrivateMemory(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.QueryLimited, false, pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                var m = new Memory();
                uint full = (uint)Marshal.SizeOf(typeof(Memory));
                m.Size = full;
                if (GetProcessMemoryInfo(h, ref m, full)) return (long)m.PrivateWorkingSet;
                uint small = (uint)(8 + 9 * IntPtr.Size); // older Windows does not know the last two values
                m.Size = small;
                return GetProcessMemoryInfo(h, ref m, small) ? (long)m.WorkingSet : 0;
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>How many Claude Code sessions are open in this data folder.</summary>
        public static int CodeSessions(string folder)
        {
            string prefix = Path.Combine(folder, "claude-code") + "\\";
            int n = 0;
            foreach (ProcessEntry e in Snapshot())
            {
                if (!string.Equals(e.File, "claude.exe", StringComparison.OrdinalIgnoreCase)) continue;
                string exe = Native.ProgramOf(e.Pid);
                if (exe != null && exe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) n++;
            }
            return n;
        }

        internal static List<ProcessEntry> Snapshot()
        {
            var list = new List<ProcessEntry>();
            IntPtr s = CreateToolhelp32Snapshot(2, 0);
            if (s == new IntPtr(-1)) return list;
            try
            {
                var e = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                if (!Process32FirstW(s, ref e)) return list;
                do list.Add(e); while (Process32NextW(s, ref e));
            }
            finally { Native.CloseHandle(s); }
            return list;
        }
    }
}
