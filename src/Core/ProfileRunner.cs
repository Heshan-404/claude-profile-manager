using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ClaudeProfileManager.Core
{
    /// <summary>Opens, shows, closes and restarts profiles. These calls wait, so run them away from the window's thread.</summary>
    internal static class ProfileRunner
    {
        /// <summary>Opens a profile, or brings it to the front when it is open. Returns null when it worked, else what went wrong.</summary>
        public static string Open(ClaudeInstall claude, ProfileStore store, Profile profile, string link)
        {
            try
            {
                bool wasOpen = RunningClaude.Of(store, profile) != null;
                if (!profile.IsMain)
                {
                    Directory.CreateDirectory(profile.Folder);
                    Watcher.Ensure();
                }
                if (!wasOpen) SubSessions.Place(store, profile, true);
                Process started = claude.Start(profile.Folder, link);
                if (wasOpen) return null;

                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < 45)
                {
                    RunningClaude r = RunningClaude.Of(store, profile);
                    if (r != null && RunningClaude.Windows(r.Pid, true).Count > 0)
                    {
                        Log.Write("Opened " + profile.Id + " in " + clock.ElapsedMilliseconds + " ms, Claude " + r.Version);
                        return null;
                    }
                    if (r == null && started != null && started.HasExited && clock.ElapsedMilliseconds > 3000)
                    {
                        Log.Write("Claude ended by itself for " + profile.Id + ", code 0x" + started.ExitCode.ToString("X8"));
                        return "Claude closed again right after starting. Try once more; if it stays like this, restart the PC.";
                    }
                    Thread.Sleep(120);
                }
                return RunningClaude.Of(store, profile) != null ? null : "Claude did not open within 45 seconds. Try again.";
            }
            catch (Win32Exception e) { Log.Write("Open " + profile.Id + ": " + e); return "Windows could not start Claude: " + e.Message; }
            catch (COMException e) { Log.Write("Open " + profile.Id + ": " + e); return "Windows could not start Claude: " + e.Message; }
            catch (IOException e) { Log.Write("Open " + profile.Id + ": " + e); return "The profile's folder cannot be used: " + e.Message; }
            catch (UnauthorizedAccessException e) { Log.Write("Open " + profile.Id + ": " + e); return "The profile's folder cannot be used: " + e.Message; }
        }

        /// <summary>Returns null when the profile is closed, else what went wrong.</summary>
        public static string Close(ProfileStore store, Profile profile)
        {
            RunningClaude r = RunningClaude.Of(store, profile);
            if (r == null || RunningClaude.Close(r.Pid, 15000)) return null;
            return "Still open. Claude may be asking something in its window.";
        }

        /// <summary>Closes one profile and opens it again. In between, its imported sub-sessions go under their main chat. Returns null when it worked, else what went wrong.</summary>
        public static string Restart(ClaudeInstall claude, ProfileStore store, Profile profile)
        {
            string waiting = WaitingUpdate(claude);
            Log.Write("Restart " + profile.Id);
            string problem = Close(store, profile);
            if (problem != null) return problem;
            if (waiting != null && RunningClaude.All().Count == 0) LetWindowsUpdate(claude.Version); // it was the last one open
            return Open(ClaudeInstall.Find() ?? claude, store, profile, null);
        }

        private static void LetWindowsUpdate(string old)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 30)
            {
                ClaudeInstall c = ClaudeInstall.Find();
                if (c != null && c.Version != old) break;
                Thread.Sleep(400);
            }
        }

        // ---- updates --------------------------------------------------------

        /// <summary>
        /// A Claude version that Windows has downloaded but not switched to yet, or null.
        /// Windows switches only when no Claude window is open any more, in any profile.
        /// </summary>
        public static string WaitingUpdate(ClaudeInstall claude)
        {
            if (claude == null || claude.AppUserModelId == null) return null;
            string family = claude.AppUserModelId.Split('!')[0];
            int cut = family.LastIndexOf('_');
            string name = family.Substring(0, cut), publisher = family.Substring(cut + 1);
            Version now, best = null;
            if (!Version.TryParse(claude.Version, out now)) return null;
            try
            {
                using (RegistryKey hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (RegistryKey key = hive.OpenSubKey(@"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages"))
                {
                    if (key == null) return null;
                    foreach (string package in key.GetSubKeyNames())
                    {
                        string[] p = package.Split('_'); // name _ version _ processor _ resource _ publisher
                        Version v;
                        if (p.Length != 5 || p[3].Length > 0 || !string.Equals(p[0], name, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(p[4], publisher, StringComparison.OrdinalIgnoreCase) || !Version.TryParse(p[1], out v)) continue;
                        if (Trim(v) > Trim(now) && (best == null || v > best)) best = v;
                    }
                }
            }
            catch (System.Security.SecurityException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
            return best == null ? null : Trim(best).ToString();
        }

        private static Version Trim(Version v)
        {
            return v.Revision > 0 ? v : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }

        /// <summary>Closes every open profile, lets Windows finish a waiting update, and opens the same profiles again.</summary>
        public static string RestartAll(ProfileStore store, List<Profile> open, Action<string> say, out bool ok)
        {
            ok = false;
            ClaudeInstall before = ClaudeInstall.Find();
            string old = before.Version, waiting = WaitingUpdate(before);
            Log.Write("Restart all: " + open.Count + " open, on " + old + ", waiting " + (waiting ?? "none"));

            say("Closing " + Count(open.Count) + "…");
            string[] errors = Task.WhenAll(open.Select(p => Task.Run(() => Close(store, p))).ToArray()).Result;
            List<Profile> stuck = open.Where((p, i) => errors[i] != null).ToList();

            if (stuck.Count == 0 && waiting != null)
            {
                say("Letting Windows finish the update…");
                LetWindowsUpdate(old);
            }

            say("Opening " + Count(open.Count) + " again…");
            ClaudeInstall now = ClaudeInstall.Find() ?? before;
            var failed = new List<string>();
            foreach (Profile p in open.Except(stuck).OrderBy(p => p.IsMain ? 0 : 1))
                if (Open(now, store, p, null) != null) failed.Add(p.Name);

            now = ClaudeInstall.Find() ?? now;
            Log.Write("Restart all: now on " + now.Version + ", stuck " + stuck.Count + ", failed " + failed.Count);
            if (failed.Count > 0) return string.Join(", ", failed) + " did not open again. Open it from the list.";
            if (stuck.Count > 0) return string.Join(", ", stuck.Select(p => p.Name)) + " did not close, so the update could not finish. Close it in its own window and try again.";
            ok = true;
            if (now.Version != old) return "Updated. Every profile now runs Claude " + now.Version + ".";
            if (waiting != null) { ok = false; return "Restarted, but Windows is still holding back Claude " + waiting + ". Try again in a few minutes."; }
            return "Restarted. No update was waiting; Claude " + old + " is the newest on this PC.";
        }

        public static string Count(int n) { return n == 1 ? "1 profile" : n + " profiles"; }
    }
}
