using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Draws the Sharp mark: a lone leaning '#' in white.
//   mark.ico / sharp-N.png  : no background, used inside the app (window title bar)
//   app.ico                 : the mark on the dark square, used for the exe and taskbar
// Usage: mkmark <app.ico> <mark.ico> <pngDir> [preview.png]
static class MkMark
{
    static readonly Color Page = Color.FromArgb(16, 18, 21);
    static readonly Color Edge = Color.FromArgb(52, 56, 62);
    static readonly Color Accent = Color.White;
    static readonly int[] Sizes = { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256 };

    static int R(double v) { return (int)Math.Round(v, MidpointRounding.AwayFromZero); }

    static void Hash(Graphics g, int n, bool background)
    {
        // 'w' is the full width including the lean; the mark is centred on the canvas.
        double fill = background ? (n <= 20 ? 0.70 : 0.62) : 0.75;
        int w = R(n * fill);
        int lean = n <= 32 ? 2 : R(w * 0.14);
        int s = w - lean;                       // width of one horizontal bar
        int h = background ? s : Math.Min(n - 1, R(s * 1.08));
        int t = Math.Max(1, R(s * 0.15));
        if (n <= 32) t = Math.Max(2, t);
        int ox = (n - w) / 2;                   // leftmost pixel (bottom of the lean)
        int oy = (n - h) / 2;

        // Stroke positions, measured on the unslanted '#'.
        int v1 = R(s * 0.27 - t / 2.0), v2 = R(s * 0.73 - t / 2.0);
        int h1 = R(h * 0.31 - t / 2.0), h2 = R(h * 0.69 - t / 2.0);

        using (var brush = new SolidBrush(Accent))
        {
            if (n <= 32)
            {
                // Whole-pixel lean: one pixel per section, with each jog hidden inside a
                // horizontal bar, so the strokes stay sharp and unbroken.
                g.SmoothingMode = SmoothingMode.None;
                foreach (int v in new[] { v1, v2 })
                {
                    g.FillRectangle(brush, ox + v + 2, oy, t, h1 + 1);
                    g.FillRectangle(brush, ox + v + 1, oy + h1, t, h2 - h1 + 1);
                    g.FillRectangle(brush, ox + v, oy + h2, t, h - h2);
                }
                g.FillRectangle(brush, ox + 1, oy + h1, s, t);
                g.FillRectangle(brush, ox, oy + h2, s, t);
            }
            else
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                Func<float, float> shift = y => lean * (1f - y / h);
                // One path with winding fill, so overlaps leave no seams.
                using (var path = new GraphicsPath(FillMode.Winding))
                {
                    foreach (int v in new[] { v1, v2 })
                        path.AddPolygon(new[] {
                            new PointF(ox + v + lean, oy), new PointF(ox + v + t + lean, oy),
                            new PointF(ox + v + t, oy + h), new PointF(ox + v, oy + h) });
                    foreach (int y in new[] { h1, h2 })
                        path.AddPolygon(new[] {
                            new PointF(ox + shift(y), oy + y), new PointF(ox + s + shift(y), oy + y),
                            new PointF(ox + s + shift(y + t), oy + y + t), new PointF(ox + shift(y + t), oy + y + t) });
                    g.FillPath(brush, path);
                }
            }
        }
    }

    static Bitmap Draw(int n, bool background)
    {
        var b = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.Transparent);
            if (background)
            {
                using (var br = new SolidBrush(Page)) g.FillRectangle(br, 0, 0, n, n);
                using (var p = new Pen(Edge, Math.Max(1, R(n / 64.0))) { Alignment = PenAlignment.Inset })
                    g.DrawRectangle(p, 0, 0, n - 1, n - 1);
            }
            Hash(g, n, background);
        }
        return b;
    }

    static byte[] Png(int n, bool background)
    {
        using (var bmp = Draw(n, background))
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    static void WriteIco(string path, bool background)
    {
        var pngs = new List<byte[]>();
        foreach (int n in Sizes) pngs.Add(Png(n, background));
        using (var w = new BinaryWriter(new FileStream(path, FileMode.Create)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)Sizes.Length);
            int off = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                int n = Sizes[i];
                w.Write((byte)(n >= 256 ? 0 : n)); w.Write((byte)(n >= 256 ? 0 : n));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(off);
                off += pngs[i].Length;
            }
            foreach (var p in pngs) w.Write(p);
        }
    }

    static void Main(string[] a)
    {
        WriteIco(a[0], true);
        WriteIco(a[1], false);
        Directory.CreateDirectory(a[2]);
        foreach (int n in Sizes) File.WriteAllBytes(Path.Combine(a[2], "sharp-" + n + ".png"), Png(n, false));
        if (a.Length < 4) return;
        // Preview: transparent mark (top, on caption grey) and background icon (bottom),
        // small sizes magnified without smoothing.
        using (var sheet = new Bitmap(1060, 540))
        using (var g = Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(32, 34, 38));
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            for (int row = 0; row < 2; row++)
            {
                int x = 10, y = 10 + row * 270;
                foreach (int n in new[] { 16, 20, 24, 32, 48, 256 })
                {
                    int zoom = n == 256 ? 1 : (n <= 24 ? 6 : (n == 32 ? 5 : 4));
                    using (var bmp = Draw(n, row == 1))
                        g.DrawImage(bmp, new Rectangle(x, y, n * zoom, n * zoom));
                    x += n * zoom + 14;
                }
            }
            sheet.Save(a[3], ImageFormat.Png);
        }
    }
}
