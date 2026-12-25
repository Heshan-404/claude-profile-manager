using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeProfileManager.Core
{
    /// <summary>One chat of the profile to import from, and whether it can go to the other profile now.</summary>
    internal sealed class ImportChoice
    {
        public enum Kind { Free, Changed, Shared, Busy, Gone }
        public Chat Chat;
        public Kind State;
        /// <summary>The session of the chat that this one stands under. Null for a main chat.</summary>
        public string Parent;
    }

    /// <summary>Puts a Code chat of one profile into another one. Claude does it itself, through its own link for that.</summary>
    internal static class ChatImport
    {
        public static string LinkTo(string session) { return "claude://resume?session=" + session; }

        /// <summary>The chats of one profile, newest first, and each main chat right before its sub-sessions. Null when nobody is signed in there.</summary>
        public static List<ImportChoice> Choices(ChatReader reader, string fromFolder, string toFolder)
        {
            List<Chat> from = fromFolder == null ? null : reader.Read(fromFolder);
            if (from == null) return null;
            List<Chat> to = (toFolder == null ? null : reader.Read(toFolder)) ?? new List<Chat>();
            var there = new HashSet<string>(to.Where(c => !c.Archived).Select(c => c.Session), StringComparer.OrdinalIgnoreCase);
            var thereBefore = new HashSet<string>(to.SelectMany(c => c.Earlier), StringComparer.OrdinalIgnoreCase);
            HashSet<string> messages = Transcript.All();
            var busy = new HashSet<string>(CodeProcess.All().Where(p => !p.Idle).Select(p => p.Session), StringComparer.OrdinalIgnoreCase);
            var byId = new Dictionary<string, Chat>(StringComparer.OrdinalIgnoreCase);
            foreach (Chat c in from) if (c.Id != null) byId[c.Id] = c;

            return InFamilies(from.Where(c => !c.Archived).GroupBy(c => c.Session, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(c => c.Used).First())
                .OrderByDescending(c => c.Used).Select(c => new ImportChoice
                {
                    Chat = c,
                    Parent = Above(c, byId),
                    State = there.Contains(c.Session) ? ImportChoice.Kind.Shared
                        : !messages.Contains(c.Session) ? ImportChoice.Kind.Gone
                        : busy.Contains(c.Session) ? ImportChoice.Kind.Busy
                        : thereBefore.Contains(c.Session) || c.Earlier.Any(there.Contains) ? ImportChoice.Kind.Changed
                        : ImportChoice.Kind.Free
                }).ToList());
        }

        /// <summary>The session of the chat above. Like Claude's sidebar this looks past archived ones.</summary>
        private static string Above(Chat chat, Dictionary<string, Chat> byId)
        {
            Chat up = chat;
            for (int i = 0; i < 32; i++) // Claude goes no further either
            {
                if (up.Parent == null || !byId.TryGetValue(up.Parent, out up)) return null;
                if (!up.Archived) return string.Equals(up.Session, chat.Session, StringComparison.OrdinalIgnoreCase) ? null : up.Session;
            }
            return null;
        }

        private static List<ImportChoice> InFamilies(List<ImportChoice> all)
        {
            ILookup<string, ImportChoice> below = all.Where(c => c.Parent != null).ToLookup(c => c.Parent, StringComparer.OrdinalIgnoreCase);
            var list = new List<ImportChoice>();
            var seen = new HashSet<ImportChoice>();
            Action<ImportChoice> add = null;
            add = c =>
            {
                seen.Add(c);
                list.Add(c);
                foreach (ImportChoice s in below[c.Chat.Session]) if (!seen.Contains(s)) add(s);
            };
            foreach (ImportChoice c in all) if (c.Parent == null) add(c);
            foreach (ImportChoice c in all) if (!seen.Contains(c)) { c.Parent = null; add(c); } // two that stand under each other
            return list;
        }

        public static bool SignedIn(ChatReader reader, string folder) { return folder != null && reader.Read(folder) != null; }

        /// <summary>Imports one chat into an open profile and waits until it is in that profile's list. False when Claude did not take it.</summary>
        public static bool Import(ClaudeInstall claude, ProfileStore store, Profile to, Chat chat, int waitMs)
        {
            RunningClaude open = RunningClaude.Of(store, to);
            if (open == null) return false;
            var reader = new ChatReader();
            Func<bool> there = () => { List<Chat> l = reader.Read(open.Folder); return l != null && l.Any(c => !c.Archived && string.Equals(c.Session, chat.Session, StringComparison.OrdinalIgnoreCase)); };
            string link = LinkTo(chat.Session), file = Transcript.Find(chat.Session);
            if (file == null) return false;
            waitMs += (int)(new FileInfo(file).Length / 10000); // Claude reads all of it first; some chats have more than 100 MB
            bool ok = open.GiveQuietly(link) && ChatSync.Wait(waitMs, there);
            if (!ok)
            {
                claude.Start(to.Folder, link, true); // the long way: a second start that hands its link over
                ok = ChatSync.Wait(15000, there);
            }
            Log.Write("Import into " + to.Id + ": " + ok);
            return ok;
        }

        /// <summary>
        /// Claude starts a process for each chat that it shows, also for one that only just came in, and keeps it for half an hour.
        /// After an import of several chats this ends those that nobody has used, because each of them takes memory.
        /// </summary>
        public static void EndUnused(ProfileStore store, Profile to, List<string> sessions)
        {
            var left = new HashSet<string>(sessions, StringComparer.OrdinalIgnoreCase);
            var reader = new ChatReader();
            for (int i = 0; i < 20 && left.Count > 0; i++)
            {
                System.Threading.Thread.Sleep(3000);
                RunningClaude open = RunningClaude.Of(store, to);
                List<Chat> all = open == null ? null : reader.Read(open.Folder);
                if (all == null) return;
                foreach (CodeProcess p in CodeProcess.All().Where(p => left.Contains(p.Session) && string.Equals(p.DataFolder, open.Folder, StringComparison.OrdinalIgnoreCase)))
                {
                    if (p.Idle && !p.CanEnd) continue;
                    left.Remove(p.Session);
                    string file = Transcript.Find(p.Session);
                    Chat chat = all.FirstOrDefault(c => string.Equals(c.Session, p.Session, StringComparison.OrdinalIgnoreCase));
                    if (!p.Idle || file == null || chat == null || Transcript.LastMessage(file) > p.Started || ChatSync.IsOnScreen(open, chat, all)) continue; // in use
                    Log.Write("Import: ended an unused process in " + to.Id + " (" + p.Pid + "): " + p.End());
                }
            }
        }
    }
}
