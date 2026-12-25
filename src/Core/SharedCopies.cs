using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// A second copy of the messages of shared chats. Claude deletes the messages when a chat is deleted, and it does not know
    /// that another profile still has the chat. Then they are put back from here.
    /// </summary>
    internal sealed class SharedCopies
    {
        public static readonly string Root = Path.Combine(ProfileStore.Root, "shared-chats");

        private readonly Dictionary<string, int> unused = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> single = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private DateTime nextCheck;
        private static bool full;

        public bool IsEmpty { get { return !Directory.Exists(Root) || !Directory.EnumerateDirectories(Root).Any(); } }

        public void Look(List<string> shared, Func<string, bool> busy, Func<IEnumerable<string>> listed)
        {
            foreach (string session in shared)
            {
                string file = Transcript.Find(session);
                if (file != null && !busy(session)) Keep(file, PathFor(file));
            }
            if (DateTime.UtcNow < nextCheck || !Directory.Exists(Root)) return;
            nextCheck = DateTime.UtcNow.AddSeconds(4);

            HashSet<string> wanted = null;
            foreach (string copy in Directory.GetDirectories(Root).SelectMany(d => Directory.GetFiles(d, "*.jsonl")).OrderByDescending(f => File.GetLastWriteTimeUtc(f)).ToList())
            {
                string session = Path.GetFileNameWithoutExtension(copy);
                if (wanted == null) wanted = new HashSet<string>(listed(), StringComparer.OrdinalIgnoreCase);
                string original = Path.Combine(Transcript.Projects, Path.GetFileName(Path.GetDirectoryName(copy)), session + ".jsonl");
                if (wanted.Contains(session))
                {
                    unused.Remove(session);
                    string file = Transcript.Find(session);
                    if (file == null) { PutBack(copy, original); continue; }
                    if (!busy(session)) Keep(file, PathFor(file));
                    DateTime since;
                    if (shared.Contains(session, StringComparer.OrdinalIgnoreCase)) single.Remove(session);
                    else if (!single.TryGetValue(session, out since)) single[session] = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - since).TotalHours > 1) Drop(copy, "a chat that only one profile has now"); // by then a delete in the other one is long done
                }
                else
                {
                    // No profile has this chat any more. A few looks in a row, so a list that is just being written does not count.
                    int n;
                    unused.TryGetValue(session, out n);
                    unused[session] = n + 1;
                    if (n + 1 < 4) continue;
                    unused.Remove(session);
                    Drop(copy, "a chat that no profile has any more");
                }
            }
        }

        private static void Drop(string copy, string of)
        {
            File.Delete(copy);
            string folder = Path.GetDirectoryName(copy);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            Log.Write("Sync: dropped the copy of " + of);
        }

        private static string PathFor(string file)
        {
            return Path.Combine(Root, Path.GetFileName(Path.GetDirectoryName(file)), Path.GetFileName(file));
        }

        /// <summary>Claude only adds to these files, so only what is new is copied.</summary>
        private static void Keep(string file, string copy)
        {
            var from = new FileInfo(file);
            var to = new FileInfo(copy);
            if (to.Exists && to.Length == from.Length) return;
            if (!HasRoom(from.Length)) return;
            Directory.CreateDirectory(to.DirectoryName);
            using (FileStream s = Files.Open(file))
            using (var d = new FileStream(copy, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                long have = d.Length;
                if (have > s.Length || !SameEnd(s, d, have)) d.SetLength(have = 0);
                s.Position = d.Position = have;
                s.CopyTo(d, 1 << 18);
            }
        }

        /// <summary>The copies are a help. A full disk would be a harm, so 1 GB always stays free.</summary>
        private static bool HasRoom(long needed)
        {
            try
            {
                bool room = new DriveInfo(Path.GetPathRoot(Root)).AvailableFreeSpace > needed + (1L << 30);
                if (!room && !full) Log.Write("Sync: the disk is almost full, so shared chats are not copied for now");
                full = !room;
                return room;
            }
            catch (ArgumentException) { return true; } // a folder on a server has no drive to ask
        }

        private static bool SameEnd(FileStream a, FileStream b, long at)
        {
            int n = (int)Math.Min(at, 4096);
            byte[] x = new byte[n], y = new byte[n];
            a.Position = b.Position = at - n;
            return a.Read(x, 0, n) == n && b.Read(y, 0, n) == n && x.SequenceEqual(y);
        }

        private static void PutBack(string copy, string original)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(original));
            string temp = original + ".coming-back";
            File.Copy(copy, temp, true);
            if (File.Exists(original)) File.Delete(temp);
            else File.Move(temp, original);
            Log.Write("Sync: put back the messages of a chat that was deleted in one profile and is still in another");
        }
    }
}
