using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// Every open Claude puts the same white star beside the clock and calls it "Claude". Windows takes another picture and another
    /// text for such an icon from any program of the same user, so each star gets the colour and the name of its profile. Claude
    /// itself is not changed.
    /// </summary>
    internal sealed class TrayIcons
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct IconData
        {
            public int Size;
            public IntPtr Window;
            public uint Id, Flags, Message;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid Item;
            public IntPtr BalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconName { public int Size; public IntPtr Window; public uint Id; public Guid Item; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint what, ref IconData data);
        [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref IconName name, out Rect where);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);

        private const string HostClass = "Electron_NotifyIconHostWindow"; // the hidden window that owns a program's icons beside the clock
        private const uint FirstId = 3; // the number that the first icon of a program gets there

        private sealed class Dressed { public IntPtr Window; public uint Id; public string Looks; public DateTime Since = DateTime.UtcNow, Again, Check; }

        private readonly Dictionary<uint, Dressed> known = new Dictionary<uint, Dressed>();
        private readonly Dictionary<string, IntPtr> pictures = new Dictionary<string, IntPtr>();
        private string surroundings;
        private Color behind;
        private DateTime hurryUntil;
        private int size;

        /// <summary>
        /// Called at every look. Claude puts its own picture back when the taskbar turns light or dark and when Windows has started
        /// the taskbar anew, both a moment later. Once a minute is for everything else that a newer Claude may do.
        /// </summary>
        public void Look(IEnumerable<KeyValuePair<RunningClaude, Profile>> open)
        {
            DateTime now = DateTime.UtcNow;
            IntPtr taskbar = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero) return;
            behind = TaskbarColour();
            string s = taskbar + " " + GetDpiForWindow(taskbar) + " " + behind.ToArgb();
            if (s != surroundings)
            {
                if (surroundings != null)
                {
                    hurryUntil = now.AddSeconds(12);
                    foreach (Dressed d in known.Values) d.Again = now;
                }
                surroundings = s;
                size = Math.Max(16, (int)GetDpiForWindow(taskbar) * 16 / 96);
            }

            var pids = new HashSet<uint>();
            foreach (KeyValuePair<RunningClaude, Profile> o in open)
            {
                pids.Add(o.Key.Pid);
                Dressed d;
                if (!known.TryGetValue(o.Key.Pid, out d)) known[o.Key.Pid] = d = new Dressed();
                string looks = o.Value.Name + "|" + o.Value.Colour + "|" + o.Key.Exe;
                bool done = d.Looks == looks && now < d.Again;
                if (done && now >= d.Check)
                {
                    d.Check = now.AddSeconds(2);
                    done = IsThere(d.Window, d.Id);
                }
                if (done) continue;
                if (d.Looks == null && now < d.Again) continue;
                bool first = d.Looks == null;
                if (Dress(d, o.Key, o.Value))
                {
                    if (first) Log.Write("Helper gave " + o.Value.Id + " its icon beside the clock");
                    d.Looks = looks;
                    d.Again = now.AddSeconds(now < hurryUntil ? 1 : 60);
                }
                else
                {
                    d.Looks = null; // it has no icon there yet, or not any more
                    d.Again = now.AddSeconds(now < d.Since.AddSeconds(60) ? 1 : 15);
                }
            }
            foreach (uint gone in known.Keys.Where(k => !pids.Contains(k)).ToList()) known.Remove(gone);
        }

        private bool Dress(Dressed d, RunningClaude claude, Profile p)
        {
            if (d.Window == IntPtr.Zero || !IsThere(d.Window, d.Id)) if (!Find(d, claude.Pid)) return false;
            IntPtr icon = Picture(claude.Exe, p);
            if (icon == IntPtr.Zero) return false;
            var data = new IconData { Window = d.Window, Id = d.Id, Flags = 2 | 4 | 0x80, Icon = icon, Tip = p.Name }; // picture, text, and Windows shows the text itself
            data.Size = Marshal.SizeOf(typeof(IconData));
            return Shell_NotifyIconW(1, ref data);
        }

        /// <summary>
        /// Claude's own icon is the first one it makes. Switched off and on again in its settings, it gets another number. A Claude can
        /// have more icons there, for example of an artifact, and those keep their picture. So with several and no first one, nothing is done.
        /// </summary>
        private static bool Find(Dressed d, uint pid)
        {
            d.Window = IntPtr.Zero;
            IntPtr h = IntPtr.Zero;
            for (int guard = 0; guard < 500 && (h = Native.FindWindowEx(IntPtr.Zero, h, HostClass, null)) != IntPtr.Zero; guard++)
            {
                uint owner;
                Native.GetWindowThreadProcessId(h, out owner);
                if (owner != pid) continue;
                List<uint> ids = IsThere(h, FirstId) ? new List<uint> { FirstId } : Enumerable.Range(1, 40).Select(i => (uint)i).Where(i => IsThere(h, i)).ToList();
                if (ids.Count != 1) return false;
                d.Window = h;
                d.Id = ids[0];
                return true;
            }
            return false;
        }

        private static bool IsThere(IntPtr window, uint id)
        {
            var name = new IconName { Window = window, Id = id };
            name.Size = Marshal.SizeOf(typeof(IconName));
            Rect r;
            return Shell_NotifyIconGetRect(ref name, out r) == 0;
        }

        /// <summary>
        /// The star in the profile's colour. A Claude that does not bring its star as a file gets the profile's icon with the tile.
        /// Windows copies the picture, so one of each is enough for as long as the helper runs.
        /// </summary>
        private IntPtr Picture(string exe, Profile p)
        {
            string key = size + " " + behind.ToArgb() + " " + p.Colour + " " + exe;
            IntPtr icon;
            if (pictures.TryGetValue(key, out icon)) return icon;
            Color? own = p.IsMain ? ProfileIcon.TileOf(exe) : p.Tile;
            if (own != null) icon = ProfileIcon.Star(exe, Palette.On(own.Value, behind), size);
            string tile = p.IsMain ? exe : p.IconFile;
            if (icon == IntPtr.Zero && File.Exists(tile)) icon = ProfileIcon.Load(tile, size);
            if (icon != IntPtr.Zero) pictures[key] = icon;
            return icon;
        }

        /// <summary>About the colour that Windows paints the taskbar with. It uses its accent colour there only in dark mode.</summary>
        private static Color TaskbarColour()
        {
            const string user = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\";
            if (Equals(Registry.GetValue(user + @"Themes\Personalize", "SystemUsesLightTheme", 0), 1)) return Color.FromArgb(0xEE, 0xEE, 0xEE);
            object accent = Equals(Registry.GetValue(user + @"Themes\Personalize", "ColorPrevalence", 0), 1) ? Registry.GetValue(user + @"Explorer\Accent", "StartColorMenu", null) : null;
            return accent is int ? Color.FromArgb((int)accent & 255, (int)accent >> 8 & 255, (int)accent >> 16 & 255) : Color.FromArgb(0x20, 0x20, 0x20);
        }
    }
}
