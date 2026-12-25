using System;
using System.Diagnostics;
using System.IO;

namespace ClaudeProfileManager.Core
{
    /// <summary>A small text log beside the profiles. Never write a link here: sign-in links are secret.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static readonly int Pid = Process.GetCurrentProcess().Id;

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    string file = Path.Combine(ProfileStore.Root, "manager.log");
                    Directory.CreateDirectory(ProfileStore.Root);
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > 200000)
                    {
                        File.Delete(file + ".old");
                        File.Move(file, file + ".old");
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + Pid + "] " + line + Environment.NewLine);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
