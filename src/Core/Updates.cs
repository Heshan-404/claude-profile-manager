using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using ClaudeProfileManager.UI;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// New versions of this program. The publisher puts the setup file and a signed note about it on one page, and every copy looks
    /// there. The key that signs exists only on the publisher's PC, so nobody else can send a program here, not even through that
    /// page. An update replaces this program only. Claude, the profiles, their sign-ins and their chats are never part of it.
    /// </summary>
    internal static class Updates
    {
        // Both stay the same for all versions; see "Publishing" in README.md. Empty: this copy does not look for updates.
        private const string PublicPage = "https://github.com/Heshan-404/claude-profile-manager/releases/";
        private const string PublicKey = "<RSAKeyValue><Modulus>wot44ugabE3keMD03rcotSAuH78T9z1ZuQuzjG0Semt2mYYqrt3IuTPYFTToCOaawMMeb7gYbRzS32Y/Ahsuy25xP2hGDIlmlbidHjwrVB/2a0aYYTBgymS2KtGFmTqjDL839Hty5TU5zIk/Cr9f7JzGn21WnpejqXJ2TABnezLTWLbMNPmaltmTM+vTnXcgZaMIBkQHgEleIkcC0Fb6bq5Jh1b2ybY+69ZL+nQqumbiALBp+wTUSHA7owU9yq5vkyr+j8YBxqOcrGYc23lvFtCe9RU9lgFmKM46J7FjEmMQ3E55u5j48RLXUxboGhF3OGbnCQ5Uno6dF45lOU8RfdsuGIwrG30R1lHEtMsVYE2MRO6Z27ZeO/MX8C+rwENYkjP01FXRitbURcdGlcuLNyNijexaWQiuWFEmYywkEepG5QT52suzrZAbvUKuZyx43kpGQ1Wy+prqQ7aTrNthO/E9iDAqi5YvIShsXQpK1X9ZVnnlHTXE3JxkuD66UnC5</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public const string SetupFile = "Claude-Profile-Manager-Setup.exe", NoteFile = "update.txt";

#if DEVTOOLS
        // Tests use a page on this PC, a key of their own and no long waits.
        private static readonly string Page = Environment.GetEnvironmentVariable("CPM_UPDATES") ?? "";
        private static readonly string Key = Page.Length == 0 ? "" : File.ReadAllText(Environment.GetEnvironmentVariable("CPM_UPDATE_KEY"));
        private static readonly int Wait = Page.Length == 0 ? 0 : int.Parse(Environment.GetEnvironmentVariable("CPM_UPDATE_WAIT") ?? "0") * 1000;
#else
        private const string Page = PublicPage, Key = PublicKey;
        private const int Wait = 0;
#endif
        private static readonly int First = Wait > 0 ? Wait : 2 * 60000, Soon = Wait > 0 ? Wait : 20 * 60000, Often = Wait > 0 ? Wait : 6 * 3600000;

        internal sealed class Found { public string Version, Sha256, News; public int Size; }

        /// <summary>Does this copy know where new versions come from?</summary>
        public static bool Known { get { return Page.Length > 0 && Key.Length > 0; } }
        public static bool On { get { return Known && Setup.IsInstalledCopy; } }

        /// <summary>May new versions install themselves? That is the user's choice. Otherwise they are only offered.</summary>
        private static bool Alone { get { return ProfileStore.Load().Settings.AutoUpdate; } }

        // ---- looking -------------------------------------------------------------

        /// <summary>Asks the page for the newest version. Null when this one is the newest. Throws one of the errors that <see cref="Expected"/> knows.</summary>
        public static Found Look()
        {
            Found f = Read(Get("latest/download/" + NoteFile, 16 * 1024));
            return IsNewer(f.Version, Program.Version) ? f : null;
        }

        /// <summary>The first line of the note is the signature of everything after it.</summary>
        internal static Found Read(byte[] note)
        {
            int line = Array.IndexOf(note, (byte)'\n');
            if (line < 1) throw new InvalidDataException("The note about the newest version is damaged.");
            byte[] text = note.Skip(line + 1).ToArray();
            using (var rsa = new RSACng())
            {
                rsa.FromXmlString(Key);
                byte[] signature = Convert.FromBase64String(Encoding.ASCII.GetString(note, 0, line).Trim());
                if (!rsa.VerifyData(text, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw new InvalidDataException("The note about the newest version is not signed by the publisher.");
            }
            var d = Json.Fields(text, 0, text.Length, "app", "version", "size", "sha256", "news");
            var f = new Found { Version = Json.Text(d, "version"), Sha256 = Json.Text(d, "sha256"), News = Json.Text(d, "news"), Size = (int)Math.Min(Json.Number(d, "size"), int.MaxValue) };
            Version v;
            if (Json.Text(d, "app") != Program.AppId || !Version.TryParse(f.Version, out v) || f.Sha256 == null || f.Sha256.Length != 64 || f.Size < 1 || f.Size > 50 * 1024 * 1024)
                throw new InvalidDataException("The note about the newest version is not for this program.");
            return f;
        }

        public static bool IsNewer(string version, string than)
        {
            Version a, b;
            return Version.TryParse(version, out a) && Version.TryParse(than, out b) && a > b;
        }

        private static byte[] Get(string path, int limit, Action<int> soFar = null) { return Download(Page + path, limit, soFar); }

        internal static byte[] Download(string url, int limit, Action<int> soFar = null)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault; // whatever Windows holds to be safe
            var q = (HttpWebRequest)WebRequest.Create(url);
            q.UserAgent = Program.AppId + "/" + Program.Version;
            q.Timeout = q.ReadWriteTimeout = 20000;
            q.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            using (WebResponse r = q.GetResponse())
            using (Stream s = r.GetResponseStream())
            {
                var all = new MemoryStream();
                var part = new byte[32768];
                for (int n; (n = s.Read(part, 0, part.Length)) > 0; )
                {
                    all.Write(part, 0, n);
                    if (all.Length > limit) throw new InvalidDataException("The page sent more than it should.");
                    if (soFar != null) soFar((int)all.Length);
                }
                return all.ToArray();
            }
        }

        // ---- installing ------------------------------------------------------------

        /// <summary>Downloads the new version beside the program, unless it is there already, and checks that it is the published one.</summary>
        public static void Fetch(Found f, Action<double> share = null)
        {
            if (IsHere(f)) return;
            byte[] program = Get("download/v" + f.Version + "/" + SetupFile, f.Size, share == null ? (Action<int>)null : n => share((double)n / f.Size));
            if (program.Length < f.Size) throw new IOException("The download broke off after " + program.Length + " of " + f.Size + " bytes.");
            if (Hash(new MemoryStream(program)) != f.Sha256) throw new InvalidDataException("The downloaded file is not the published one.");
            File.WriteAllBytes(Setup.NextExe, program); // half a file is no problem: it is checked again before it is started
        }

        private static bool IsHere(Found f) { return File.Exists(Setup.NextExe) && HashOf(Setup.NextExe) == f.Sha256; }

        public static string HashOf(string file)
        {
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) return Hash(s);
        }

        private static string Hash(Stream s)
        {
            using (var sha = SHA256.Create()) return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
        }

        /// <summary>
        /// Starts the new version, which takes the place of this one and closes this process on its way. So a return means that it
        /// did not work, and says why. With a window, the window comes back at the same place. Share: how much is downloaded, up to 1.
        /// </summary>
        public static string Install(Found f, string window, Action<double> share = null)
        {
            try
            {
                Fetch(f, share);
                if (share != null) share(1);
                using (Process p = Start(f, window))
                {
                    if (p == null) return null;
                    bool ended = p.WaitForExit(180000);
                    if (ended && p.ExitCode == Setup.Done) return null;
                    Log.Write("Version " + f.Version + " did not take over: " + (ended ? "code " + p.ExitCode : "no answer"));
                    if (!ended || p.ExitCode == Setup.NotNow) return "Version " + f.Version + " could not be installed just now. Try again in a moment.";
                    if (p.ExitCode != Setup.DoesNotWork) Skip(f.Sha256, true); // it broke off, so it could not say so itself
                }
                return "Version " + f.Version + " could not be installed. You still have " + Program.Version + ", and your profiles are as they were.";
            }
            catch (Exception e)
            {
                if (!Expected(e)) throw;
                Log.Write("Update: " + e.Message);
                return e is InvalidDataException ? e.Message + " It was not installed." : "The update could not be downloaded. Check your internet connection and try again.";
            }
        }

        /// <summary>For the moment when the window closes: hands over to the version that is waiting, if there is one.</summary>
        public static void InstallWaiting(Found f)
        {
            try
            {
                if (f == null || !On || !Alone || IsSkipped(f) || !IsHere(f)) return;
                Process p = Start(f, null);
                if (p != null) p.Dispose();
            }
            catch (Exception e) { if (!Expected(e)) throw; Log.Write("Update: " + e.Message); }
        }

        private static Process Start(Found f, string window)
        {
            if (Native.GetSystemMetrics(0x2000) != 0) return null; // Windows is shutting down
            using (var s = new FileStream(Setup.NextExe, FileMode.Open, FileAccess.Read, FileShare.Read)) // nobody can change it from here on
            {
                if (Hash(s) != f.Sha256) throw new InvalidDataException("The downloaded file is not the published one.");
                Log.Write("Version " + f.Version + " takes over from " + Program.Version);
                return Process.Start(new ProcessStartInfo(Setup.NextExe, "--update " + ProfileStore.Load().Profiles.Count + (window == null ? "" : " " + window))
                {
                    UseShellExecute = false,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                });
            }
        }

        /// <summary>The window's part when it finds a new version: it gets ready, so that it can be installed when the window closes. Or Windows says it, when nobody looks at the window.</summary>
        public static void Prepare(Found f) { if (Alone) Fetch(f); else Tell(f); }

        /// <summary>What somebody wants to know before an update: what it brings, and that it disturbs nothing.</summary>
        public static string About(Found f) { return (f.News + " Open profiles stay open.").Trim(); }

        /// <summary>The helper's part: looks now and then, and says that there is a new version, or installs it while the window is closed.</summary>
        public static void Follow(WaitHandle end)
        {
            if (!On) return;
            for (int wait = First; !end.WaitOne(wait); )
            {
                wait = Often;
                try
                {
                    Found f = Look();
                    if (f == null || IsSkipped(f)) continue;
                    if (!Alone) { Tell(f); continue; }
                    wait = Soon;
                    if (AppWindow.IsOpen) continue; // the window offers it, and installs it when it closes
                    Fetch(f);
                    lock (ChatSync.Round) Install(f, null);
                }
                catch (Exception e)
                {
                    if (!Expected(e)) throw;
                    Log.Write("Update: " + e.Message);
                    wait = Soon;
                }
            }
        }

        /// <summary>A message from Windows, once a week until the version is installed. Not when somebody looks at the window or has just seen the offer there.</summary>
        private static void Tell(Found f)
        {
            if (AppWindow.InFront || WasSeen(f)) return;
            Log.Write("Says that version " + f.Version + " is there");
            Notice.Show("Version " + f.Version + " is ready", About(f), Links.To("show"), new[] { "Update", Links.To("update") }, new[] { "Update automatically", Links.To("always") });
            Seen(f);
        }

        /// <summary>Remembers that the user knows about this version.</summary>
        public static void Seen(Found f)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Links.Own)) k.SetValue("SeenUpdate", f.Version + " " + DateTime.Now.ToString("s"));
        }

        private static bool WasSeen(Found f)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Links.Own))
            {
                string[] v = ((k == null ? null : k.GetValue("SeenUpdate") as string) ?? "").Split(' ');
                return v.Length == 2 && v[0] == f.Version && string.CompareOrdinal(DateTime.Now.AddDays(-7).ToString("s"), v[1]) < 0;
            }
        }

        /// <summary>After an installation there is nothing left to say about a version.</summary>
        public static void ForgetSeen()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Links.Own, true))
            {
                if (k == null || k.GetValue("SeenUpdate") == null) return;
                k.DeleteValue("SeenUpdate", false);
            }
            Notice.Clear();
        }

        /// <summary>A version that did not work here is not tried again by itself, only when somebody presses "Update". When a file was in the way, that holds for one day.</summary>
        public static void Skip(string sha256, bool forGood)
        {
            string until = (forGood ? DateTime.MaxValue : DateTime.Now.AddDays(1)).ToString("s");
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Links.Own)) k.SetValue("SkippedUpdate", sha256 + " " + until);
        }

        public static bool IsSkipped(Found f)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Links.Own))
            {
                string[] v = ((k == null ? null : k.GetValue("SkippedUpdate") as string) ?? "").Split(' ');
                return v.Length == 2 && v[0] == f.Sha256 && string.CompareOrdinal(DateTime.Now.ToString("s"), v[1]) < 0;
            }
        }

        /// <summary>No connection, a damaged download, a file in use: things that happen and are not a fault of this program.</summary>
        public static bool Expected(Exception e)
        {
            return e is WebException || e is IOException || e is InvalidDataException || e is UnauthorizedAccessException
                || e is CryptographicException || e is FormatException || e is Win32Exception;
        }
    }
}
