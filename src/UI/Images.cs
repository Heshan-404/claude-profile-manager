using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClaudeProfileManager.Core;

namespace ClaudeProfileManager.UI
{
    /// <summary>Icons for the window, made from the installed Claude's own icon.</summary>
    internal static class Images
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();
        private static System.Drawing.Bitmap official;
        private static string officialFrom;

        public static ImageSource For(Profile p, ClaudeInstall claude)
        {
            return p.IsMain ? Official(claude) : Coloured(p.Tile, claude);
        }

        private static bool Read(ClaudeInstall claude)
        {
            if (claude == null) return false;
            if (officialFrom != claude.Exe)
            {
                Cache.Clear();
                officialFrom = claude.Exe;
                official = ProfileIcon.Extract(claude.Exe, 128);
            }
            return official != null;
        }

        public static ImageSource Official(ClaudeInstall claude)
        {
            if (!Read(claude)) return null;
            ImageSource s;
            if (!Cache.TryGetValue("", out s)) Cache[""] = s = From(official);
            return s;
        }

        public static ImageSource Coloured(System.Drawing.Color tile, ClaudeInstall claude)
        {
            if (!Read(claude)) return null;
            string key = tile.R + "," + tile.G + "," + tile.B;
            ImageSource s;
            if (Cache.TryGetValue(key, out s)) return s;
            if (Cache.Count > 60) Cache.Clear(); // dragging the colour slider makes many
            using (System.Drawing.Bitmap b = ProfileIcon.Recolour(official, tile)) Cache[key] = s = From(b);
            return s;
        }

        /// <summary>The icon of another program, for example of a browser.</summary>
        public static ImageSource Of(string program)
        {
            ImageSource s;
            if (Cache.TryGetValue(program, out s)) return s;
            using (System.Drawing.Bitmap b = ProfileIcon.Extract(program, 64)) return Cache[program] = b == null ? null : From(b);
        }

        /// <summary>A small picture from a file, or null when there is none that can be read.</summary>
        public static ImageSource FromFile(string file)
        {
            if (file == null) return null;
            try
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                b.DecodePixelWidth = 64;
                b.UriSource = new System.Uri(file);
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (System.IO.IOException) { return null; }
            catch (System.UnauthorizedAccessException) { return null; }
            catch (System.NotSupportedException) { return null; } // not a picture
        }

        private static ImageSource From(System.Drawing.Bitmap b)
        {
            var area = new System.Drawing.Rectangle(0, 0, b.Width, b.Height);
            BitmapData d = b.LockBits(area, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                BitmapSource s = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgra32, null, d.Scan0, d.Stride * d.Height, d.Stride);
                s.Freeze();
                return s;
            }
            finally { b.UnlockBits(d); }
        }
    }
}
