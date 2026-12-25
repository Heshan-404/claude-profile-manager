using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ClaudeProfileManager.Core
{
    /// <summary>
    /// Makes a coloured icon for a profile from the icon of the Claude that is installed on this PC.
    /// Nothing of Claude is shipped with this program: the picture is read here and only the tile colour changes.
    /// </summary>
    internal static class ProfileIcon
    {
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint count, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr CreateIconFromResourceEx(byte[] bits, int length, bool isIcon, uint version, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")]
        private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo { public bool IsIcon; public int X, Y; public IntPtr Mask, Color; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint Size; public int Width, Height; public ushort Planes, BitCount;
            public uint Compression, SizeImage; public int XPels, YPels; public uint ClrUsed, ClrImportant;
            public uint Pad0, Pad1, Pad2;
        }

        /// <summary>The icon of a program or of an .ico file at one size, as Windows wants it. Zero when there is none.</summary>
        public static IntPtr Load(string file, int size)
        {
            var icons = new IntPtr[1];
            PrivateExtractIconsW(file, 0, size, size, icons, new uint[1], 1, 0);
            return icons[0];
        }

        /// <summary>Reads the program's icon at the given size with its transparency, or null.</summary>
        public static Bitmap Extract(string file, int size)
        {
            var icons = new IntPtr[1];
            if (PrivateExtractIconsW(file, 0, size, size, icons, new uint[1], 1, 0) == 0 || icons[0] == IntPtr.Zero) return null;
            try
            {
                IconInfo info;
                if (!GetIconInfo(icons[0], out info)) return null;
                IntPtr dc = GetDC(IntPtr.Zero);
                try
                {
                    var h = new BitmapInfoHeader { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
                    var bits = new byte[size * size * 4];
                    if (GetDIBits(dc, info.Color, 0, (uint)size, bits, ref h, 0) == 0) return null;
                    return From(bits, size, size);
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, dc);
                    DeleteObject(info.Color);
                    DeleteObject(info.Mask);
                }
            }
            finally { DestroyIcon(icons[0]); }
        }

        /// <summary>
        /// Changes the tile colour and keeps the white mark, the shape and the soft edges.
        /// Every pixel lies between the tile colour and the mark colour, so its share of "mark" is kept and only the tile is replaced.
        /// </summary>
        public static Bitmap Recolour(Bitmap source, Color tile)
        {
            byte[] src = Bits(source);
            double[] from = TileColour(src), mark = { 255, 255, 255 };
            double[] axis = { mark[0] - from[0], mark[1] - from[1], mark[2] - from[2] };
            double len = axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2];
            if (len < 1) len = 1;
            double[] to = { tile.B, tile.G, tile.R };

            for (int i = 0; i < src.Length; i += 4)
            {
                if (src[i + 3] == 0) continue;
                double t = ((src[i] - from[0]) * axis[0] + (src[i + 1] - from[1]) * axis[1] + (src[i + 2] - from[2]) * axis[2]) / len;
                t = Math.Max(0, Math.Min(1, t));
                for (int c = 0; c < 3; c++) src[i + c] = (byte)Math.Round(to[c] + (mark[c] - to[c]) * t);
            }

            return From(src, source.Width, source.Height);
        }

        /// <summary>Claude's own file with the plain star that it puts beside the clock.</summary>
        public static string StarFile(string claudeExe) { return Path.Combine(Path.GetDirectoryName(claudeExe), "resources", "Tray-Win32-Dark.ico"); }

        /// <summary>The plain star that Claude itself puts beside the clock, in one colour. Zero when this Claude has no such file.</summary>
        public static IntPtr Star(string claudeExe, Color colour, int size)
        {
            string file = StarFile(claudeExe);
            using (Bitmap star = File.Exists(file) ? Extract(file, size) : null)
            {
                if (star == null) return IntPtr.Zero;
                byte[] bits = Bits(star);
                for (int i = 0; i < bits.Length; i += 4) { bits[i] = colour.B; bits[i + 1] = colour.G; bits[i + 2] = colour.R; } // how solid each pixel is stays
                using (Bitmap coloured = From(bits, size, size))
                using (var ms = new MemoryStream())
                {
                    coloured.Save(ms, ImageFormat.Png); // Bitmap.GetHicon would darken the soft edges
                    return CreateIconFromResourceEx(ms.ToArray(), (int)ms.Length, true, 0x30000, size, size, 0);
                }
            }
        }

        /// <summary>The colour of the tile in a program's icon, or null when it has no icon.</summary>
        public static Color? TileOf(string exe)
        {
            using (Bitmap b = Extract(exe, 64))
            {
                if (b == null) return null;
                double[] bgr = TileColour(Bits(b));
                return Color.FromArgb((int)bgr[2], (int)bgr[1], (int)bgr[0]);
            }
        }

        private static byte[] Bits(Bitmap b)
        {
            var bits = new byte[b.Width * b.Height * 4];
            BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(d.Scan0, bits, 0, bits.Length);
            b.UnlockBits(d);
            return bits;
        }

        private static Bitmap From(byte[] bits, int width, int height)
        {
            var b = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(bits, 0, d.Scan0, bits.Length);
            b.UnlockBits(d);
            return b;
        }

        /// <summary>The most common solid colour of the icon is its tile.</summary>
        private static double[] TileColour(byte[] bgra)
        {
            var count = new Dictionary<int, int>();
            int best = 0, bestCount = 0;
            for (int i = 0; i < bgra.Length; i += 4)
            {
                if (bgra[i + 3] < 250) continue;
                int key = (bgra[i] >> 2) | ((bgra[i + 1] >> 2) << 6) | ((bgra[i + 2] >> 2) << 12);
                bool nearlyWhite = bgra[i] > 225 && bgra[i + 1] > 225 && bgra[i + 2] > 225;
                if (nearlyWhite) continue;
                int n; count.TryGetValue(key, out n); count[key] = ++n;
                if (n > bestCount) { bestCount = n; best = key; }
            }
            return new double[] { ((best & 63) << 2) + 2, (((best >> 6) & 63) << 2) + 2, (((best >> 12) & 63) << 2) + 2 };
        }

        /// <summary>Writes the profile's icon and removes the ones with its earlier colours.</summary>
        public static void WriteFor(Profile p, ClaudeInstall claude)
        {
            if (claude == null || !Write(claude.Exe, p.Tile, p.IconFile)) return;
            foreach (string old in Directory.GetFiles(Path.GetDirectoryName(p.IconFile), p.Id + "-??????.ico"))
                if (!string.Equals(old, p.IconFile, StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>Writes all icon sizes for one profile into a single .ico file.</summary>
        public static bool Write(string claudeExe, Color tile, string icoFile)
        {
            var frames = new List<byte[]>();
            var sizes = new List<int>();
            foreach (int size in Sizes)
            {
                using (Bitmap original = Extract(claudeExe, size))
                {
                    if (original == null) continue;
                    using (Bitmap coloured = Recolour(original, tile))
                    using (var ms = new MemoryStream())
                    {
                        coloured.Save(ms, ImageFormat.Png);
                        frames.Add(ms.ToArray());
                        sizes.Add(size);
                    }
                }
            }
            if (frames.Count == 0) return false;

            Directory.CreateDirectory(Path.GetDirectoryName(icoFile));
            using (var fs = new FileStream(icoFile, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)frames.Count);
                int offset = 6 + 16 * frames.Count;
                for (int i = 0; i < frames.Count; i++)
                {
                    byte s = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(s); w.Write(s); w.Write((byte)0); w.Write((byte)0);
                    w.Write((ushort)1); w.Write((ushort)32);
                    w.Write(frames[i].Length); w.Write(offset);
                    offset += frames[i].Length;
                }
                foreach (byte[] f in frames) w.Write(f);
            }
            return true;
        }
    }
}
