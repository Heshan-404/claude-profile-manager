using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// One Code chat as one profile lists it. The list entry belongs to the profile, but the messages are in a file that
    /// all profiles on this PC share. Two profiles whose entries name the same session have the same chat.
    /// </summary>
    internal sealed class Chat
    {
        public string Session, Title, Folder;
        /// <summary>The name of the entry in this profile's list, and the name of the entry that it stands under there.</summary>
        public string Id, Parent;
        public string[] Earlier;
        public DateTime Used, Focused;
        public bool Archived;
        /// <summary>Claude has set itself a timer in this chat. It lives as long as the chat's process.</summary>
        public bool HasTimer;
    }

    /// <summary>Reads which Code chats a profile has. It only reads; Claude is the only one that changes its list.</summary>
    internal sealed class ChatReader
    {
        private sealed class Known { public DateTime Time; public long Size; public Chat Chat; }

        private static readonly Regex Id = new Regex("^[0-9A-Za-z-]{8,64}$");
        private static readonly Regex IdInList = new Regex("\"([0-9A-Za-z_-]{8,64})\"");

        private readonly Dictionary<string, Known> known = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
        private byte[] buffer = new byte[1 << 20];

        /// <summary>The chats of the account that is signed in. Null when nobody has signed in to this profile yet.</summary>
        public List<Chat> Read(string dataFolder)
        {
            string account, org;
            if (!SignedIn(dataFolder, out account, out org)) return null;
            string folder = Path.Combine(dataFolder, "claude-code-sessions", account, org);
            return Entries(folder);
        }

        /// <summary>Every session that this profile lists under any account, also under one that is not signed in now.</summary>
        public IEnumerable<string> Everywhere(string dataFolder)
        {
            string root = Path.Combine(dataFolder, "claude-code-sessions");
            if (!Directory.Exists(root)) return new string[0];
            return Directory.GetDirectories(root).SelectMany(a => Directory.GetDirectories(a)).SelectMany(o => Entries(o)).Select(c => c.Session).ToList();
        }

        /// <summary>Only the two ids are taken from this file. It also holds sign-in keys, and those stay unread.</summary>
        private bool SignedIn(string dataFolder, out string account, out string org)
        {
            account = org = null;
            int n = ReadFile(Path.Combine(dataFolder, "config.json"));
            if (n < 0) return false;
            Dictionary<string, string> f = Json.Fields(buffer, 0, n, "lastKnownAccountUuid", "lastActiveOrgUuid");
            account = Json.Text(f, "lastKnownAccountUuid");
            org = Json.Text(f, "lastActiveOrgUuid");
            return account != null && org != null && Id.IsMatch(account) && Id.IsMatch(org);
        }

        /// <summary>The chats in one list folder.</summary>
        public List<Chat> Entries(string folder)
        {
            var list = new List<Chat>();
            var dir = new DirectoryInfo(folder);
            if (!dir.Exists) return list;
            foreach (FileInfo file in dir.GetFiles("local_*.json"))
            {
                if (!file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue; // Windows also finds "local_x.json.tmp"
                Known k;
                bool have = known.TryGetValue(file.FullName, out k);
                // A file that is being written right now is read a moment later.
                bool fresh = have && ((k.Time == file.LastWriteTimeUtc && k.Size == file.Length) || (DateTime.UtcNow - file.LastWriteTimeUtc).TotalSeconds < 1.5);
                if (!fresh)
                {
                    Chat c = ReadChat(file.FullName);
                    if (c != null) known[file.FullName] = k = new Known { Time = file.LastWriteTimeUtc, Size = file.Length, Chat = c };
                }
                if (k != null) list.Add(k.Chat);
            }
            return list;
        }

        private Chat ReadChat(string file)
        {
            int n = ReadFile(file);
            if (n < 0) return null;
            Dictionary<string, string> f = Json.Fields(buffer, 0, n, "sessionId", "cliSessionId", "title", "cwd", "originCwd", "lastActivityAt", "lastFocusedAt", "createdAt", "isArchived", "priorCliSessionIds",
                "spawnedFrom", "forkedFromSessionId", "displayParentSessionId", "lineageDetached", "cronJobsMade");
            string session = Json.Text(f, "cliSessionId"), earlier, timers;
            if (session == null || !Id.IsMatch(session)) return null; // a chat without a single message
            if (!f.TryGetValue("priorCliSessionIds", out earlier)) earlier = "";
            DateTime used = Json.Time(f, "lastActivityAt");
            string title = (Json.Text(f, "title") ?? "").Trim();
            return new Chat
            {
                Session = session,
                Id = Json.Text(f, "sessionId"),
                Parent = ParentOf(f),
                Title = title.Length == 0 ? "Untitled" : title,
                Folder = Json.Text(f, "originCwd") ?? Json.Text(f, "cwd") ?? "",
                Earlier = IdInList.Matches(earlier).Cast<Match>().Select(m => m.Groups[1].Value).ToArray(),
                Used = used == DateTime.MinValue ? Json.Time(f, "createdAt") : used,
                Focused = Json.Time(f, "lastFocusedAt"),
                Archived = Json.True(f, "isArchived"),
                HasTimer = f.TryGetValue("cronJobsMade", out timers) && timers.Contains("\"id\"")
            };
        }

        /// <summary>
        /// The chat above this one in Claude's sidebar, by the rule that Claude has: a chat that Claude started stands under the one
        /// that started it. Any other stands where somebody put it with "Nest under", or else under the one it was forked from.
        /// </summary>
        private static string ParentOf(Dictionary<string, string> f)
        {
            Dictionary<string, string> made = Json.Inside(f, "spawnedFrom", "sessionId", "sideSession", "userFork", "sharedCheckout", "deletedParent");
            string own = Json.Text(f, "sessionId"), maker = Json.Text(made, "sessionId"), fork = Json.Text(f, "forkedFromSessionId");
            bool side = Json.True(made, "sideSession"), apart = Json.True(f, "lineageDetached");
            if (maker == own) maker = null;
            if (fork == own) fork = null;
            if (side && !apart)
            {
                bool byClaude = !Json.True(made, "userFork") && (fork == null || fork == maker || fork == Json.Text(Json.Inside(made, "deletedParent", "sessionId"), "sessionId"));
                return byClaude ? maker : fork ?? maker;
            }
            string put = side && Json.True(made, "sharedCheckout") ? null : Json.Text(f, "displayParentSessionId");
            return put ?? (apart ? null : fork ?? maker);
        }

        /// <summary>Fills the buffer and returns the length, or -1 when the file cannot be read now.</summary>
        private int ReadFile(string file)
        {
            try
            {
                using (FileStream s = Files.Open(file))
                {
                    if (s.Length > 64 << 20) return -1;
                    if (buffer.Length < s.Length) buffer = new byte[s.Length + (1 << 16)];
                    int n = 0, got;
                    while (n < buffer.Length && (got = s.Read(buffer, n, buffer.Length - n)) > 0) n += got;
                    return n;
                }
            }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
        }
    }

    internal static class Files
    {
        /// <summary>Opens a file of Claude for reading. Claude can still write, replace and delete it meanwhile.</summary>
        public static FileStream Open(string file)
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        }
    }

    /// <summary>The messages of a Code chat: one file for all profiles on this PC. Claude adds lines at its end.</summary>
    internal static class Transcript
    {
        /// <summary>Claude Code's own folder. All profiles use the same one.</summary>
        public static string Home
        {
            get
            {
#if DEVTOOLS
                if (ProfileStore.TestOnly) return Path.Combine(ProfileStore.Root, "home", ".claude");
#endif
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            }
        }

        public static string Projects { get { return Path.Combine(Home, "projects"); } }

        /// <summary>The file with the messages of this chat, or null when they are not on this PC.</summary>
        public static string Find(string session)
        {
            if (!Directory.Exists(Projects)) return null;
            return Directory.GetDirectories(Projects).Select(d => Path.Combine(d, session + ".jsonl")).Where(File.Exists)
                .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault();
        }

        /// <summary>All chats whose messages are on this PC.</summary>
        public static HashSet<string> All()
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(Projects)) return all;
            foreach (string dir in Directory.GetDirectories(Projects))
                foreach (string f in Directory.GetFiles(dir, "*.jsonl")) all.Add(Path.GetFileNameWithoutExtension(f));
            return all;
        }

        /// <summary>When the newest message was written. Only the end of the file is read, because a chat can be hundreds of megabytes.</summary>
        public static DateTime LastMessage(string file)
        {
            using (FileStream s = Files.Open(file))
            {
                long length = s.Length;
                for (long size = 1 << 16; ; size *= 8)
                {
                    int n = (int)Math.Min(length, size);
                    var d = new byte[n];
                    s.Position = length - n;
                    int have = 0, got;
                    while (have < n && (got = s.Read(d, have, n - have)) > 0) have += got;
                    for (int to = have; to > 0; )
                    {
                        int from = Array.LastIndexOf(d, (byte)'\n', to - 1) + 1;
                        if (from == 0 && n < length) break; // the start of this line is further up
                        Dictionary<string, string> f = Json.Fields(d, from, to, "type", "timestamp", "isSidechain");
                        string type = Json.Text(f, "type");
                        if ((type == "user" || type == "assistant") && !Json.True(f, "isSidechain")) return Json.WrittenTime(f, "timestamp");
                        to = from - 1;
                    }
                    if (n == length || size >= 1 << 27) return DateTime.MinValue;
                }
            }
        }
    }
}
