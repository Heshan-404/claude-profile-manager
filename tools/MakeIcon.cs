using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Draws the program's own icon: two app tiles on a taskbar, the front one open.
internal static class MakeIcon
{
    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath(); float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }

    static Bitmap Draw(int s)
    {
        const int over = 4; int big = s * over;
        using (var b = new Bitmap(big, big, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.ScaleTransform(big / 256f, big / 256f);
                Color ink = Color.FromArgb(0x12, 0x35, 0x32), mint = Color.FromArgb(0x3F, 0xBF, 0xAE), white = Color.FromArgb(0xF6, 0xFB, 0xFA);
                using (var p = Round(8, 8, 240, 240, 54)) using (var f = new SolidBrush(ink)) g.FillPath(f, p);
                using (var p = Round(42, 50, 104, 104, 26)) using (var f = new SolidBrush(mint)) g.FillPath(f, p);
                using (var p = Round(98, 72, 124, 124, 34)) using (var f = new SolidBrush(ink)) g.FillPath(f, p);
                using (var p = Round(110, 84, 100, 100, 25)) using (var f = new SolidBrush(white)) g.FillPath(f, p);
                using (var p = Round(130, 201, 60, 16, 8)) using (var f = new SolidBrush(mint)) g.FillPath(f, p);
            }
            var o = new Bitmap(s, s, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingMode = CompositingMode.SourceCopy; g.DrawImage(b, new Rectangle(0, 0, s, s), 0, 0, big, big, GraphicsUnit.Pixel); }
            return o;
        }
    }

    static void Main(string[] a)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 }; var frames = new List<byte[]>();
        foreach (int s in sizes) using (var b = Draw(s)) using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Png); frames.Add(m.ToArray()); }
        using (var w = new BinaryWriter(File.Create(a[0])))
        {
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length); int at = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) { byte s = (byte)(sizes[i] % 256); w.Write(s); w.Write(s); w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)32); w.Write(frames[i].Length); w.Write(at); at += frames[i].Length; }
            foreach (var f in frames) w.Write(f);
        }
        if (a.Length > 1) using (var b = Draw(256)) b.Save(a[1], ImageFormat.Png);
    }
}
