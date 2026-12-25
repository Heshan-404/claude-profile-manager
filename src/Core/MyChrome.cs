using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ClaudeProfileManager.Core
{
    /// <summary>A browser that is built on Chromium, as Chrome is. All of them keep their files the same way.</summary>
    internal sealed class Browser
    {
        /// <summary>Also the word before "://" in its own addresses.</summary>
        public string Id;
        public string Name, Program;
        public readonly List<ChromeProfile> Profiles = new List<ChromeProfile>();
        public bool IsOpen;
        /// <summary>"Allow remote debugging" is ticked there.</summary>
        public bool LetsIn;
        /// <summary>The place where the user lets Claude in. The browser opens it only when somebody pastes or types it there.</summary>
        public string Address { get { return Id + "://inspect/#remote-debugging"; } }
        /// <summary>The place where the user adds the small extension.</summary>
        public string Extensions { get { return Id + "://extensions"; } }
    }

    /// <summary>One profile of such a browser.</summary>
    internal sealed class ChromeProfile
    {
        public Browser Browser;
        public string Folder, Name, Mail;
        /// <summary>The picture file of the account, or null.</summary>
        public string Picture;
        public System.Drawing.Color Colour;
        /// <summary>The user has added the small extension there, so Claude's tabs come into a group with a name. Looked up only for the picked ones.</summary>
        public bool Groups;
        /// <summary>How the list of Claude profiles names it.</summary>
        public string Key { get { return Browser.Id + "/" + Folder; } }
    }

    /// <summary>
    /// Lets Claude Code work in the user's own browser: Chrome or another one that is built like it. Google's connector does the
    /// work there. The small programs in the folder "Chrome" of this project join all chats to one connection, so the browser asks
    /// only once, and keep every chat to the browser profile that is picked for its Claude profile. Claude Code gets one entry
    /// and one helper that has only these tools, which all Claude profiles share.
    /// </summary>
    internal static class MyChrome
    {
        public const string NodePage = "https://nodejs.org/en/download";

        private const string Entry = "my-browser", Program = "my-browser.mjs";
        // Always this one version, checked against the published one. A newer one comes with a new version of this program.
        private const string Connector = "1.17.0", Sha512 = "ak40ip3Q5hp9U45Dta4nKM1rmG1PhKO66JoQvR1jCdfqK8m/HWPxEhXC9LZT4VVenAUkNjkfnYCjrisX53rHPg==";
        private const int PackageSize = 2449631;
        private static readonly Version NodeNeeded = new Version(22, 12);

        private static readonly string Folder = Path.Combine(ProfileStore.Root, "chrome");
        private static readonly string ConnectorFolder = Path.Combine(Folder, "connector-" + Connector);
        private static readonly string ToolList = Path.Combine(Folder, "tools.json");

        /// <summary>Only an extension can make a tab group, and only the user can add one, from this folder. Its id follows from the key in its manifest.</summary>
        public static readonly string ExtensionFolder = Path.Combine(Folder, "Claude tab group");
        private const string Extension = "omchkfjdfhmfoedcflpmfimfphpeemdh";

        // ---- what the browsers' own files say ------------------------------------------

        private static Dictionary<string, string> Known()
        {
            byte[] d = Programs()["browsers.json"]; // the small programs read the same list
            return Json.Fields(d, 0, d.Length);
        }

        /// <summary>The browsers that it works with, for a sentence: "Chrome, Brave or Edge".</summary>
        public static string Names()
        {
            List<string> all = Known().Values.Select(b => Json.Text(Json.Fields(b), "name")).ToList();
            return string.Join(", ", all.Take(all.Count - 1)) + " or " + all.Last();
        }

        /// <summary>The browsers on this PC that somebody has used already. "Picked" are the keys of the browser profiles that are in use.</summary>
        public static List<Browser> Look(ICollection<string> picked)
        {
            return Known().Select(b => Look(b.Key, Json.Fields(b.Value), picked)).Where(b => b != null).ToList();
        }

        private static Browser Look(string id, Dictionary<string, string> known, ICollection<string> picked)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder = Json.Text(known, "folder"), data = Path.Combine(local, folder, "User Data");
#if DEVTOOLS
            if (ProfileStore.TestOnly) data = Environment.GetEnvironmentVariable("CPM_" + id.ToUpperInvariant() + "_DATA"); // tests never look into the real ones
            if (string.IsNullOrEmpty(data)) return null;
#endif
            string program = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), local }
                .Select(p => Path.Combine(p, folder, "Application", Json.Text(known, "program"))).FirstOrDefault(File.Exists);
            byte[] d = Read(Path.Combine(data, "Local State"));
            if (program == null || d == null) return null;
            var b = new Browser { Id = id, Name = Json.Text(known, "name"), Program = program, IsOpen = File.Exists(Path.Combine(data, "lockfile")) }; // it is there as long as the browser runs
            Dictionary<string, string> all = Json.Fields(d, 0, d.Length, "profile", "devtools");
            foreach (KeyValuePair<string, string> p in Json.Inside(Json.Inside(all, "profile", "info_cache"), "info_cache"))
            {
                Dictionary<string, string> f = Json.Fields(p.Value, "name", "user_name", "is_ephemeral", "default_avatar_fill_color");
                if (f == null || Json.True(f, "is_ephemeral")) continue;
                string picture = Path.Combine(data, p.Key, "Google Profile Picture.png");
                long colour = Json.Number(f, "default_avatar_fill_color");
                b.Profiles.Add(new ChromeProfile
                {
                    Browser = b,
                    Folder = p.Key,
                    Name = Json.Text(f, "name") ?? p.Key,
                    Mail = Json.Text(f, "user_name") ?? "",
                    Picture = File.Exists(picture) ? picture : null,
                    Colour = colour == 0 ? System.Drawing.Color.SlateGray : System.Drawing.Color.FromArgb(unchecked((int)colour)),
                    Groups = picked.Contains(id + "/" + p.Key) && HasExtension(Path.Combine(data, p.Key))
                });
            }
            if (b.Profiles.Count == 0) return null;
            b.Profiles.Sort((x, y) => StringComparer.CurrentCultureIgnoreCase.Compare(x.Name, y.Name));
            b.LetsIn = b.IsOpen ? Answers(data) : Json.True(Json.Inside(Json.Inside(all, "devtools", "remote_debugging"), "remote_debugging"), "user-enabled");
            return b;
        }

        /// <summary>The browser notes its extensions in one of these files, a few seconds after a change.</summary>
        private static bool HasExtension(string profile)
        {
            foreach (string file in new[] { "Secure Preferences", "Preferences" })
            {
                byte[] d = Read(Path.Combine(profile, file));
                int at = d == null ? -1 : Encoding.GetEncoding(28591).GetString(d).IndexOf("\"" + Extension + "\":{", StringComparison.Ordinal); // one letter for every byte
                Dictionary<string, string> e = at < 0 ? null : Json.Fields(d, at + Extension.Length + 3, d.Length, "disable_reasons");
                string off;
                if (e != null) return !e.TryGetValue("disable_reasons", out off) || off == "[]" || off == "0"; // there, and switched on
            }
            return false;
        }

        /// <summary>While the box is ticked, the browser listens at a port that it writes down. Knocking there asks the user nothing.</summary>
        private static bool Answers(string data)
        {
            byte[] d = Read(Path.Combine(data, "DevToolsActivePort"));
            int port;
            if (d == null || !int.TryParse(Encoding.ASCII.GetString(d).Split('\n')[0].Trim(), out port) || port < 1 || port > 65535) return false;
            using (var c = new TcpClient())
            {
                try { return c.ConnectAsync("127.0.0.1", port).Wait(400); }
                catch (AggregateException) { return false; }
            }
        }

        private static byte[] Read(string file)
        {
            try
            {
                using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var m = new MemoryStream();
                    s.CopyTo(m);
                    return m.ToArray();
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // ---- what it needs -------------------------------------------------------------

        /// <summary>The program that runs the connector, or null when there is none on this PC that is new enough.</summary>
        public static string Node()
        {
            var places = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "nodejs")
            };
            places.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0 && p.IndexOfAny(Path.GetInvalidPathChars()) < 0));
#if DEVTOOLS
            string test = Environment.GetEnvironmentVariable("CPM_NODE");
            if (test != null) places = new List<string> { test };
#endif
            foreach (string file in places.Select(p => Path.Combine(p, "node.exe")))
            {
                Version v;
                if (File.Exists(file) && Version.TryParse((FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "").Split('-')[0], out v) && v >= NodeNeeded) return file;
            }
            return null;
        }

        /// <summary>Claude Code's own program, the newest one first. Every profile has a copy in its data folder.</summary>
        private static List<string> ClaudeCode(ProfileStore store)
        {
            var found = new List<KeyValuePair<Version, string>>();
            foreach (string data in store.Profiles.Select(p => ProfileStore.DataFolder(p, null)).Where(d => d != null))
            {
                string folder = Path.Combine(data, "claude-code");
                if (!Directory.Exists(folder)) continue;
                foreach (string dir in Directory.GetDirectories(folder))
                {
                    Version v;
                    if (!Version.TryParse(Path.GetFileName(dir), out v)) continue;
                    foreach (string exe in Directory.GetFiles(dir, "claude.exe", SearchOption.AllDirectories)) found.Add(new KeyValuePair<Version, string>(v, exe));
                }
            }
            List<string> list = found.OrderByDescending(f => f.Key).Select(f => f.Value).Take(3).ToList();
            string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
            if (File.Exists(own)) list.Add(own);
            return list;
        }

        // ---- switching it on and off -----------------------------------------------------

        /// <summary>
        /// Gets everything ready, as far as it is not. Says what went wrong, or null. Share tells how much is downloaded, up to 1;
        /// it is not called when nothing has to be downloaded.
        /// </summary>
        public static string SetUp(ProfileStore store, Action<double> share)
        {
            using (Alone())
            {
                string node = Node();
                if (node == null) return "This needs Node.js " + NodeNeeded + " or newer, a free program. Install it, then pick the profile again.";
                try
                {
                    if (!Directory.Exists(ConnectorFolder)) GetConnector(share);
                    bool changed = WritePrograms();
                    string said = null;
                    if ((changed || !File.Exists(ToolList)) && Run(node, "\"" + Path.Combine(Folder, Program) + "\" prepare", 90000, out said) != 0)
                    {
                        Log.Write("Chrome: the connector does not start: " + said);
                        File.Delete(ToolList);
                        return "Google's connector does not start on this PC. The file manager.log in the profiles folder says why.";
                    }
                    string problem = Enter(store, node);
                    if (problem == null) PutHelper();
                    return problem;
                }
                catch (Exception e)
                {
                    if (!Updates.Expected(e)) throw;
                    Log.Write("Chrome: " + e.Message);
                    return e is InvalidDataException ? e.Message + " Nothing was changed."
                        : e is System.Net.WebException ? "The connector could not be downloaded. Check your internet connection and try again."
                        : "Not switched on: " + e.Message;
                }
            }
        }

        /// <summary>After an update of this program the small programs may be newer, or need a newer connector.</summary>
        public static void KeepUp(ProfileStore store)
        {
            if (!store.Profiles.Any(p => p.Chrome != null)) return;
            string node = Node();
            if (node != null && Directory.Exists(ConnectorFolder) && File.Exists(ToolList) && !Programs().Any(p => IsNew(p.Key, p.Value)) && IsEntered(node) && HelperIsThere()) return;
            string problem = SetUp(store, null);
            Log.Write(problem == null ? "Chrome: brought up to date" : "Chrome: " + problem);
        }

        /// <summary>No Claude profile uses a browser any more, so Claude Code does not need the entry.</summary>
        public static void SwitchOff(ProfileStore store)
        {
            using (Alone())
            {
                string said = "Claude Code was not found";
                TakeHelper();
                if (!IsOurs(Entered())) return;
                foreach (string claude in ClaudeCode(store)) if (Run(claude, "mcp remove --scope user " + Entry, 60000, out said) == 0 && Entered() == null) return;
                Log.Write("Chrome: the entry stays in Claude Code, but it gives Claude nothing to use any more: " + said);
            }
        }

        /// <summary>For the removal of this program. The shared connection ends by itself when its files are gone.</summary>
        public static void Remove(ProfileStore store)
        {
            if (store.Profiles.Any(p => p.Chrome != null))
            {
                foreach (Profile p in store.Profiles) p.Chrome = null;
                store.Save();
            }
            SwitchOff(store);
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); }
            catch (IOException e) { Log.Write("Chrome: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Chrome: " + e.Message); }
        }

        // ---- the parts --------------------------------------------------------------------

        /// <summary>The window and the helper can both want to change something here. One waits for the other.</summary>
        private static IDisposable Alone()
        {
            var m = new Mutex(false, @"Local\ClaudeProfileManager.Chrome" + ProfileStore.Channel);
            try { m.WaitOne(); }
            catch (AbandonedMutexException) { } // the other one was ended in the middle; everything here can be done again
            return new Turn { Mutex = m };
        }

        private sealed class Turn : IDisposable
        {
            public Mutex Mutex;
            public void Dispose() { Mutex.ReleaseMutex(); Mutex.Dispose(); }
        }

        private static Dictionary<string, byte[]> Programs()
        {
            var all = new Dictionary<string, byte[]>();
            Assembly me = Assembly.GetExecutingAssembly();
            foreach (string name in me.GetManifestResourceNames().Where(n => n.StartsWith("chrome/")))
                using (Stream s = me.GetManifestResourceStream(name))
                {
                    var m = new MemoryStream();
                    s.CopyTo(m);
                    all[name.Substring(7)] = m.ToArray();
                }
            return all;
        }

        private static bool IsNew(string name, byte[] content)
        {
            byte[] there = Read(Path.Combine(Folder, name));
            return there == null || !there.SequenceEqual(content);
        }

        private static bool WritePrograms()
        {
            bool changed = false;
            foreach (KeyValuePair<string, byte[]> p in Programs())
            {
                if (!IsNew(p.Key, p.Value)) continue;
                string file = Path.Combine(Folder, p.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, p.Value);
                changed = true;
            }
            return changed;
        }

        private static void GetConnector(Action<double> share)
        {
            string url = "https://registry.npmjs.org/chrome-devtools-mcp/-/chrome-devtools-mcp-" + Connector + ".tgz";
#if DEVTOOLS
            url = Environment.GetEnvironmentVariable("CPM_CONNECTOR") ?? url;
#endif
            if (share != null) share(0);
            byte[] package = Updates.Download(url, PackageSize, share == null ? (Action<int>)null : n => share(Math.Min(1, (double)n / PackageSize)));
            if (package.Length < PackageSize) throw new System.Net.WebException("The download broke off after " + package.Length + " bytes.");
            using (var sha = SHA512.Create())
                if (Convert.ToBase64String(sha.ComputeHash(package)) != Sha512) throw new InvalidDataException("The downloaded connector is not the one that Google published.");
            string part = ConnectorFolder + ".part"; // half a folder never gets the real name
            if (Directory.Exists(part)) Directory.Delete(part, true);
            Unpack(new MemoryStream(package), part);
            Directory.Move(part, ConnectorFolder);
            Log.Write("Chrome: got Google's connector " + Connector);
        }

        /// <summary>A .tgz file: one header of 512 bytes before every file, and all files start at such a step.</summary>
        internal static void Unpack(Stream package, string to)
        {
            string root = Path.GetFullPath(to) + "\\";
            using (var s = new GZipStream(package, CompressionMode.Decompress))
            {
                var head = new byte[512];
                while (Fill(s, head, 512) && head[0] != 0)
                {
                    string name = Word(head, 0, 100), before = Word(head, 345, 155);
                    int size = Convert.ToInt32(Word(head, 124, 12).Trim(), 8);
                    var content = new byte[size];
                    if (!Fill(s, content, size) || !Fill(s, new byte[512], (512 - size % 512) % 512)) throw new InvalidDataException("The downloaded connector is not complete.");
                    if (head[156] != '0' && head[156] != 0) continue; // only files; folders come with them
                    if (before.Length > 0) name = before + "/" + name;
                    string file = Path.GetFullPath(Path.Combine(to, name.Substring(name.IndexOf('/') + 1).Replace('/', '\\')));
                    if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The downloaded connector wants to write outside its folder.");
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllBytes(file, content);
                }
            }
        }

        private static bool Fill(Stream s, byte[] to, int count)
        {
            int have = 0;
            for (int n; have < count && (n = s.Read(to, have, count - have)) > 0; ) have += n;
            return have == count;
        }

        private static string Word(byte[] d, int from, int max)
        {
            int n = 0;
            while (n < max && d[from + n] != 0) n++;
            return Encoding.UTF8.GetString(d, from, n);
        }

        // ---- the entry in Claude Code -------------------------------------------------------

        /// <summary>The entry as Claude Code has it now, or null.</summary>
        private static Dictionary<string, string> Entered()
        {
            byte[] d = Read(Path.Combine(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"));
            Dictionary<string, string> servers = d == null ? null : Json.Inside(Json.Fields(d, 0, d.Length, "mcpServers"), "mcpServers", Entry);
            return servers == null || !servers.ContainsKey(Entry) ? null : Json.Inside(servers, Entry, "command", "args");
        }

        private static bool IsOurs(Dictionary<string, string> e)
        {
            string args;
            return e != null && e.TryGetValue("args", out args) && args.Contains(Path.Combine(Folder, Program).Replace("\\", "\\\\"));
        }

        private static bool IsEntered(string node)
        {
            Dictionary<string, string> e = Entered();
            return IsOurs(e) && Json.Text(e, "command") == node;
        }

        /// <summary>Claude Code writes its own settings file all the time, so it adds the entry itself.</summary>
        private static string Enter(ProfileStore store, string node)
        {
#if DEVTOOLS
            if (ProfileStore.TestOnly && Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") == null) throw new InvalidOperationException("A test needs its own settings folder for Claude Code.");
#endif
            if (IsEntered(node)) return null;
            string said = null;
            List<string> programs = ClaudeCode(store);
            foreach (string claude in programs)
            {
                if (Entered() != null) Run(claude, "mcp remove --scope user " + Entry, 60000, out said); // one that points somewhere else
                if (Run(claude, "mcp add --scope user " + Entry + " -- \"" + node + "\" \"" + Path.Combine(Folder, Program) + "\"", 60000, out said) == 0 && IsEntered(node)) return null;
            }
            Log.Write("Chrome: no entry in Claude Code: " + (said ?? "it is not there"));
            return programs.Count == 0 ? "Claude Code is not on this PC yet. Open the Code tab in Claude once, then pick the profile again." : "Claude Code did not take the entry. The file manager.log in the profiles folder says why.";
        }

        // ---- the helper in Claude Code ---------------------------------------------------------

        /// <summary>
        /// With every step in the browser Claude reads its whole chat again. This helper starts empty and has only the browser's tools, so a longer
        /// job costs much less there. It is one file, and Claude hands such a job over by itself. Chats that were open before do not know it yet.
        /// </summary>
        private static string HelperFile
        {
            get
            {
                string home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
                return Path.Combine(home, "agents", Entry + ".md");
            }
        }

        /// <summary>A file of this name without our line in it is the user's own.</summary>
        private static bool IsOurs(byte[] helper) { return Encoding.UTF8.GetString(helper).Contains("\n# Made by Claude Profile Manager"); }

        private static byte[] Helper()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("claude/" + Entry + ".md"))
            {
                var m = new MemoryStream();
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        private static bool HelperIsThere()
        {
            byte[] there = Read(HelperFile);
            return there != null && (!IsOurs(there) || there.SequenceEqual(Helper()));
        }

        /// <summary>Everything works without it too, so a problem here is only written down.</summary>
        private static void PutHelper()
        {
            if (HelperIsThere()) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HelperFile));
                File.WriteAllBytes(HelperFile, Helper());
            }
            catch (IOException e) { Log.Write("Chrome: no helper in Claude Code: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Chrome: no helper in Claude Code: " + e.Message); }
        }

        private static void TakeHelper()
        {
            byte[] there = Read(HelperFile);
            if (there == null || !IsOurs(there)) return;
            try { File.Delete(HelperFile); }
            catch (IOException e) { Log.Write("Chrome: the helper stays in Claude Code: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Chrome: the helper stays in Claude Code: " + e.Message); }
        }

        private static int Run(string program, string arguments, int ms, out string said)
        {
            var info = new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            };
            // Started from a Claude chat, this program carries that chat's variables. Claude Code would think it runs inside it.
            foreach (string name in info.EnvironmentVariables.Keys.Cast<string>().ToList())
                if (new[] { "CLAUDECODE", "CLAUDE_CODE", "CLAUDE_AGENT", "ANTHROPIC_", "MCP_" }.Any(x => name.StartsWith(x, StringComparison.OrdinalIgnoreCase))) info.EnvironmentVariables.Remove(name);
            var text = new StringBuilder();
            var silent = new CountdownEvent(2); // both of its outputs have ended
            DataReceivedEventHandler hear = (s, e) =>
            {
                if (e.Data == null) silent.Signal();
                else lock (text) if (text.Length < 2000) text.AppendLine(e.Data);
            };
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += hear;
                p.ErrorDataReceived += hear;
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                bool ended = p.WaitForExit(ms);
                if (ended) silent.Wait(2000); // for the last lines; something that it started may keep an output open much longer
                else
                {
                    try { p.Kill(); }
                    catch (InvalidOperationException) { } // it just ended by itself
                    catch (System.ComponentModel.Win32Exception) { }
                }
                lock (text) said = (ended ? "code " + p.ExitCode : "no answer after " + ms / 1000 + " s") + ", " + text.ToString().Trim();
                return ended ? p.ExitCode : -1;
            }
        }
    }
}
