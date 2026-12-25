using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// Keeps a chat that is in several profiles the same in all of them. Its messages are in one shared file, but an open Claude
    /// does not look at that file again by itself. So when one profile has finished writing, this
    /// 1. ends the idle process of another profile that still remembers the old chat (Claude starts it again with everything in it),
    /// 2. shows the chat again in another profile's window that has it on screen, without bringing that window to the front,
    /// 3. keeps a copy of the messages, because deleting the chat in one profile deletes them for all.
    /// It runs in the helper, beside the taskbar work.
    /// </summary>
    internal sealed class ChatSync
    {
        private sealed class Place { public Profile Profile; public string Folder; public RunningClaude Open; public Chat Chat; public List<Chat> All; }
        private sealed class Text { public string File; public long Size = -1; public DateTime Last, Changed; }
        private sealed class Seen { public DateTime Until; public bool Own, OnScreen; }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size, Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);

        private const string AwayLink = "claude://code/new";

        private readonly ChatReader reader = new ChatReader();
        private readonly SharedCopies copies = new SharedCopies();
        private readonly Dictionary<string, Text> texts = new Dictionary<string, Text>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Held during one round, so that an update never stops the helper in the middle of one.</summary>
        public static readonly object Round = new object();

        public void Run(WaitHandle quit)
        {
            int wait = 3000;
            while (!quit.WaitOne(wait))
            {
                try { lock (Round) wait = Look(); }
                catch (Exception e) { Once("Sync: " + e.GetType().Name + ", " + e.Message); wait = 5000; } // the taskbar work in this process must go on
            }
        }

        /// <summary>One round. Returns how long to wait for the next one.</summary>
        private int Look()
        {
            ProfileStore store = ProfileStore.Load();
            List<RunningClaude> running = RunningClaude.All();
            var chats = new Dictionary<string, List<Place>>(StringComparer.OrdinalIgnoreCase);
            var folders = new List<string>();
            foreach (Profile p in store.Profiles)
            {
                RunningClaude open = running.FirstOrDefault(r => { Profile m = store.Match(r.Folder); return m != null && m.Id == p.Id; });
                string folder = ProfileStore.DataFolder(p, open);
                if (folder == null) continue;
                if (open == null) SubSessions.Place(store, p, false);
                folders.Add(folder);
                List<Chat> all = reader.Read(folder);
                if (all == null) continue;
                foreach (Chat c in all)
                {
                    List<Place> l;
                    if (!chats.TryGetValue(c.Session, out l)) chats[c.Session] = l = new List<Place>();
                    if (!l.Any(x => x.Profile.Id == p.Id)) l.Add(new Place { Profile = p, Folder = folder, Open = open, Chat = c, All = all });
                }
            }
            List<List<Place>> shared = chats.Values.Where(l => l.Count > 1).ToList();
            if (shared.Count == 0 && copies.IsEmpty) return 5000;

            List<CodeProcess> processes = shared.Count == 0 ? new List<CodeProcess>() : CodeProcess.All();
            bool working = false;
            foreach (List<Place> chat in shared)
            {
                string session = chat[0].Chat.Session;
                bool busy = processes.Any(p => !p.Idle && Same(p.Session, session));
                working |= busy;
                Text t = Follow(session);
                if (t != null) Sync(chat, t, busy, processes.Where(p => Same(p.Session, session)).ToList());
            }
            copies.Look(shared.Select(l => l[0].Chat.Session).ToList(), s => processes.Any(p => !p.Idle && Same(p.Session, s)), () => folders.SelectMany(f => reader.Everywhere(f)));
            return working ? 800 : 2000;
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Where the messages are and when the last one was written. Null while the file is missing.</summary>
        private Text Follow(string session)
        {
            Text t;
            if (!texts.TryGetValue(session, out t) || !File.Exists(t.File))
            {
                string file = Transcript.Find(session);
                if (file == null) { texts.Remove(session); return null; }
                texts[session] = t = new Text { File = file };
            }
            long size = new FileInfo(t.File).Length;
            if (size != t.Size)
            {
                DateTime last = Transcript.LastMessage(t.File);
                if (last > t.Last) t.Last = last;
                t.Changed = t.Size < 0 ? DateTime.MinValue : DateTime.UtcNow;
                t.Size = size;
            }
            return t;
        }

        private void Sync(List<Place> chat, Text text, bool busy, List<CodeProcess> processes)
        {
            foreach (Place x in chat)
            {
                string key = x.Profile.Id + "|" + x.Chat.Session;
                if (x.Open == null) { seen.Remove(key); continue; }
                Seen s;
                if (!seen.TryGetValue(key, out s)) seen[key] = s = new Seen();

                CodeProcess process = processes.FirstOrDefault(p => p.DataFolder != null && Same(p.DataFolder, x.Folder));
                bool own = process != null && (!process.Idle || (text.Last > process.Started && text.Last <= process.KnowsUntil.AddSeconds(2)));
                bool onScreen = IsOnScreen(x.Open, x.Chat, x.All);
                // What this profile writes itself it also shows, and a chat that was just opened there was read from the file.
                if (own || s.Own || (onScreen && !s.OnScreen)) s.Until = text.Last;
                s.Own = own;
                s.OnScreen = onScreen;
                if (busy || (DateTime.UtcNow - text.Changed).TotalSeconds < 1.2) continue;

                if (process != null && text.Last > process.KnowsUntil.AddSeconds(2) && process.CanEnd)
                {
                    // It must not go on from the old state: its next message would split the chat in two.
                    if (process.HasWork()) Once("Sync: " + x.Profile.Id + " keeps an older state, because something still runs there in the background");
                    else Log.Write("Sync: ended the idle process of " + x.Profile.Id + " (" + process.Pid + "), it had an older state: " + process.End());
                }
                if (!onScreen || text.Last <= s.Until) continue;
                if (InFront(x.Open) && SinceInput() < 3000) continue; // somebody is using this window right now
                s.Until = text.Last;
                Log.Write("Sync: new messages shown in " + x.Profile.Id + ": " + ShowAgain(x));
            }
        }

        private string lastNote;
        private void Once(string note) { if (lastNote != note) Log.Write(lastNote = note); }

        // ---- the window ------------------------------------------------------

        /// <summary>Claude names its window after the chat that it shows.</summary>
        internal static bool IsOnScreen(RunningClaude open, Chat chat, List<Chat> all)
        {
            if (chat.Archived) return false;
            string name = Plain(chat.Title);
            foreach (string title in open.Titles())
            {
                int cut = title.LastIndexOf(" \u2014 ", StringComparison.Ordinal);
                if (cut < 1) continue;
                string shown = Plain(title.Substring(0, cut));
                if (shown != name && !(shown.Length > 70 && name.StartsWith(shown.TrimEnd('\u2026'), StringComparison.Ordinal))) continue;
                // Two chats can have the same name. Then it is the one that was looked at last.
                return !all.Any(c => c != chat && !c.Archived && Plain(c.Title) == name && c.Focused > chat.Focused);
            }
            return false;
        }

        private static string Plain(string title) { return string.Join(" ", title.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)); }

        private static bool InFront(RunningClaude r)
        {
            uint pid;
            Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
            return pid == r.Pid;
        }

        private static uint SinceInput()
        {
            var info = new LastInput { Size = 8 };
            return GetLastInputInfo(ref info) ? (uint)Environment.TickCount - info.Time : 0;
        }

        /// <summary>Claude reads a chat again when it is opened. So the window goes to its empty start page for a moment and comes back.</summary>
        private static bool ShowAgain(Place x)
        {
            ClaudeInstall claude = ClaudeInstall.Find();
            if (claude == null) return false;
            if (!Give(claude, x, AwayLink, () => !IsOnScreen(x.Open, x.Chat, x.All))) return false;
            Thread.Sleep(150);
            return Give(claude, x, ChatImport.LinkTo(x.Chat.Session), () => IsOnScreen(x.Open, x.Chat, x.All));
        }

        private static bool Give(ClaudeInstall claude, Place x, string link, Func<bool> done)
        {
            if (x.Open.GiveQuietly(link) && Wait(4000, done)) return true;
            claude.Start(x.Profile.Folder, link, true); // the long way: a second start that hands its link over
            return Wait(12000, done);
        }

        internal static bool Wait(int ms, Func<bool> done)
        {
            int start = Environment.TickCount;
            while (Environment.TickCount - start < ms)
            {
                if (done()) return true;
                Thread.Sleep(50);
            }
            return false;
        }
    }
}
