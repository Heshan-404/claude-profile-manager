using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager
{
    internal static class Program
    {
        public const string Name = "Claude Profile Manager";
        public const string Version = "1.6.0";
        /// <summary>What this version brings, in one short sentence. The window says it once after an update.</summary>
        public const string News = "Browser jobs cost far fewer tokens, a little ghost shows what Claude does there, and sub-sessions come along with their chat.";
        public const string AppId = "ClaudeProfileManager";

#if DEVTOOLS
        /// <summary>A test installation gets its own names in Windows, so it never touches the real one or another test.</summary>
        public static readonly string Test = ProfileStore.TestOnly ? " Test" + Environment.GetEnvironmentVariable("CPM_NAME") : "";
#else
        public const string Test = "";
#endif
        /// <summary>The name in the Start menu, in Windows Settings and on the windows.</summary>
        public static string Title { get { return Name + Test; } }
        /// <summary>The name by which Windows knows the Start menu entry and the messages of this program.</summary>
        public static string Identity { get { return AppId + Test.Replace(" ", ""); } }
#if DEVTOOLS

        /// <summary>Tests write down what would appear outside this program's own windows, instead of showing it.</summary>
        public static bool OnlyNoted(string what)
        {
            string file = Environment.GetEnvironmentVariable("CPM_OUTSIDE");
            if (string.IsNullOrEmpty(file)) return false;
            System.IO.File.AppendAllText(file, what + "\n");
            return true;
        }
#endif

        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("Stopped by an error: " + e.ExceptionObject);
            string verb = args.Length > 0 ? args[0] : "", value = args.Length > 1 ? args[1] : "";
            switch (verb)
            {
                case "--watch": return Watcher.Run();
                case "--open": return OpenProfile(value);
                case "--link": return OpenLink(value);
                case "--finish-install": return Setup.FinishInstall();
                case "--update": return Update(value, args.Length > 2 ? args[2] : null);
                case "--at": return ShowManager(null, null, value);
                case "--uninstall": return ShowSetup(true);
#if DEVTOOLS
                case "--dev": return ShowManager(null, null);
                case "--dev-setup": return ShowSetup(false);
                case "--dev-message": Notice.Show("Version 1.3.0 is ready", "You can now put the profiles in your own order. Open profiles stay open.", Links.To("show"), new[] { "Update", Links.To("update") }, new[] { "Update automatically", Links.To("always") }); return 0;
                case "--dev-clear": Notice.Clear(); return 0;
                case "--render": return Render(value);
#endif
                default: return Setup.IsInstalledCopy ? ShowManager(null, null) : ShowSetup(false);
            }
        }

        /// <summary>A profile's own entry in the Start menu, on the desktop or in the taskbar.</summary>
        private static int OpenProfile(string id)
        {
            ProfileStore store = ProfileStore.Load();
            Profile profile = store.Find(id);
            ClaudeInstall claude = ClaudeInstall.Find();
            if (claude == null) return ShowManager(null, null);
            if (profile == null) return ShowManager(null, "That profile is not on this PC any more.");
            string problem = ProfileRunner.Open(claude, store, profile, null);
            return problem == null ? 0 : ShowManager(profile.Id, problem);
        }

        /// <summary>A claude:// link from the browser, or one of this program's own. With several profiles open, the user says which one it is for.</summary>
        private static int OpenLink(string link)
        {
            string wish = Links.WishIn(link);
            if (wish != null) { Setup.Leave("Wish", wish); return ShowManager(null, null); }
            if (!Links.IsSafe(link)) { Log.Write("Refused something that is not a plain Claude link"); return 1; }
            if (link.StartsWith(Links.SetupLink, StringComparison.OrdinalIgnoreCase)) return ShowManager(null, null);
            ProfileStore store = ProfileStore.Load();
            ClaudeInstall claude = ClaudeInstall.Find();
            if (claude == null) return ShowManager(null, null);

            List<RunningClaude> running = RunningClaude.All().Where(r => store.Match(r.Folder) != null).ToList();
            Log.Write("Link (" + Links.KindOf(link) + ") with " + running.Count + " open");
            if (running.Count > 1) return AskWhich(claude, store, running, link);

            Profile target = running.Count == 1 ? store.Match(running[0].Folder) : store.Find(Profile.MainId);
            string problem = ProfileRunner.Open(claude, store, target, link);
            return problem == null ? 0 : ShowManager(target.Id, problem);
        }

        // These are kept apart so that the small helper process never loads the window code.

        private static int Show(UI.App app, Func<System.Windows.Window> make)
        {
            System.Windows.Window window = make();
            window.Closing += (s, e) => { if (!e.Cancel) UI.AppWindow.Leave(); };
#if DEVTOOLS
            UI.AppWindow.Watch(window);
            if (Environment.GetEnvironmentVariable("CPM_ASIDE") != null) // tests: beside the screen and never in front
            {
                window.ShowActivated = false;
                window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual;
                window.Left = -5000;
                window.Top = 100;
            }
#endif
            return app.Run(window);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ShowManager(string failedId, string message, string place = null)
        {
            if (!UI.AppWindow.BecomeFirst()) return 0;
            return Show(new UI.App(), () => new UI.MainWindow(failedId, message) { Place = place });
        }

        /// <summary>
        /// Runs inside a new version, before it takes the place of the installed one. It must open its window on this PC and
        /// read the same list of profiles; otherwise the installed one stays as it is.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Update(string profiles, string window)
        {
            try
            {
                new UI.App();
                new UI.MainWindow(null, null);
                int found = ProfileStore.Load().Profiles.Count;
                if (found.ToString() != profiles) throw new InvalidOperationException("It sees " + found + " profiles instead of " + profiles);
            }
            catch (Exception e) // whatever it is, this version is not for this PC
            {
                Log.Write("Version " + Version + " does not work here: " + e);
                Updates.Skip(Updates.HashOf(Setup.CurrentExe), true);
                return Setup.DoesNotWork;
            }
            int code = Setup.Update(window);
            UI.AppWindow.Leave();
            return code;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int AskWhich(ClaudeInstall claude, ProfileStore store, List<RunningClaude> running, string link)
        {
            return Show(new UI.App(), () => new UI.LinkWindow(claude, store, running, link));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int ShowSetup(bool uninstall)
        {
            return Show(new UI.App(), () => new UI.SetupWindow(uninstall));
        }

#if DEVTOOLS
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Render(string folder) { return UI.Renderer.Run(folder); }
#endif
    }
}
