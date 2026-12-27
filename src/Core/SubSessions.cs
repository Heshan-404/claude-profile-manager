using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// Puts imported sub-sessions under their main chat again. Claude's link for the import cannot say where a chat belongs. So this
    /// adds it to the chat's entry: one field, the same one that "Nest under" in Claude's sidebar writes, and Claude uses it for nothing else.
    /// An open Claude keeps its entries in memory and would write over it. That is why it waits until the profile is closed.
    /// </summary>
    internal static class SubSessions
    {
        private const string Field = "displayParentSessionId";
        private const int Largest = 10 << 20; // Claude passes over an entry that is larger

        private static readonly string Folder = Path.Combine(ProfileStore.Root, "sub-sessions");
        private static readonly string Waiting = Path.Combine(Folder, "waiting.txt");
        private static readonly Regex Session = new Regex("^[0-9A-Za-z-]{8,64}$"), Entry = new Regex("^local_[0-9A-Za-z-]{8,64}$");
        private static readonly Dictionary<string, string> looked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string from, string to, int flags);

        /// <summary>Remembers a chat that was just imported, and the chats above it, the nearest one first.</summary>
        public static void Note(Profile to, string session, IEnumerable<string> above)
        {
            try
            {
                using (IDisposable turn = Alone())
                {
                    List<string[]> all = Read();
                    all.RemoveAll(w => Same(w[0], to.Id) && Same(w[1], session));
                    all.Add(new[] { to.Id, session }.Concat(above).ToArray());
                    Write(all);
                }
            }
            catch (IOException e) { Log.Write("Sub-sessions: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Sub-sessions: " + e.Message); }
        }

        /// <summary>Something waits, in whichever profile.</summary>
        public static bool Any { get { return File.Exists(Waiting); } }

        /// <summary>How many imported sub-sessions only wait for the next start of this profile, because they and their main chat are in its list.</summary>
        public static int Ready(Profile p, List<Chat> chats)
        {
            if (chats == null || !Any) return 0;
            try
            {
                var there = new HashSet<string>(chats.Where(c => !c.Archived).Select(c => c.Session), StringComparer.OrdinalIgnoreCase);
                var before = new HashSet<string>(chats.Where(c => !c.Archived).SelectMany(c => c.Earlier), StringComparer.OrdinalIgnoreCase);
                return Read().Count(w => Same(w[0], p.Id) && there.Contains(w[1]) && w.Skip(2).Any(s => there.Contains(s) || before.Contains(s)));
            }
            catch (IOException) { return 0; } // the next look tells
            catch (UnauthorizedAccessException) { return 0; }
        }

        /// <summary>Does what waits for this profile, when it is closed. A chat for which anything is not as expected stays as it is.</summary>
        public static void Place(ProfileStore store, Profile p, bool starting)
        {
            try
            {
                if (!Any) return;
                using (IDisposable turn = Alone())
                {
                    List<string[]> all = Read(), mine = all.Where(w => Same(w[0], p.Id)).ToList();
                    string data = mine.Count == 0 ? null : ProfileStore.DataFolder(p, null), root = data == null ? null : Path.Combine(data, "claude-code-sessions");
                    if (root == null || RunningClaude.Of(store, p) != null) return;
                    List<string> lists = !Directory.Exists(root) ? new List<string>() : Directory.GetDirectories(root).SelectMany(a => Directory.GetDirectories(a)).ToList();

                    // The helper looks often. While nothing has changed, the answer stays the same.
                    string stamp = string.Join(" ", lists.Concat(new[] { Waiting }).Select(f => File.GetLastWriteTimeUtc(f).Ticks)), last;
                    if (!starting && looked.TryGetValue(p.Id, out last) && last == stamp) return;
                    looked[p.Id] = stamp;

                    var reader = new ChatReader();
                    foreach (string[] w in mine)
                    {
                        string end = null;
                        try { end = PlaceOne(reader, lists, w, () => RunningClaude.Of(store, p) == null); }
                        catch (IOException e) { Log.Write("Sub-sessions: " + e.Message); looked.Remove(p.Id); }
                        if (end == null) continue;
                        all.Remove(w);
                        Log.Write("Sub-sessions: one in " + p.Id + ": " + end);
                    }
                    if (mine.Any(w => !all.Contains(w))) Write(all);
                }
            }
            catch (Exception e) { Log.Write("Sub-sessions: " + e.GetType().Name + ", " + e.Message); } // a profile must open and the helper must go on, whatever is wrong here
        }

        /// <summary>A profile is removed, or with null the whole program: what waits and what was kept goes too.</summary>
        public static void Forget(Profile p)
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                using (IDisposable turn = Alone())
                {
                    if (p == null) { Directory.Delete(Folder, true); return; }
                    List<string[]> all = Read();
                    if (all.RemoveAll(w => Same(w[0], p.Id)) > 0) Write(all);
                    string kept = Path.Combine(Folder, p.Id);
                    if (!Directory.Exists(kept)) return;
                    foreach (string f in Directory.GetFiles(kept, "local_*.json")) File.Delete(f);
                    Directory.Delete(kept);
                }
            }
            catch (IOException e) { Log.Write("Sub-sessions: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Sub-sessions: " + e.Message); }
        }

        /// <summary>What became of this chat. Null when it has to wait longer.</summary>
        private static string PlaceOne(ChatReader reader, List<string> lists, string[] wish, Func<bool> closed)
        {
            string id = "local_" + wish[1]; // Claude's link always gives this name
            string file = lists.Select(d => Path.Combine(d, id + ".json")).Where(File.Exists).OrderByDescending(f => File.GetLastWriteTimeUtc(f)).FirstOrDefault();
            if (file == null) return "the chat is gone";

            // A Claude that has just closed may still be writing.
            double old = (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalMilliseconds;
            if (old >= 0 && old < 2000) Thread.Sleep(2000 - (int)old);
            DateTime time = File.GetLastWriteTimeUtc(file);
            if (new FileInfo(file).Length > Largest) return "too large";
            byte[] was = File.ReadAllBytes(file);
            Dictionary<string, string> f1 = Fields(was);
            if (f1 == null) return "unknown format";
            if (Json.Text(f1, "sessionId") != id || !Json.True(f1, "adoptedFromOtherSurface") && !Json.True(f1, "fromCliTranscript")) return "not from an import"; // Claude's link writes both
            if (Json.True(f1, "isArchived")) return "archived";
            if (f1.ContainsKey(Field) || f1.ContainsKey("spawnedFrom") || f1.ContainsKey("forkedFromSessionId") || f1.ContainsKey("lineageDetached")) return "has its place already";

            List<Chat> chats = reader.Entries(Path.GetDirectoryName(file)).Where(c => c.Id != null && !c.Archived).ToList();
            Chat main = wish.Skip(2).Select(s => chats.FirstOrDefault(c => Same(c.Session, s)) ?? chats.FirstOrDefault(c => c.Earlier.Contains(s, StringComparer.OrdinalIgnoreCase))).FirstOrDefault(c => c != null);
            if (main == null) return null; // its main chat is not in this profile yet
            if (!Entry.IsMatch(main.Id) || !File.Exists(Path.Combine(Path.GetDirectoryName(file), main.Id + ".json"))) return "unknown main chat";
            Chat up = main;
            for (int i = 0; i < 32 && up != null; i++) { if (Same(up.Id, id)) return "its main chat stands under it"; up = chats.FirstOrDefault(c => Same(c.Id, up.Parent)); }

            byte[] add = Encoding.UTF8.GetBytes(",\"" + Field + "\":\"" + main.Id + "\"");
            int end = Array.LastIndexOf(was, (byte)'}');
            byte[] now = was.Take(end).Concat(add).Concat(was.Skip(end)).ToArray();
            Dictionary<string, string> f2 = Fields(now);
            string value;
            if (f2 == null || f2.Count != f1.Count + 1 || Json.Text(f2, Field) != main.Id || f1.Any(x => !f2.TryGetValue(x.Key, out value) || value != x.Value)) return "unknown format";
            if (now.Length > Largest) return "too large";

            // The entry as it was is kept. The new one is written beside it, read back, and put in its place in one step, as Claude does it.
            string kept = Path.Combine(Folder, wish[0], id + ".json"), next = file + ".new-place";
            Directory.CreateDirectory(Path.GetDirectoryName(kept));
            File.WriteAllBytes(kept, was);
            try
            {
                using (var s = new FileStream(next, FileMode.Create, FileAccess.Write, FileShare.None)) { s.Write(now, 0, now.Length); s.Flush(true); }
                File.SetLastWriteTimeUtc(next, time); // Claude takes this for the time of its own last change
                if (!File.ReadAllBytes(next).SequenceEqual(now) || !closed() || File.GetLastWriteTimeUtc(file) != time || new FileInfo(file).Length != was.Length) return null;
                if (!MoveFileEx(next, file, 9)) throw new IOException("the entry is in use, error " + Marshal.GetLastWin32Error()); // replace, and wait for the disk
            }
            finally { File.Delete(next); }
            if (!closed()) return null; // it may have read the entry a moment before; then the next time tells
            return File.ReadAllBytes(file).SequenceEqual(now) ? "under its main chat" : "changed by somebody else";
        }

        /// <summary>All fields as they are written. Null when this is anything else than one whole JSON object.</summary>
        private static Dictionary<string, string> Fields(byte[] d)
        {
            try
            {
                new UTF8Encoding(false, true).GetCharCount(d); // the reader below would let broken letters pass
                if (d.Length == 0 || d[0] != '{') return null;
                using (XmlDictionaryReader r = JsonReaderWriterFactory.CreateJsonReader(d, XmlDictionaryReaderQuotas.Max)) while (r.Read()) { }
                return Json.Fields(d, 0, d.Length);
            }
            catch (XmlException) { return null; }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }

        // ---- what waits: one line for each chat with the profile, the session and the sessions above it ----------------

        private static List<string[]> Read()
        {
            if (!File.Exists(Waiting)) return new List<string[]>();
            string[] lines;
            using (var r = new StreamReader(Files.Open(Waiting))) lines = r.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries); // the other program can replace it meanwhile
            return lines.Select(l => l.Split('\t')).Where(w => w.Length > 2 && w[0].Length > 0 && w[0].IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && w.Skip(1).All(s => Session.IsMatch(s))).ToList();
        }

        private static void Write(List<string[]> all)
        {
            Directory.CreateDirectory(Folder);
            string next = Waiting + ".new";
            File.WriteAllLines(next, all.Select(w => string.Join("\t", w)));
            if (all.Count == 0) { File.Delete(Waiting); File.Delete(next); }
            else if (!MoveFileEx(next, Waiting, 9)) throw new IOException("the list of what waits is in use");
            foreach (string f in Directory.GetDirectories(Folder).SelectMany(d => Directory.GetFiles(d)))
                if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-30)) File.Delete(f); // an entry as it was a month ago helps nobody
        }

        private static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The window and the helper can both be here. One waits for the other.</summary>
        private static IDisposable Alone()
        {
            var m = new Mutex(false, @"Local\ClaudeProfileManager.SubSessions" + ProfileStore.Channel);
            try { if (!m.WaitOne(10000)) { m.Dispose(); throw new IOException("the other program is still busy with them"); } }
            catch (AbandonedMutexException) { } // the other one was ended in the middle; every step here is whole by itself
            return new Turn { Mutex = m };
        }

        private sealed class Turn : IDisposable
        {
            public Mutex Mutex;
            public void Dispose() { Mutex.ReleaseMutex(); Mutex.Dispose(); }
        }
    }
}
