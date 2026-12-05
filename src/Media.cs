using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Sharp
{
    // Media store: content-addressed files under <data>\media, referenced from
    // markdown as ../media/<sha1>.<ext> (works for a repo with notes/ and media/ siblings).
    static class Media
    {
        internal const int MaxWidth = 680;

        internal static string Dir
        {
            get
            {
                string d = Path.Combine(Program.DataDir, "media");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        internal static string ExtOf(byte[] d)
        {
            if (d == null) return null;
            if (d.Length > 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return ".png";
            if (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8) return ".jpg";
            if (d.Length > 6 && d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46) return ".gif";
            if (d.Length > 2 && d[0] == 0x42 && d[1] == 0x4D) return ".bmp";
            if (d.Length > 12 && d[0] == 0x52 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x46 &&
                d[8] == 0x57 && d[9] == 0x45 && d[10] == 0x42 && d[11] == 0x50) return ".webp";
            return null;
        }

        // Stores the bytes (deduped by SHA-1) and returns the markdown reference.
        internal static string Store(byte[] data)
        {
            string ext = ExtOf(data);
            if (ext == null) return null;
            string hash;
            using (var sha = new SHA1Managed())
                hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            string name = hash + ext;
            try
            {
                string path = Path.Combine(Dir, name);
                if (!File.Exists(path)) File.WriteAllBytes(path, data);
            }
            catch { return null; }
            return "../media/" + name;
        }

        // An image reference may carry a chosen display width as "path|320".
        internal static string RefPath(string r)
        {
            int sep = r == null ? -1 : r.IndexOf('\t');
            if (sep >= 0) return r.Substring(0, sep);
            int w = RefWidth(r);
            return w > 0 ? r.Substring(0, r.LastIndexOf('|')) : r;
        }

        internal static string RefAlt(string r)
        {
            int sep = r == null ? -1 : r.IndexOf('\t');
            if (sep >= 0) return r.Substring(sep + 1);
            int w = RefWidth(r);
            return w > 0 ? "|" + w : "";
        }

        internal static int RefWidth(string r)
        {
            if (string.IsNullOrEmpty(r)) return 0;
            int sep = r.IndexOf('\t');
            if (sep >= 0) return AltToWidth(r.Substring(sep + 1));
            int bar = r.LastIndexOf('|');
            if (bar <= 0 || bar == r.Length - 1) return 0;
            int w;
            return int.TryParse(r.Substring(bar + 1), out w) && w >= 16 && w <= 4000 ? w : 0;
        }

        static readonly Regex AltWidth = new Regex(@"(?:^|\|)\s*(\d{2,4})(?:\s*x\s*\d+)?\s*$", RegexOptions.Compiled);

        // Width from markdown alt text: "|320", "alt|320" or "320x200".
        internal static int AltToWidth(string alt)
        {
            var m = AltWidth.Match(alt ?? "");
            int w;
            return m.Success && int.TryParse(m.Groups[1].Value, out w) && w >= 16 ? w : 0;
        }

        internal static string Resolve(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            string r = reference.Trim().Replace('\\', '/');
            if (r.Length == 0) return null;
            try
            {
                if (Path.IsPathRooted(r)) return null;
                string root = Path.GetFullPath(Dir).TrimEnd(Path.DirectorySeparatorChar);
                string rel = r.Replace('/', Path.DirectorySeparatorChar);
                string file = Path.GetFullPath(Path.Combine(Program.NotesDir, rel));
                if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    file = Path.GetFullPath(Path.Combine(Program.DataDir, rel));
                if (!string.Equals(Path.GetDirectoryName(file), root, StringComparison.OrdinalIgnoreCase) ||
                    !IsImageFile(file) || !File.Exists(file)) return null;
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return null;
                return file;
            }
            catch { }
            return null;
        }

        // Builds a single-picture RTF fragment, or null if undecodable. The picture is laid
        // out at `maxWidth` logical pixels at most and rasterised at the screen's real
        // pixel density (`scale`), so it stays sharp at 125-200 % instead of being
        // stretched; corners are rounded into the editor background.
        internal static string BuildRtf(string path, int maxWidth = MaxWidth, float scale = 1f)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var src = Image.FromStream(fs, false, false))
                {
                    int sw = src.Width, sh = src.Height;
                    if (sw < 1 || sh < 1) return null;
                    if (scale < 1f) scale = 1f;
                    maxWidth = Math.Max(80, maxWidth);
                    // Logical size: never upscale a small image beyond its own pixels.
                    double lw = Math.Min(maxWidth, sw / (double)scale);
                    if (lw < 1) lw = 1;
                    double lh = lw * sh / sw;
                    int dw = Math.Max(1, (int)Math.Round(lw * scale));
                    int dh = Math.Max(1, (int)Math.Round(lh * scale));
                    var bmp = new Bitmap(dw, dh, PixelFormat.Format24bppRgb);
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Theme.Bg);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.CompositingQuality = CompositingQuality.HighQuality;
                            int rad = (int)Math.Round(8 * scale);
                            using (var clip = Theme.Round(new Rectangle(0, 0, dw, dh), rad))
                            using (var scaled = Scaled(src, dw, dh))
                            using (var tb = new TextureBrush(scaled))
                                g.FillPath(tb, clip);
                        }
                        Keep(path, bmp);
                        using (var ms = new MemoryStream())
                        {
                            bmp.Save(ms, ImageFormat.Bmp);
                            byte[] raw = ms.ToArray();
                            if (raw.Length <= 14) return null;
                            int gw = (int)Math.Round(lw * 15), gh = (int)Math.Round(lh * 15);
                            var sb = new StringBuilder(raw.Length * 2 + 160);
                            sb.Append(@"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Consolas;}}\viewkind4\uc1\pard\f0\fs30");
                            sb.Append(@"{\pict\dibitmap0\picw").Append(dw).Append(@"\pich").Append(dh)
                              .Append(@"\picwgoal").Append(gw).Append(@"\pichgoal").Append(gh);
                            int n = 0;
                            for (int i = 14; i < raw.Length; i++)
                            {
                                if (n == 0) sb.Append("\r\n");
                                sb.Append(raw[i].ToString("x2"));
                                if (++n == 128) n = 0;
                            }
                            sb.Append("}}");
                            return sb.ToString();
                        }
                    }
                }
            }
            catch { return null; }
        }

        // The last rendering of each picture, by path and pixel width. RichEdit inverts a
        // picture inside a selection and frames it with its own handles; the editor
        // paints these back over it.
        static readonly Dictionary<string, Bitmap> Rendered = new Dictionary<string, Bitmap>();

        static void Keep(string path, Bitmap b)
        {
            string key = path.ToLowerInvariant() + "|" + b.Width;
            Bitmap old;
            if (Rendered.TryGetValue(key, out old)) old.Dispose();
            else if (Rendered.Count >= 24)
            {
                foreach (var v in Rendered.Values) v.Dispose();
                Rendered.Clear();
            }
            Rendered[key] = b;
        }

        internal static Bitmap RenderedAt(string path, int width)
        {
            Bitmap b;
            return path != null && Rendered.TryGetValue(path.ToLowerInvariant() + "|" + width, out b) ? b : null;
        }

        // High-quality resample used as the texture for the rounded clip.
        static Bitmap Scaled(Image src, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            using (var ia = new ImageAttributes())
            {
                g.Clear(Theme.Bg);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            return b;
        }

        internal static bool IsImageFile(string f)
        {
            string e = (Path.GetExtension(f) ?? "").ToLowerInvariant();
            return e == ".png" || e == ".jpg" || e == ".jpeg" || e == ".gif" || e == ".bmp" || e == ".webp";
        }
    }
}
