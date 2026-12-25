using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ClaudeProfileManager.Core
{
    /// <summary>One running Claude Code: the process behind one chat. It remembers the chat as it was when it started or last worked.</summary>
    internal sealed class CodeProcess
    {
        [DllImport("kernel32.dll")]
        private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint code);

        private static readonly string[] Shells = { "bash.exe", "sh.exe", "zsh.exe", "powershell.exe", "pwsh.exe", "cmd.exe" };

        public uint Pid;
        public string Session;
        /// <summary>The data folder of the profile that started it. Null for one in a terminal.</summary>
        public string DataFolder;
        public bool Idle;
        public DateTime Started;
        /// <summary>Until this moment it knows what is in the chat, if it does not work right now.</summary>
        public DateTime KnowsUntil;
        /// <summary>Claude counts a process that ends in its first 30 seconds as a crash.</summary>
        public bool CanEnd { get { return Idle && (DateTime.UtcNow - Started).TotalSeconds > 35; } }

        /// <summary>
        /// Every Claude Code keeps a small file that says which chat it has and whether it is working. Files of processes that
        /// ended badly stay behind, so each one is checked against the process that has this number now.
        /// </summary>
        public static List<CodeProcess> All()
        {
            var list = new List<CodeProcess>();
            string folder = Path.Combine(Transcript.Home, "sessions");
            if (!Directory.Exists(folder)) return list;
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                Dictionary<string, string> f = Read(file);
                uint pid = (uint)Json.Number(f, "pid");
                string session = Json.Text(f, "sessionId"), exe = pid == 0 ? null : Native.ProgramOf(pid);
                if (session == null || exe == null) continue;
                DateTime created = CreatedAt(pid), says = Json.Time(f, "startedAt");
                long exact;
                bool same = long.TryParse(Json.Text(f, "procStart") ?? "", out exact) ? created == DateTime.FromFileTimeUtc(exact) : Math.Abs((says - created).TotalSeconds) < 60;
                if (!same) continue;
                int cut = exe.IndexOf("\\claude-code\\", StringComparison.OrdinalIgnoreCase);
                DateTime since = Json.Time(f, "statusUpdatedAt");
                list.Add(new CodeProcess
                {
                    Pid = pid,
                    Session = session,
                    DataFolder = cut > 0 ? exe.Substring(0, cut) : null,
                    Idle = Json.Text(f, "status") == "idle",
                    Started = created,
                    KnowsUntil = since > created ? since : created
                });
            }
            return list;
        }

        private static Dictionary<string, string> Read(string file)
        {
            try
            {
                using (FileStream s = Files.Open(file))
                {
                    var d = new byte[Math.Min(s.Length, 1 << 18)];
                    int n = s.Read(d, 0, d.Length);
                    return Json.Fields(d, 0, n, "pid", "sessionId", "startedAt", "procStart", "status", "statusUpdatedAt");
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static DateTime CreatedAt(uint pid)
        {
            IntPtr h = Native.OpenProcess(Native.QueryLimited, false, pid);
            if (h == IntPtr.Zero) return DateTime.MinValue;
            try { return CreatedAt(h); }
            finally { Native.CloseHandle(h); }
        }

        private static DateTime CreatedAt(IntPtr process)
        {
            long created, a, b, c;
            return GetProcessTimes(process, out created, out a, out b, out c) ? DateTime.FromFileTimeUtc(created) : DateTime.MinValue;
        }

        /// <summary>Something that it started in the background, such as a test server, still runs.</summary>
        public bool HasWork()
        {
            // The tools that belong to every chat start together with the process. A shell that started later is somebody's work.
            return RunningClaude.Snapshot().Any(e => e.Parent == Pid && Shells.Contains(e.File, StringComparer.OrdinalIgnoreCase)
                && CreatedAt(e.Pid) > Started.AddSeconds(45));
        }

        /// <summary>
        /// Ends an idle process. Claude does the same when memory is short, and starts it again with the whole chat when the
        /// next message is sent. Code 0 tells Claude that nothing went wrong.
        /// </summary>
        public bool End()
        {
            IntPtr h = Native.OpenProcess(Native.QueryLimited | 1, false, Pid);
            if (h == IntPtr.Zero) return false;
            try { return CreatedAt(h) == Started && TerminateProcess(h, 0); }
            finally { Native.CloseHandle(h); }
        }
    }
}
