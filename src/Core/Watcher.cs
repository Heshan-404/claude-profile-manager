using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// A small helper without a window. While an extra profile is open it gives that profile's windows their own taskbar button,
    /// also after Claude restarts itself, every open Claude its colour beside the clock, and keeps imported chats in sync.
    /// It ends by itself when no extra profile is open.
    /// </summary>
    internal static class Watcher
    {
        private static readonly string MutexName = @"Local\ClaudeProfileManager.Watcher" + ProfileStore.Channel;
        private static readonly string NudgeName = @"Local\ClaudeProfileManager.Watcher.Nudge" + ProfileStore.Channel;
        private static readonly string QuitName = @"Local\ClaudeProfileManager.Watcher.Quit" + ProfileStore.Channel;

        public static bool IsRunning
        {
            get
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(MutexName, out m)) return false;
                m.Dispose();
                return true;
            }
        }

        /// <summary>Starts the helper, or tells the running one to look closely because a profile is about to open.</summary>
        public static void Ensure()
        {
            if (IsRunning && Signal(NudgeName)) return;
            Process.Start(new ProcessStartInfo(Setup.CurrentExe, "--watch")
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            });
        }

        public static void Quit(int waitMs)
        {
            var clock = Stopwatch.StartNew();
            while (IsRunning && clock.ElapsedMilliseconds < waitMs) { Signal(QuitName); Thread.Sleep(60); }
        }

        private static bool Signal(string name)
        {
            EventWaitHandle e;
            if (!EventWaitHandle.TryOpenExisting(name, out e)) return false;
            using (e) e.Set();
            return true;
        }

        public static int Run()
        {
            bool mine;
            using (var mutex = new Mutex(true, MutexName, out mine))
            {
                if (!mine) return 0;
                using (var quit = new EventWaitHandle(false, EventResetMode.ManualReset, QuitName))
                using (var nudge = new EventWaitHandle(false, EventResetMode.AutoReset, NudgeName))
                using (var end = new ManualResetEvent(false))
                {
                    var sync = new Thread(() => new ChatSync().Run(end)) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
                    sync.Start();
                    new Thread(() => { MyChrome.KeepUp(ProfileStore.Load()); Updates.Follow(end); }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
                    new Loop(quit, nudge).Run();
                    end.Set();
                    sync.Join(1000);
                }
                mutex.ReleaseMutex();
            }
            return 0;
        }

        private sealed class Loop
        {
            private delegate void WinEvent(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time);

            [StructLayout(LayoutKind.Sequential)]
            private struct Msg { public IntPtr Window; public uint Id; public IntPtr W, L; public uint Time; public int X, Y, Extra; }

            [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEvent callback, uint pid, uint thread, uint flags);
            [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
            [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint ms, uint wake, uint flags);
            [DllImport("user32.dll")] private static extern bool PeekMessage(out Msg msg, IntPtr window, uint min, uint max, uint remove);
            [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Msg msg);

            private sealed class Tracked { public Profile Profile; public IntPtr Hook; }

            private readonly EventWaitHandle quit, nudge;
            private readonly WinEvent callback; // keeps the callback alive for Windows
            private readonly Dictionary<uint, Tracked> tracked = new Dictionary<uint, Tracked>();
            private readonly TrayIcons tray = new TrayIcons();
            private ProfileStore store;
            private DateTime storeTime;

            public Loop(EventWaitHandle quit, EventWaitHandle nudge)
            {
                this.quit = quit;
                this.nudge = nudge;
                callback = OnWindow;
            }

            public void Run()
            {
                Log.Write("Helper started");
                var handles = new[] { quit.SafeWaitHandle.DangerousGetHandle(), nudge.SafeWaitHandle.DangerousGetHandle() };
                DateTime fastUntil = DateTime.UtcNow.AddSeconds(50), next = DateTime.MinValue, lastSeen = DateTime.UtcNow;
                while (true)
                {
                    DateTime now = DateTime.UtcNow;
                    if (now >= next)
                    {
                        if (Look()) fastUntil = now.AddSeconds(60); // one just closed; it may be Claude restarting itself
                        if (tracked.Count > 0) lastSeen = now;
                        else if ((now - lastSeen).TotalSeconds > 90) break;
                        next = DateTime.UtcNow.AddMilliseconds(now < fastUntil ? 120 : 2000);
                    }
                    uint wait = (uint)Math.Max(1, (next - DateTime.UtcNow).TotalMilliseconds);
                    uint r = MsgWaitForMultipleObjectsEx(2, handles, wait, 0x04FF, 4);
                    if (r == 0) break;
                    if (r == 1) { fastUntil = DateTime.UtcNow.AddSeconds(50); lastSeen = DateTime.UtcNow; next = DateTime.MinValue; }
                    Msg m;
                    while (PeekMessage(out m, IntPtr.Zero, 0, 0, 1)) DispatchMessage(ref m);
                }
                foreach (Tracked t in tracked.Values) UnhookWinEvent(t.Hook);
                Log.Write("Helper ended");
            }

            /// <summary>Finds the open extra profiles and marks their windows. True when one of them closed.</summary>
            private bool Look()
            {
                DateTime stamp = File.Exists(ProfileStore.FilePath) ? File.GetLastWriteTimeUtc(ProfileStore.FilePath) : DateTime.MinValue;
                if (store == null || stamp != storeTime) { store = ProfileStore.Load(); storeTime = stamp; }

                List<KeyValuePair<RunningClaude, Profile>> all = RunningClaude.All().Select(x => new KeyValuePair<RunningClaude, Profile>(x, store.Match(x.Folder))).Where(x => x.Value != null).ToList();
                tray.Look(all);
                var open = new HashSet<uint>();
                foreach (KeyValuePair<RunningClaude, Profile> x in all)
                {
                    RunningClaude r = x.Key;
                    Profile p = x.Value;
                    if (p.IsMain) continue;
                    open.Add(r.Pid);
                    Tracked t;
                    if (!tracked.TryGetValue(r.Pid, out t))
                    {
                        // Only this one process is watched, for new windows (create .. show).
                        tracked[r.Pid] = t = new Tracked { Hook = SetWinEventHook(0x8000, 0x8002, IntPtr.Zero, callback, r.Pid, 0, 0) };
                        Log.Write("Helper watches " + p.Id + " (" + r.Pid + ")");
                    }
                    t.Profile = p;
                    foreach (IntPtr w in RunningClaude.Windows(r.Pid, false)) Tag(w, p);
                }

                bool closed = false;
                foreach (uint gone in tracked.Keys.Where(pid => !open.Contains(pid)).ToList())
                {
                    UnhookWinEvent(tracked[gone].Hook);
                    tracked.Remove(gone);
                    closed = true;
                }
                return closed;
            }

            private void OnWindow(IntPtr hook, uint type, IntPtr window, int obj, int child, uint thread, uint time)
            {
                if (obj != 0 || child != 0 || window == IntPtr.Zero || type == 0x8001) return;
                var name = new StringBuilder(64);
                Native.GetClassName(window, name, name.Capacity);
                if (name.ToString() != "Chrome_WidgetWin_1" || Native.GetAncestor(window, 2) != window) return;
                uint pid;
                Native.GetWindowThreadProcessId(window, out pid);
                Tracked t;
                if (tracked.TryGetValue(pid, out t)) Tag(window, t.Profile);
            }

            private static void Tag(IntPtr window, Profile p)
            {
                string icon = File.Exists(p.IconFile) ? p.IconFile : Setup.CurrentExe;
                ShellIdentity.TagWindow(window, p.AppId, p.AppName, Shortcuts.CommandFor(p), icon + ",0");
            }
        }
    }
}
