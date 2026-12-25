using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ClaudeProfileManager.Core
{
    internal enum LinkKind { Other, SignIn, Connect }

    /// <summary>
    /// Links such as claude://login/... that a browser hands over after a sign-in. Windows gives them to the main profile;
    /// when the user chooses this program for them, it can ask which profile a link is for.
    /// </summary>
    internal static class Links
    {
        private static readonly string ProgId = "ClaudeProfileManager.Link" + Program.Test.Trim();
        private const string Classes = @"Software\Classes\";
        public static readonly string Own = @"Software\ClaudeProfileManager" + Program.Test;

        // This program's own links. The buttons of its message about a new version open them.
        private static readonly string Scheme = "claude-profile-manager" + Program.Test.ToLowerInvariant().Replace(' ', '-');

        public static string To(string wish) { return Scheme + ":" + wish; }

        /// <summary>What one of this program's own links asks for. Null for every other link.</summary>
        public static string WishIn(string link)
        {
            return new[] { "show", "update", "always" }.FirstOrDefault(w => string.Equals(link, To(w), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Only plain claude:// links are passed on. Anything that could add its own command is refused.</summary>
        public static bool IsSafe(string link)
        {
            if (link == null || link.Length > 16000 || !link.StartsWith("claude://", StringComparison.OrdinalIgnoreCase)) return false;
            if (link.Any(c => c <= ' ' || c == '"' || c == '\\' || c == '<' || c == '>' || c == '^' || c == '`' || c == '|' || c == 127)) return false;
            Uri uri;
            return Uri.TryCreate(link, UriKind.Absolute, out uri);
        }

        public static LinkKind KindOf(string link)
        {
            string start = link.Split('?', '#')[0].ToLowerInvariant();
            if (start.StartsWith("claude://login") || start.Contains("magic-link") || start.Contains("sso-callback") || start.Contains("google-auth")) return LinkKind.SignIn;
            if (start.Contains("auth-callback") || start.Contains("/connect") || start.Contains("callback")) return LinkKind.Connect;
            return LinkKind.Other;
        }

        /// <summary>Makes this program selectable for claude:// links in Windows Settings. The choice stays with the user.</summary>
        public static void Register()
        {
            string exe = Setup.CurrentExe;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Classes + ProgId))
            {
                k.SetValue("", "Claude link");
                k.SetValue("URL Protocol", "");
                using (RegistryKey i = k.CreateSubKey("DefaultIcon")) i.SetValue("", exe + ",0");
                using (RegistryKey c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\" --link \"%1\"");
                using (RegistryKey a = k.CreateSubKey("Application"))
                {
                    a.SetValue("ApplicationName", Program.Title);
                    a.SetValue("ApplicationIcon", exe + ",0");
                    a.SetValue("AppUserModelID", Program.Identity);
                }
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Classes + Scheme))
            {
                k.SetValue("", "URL:" + Program.Title);
                k.SetValue("URL Protocol", "");
                using (RegistryKey c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\" --link \"%1\"");
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Own + @"\Capabilities"))
            {
                k.SetValue("ApplicationName", Program.Title);
                k.SetValue("ApplicationDescription", "Asks which Claude profile a link is for");
                k.SetValue("ApplicationIcon", exe + ",0");
                using (RegistryKey u = k.CreateSubKey("URLAssociations")) u.SetValue("claude", ProgId);
            }
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications")) k.SetValue(Program.Title, Own + @"\Capabilities");
            ShellIdentity.RefreshIcons();
        }

        public static void Unregister()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) if (k != null) k.DeleteValue(Program.Title, false);
            Registry.CurrentUser.DeleteSubKeyTree(Own, false);
            foreach (string name in new[] { ProgId, Scheme }) Registry.CurrentUser.DeleteSubKeyTree(Classes + name, false);
            ShellIdentity.RefreshIcons();
        }

        private const uint ProgramFile = 2, Entry = 20;

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int AssocQueryString(uint flags, uint str, string assoc, string extra, StringBuilder text, ref uint size);

        private static string Ask(uint what)
        {
            var sb = new StringBuilder(2048);
            uint size = (uint)sb.Capacity;
            return AssocQueryString(0x1000, what, "claude", null, sb, ref size) == 0 ? sb.ToString() : "";
        }

        /// <summary>Does Windows send claude:// links to this program?</summary>
        public static bool ComeHere
        {
            get
            {
                if (Ask(Entry) == ProgId) return true;
                return Program.Test.Length == 0 && Ask(ProgramFile).EndsWith("\\" + Setup.ExeName, StringComparison.OrdinalIgnoreCase); // in a test this would be the real one
            }
        }

        /// <summary>After an app for these links is added, Windows asks the user at the next link which app to use.</summary>
        public static bool WindowsAsks { get { return string.Equals(Ask(Entry), "Undecided", StringComparison.OrdinalIgnoreCase); } }

        /// <summary>A link that only makes Windows ask. It carries nothing and is not passed on to Claude.</summary>
        public const string SetupLink = "claude://claude-profile-manager/setup";

        public static string SettingsPage { get { return "ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(Program.Title); } }
    }
}
