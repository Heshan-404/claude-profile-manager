using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;
using ClaudeProfileManager.UI;

namespace ClaudeProfileManager.Core
{
    /// <summary>The program installs itself for the current user. No administrator rights, no other downloads.</summary>
    internal static class Setup
    {
        public const string ExeName = "ClaudeProfileManager.exe";
        private static readonly string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ClaudeProfileManager" + Program.Test;

#if DEVTOOLS
        // Tests can keep their installation in their own folder.
        public static readonly string InstallFolder = Environment.GetEnvironmentVariable("CPM_INSTALL") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Program.Title);
#else
        public static readonly string InstallFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Program.Title);
#endif
        public static readonly string InstalledExe = Path.Combine(InstallFolder, ExeName);
        /// <summary>A new version waits here until it takes over, and the version before it stays here until the new one runs.</summary>
        public static readonly string NextExe = Path.Combine(InstallFolder, "ClaudeProfileManager.next.exe"), OldExe = Path.Combine(InstallFolder, "ClaudeProfileManager.old.exe");
        public static readonly string CurrentExe = Assembly.GetExecutingAssembly().Location;

        public static bool IsInstalledCopy { get { return string.Equals(CurrentExe, InstalledExe, StringComparison.OrdinalIgnoreCase); } }

        public static string InstalledVersion
        {
            get { return File.Exists(InstalledExe) ? FileVersionInfo.GetVersionInfo(InstalledExe).ProductVersion : null; }
        }

        /// <summary>By hand, with the setup file. The installed copy does the rest, so every entry points to the right place.</summary>
        public static void Install()
        {
            using (Mutex turn = TakeTurn())
            {
                if (turn == null) throw new IOException("Another version is being installed right now. Try again in a moment.");
                if (!AppWindow.AskToQuit(60000)) throw new IOException("Claude Profile Manager is still busy. Try again when it is done.");
                Watcher.Quit(5000);
                Directory.CreateDirectory(InstallFolder);
                byte[] program = File.ReadAllBytes(CurrentExe);
                Patiently(() => File.WriteAllBytes(NextExe, program));
                PutInPlace();
            }
        }

        /// <summary>Only one version takes over at a time. Null when another one is doing it.</summary>
        private static Mutex TakeTurn()
        {
            bool mine;
            var turn = new Mutex(true, @"Local\ClaudeProfileManager.Setup" + ProfileStore.Channel, out mine);
            if (mine) return turn;
            turn.Dispose();
            return null;
        }

        public const int Done = 0, DoesNotWork = 2, NotNow = 3;

        /// <summary>
        /// Runs inside a new version that <see cref="Updates"/> downloaded, after it has shown that it works on this PC. The old
        /// window and helper go on until the new version is in its place; only then does it ask them to end and starts its own.
        /// </summary>
        public static int Update(string window)
        {
            using (Mutex turn = TakeTurn()) return turn == null || (window == null && AppWindow.IsOpen) ? NotNow : TakeOver(window);
        }

        private static int TakeOver(string window)
        {
            try
            {
                if (File.Exists(ProfileStore.FilePath)) File.Copy(ProfileStore.FilePath, ProfileStore.FilePath + ".before-update", true);
                PutInPlace();
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException || e is System.ComponentModel.Win32Exception)) throw;
                Log.Write("Update to " + Program.Version + ": " + e.Message);
                Updates.Skip(Updates.HashOf(CurrentExe), false);
                return DoesNotWork;
            }
            // Whoever pressed "Update" has just read what it brings.
            if (window != null) Leave("Message", "Updated to " + Program.Version + "." + (ProfileStore.Load().Settings.AutoUpdate ? " Automatic updates are on." : ""));
            if (window != null && AppWindow.AskToQuit(600000)) StartInstalled("--at " + window).Dispose();
            if (Watcher.IsRunning) { Watcher.Quit(5000); StartInstalled("--watch").Dispose(); }
            return Done;
        }

        /// <summary>
        /// Swaps the program file at <see cref="NextExe"/> in and lets it finish the setup. Windows lets a running program be
        /// renamed, so nothing has to end for this. When something goes wrong, the version before is back in its place.
        /// </summary>
        private static void PutInPlace()
        {
            bool old = File.Exists(InstalledExe);
            if (old)
            {
                Patiently(() => File.Delete(OldExe));
                Patiently(() => File.Move(InstalledExe, OldExe));
            }
            try
            {
                Patiently(() => File.Move(NextExe, InstalledExe));
                Finish();
            }
            catch (Exception e)
            {
                if (!old) throw;
                Log.Write("Back to the version before: " + e.Message);
                if (File.Exists(InstalledExe)) Patiently(() => File.Move(InstalledExe, NextExe));
                Patiently(() => File.Move(OldExe, InstalledExe));
                Finish();
                Leave("Message", null);
                throw;
            }
        }

        private static void Finish()
        {
            using (Process p = StartInstalled("--finish-install"))
                if (!p.WaitForExit(60000) || p.ExitCode != 0) throw new IOException("The installed copy could not finish its setup.");
        }

        private static Process StartInstalled(string arguments)
        {
            return Process.Start(new ProcessStartInfo(InstalledExe, arguments) { UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
        }

        /// <summary>A virus scanner may hold a new program file for a moment.</summary>
        private static void Patiently(Action action)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { action(); return; }
                catch (IOException) { if (attempt == 10) throw; }
                catch (UnauthorizedAccessException) { if (attempt == 10) throw; }
                Thread.Sleep(300);
            }
        }

        /// <summary>Removes what updates leave behind. A file that is still in use stays until the next time.</summary>
        public static void CleanUp()
        {
            bool waiting = File.Exists(NextExe) && Updates.IsNewer(FileVersionInfo.GetVersionInfo(NextExe).ProductVersion, Program.Version);
            foreach (string file in new[] { OldExe, waiting ? null : NextExe })
            {
                if (file == null) continue;
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Something for the window that opens next or is open already: "Message" is one sentence to show, for example after an
        /// update. "Wish" is something to do: "links" (from the setup window), "update" or "always" (from a message about a new version).
        /// </summary>
        public static void Leave(string what, string value)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Links.Own))
                if (value == null) k.DeleteValue(what, false);
                else k.SetValue(what, value);
        }

        /// <summary>Reads what was left, once.</summary>
        public static string Take(string what)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Links.Own, true))
            {
                string value = k == null ? null : k.GetValue(what) as string;
                if (value != null) k.DeleteValue(what, false);
                return value;
            }
        }

        /// <summary>Runs inside the installed copy: Start menu, Windows' app list, links and the entries of existing profiles.</summary>
        public static int FinishInstall()
        {
            Shortcuts.SaveManager();
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                string before = k.GetValue("DisplayVersion") as string;
                if (before != null && before != Program.Version) Leave("Message", "Updated to " + Program.Version + ". " + Program.News);
                k.SetValue("DisplayName", Program.Title);
                k.SetValue("DisplayVersion", Program.Version);
                k.SetValue("DisplayIcon", InstalledExe + ",0");
                k.SetValue("Publisher", "Unofficial, not made by Anthropic");
                k.SetValue("InstallLocation", InstallFolder);
                k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }
            Links.Register();
            SyncProfiles();
            Updates.ForgetSeen();
            Log.Write("Installed version " + Program.Version);
            return 0;
        }

        /// <summary>Makes sure that every extra profile has its icon and its Start menu entry.</summary>
        public static void SyncProfiles()
        {
            ProfileStore store = ProfileStore.Load();
            ClaudeInstall claude = ClaudeInstall.Find();
            store.Save();
            foreach (Profile p in store.Profiles) Shortcuts.Save(p, claude);
        }

        /// <summary>Takes the program away. The profiles' data is a separate choice.</summary>
        public static void Uninstall(bool alsoProfiles)
        {
            Watcher.Quit(5000);
            ProfileStore store = ProfileStore.Load();
            MyChrome.Remove(store);
            foreach (Profile p in store.Profiles)
            {
                if (p.IsMain) continue;
                Shortcuts.Remove(p.Id);
                if (alsoProfiles) RecycleBin.Move(p.Folder);
            }
            Shortcuts.RemoveManager();
            string icons = Path.Combine(ProfileStore.Root, "icons");
            if (Directory.Exists(icons)) Directory.Delete(icons, true);
            if (Directory.Exists(SharedCopies.Root)) Directory.Delete(SharedCopies.Root, true); // only second copies; the chats themselves are Claude's
            SubSessions.Forget(null);
            if (alsoProfiles) foreach (string f in new[] { ProfileStore.FilePath, ProfileStore.FilePath + ".bak" }) File.Delete(f);
            Updates.ForgetSeen();
            Links.Unregister();
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            foreach (string file in new[] { OldExe, NextExe }) if (File.Exists(file)) Patiently(() => File.Delete(file));
            Log.Write("Uninstalled" + (alsoProfiles ? ", profiles moved to the Recycle Bin" : ", profiles kept"));
        }

        /// <summary>
        /// A running program cannot delete its own file. So this is called when the last window closes, and Windows'
        /// command line tries once a second, for half a minute, until this process is gone.
        /// </summary>
        public static void DeleteProgram()
        {
            string exe = "\"" + InstalledExe + "\"", folder = "\"" + InstallFolder + "\"";
            string command = "for /l %i in (1,1,30) do (del /q " + exe + " 2>nul & if not exist " + exe + " (rmdir " + folder + " & exit) & ping 127.0.0.1 -n 2 >nul)";
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /s /c \"" + command + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            });
        }
    }

    internal static class RecycleBin
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private struct FileOperation
        {
            public IntPtr Window; public uint Function; public string From, To; public ushort Flags;
            public bool Aborted; public IntPtr Mappings; public string Title;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int SHFileOperation(ref FileOperation operation);

        /// <summary>Moves a folder to the Recycle Bin. It throws when Windows could not do it, and never deletes for good on its own.</summary>
        public static void Move(string folder)
        {
            if (!Directory.Exists(folder)) return;
            const ushort AllowUndo = 0x40, NoConfirmation = 0x10, Silent = 0x4, NoErrorUi = 0x400, WarnIfNotRecyclable = 0x4000;
            var op = new FileOperation { Function = 3, From = folder + "\0\0", Flags = AllowUndo | NoConfirmation | Silent | NoErrorUi | WarnIfNotRecyclable };
            int code = SHFileOperation(ref op);
            if (code != 0 || op.Aborted || Directory.Exists(folder)) throw new IOException("Windows could not move the folder to the Recycle Bin (code " + code + ").");
        }
    }
}
