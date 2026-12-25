using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace ClaudeProfileManager.Core
{
    [DataContract]
    internal sealed class Profile
    {
        public const string MainId = "main";

        [DataMember(Name = "id", Order = 0)] public string Id { get; set; }
        [DataMember(Name = "name", Order = 1)] public string Name { get; set; }
        [DataMember(Name = "colour", Order = 2, EmitDefaultValue = false)] public string Colour { get; set; }
        /// <summary>The browser profile that Claude Code may use from this profile, like "brave/Profile 3". Null: none.</summary>
        [DataMember(Name = "chrome", Order = 3, EmitDefaultValue = false)] public string Chrome { get; set; }

        /// <summary>The main profile is the normal Claude with its own data folder. This program changes nothing there, only where chats stand that it has imported (SubSessions).</summary>
        public bool IsMain { get { return Id == MainId; } }
        public string Folder { get { return IsMain ? null : Path.Combine(ProfileStore.Root, Id); } }
        public string AppName { get { return IsMain ? "Claude" : "Claude (" + Name + ")"; } }
        public string AppId { get { return "ClaudeProfileManager." + Id; } }
        public Color Tile { get { return ColorTranslator.FromHtml(Colour ?? Palette.Preset[0].Hex); } }
        public string IconFile { get { return Path.Combine(ProfileStore.Root, "icons", Id + "-" + (Colour ?? "").TrimStart('#') + ".ico"); } }

        public Profile Copy() { return (Profile)MemberwiseClone(); }
    }

    [DataContract]
    internal sealed class Settings
    {
        [DataMember(Name = "version", Order = 0)] public int Version { get; set; }
        [DataMember(Name = "hideLinkTip", Order = 1, EmitDefaultValue = false)] public bool HideLinkTip { get; set; }
        [DataMember(Name = "autoUpdate", Order = 2, EmitDefaultValue = false)] public bool AutoUpdate { get; set; }
        [DataMember(Name = "profiles", Order = 3)] public List<Profile> Profiles { get; set; }
    }

    /// <summary>The list of profiles, kept in one readable file next to the profile folders.</summary>
    internal sealed class ProfileStore
    {
        public static readonly string Root = FindRoot();
        public static readonly string FilePath = Path.Combine(Root, "profiles.json");

        public Settings Settings { get; private set; }
        public List<Profile> Profiles { get { return Settings.Profiles; } }

#if DEVTOOLS
        /// <summary>Tests use their own folder and never see the real profiles.</summary>
        public static bool TestOnly { get { return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CPM_ROOT")); } }
#endif

        /// <summary>Part of the names that running copies use to find each other.</summary>
        public static string Channel
        {
            get
            {
#if DEVTOOLS
                if (TestOnly) return ".Test" + (uint)Root.ToLowerInvariant().GetHashCode();
#endif
                return "";
            }
        }

        /// <summary>A copy of the list for work in the background, so the window can change its own list meanwhile.</summary>
        public ProfileStore Snapshot()
        {
            return new ProfileStore { Settings = new Settings { Version = Settings.Version, HideLinkTip = Settings.HideLinkTip, AutoUpdate = Settings.AutoUpdate, Profiles = new List<Profile>(Profiles) } };
        }

        private static string FindRoot()
        {
#if DEVTOOLS
            string test = Environment.GetEnvironmentVariable("CPM_ROOT");
            if (!string.IsNullOrEmpty(test)) return Path.GetFullPath(test);
#endif
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude-profiles");
        }

        public static ProfileStore Load()
        {
            var store = new ProfileStore { Settings = Read() ?? new Settings() };
            Settings s = store.Settings;
            s.Version = 1;
            if (s.Profiles == null) s.Profiles = new List<Profile>();
            s.Profiles.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Id) || p.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0);
            if (!s.Profiles.Any(p => p.IsMain)) s.Profiles.Insert(0, new Profile { Id = Profile.MainId, Name = "Main" });
            foreach (Profile p in s.Profiles)
            {
                if (string.IsNullOrWhiteSpace(p.Name)) p.Name = p.Id;
                if (!p.IsMain && !Palette.IsColour(p.Colour)) p.Colour = store.NextColour();
                if (p.Chrome != null && p.Chrome.IndexOf('/') < 0) p.Chrome = "chrome/" + p.Chrome; // version 1.3.0 knew only Chrome
            }
            store.Adopt();
            return store;
        }

        /// <summary>Profile folders that are not on the list yet are added, so nobody loses a profile when the list is lost.</summary>
        private void Adopt()
        {
            if (!Directory.Exists(Root)) return;
            foreach (string dir in Directory.GetDirectories(Root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                if (Profiles.Any(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
                if (!File.Exists(Path.Combine(dir, "Local State"))) continue;
                string name = id.Replace('-', ' ').Trim();
                if (name.Length == 0) continue;
                Profiles.Add(new Profile { Id = id, Name = char.ToUpper(name[0]) + name.Substring(1), Colour = NextColour() });
            }
        }

        private static Settings Read()
        {
            foreach (string file in new[] { FilePath, FilePath + ".bak" })
            {
                try
                {
                    if (!File.Exists(file)) continue;
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(fs);
                        if (s != null) return s;
                    }
                }
                catch (SerializationException e) { Log.Write("Could not read " + Path.GetFileName(file) + ": " + e.Message); }
                catch (IOException e) { Log.Write("Could not open " + Path.GetFileName(file) + ": " + e.Message); }
            }
            return null;
        }

        /// <summary>Writes a new file first and then swaps it in, so a power cut cannot leave half a list.</summary>
        public void Save()
        {
            Directory.CreateDirectory(Root);
            string temp = FilePath + ".new";
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), false, true, "  "))
                new DataContractJsonSerializer(typeof(Settings)).WriteObject(w, Settings);
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak");
            else File.Move(temp, FilePath);
        }

        public Profile Find(string id)
        {
            return Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Which profile uses this data folder? Null when it is a Claude that this program does not know.</summary>
        public Profile Match(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string full = Normal(folder);
            Profile own = Profiles.FirstOrDefault(p => !p.IsMain && Normal(p.Folder) == full);
            if (own != null) return own;
            return IsStandardFolder(full) ? Find(Profile.MainId) : null;
        }

        private static string Normal(string path)
        {
            try { return Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant(); }
            catch (ArgumentException) { return path.ToLowerInvariant(); }
            catch (NotSupportedException) { return path.ToLowerInvariant(); }
        }

        /// <summary>Claude's own data folder: Roaming\Claude in older versions, Local\Claude-Data\... in newer ones.</summary>
        private static bool IsStandardFolder(string full)
        {
#if DEVTOOLS
            if (TestOnly && full == Normal(Path.Combine(Root, "main-data"))) return true;
#endif
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).ToLowerInvariant();
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData).ToLowerInvariant();
            if (full == roaming + "\\claude" || full.StartsWith(local + "\\claude-data\\")) return true;
            return full.StartsWith(local + "\\packages\\") && full.EndsWith("\\localcache\\roaming\\claude");
        }

        /// <summary>The data folder of a profile, also while it is closed. Null when the main one was never used on this PC.</summary>
        public static string DataFolder(Profile p, RunningClaude open)
        {
            if (open != null) return open.Folder;
            if (!p.IsMain) return p.Folder;
#if DEVTOOLS
            if (TestOnly) return Path.Combine(Root, "main-data");
#endif
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var places = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude") };
            string data = Path.Combine(local, "Claude-Data"), packages = Path.Combine(local, "Packages");
            if (Directory.Exists(data)) places.AddRange(Directory.GetDirectories(data));
            if (Directory.Exists(packages)) places.AddRange(Directory.GetDirectories(packages, "*Claude_*").Select(d => Path.Combine(d, "LocalCache", "Roaming", "Claude")));
            return places.Where(d => File.Exists(Path.Combine(d, "config.json"))).OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "config.json"))).FirstOrDefault();
        }

        public string NextColour()
        {
            foreach (Palette.Entry c in Palette.Preset)
                if (!Profiles.Any(p => string.Equals(p.Colour, c.Hex, StringComparison.OrdinalIgnoreCase))) return c.Hex;
            return Palette.Preset[Profiles.Count % Palette.Preset.Length].Hex;
        }

        public string NextName()
        {
            for (int n = 2; ; n++)
            {
                string name = "Profile " + n;
                if (!Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) return name;
            }
        }

        /// <summary>A short folder name made from the profile's name.</summary>
        public string NewId(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name.ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            string slug = sb.ToString().Trim('-');
            if (slug.Length > 24) slug = slug.Substring(0, 24).Trim('-');
            if (slug.Length == 0 || slug == Profile.MainId || slug == "icons" || slug == "shared-chats" || slug == "sub-sessions" || slug == "chrome") slug = "profile";
            string id = slug;
            for (int n = 2; Find(id) != null || Directory.Exists(Path.Combine(Root, id)); n++) id = slug + "-" + n;
            return id;
        }

        /// <summary>Says what is wrong with a name, or null when it is fine.</summary>
        public string CheckName(string name, string ownId)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return "Give the profile a name.";
            if (n.Length > 30) return "Use 30 letters or fewer.";
            if (Profiles.Any(p => p.Id != ownId && string.Equals(p.Name, n, StringComparison.CurrentCultureIgnoreCase))) return "You already have a profile with this name.";
            return null;
        }
    }

    /// <summary>Tile colours that stay easy to tell apart at taskbar size and keep the white mark readable.</summary>
    internal static class Palette
    {
        internal sealed class Entry
        {
            public readonly string Name, Hex;
            public Entry(string name, string hex) { Name = name; Hex = hex; }
        }

        public static readonly Entry[] Preset =
        {
            new Entry("Blue", "#2F6FED"), new Entry("Green", "#2E9E4F"), new Entry("Violet", "#8B5CF6"), new Entry("Pink", "#D6457A"),
            new Entry("Teal", "#0E9384"), new Entry("Amber", "#CF8A00"), new Entry("Slate", "#5B6B80"), new Entry("Brown", "#8F5B3A")
        };

        public static bool IsColour(string hex)
        {
            if (hex == null || hex.Length != 7 || hex[0] != '#') return false;
            return hex.Skip(1).All(Uri.IsHexDigit);
        }

        /// <summary>A strong colour for any hue. It gets darker where white would be hard to see, for example on yellow.</summary>
        public static Color FromHue(double hue)
        {
            for (double light = 0.55; ; light -= 0.01)
            {
                Color c = FromHsl(hue, 0.68, light);
                if (light < 0.2 || 1.05 / (Luminance(c) + 0.05) >= 3.0) return c;
            }
        }

        /// <summary>The same colour for a thin mark: as much lighter or darker as it takes to see it well on this background.</summary>
        public static Color On(Color c, Color behind)
        {
            double back = Luminance(behind), step = back < 0.18 ? 0.01 : -0.01, hue = c.GetHue(), strength = c.GetSaturation();
            for (double light = c.GetBrightness() + step; light > 0 && light < 1; light += step)
            {
                double own = Luminance(c);
                if ((Math.Max(own, back) + 0.05) / (Math.Min(own, back) + 0.05) >= 4) break;
                c = FromHsl(hue, strength, light);
            }
            return c;
        }

        public static double HueOf(Color c) { return c.GetHue(); }

        private static double Luminance(Color c)
        {
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        private static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        private static Color FromHsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }
    }
}
