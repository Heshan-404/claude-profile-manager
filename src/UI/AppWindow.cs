using System;
using System.Diagnostics;
using System.Threading;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Keeps the manager to one window: a second start brings the first one to the front.</summary>
    internal static class AppWindow
    {
        private static readonly string MutexName = @"Local\ClaudeProfileManager.Window" + ProfileStore.Channel;
        private static readonly string ShowName = @"Local\ClaudeProfileManager.Window.Show" + ProfileStore.Channel;
        private static readonly string QuitName = @"Local\ClaudeProfileManager.Window.Quit" + ProfileStore.Channel;
        private static readonly string HereName = @"Local\ClaudeProfileManager.Window.Here" + ProfileStore.Channel;
        private static Mutex mutex;
        private static EventWaitHandle show, quit;
        private static RegisteredWaitHandle onShow, onQuit;

        /// <summary>True for the first window. Otherwise the open window comes forward and this start can end.</summary>
        public static bool BecomeFirst()
        {
            bool mine;
            mutex = new Mutex(true, MutexName, out mine);
            if (!mine)
            {
                Native.AllowSetForegroundWindow(-1);
                using (var here = new EventWaitHandle(false, EventResetMode.AutoReset, HereName))
                    if (Signal(ShowName) && here.WaitOne(8000)) return false;
                Log.Write("The open window does not answer, so a new one is opened");
            }
            show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
            quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName);
            return true;
        }

        public static void Listen(Action comeForward, Action close)
        {
            if (show == null) return;
            onShow = ThreadPool.RegisterWaitForSingleObject(show, (s, t) => comeForward(), null, -1, false);
            onQuit = ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => close(), null, -1, false);
        }

        /// <summary>Tells a second start that the window is there and came forward.</summary>
        public static void Answer() { Signal(HereName); }

        /// <summary>
        /// Called when a window closes. The next start must never wait for this process, whatever Windows still does in it,
        /// so it gives its place away at once and is gone three seconds later at the latest.
        /// </summary>
        public static void Leave()
        {
            if (onShow != null) { onShow.Unregister(null); onQuit.Unregister(null); }
            foreach (IDisposable d in new IDisposable[] { show, quit, mutex }) if (d != null) d.Dispose();
#if DEVTOOLS
            Thread ui = Thread.CurrentThread;
            new Thread(() => { Thread.Sleep(1500); Log.Write("Still closing: " + Where(ui)); }) { IsBackground = true }.Start();
#endif
            new Thread(() => { Thread.Sleep(3000); Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
        }

        public static bool IsOpen
        {
            get
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(MutexName, out m)) return false;
                m.Dispose();
                return true;
            }
        }

        /// <summary>Is somebody looking at the window right now? The helper asks this too.</summary>
        public static bool InFront
        {
            get
            {
                if (!IsOpen) return false;
#if DEVTOOLS
                string say = Environment.GetEnvironmentVariable("CPM_FRONT"); // on a desktop that is not shown nothing is in front
                if (say != null) return say == "1";
#endif
                uint pid;
                Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                return pid != 0 && string.Equals(Native.ProgramOf(pid), Setup.CurrentExe, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Used before the program file is replaced. A window that is working finishes that first. False when it is still there.</summary>
        public static bool AskToQuit(int waitMs)
        {
            var clock = Stopwatch.StartNew();
            while (IsOpen)
            {
                if (clock.ElapsedMilliseconds >= waitMs) return false;
                Signal(QuitName);
                Thread.Sleep(80);
            }
            return true;
        }

#if DEVTOOLS
        /// <summary>Tests only: notes where the window's thread is when it does not react for three seconds.</summary>
        public static void Watch(System.Windows.Window w)
        {
            Thread ui = Thread.CurrentThread;
            int seen = 0, asked = 0;
            new Thread(() =>
            {
                for (bool told = false; ; )
                {
                    asked++;
                    w.Dispatcher.BeginInvoke(new Action(() => seen = asked));
                    Thread.Sleep(3000);
                    if (seen == asked) { told = false; continue; }
                    if (!told) Log.Write("No reaction, shut down " + w.Dispatcher.HasShutdownStarted + ": " + Where(ui));
                    told = true;
                }
            }) { IsBackground = true }.Start();
        }

#pragma warning disable 618
        private static string Where(Thread t)
        {
            t.Suspend();
            try { return new StackTrace(t, false).ToString(); }
            finally { t.Resume(); }
        }
#pragma warning restore 618
#endif

        private static bool Signal(string name)
        {
            EventWaitHandle e;
            if (!EventWaitHandle.TryOpenExisting(name, out e)) return false;
            using (e) e.Set();
            return true;
        }
    }
}
