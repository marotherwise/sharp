using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    static class Theme
    {
        internal static readonly Color Bg = Color.FromArgb(16, 18, 21);
        internal static readonly Color Panel = Color.FromArgb(23, 25, 29);
        internal static readonly Color PanelBorder = Color.FromArgb(42, 43, 47);
        internal static readonly Color HoverBg = Color.FromArgb(28, 30, 33);
        internal static readonly Color HoverPanel = Color.FromArgb(36, 38, 42);
        internal static readonly Color PressBg = Color.FromArgb(31, 33, 37);
        internal static readonly Color RowSel = Color.FromArgb(23, 27, 32);
        internal static readonly Color Text = Color.FromArgb(230, 231, 233);
        internal static readonly Color TextBright = Color.FromArgb(246, 247, 249);
        internal static readonly Color Muted = Color.FromArgb(138, 143, 152);
        internal static readonly Color Faint = Color.FromArgb(94, 99, 107);
        internal static readonly Color Accent = Color.FromArgb(143, 211, 255);
        internal static readonly Color AccentWash = Color.FromArgb(34, 43, 51);
        internal static readonly Color Hairline = Color.FromArgb(33, 35, 38);
        internal static readonly Color BtnBorder = Color.FromArgb(40, 42, 45);
        internal static readonly Color BtnBorderHot = Color.FromArgb(56, 58, 62);
        internal static readonly Color Label = Color.FromArgb(185, 189, 195);
        internal static readonly Color Danger = Color.FromArgb(224, 138, 138);
        internal static readonly Color Ok = Color.FromArgb(146, 205, 160);
        internal static readonly Color HiBg = Color.FromArgb(58, 52, 36);       // swatch: the wash over Bg
        internal static readonly Color SelWash = Color.FromArgb(120, 165, 210);  // selection, laid on at low alpha
        internal static readonly Color HiWash = Color.FromArgb(225, 190, 110);   // ==highlight==, same way
        internal static readonly Color CodeWash = Color.FromArgb(160, 185, 215); // `code` and ``` blocks
        internal static readonly Color HiText = Color.FromArgb(252, 240, 205);
        // Code in a ``` block that names its language.
        internal static readonly Color CodeText = Color.FromArgb(214, 219, 226);
        internal static readonly Color CodeKeyword = Color.FromArgb(203, 166, 247);
        internal static readonly Color CodeType = Color.FromArgb(240, 212, 150);
        internal static readonly Color CodeString = Color.FromArgb(166, 214, 150);
        internal static readonly Color CodeComment = Color.FromArgb(112, 120, 132);
        internal static readonly Color CodeNumber = Color.FromArgb(247, 178, 135);
        internal static readonly Color CodeFunc = Accent;
        internal static readonly Color CodeRemoved = Danger;
        internal static readonly Font UiFont = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        static readonly Dictionary<int, Font> EditorFonts = new Dictionary<int, Font>();

        internal static Font EditorFont(int px, FontStyle fs)
        {
            int key = px * 16 + (int)fs;
            Font f;
            if (!EditorFonts.TryGetValue(key, out f))
            {
                f = new Font("Consolas", px, fs, GraphicsUnit.Pixel);
                EditorFonts[key] = f;
            }
            return f;
        }

        // Consolas has no Arabic or Hebrew letters; right-to-left text is set in Segoe UI,
        // which has both, a touch larger so it reads at the same weight as the Latin.
        internal static Font RtlFont(int px, FontStyle fs)
        {
            int key = -(px * 16 + (int)fs) - 1;
            Font f;
            if (!EditorFonts.TryGetValue(key, out f))
            {
                f = new Font("Segoe UI", (int)Math.Round(px * 1.1), fs, GraphicsUnit.Pixel);
                EditorFonts[key] = f;
            }
            return f;
        }

        static readonly Dictionary<string, Font> UiFonts = new Dictionary<string, Font>();

        internal static Font Ui(float pt, FontStyle fs = FontStyle.Regular)
        {
            string key = pt + "/" + (int)fs;
            Font f;
            if (!UiFonts.TryGetValue(key, out f))
            {
                f = new Font("Segoe UI", pt, fs, GraphicsUnit.Point);
                UiFonts[key] = f;
            }
            return f;
        }

        // Two icons, both read from the exe's own resources (never the shell's icon
        // cache): the bare mark for the title bar, and the one on its dark square for
        // the taskbar and Alt+Tab.
        static Icon markIcon, tileIcon;
        internal static Icon AppIcon
        {
            get { return markIcon ?? (markIcon = Embedded("Sharp.mark.ico", SystemInformation.SmallIconSize)); }
        }

        static Icon Embedded(string name, Size size)
        {
            try
            {
                using (var st = typeof(Theme).Assembly.GetManifestResourceStream(name))
                    if (st != null) return new Icon(st, size);
            }
            catch { }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { return null; }
        }

        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        static extern IntPtr SendIcon(IntPtr hwnd, int msg, IntPtr which, IntPtr icon);

        // Form.Icon sets both sizes at once, so the large one is replaced afterwards.
        internal static void TaskbarIcon(IntPtr hwnd)
        {
            const int WM_SETICON = 0x80, ICON_BIG = 1;
            if (tileIcon == null) tileIcon = Embedded("Sharp.app.ico", SystemInformation.IconSize);
            if (tileIcon != null) SendIcon(hwnd, WM_SETICON, (IntPtr)ICON_BIG, tileIcon.Handle);
        }

        internal static Color Mix(Color a, Color b, float t)
        {
            if (t <= 0) return a;
            if (t >= 1) return b;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        // Dark title bar painted in the window's own background so the caption and the
        // body read as one surface (caption/border/text colours need Windows 11).
        internal static void DarkCaption(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref on, 4);
                int cap = ColorRef(Bg), border = ColorRef(Hairline), text = ColorRef(Muted);
                DwmSetWindowAttribute(hwnd, 35, ref cap, 4);      // DWMWA_CAPTION_COLOR
                DwmSetWindowAttribute(hwnd, 34, ref border, 4);   // DWMWA_BORDER_COLOR
                DwmSetWindowAttribute(hwnd, 36, ref text, 4);     // DWMWA_TEXT_COLOR
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmFlush();
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);

        // A window is kept off the screen (cloaked) whenever it appears, until every control
        // in it has painted and the screen has that picture: otherwise its controls can show
        // white for a moment. Cloak when the handle is made or before Show; Reveal once shown.
        internal static void Cloak(IntPtr hwnd, bool on)
        {
            int v = on ? 1 : 0;
            try { DwmSetWindowAttribute(hwnd, 13, ref v, 4); } catch { }   // DWMWA_CLOAK
        }

        // Layout and paint messages already queued run first; then everything paints now,
        // the compositor catches up, and the window is shown.
        internal static void Reveal(Form f)
        {
            f.BeginInvoke(new Action(delegate
            {
                if (f.IsDisposed) return;
                RedrawWindow(f.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x4 | 0x400 | 0x80 | 0x100);   // invalidate, erase, frame, children, now
                try { DwmFlush(); } catch { }
                Cloak(f.Handle, false);
            }));
        }

        internal static GraphicsPath RoundF(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        internal static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            if (rad <= 0 || r.Width <= 0 || r.Height <= 0) { p.AddRectangle(r); return p; }
            int d = rad * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // Toolbar icons, drawn by hand so they stay crisp at any DPI.
    static class Glyph
    {
        // 1.5 px strokes with round caps on a 16 px grid, so every icon has the same weight.
        static Pen Stroke(Color c, float s)
        {
            var p = new Pen(c, Math.Max(1f, 1.5f * s));
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }

        internal static void Plus(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float half = 5f * s;
            using (var p = Stroke(c, s))
            {
                g.DrawLine(p, cx - half, cy, cx + half, cy);
                g.DrawLine(p, cx, cy - half, cx, cy + half);
            }
        }

        internal static void Cross(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float d = 3.5f * s;
            using (var p = Stroke(c, s))
            {
                g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(p, cx - d, cy + d, cx + d, cy - d);
            }
        }

        // A push pin leaning right: square head, cross bar, needle. Filled when pinned.
        internal static void Pin(Graphics g, Rectangle r, Color c, float s, bool filled)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(cx, cy);
            g.RotateTransform(40);
            using (var p = Stroke(c, s))
            {
                var head = new RectangleF(-2.5f * s, -6f * s, 5f * s, 4.5f * s);
                if (filled) using (var b = new SolidBrush(c)) g.FillRectangle(b, head);
                g.DrawRectangle(p, head.X, head.Y, head.Width, head.Height);
                g.DrawLine(p, -4.5f * s, -1.5f * s, 4.5f * s, -1.5f * s);
                g.DrawLine(p, 0, -1.5f * s, 0, 5.5f * s);
            }
            g.Restore(state);
        }

        static Pen Chevron(Color c, float s) { return Stroke(c, s); }

        // A small chevron pointing up, down or right.
        internal static void Arrow(Graphics g, Rectangle r, Color c, float s, int dir)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float d = 3.5f * s;
            using (var p = Chevron(c, s))
            {
                if (dir < 0) g.DrawLines(p, new PointF[] { new PointF(cx - d, cy + d / 2), new PointF(cx, cy - d / 2), new PointF(cx + d, cy + d / 2) });
                else if (dir > 0) g.DrawLines(p, new PointF[] { new PointF(cx - d, cy - d / 2), new PointF(cx, cy + d / 2), new PointF(cx + d, cy - d / 2) });
                else g.DrawLines(p, new PointF[] { new PointF(cx - d / 2, cy - d), new PointF(cx + d / 2, cy), new PointF(cx - d / 2, cy + d) });
            }
        }

        // Bulleted list: three dots with lines.
        internal static void Bullets(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (var p = Stroke(c, s))
            using (var b = new SolidBrush(c))
                for (int i = -1; i <= 1; i++)
                {
                    float y = cy + i * 4.5f * s;
                    float d = 2.2f * s;
                    g.FillEllipse(b, cx - 6f * s - d / 2, y - d / 2, d, d);
                    g.DrawLine(p, cx - 2.5f * s, y, cx + 6.5f * s, y);
                }
        }

        // Checkbox with a tick.
        internal static void Task(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float h = 6f * s;
            using (var p = Stroke(c, s))
            {
                using (var path = Theme.Round(new Rectangle((int)(cx - h), (int)(cy - h), (int)(2 * h), (int)(2 * h)), (int)Math.Round(3 * s)))
                    g.DrawPath(p, path);
                g.DrawLines(p, new PointF[]
                {
                    new PointF(cx - 3f * s, cy + 0.2f * s),
                    new PointF(cx - 0.8f * s, cy + 2.6f * s),
                    new PointF(cx + 3.4f * s, cy - 2.4f * s)
                });
            }
        }

        // Quote: a bar and two lines.
        internal static void Quote(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (var p = Stroke(c, s))
            {
                g.DrawLine(p, cx - 6f * s, cy - 5.5f * s, cx - 6f * s, cy + 5.5f * s);
                g.DrawLine(p, cx - 2f * s, cy - 3f * s, cx + 6f * s, cy - 3f * s);
                g.DrawLine(p, cx - 2f * s, cy + 1f * s, cx + 6f * s, cy + 1f * s);
                g.DrawLine(p, cx - 2f * s, cy + 5f * s, cx + 3f * s, cy + 5f * s);
            }
        }

        // Link: two interlocked rounded links on a diagonal.
        internal static void Link(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (var p = Stroke(c, s))
            {
                var st = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(-45);
                float w = 7.5f * s, h = 5f * s;
                using (var a = Theme.RoundF(new RectangleF(-w + 0.5f * s, -h / 2, w, h), h / 2))
                    g.DrawPath(p, a);
                using (var b = Theme.RoundF(new RectangleF(-0.5f * s, -h / 2, w, h), h / 2))
                    g.DrawPath(p, b);
                g.Restore(st);
            }
        }

        // Code: angle brackets.
        internal static void Code(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (var p = Stroke(c, s))
            {
                g.DrawLines(p, new PointF[] { new PointF(cx - 2.5f * s, cy - 4.5f * s), new PointF(cx - 7f * s, cy), new PointF(cx - 2.5f * s, cy + 4.5f * s) });
                g.DrawLines(p, new PointF[] { new PointF(cx + 2.5f * s, cy - 4.5f * s), new PointF(cx + 7f * s, cy), new PointF(cx + 2.5f * s, cy + 4.5f * s) });
            }
        }

        // Three even lines, 14 px wide including the round caps: the drawer toggle.
        internal static void List(Graphics g, Rectangle r, Color c, float s)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float half = 6.25f * s;
            float step = 5f * s;
            using (var p = Stroke(c, s))
            {
                for (int i = -1; i <= 1; i++)
                    g.DrawLine(p, cx - half, cy + i * step, cx + half, cy + i * step);
            }
        }

        // A drawn as strokes with a small minus / plus badge at its waist, centred as one group.
        internal static void Size(Graphics g, Rectangle r, bool plus, Color c, float s)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float top = cy - 6f * s;
            float bottom = cy + 5.5f * s;
            float apexX = cx - 2.5f * s;
            float foot = 4.5f * s;
            using (var p = Stroke(c, s))
            {
                g.DrawLine(p, apexX, top, apexX - foot, bottom);
                g.DrawLine(p, apexX, top, apexX + foot, bottom);
                float barY = cy + 0.6f * s;
                float t = (barY - top) / (bottom - top);
                g.DrawLine(p, apexX - foot * t, barY, apexX + foot * t, barY);

                float bx = cx + 5.5f * s;
                float by = cy + 1.2f * s;
                float bh = 2.5f * s;
                g.DrawLine(p, bx - bh, by, bx + bh, by);
                if (plus) g.DrawLine(p, bx, by - bh, bx, by + bh);
            }
        }

        // Picture: rounded frame, mountain range, small sun.
        internal static void Picture(Graphics g, Rectangle r, Color c, float s)
        {
            int pad = (int)Math.Round(6 * s);
            var inner = Rectangle.Inflate(r, -pad, -pad);
            if (inner.Width < 10 || inner.Height < 10) return;
            using (var p = Stroke(c, s))
            using (var frame = Theme.Round(inner, (int)Math.Round(2.5 * s)))
                g.DrawPath(p, frame);
            using (var b = new SolidBrush(c))
            {
                float d = 2.4f * s;
                g.FillEllipse(b, inner.Right - 3.6f * s - d, inner.Top + 3.4f * s, d, d);
            }
            using (var p = Stroke(c, s))
            {
                float baseY = inner.Bottom - 2.6f * s;
                float left = inner.Left + 2.4f * s;
                float right = inner.Right - 2.4f * s;
                float midX = inner.Left + inner.Width * 0.44f;
                float peakY = inner.Top + inner.Height * 0.47f;
                float foot2 = inner.Left + inner.Width * 0.72f;
                float peak2 = inner.Top + inner.Height * 0.64f;
                g.DrawLines(p, new PointF[]
                {
                    new PointF(left, baseY), new PointF(midX, peakY), new PointF(foot2, baseY)
                });
                g.DrawLines(p, new PointF[]
                {
                    new PointF(midX, baseY), new PointF(foot2, peak2), new PointF(right, baseY)
                });
            }
        }

        // Sliders: three 1.5 px rails with small knobs (settings).
        internal static void Sliders(Graphics g, Rectangle r, Color c, float s)
        {
            int pad = (int)Math.Round(6 * s);
            var inner = Rectangle.Inflate(r, -pad, -pad);
            if (inner.Width < 10 || inner.Height < 10) return;
            float knob = 3f * s;
            float y0 = inner.Y + inner.Height / 6f;
            float y1 = inner.Y + inner.Height / 2f;
            float y2 = inner.Y + inner.Height * 5f / 6f;
            using (var pen = Stroke(c, s))
            using (var b = new SolidBrush(c))
            {
                g.DrawLine(pen, inner.X, y0, inner.Right, y0);
                g.DrawLine(pen, inner.X, y1, inner.Right, y1);
                g.DrawLine(pen, inner.X, y2, inner.Right, y2);
                float k1 = inner.X + inner.Width * 0.32f;
                float k2 = inner.X + inner.Width * 0.68f;
                float k3 = inner.X + inner.Width * 0.45f;
                g.FillEllipse(b, k1 - knob / 2, y0 - knob / 2, knob, knob);
                g.FillEllipse(b, k2 - knob / 2, y1 - knob / 2, knob, knob);
                g.FillEllipse(b, k3 - knob / 2, y2 - knob / 2, knob, knob);
            }
        }

    }
}
