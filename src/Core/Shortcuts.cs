using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeProfileManager.Core
{
    /// <summary>Each extra profile has its own entry in the Start menu and, if wanted, on the desktop.</summary>
    internal static class Shortcuts
    {
        private static readonly string StartMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        private static readonly string Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        // Where Windows keeps what the user pinned to the taskbar. Existing pins follow a new name or colour; none are added.
        private static readonly string Pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        public static string ArgumentsFor(Profile p) { return "--open " + p.Id; }
        public static string CommandFor(Profile p) { return "\"" + Setup.CurrentExe + "\" " + ArgumentsFor(p); }

        private static string FileFor(string folder, Profile p)
        {
            string name = p.AppName;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, ' ');
            return Path.Combine(folder, name.Trim() + ".lnk");
        }

        /// <summary>Writes the profile's icon and entries, and removes entries with an older name.</summary>
        public static void Save(Profile p, ClaudeInstall claude)
        {
            if (p.IsMain) return;
            if (!File.Exists(p.IconFile)) ProfileIcon.WriteFor(p, claude);
            foreach (string folder in new[] { StartMenu, Desktop })
            {
                string wanted = FileFor(folder, p);
                List<string> old = Find(folder, p.Id);
                bool keep = folder == StartMenu || old.Count > 0 || File.Exists(wanted);
                foreach (string file in old) if (!Same(file, wanted)) File.Delete(file);
                if (keep) Write(wanted, p);
            }
            foreach (string pin in Find(Pinned, p.Id)) Write(pin, p);
            ShellIdentity.RefreshIcons();
        }

        private static void Write(string file, Profile p)
        {
            ShellIdentity.SaveShortcut(file, Setup.CurrentExe, ArgumentsFor(p), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                p.IconFile, "Opens Claude with the profile " + p.Name, p.AppId);
        }

        public static bool OnDesktop(Profile p) { return Find(Desktop, p.Id).Count > 0; }

        public static void SetDesktop(Profile p, bool on)
        {
            if (on) Write(FileFor(Desktop, p), p);
            else foreach (string file in Find(Desktop, p.Id)) File.Delete(file);
        }

        public static void Remove(string id)
        {
            foreach (string folder in new[] { StartMenu, Desktop })
                foreach (string file in Find(folder, id)) File.Delete(file);
        }

        /// <summary>This program's entries for one profile, whatever they are called.</summary>
        private static List<string> Find(string folder, string id)
        {
            var found = new List<string>();
            if (!Directory.Exists(folder)) return found;
            foreach (string file in Directory.GetFiles(folder, "Claude*.lnk"))
            {
                string target, args;
                if (!ShellIdentity.ReadShortcut(file, out target, out args)) continue;
#if DEVTOOLS
                // A made-up profile can have the same id as a real one. Tests never touch the entries of the real installation.
                if (ProfileStore.TestOnly && Same(Path.GetDirectoryName(target), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Program.Name))) continue;
#endif
                if (string.Equals(Path.GetFileName(target), Setup.ExeName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(args.Trim(), "--open " + id, StringComparison.OrdinalIgnoreCase)) found.Add(file);
            }
            return found;
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static string ManagerFile { get { return Path.Combine(StartMenu, Program.Title + ".lnk"); } }

        public static void SaveManager()
        {
            // The Start menu always; the desktop only when the user already has an entry there.
            foreach (string file in new[] { ManagerFile, Path.Combine(Desktop, Program.Title + ".lnk") })
                if (file == ManagerFile || File.Exists(file))
                    ShellIdentity.SaveShortcut(file, Setup.CurrentExe, "", Path.GetDirectoryName(Setup.CurrentExe), Setup.CurrentExe, "Open, add and update your Claude profiles", Program.Identity);
        }

        public static void RemoveManager()
        {
            foreach (string folder in new[] { StartMenu, Desktop, Pinned })
                foreach (string file in Directory.Exists(folder) ? Directory.GetFiles(folder, Program.Title + "*.lnk") : new string[0])
                {
                    string target, args;
                    if (ShellIdentity.ReadShortcut(file, out target, out args) && Same(Path.GetFileName(target), Setup.ExeName)) File.Delete(file);
                }
        }
    }
}
