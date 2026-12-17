using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    // Header strip: drawer toggle on the left, note actions on the right.
    class TopBar : Control
    {
        internal Action<string> Act;
        internal ToolTip Tip;
        static readonly string[] Ids = { "code", "img", "set" };
        static readonly string[] Hints =
        {
            "New code file (Ctrl+Shift+N)",
            "Insert image",
            "Settings and save options"
        };
        readonly Rectangle[] rects = new Rectangle[Ids.Length];
        Rectangle listRect;
        int hot = -2;   // -2 = nothing, -1 = list toggle, otherwise a right button
        int down = -2;

        // Icons fade out while typing and come back when the mouse moves.
        float alpha = 1f, target = 1f;
        readonly Timer fade;

        public TopBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            TabStop = false;
            fade = new Timer();
            fade.Interval = 16;
            fade.Tick += delegate
            {
                float step = target < alpha ? 0.08f : 0.2f;   // fade out slowly, back in quickly
                alpha = target < alpha ? Math.Max(target, alpha - step) : Math.Min(target, alpha + step);
                if (alpha == target) fade.Stop();
                Invalidate();
            };
        }

        internal void Dim(bool dim)
        {
            float t = dim ? 0f : 1f;
            if (t == target) return;
            target = t;
            fade.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) fade.Dispose();
            base.Dispose(disposing);
        }

        float Sc { get { return DeviceDpi / 96f; } }

        internal void Relayout()
        {
            float s = Sc;
            int b = (int)Math.Round(28 * s);
            int gap = (int)Math.Round(8 * s);
            int inset = (int)Math.Round(14 * s);
            int y = Math.Max(0, (Height - b) / 2);
            listRect = new Rectangle(inset, y, b, b);
            int x = Width - inset - b;
            for (int i = Ids.Length - 1; i >= 0; i--)
            {
                rects[i] = new Rectangle(x, y, b, b);
                x -= b + gap;
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
        }

        // -1 = list toggle, 0..2 = right buttons, -2 = nothing
        int Hit(Point p)
        {
            if (listRect.Width > 0 && listRect.Contains(p)) return -1;
            for (int i = 0; i < rects.Length; i++)
                if (rects[i].Width > 0 && rects[i].Contains(p)) return i;
            return -2;
        }

        void SyncTip()
        {
            if (Tip == null) return;
            Tip.SetToolTip(this, hot == -1 ? "Notes" : (hot >= 0 ? Hints[hot] : ""));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot) { hot = h; Invalidate(); SyncTip(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hot != -2) { hot = -2; Invalidate(); SyncTip(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = Hit(e.Location); if (down != -2) Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int up = Hit(e.Location);
            if (e.Button == MouseButtons.Left && up == down && up != -2 && Act != null)
                Act(up == -1 ? "list" : Ids[up]);
            down = -2;
            Invalidate();
        }

        // Shared by the drawer header so the toggle reads identically on both sides.
        // Bare icons: no outline at rest, a soft fill only on hover / press.
        internal static void PaintBox(Graphics g, Rectangle r, bool on, bool press, float s)
        {
            if (!on && !press) return;
            using (var path = Theme.Round(r, (int)Math.Round(8 * s)))
            using (var b = new SolidBrush(press ? Theme.PressBg : Theme.HoverBg))
                g.FillPath(b, path);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
            if (alpha <= 0f && hot == -2) return;

            float s = Sc;
            if (listRect.Width > 0)
            {
                bool on = (hot == -1);
                PaintBox(g, listRect, on, on && down == -1, s);
                Glyph.List(g, listRect, Theme.Mix(Theme.Bg, on ? Theme.Text : Theme.Muted, on ? 1f : alpha), s);
            }
            for (int i = 0; i < rects.Length; i++)
            {
                var r = rects[i];
                if (r.Width <= 0) continue;
                bool on = (i == hot);
                bool press = (on && down == i);
                PaintBox(g, r, on, press, s);
                var fg = Theme.Mix(Theme.Bg, (on || press) ? Theme.Text : Theme.Muted, (on || press) ? 1f : alpha);
                if (Ids[i] == "set") Glyph.Sliders(g, r, fg, s);
                else if (Ids[i] == "code") Glyph.Code(g, r, fg, s);
                else Glyph.Picture(g, r, fg, s);
            }
        }
    }

    class Item
    {
        internal string Id;
        internal string Text;
        internal Rectangle R;
        internal Item(string id, string text)
        {
            Id = id;
            Text = text;
        }
    }

    // Selection toolbar: square icon buttons in three groups (inline marks, blocks,
    // link), live active states, shortcut tooltips.
    class Popover : Control
    {
        internal readonly List<Item> Items = new List<Item>();
        internal Action<string> Act;
        internal ToolTip Tip;
        internal byte Active;           // inline flags fully applied to the selection
        internal string Block = "";     // block kind of the first selected line: h l t q
        int hot = -1, down = -1;

        static readonly string[] Ids = { "b", "i", "s", "c", "m", "|", "h", "l", "t", "q", "|", "k" };
        static readonly string[] Hints =
        {
            "Bold  Ctrl+B", "Italic  Ctrl+I", "Strikethrough  Ctrl+Shift+X", "Code  Ctrl+E",
            "Highlight  Ctrl+Shift+H", "", "Heading  Ctrl+H", "List  Ctrl+Shift+L",
            "Checklist  Ctrl+Enter", "Quote", "", "Link  Ctrl+K"
        };

        public Popover()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            Visible = false;
            TabStop = false;
        }

        internal void Relayout()
        {
            float s = DeviceDpi / 96f;
            int b = (int)Math.Round(28 * s);
            int gap = (int)Math.Round(2 * s);
            int sep = (int)Math.Round(9 * s);
            int pad = (int)Math.Round(5 * s);
            Items.Clear();
            int x = pad;
            for (int i = 0; i < Ids.Length; i++)
            {
                var it = new Item(Ids[i], Hints[i]);
                if (Ids[i] == "|")
                {
                    it.R = new Rectangle(x - gap + sep / 2, pad, 1, b);
                    x += sep - gap;
                }
                else
                {
                    it.R = new Rectangle(x, pad, b, b);
                    x += b + gap;
                }
                Items.Add(it);
            }
            Width = x - gap + pad;
            Height = b + pad * 2;
            Invalidate();
        }

        int Hit(Point p)
        {
            for (int i = 0; i < Items.Count; i++)
                if (Items[i].Id != "|" && Items[i].R.Contains(p)) return i;
            return -1;
        }

        static byte FlagOf(string id)
        {
            switch (id)
            {
                case "b": return 1;
                case "i": return 2;
                case "s": return 4;
                case "c": return 8;
                case "m": return 32;
            }
            return 0;
        }

        bool IsActive(string id)
        {
            byte f = FlagOf(id);
            if (f != 0) return (Active & f) != 0;
            return id.Length == 1 && Block == id;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot)
            {
                hot = h;
                Invalidate();
                if (Tip != null) Tip.SetToolTip(this, h >= 0 ? Items[h].Text : "");
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hot != -1) { hot = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { down = Hit(e.Location); Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int up = Hit(e.Location);
            if (e.Button == MouseButtons.Left && up >= 0 && up == down && Act != null)
                Act(Items[up].Id);
            down = -1;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, ClientRectangle);

            float s = DeviceDpi / 96f;
            var all = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(all, (int)Math.Round(10 * s)))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                using (var p = new Pen(Theme.PanelBorder)) g.DrawPath(p, path);
            }

            for (int i = 0; i < Items.Count; i++)
            {
                var it = Items[i];
                if (it.Id == "|")
                {
                    int inset = (int)Math.Round(7 * s);
                    using (var p = new Pen(Theme.PanelBorder))
                        g.DrawLine(p, it.R.X + 0.5f, it.R.Y + inset, it.R.X + 0.5f, it.R.Bottom - inset);
                    continue;
                }
                bool on = i == hot;
                bool press = i == down && on;
                bool act = IsActive(it.Id);
                if (act || on || press)
                {
                    Color fill = press ? Theme.PressBg : (act ? Theme.AccentWash : Theme.HoverPanel);
                    using (var path = Theme.Round(it.R, (int)Math.Round(7 * s)))
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                }
                Color fg = act ? Theme.Accent : (on ? Theme.TextBright : Theme.Label);
                DrawIcon(g, it, fg, s);
            }
        }

        void DrawIcon(Graphics g, Item it, Color fg, float s)
        {
            var r = it.R;
            switch (it.Id)
            {
                case "b": Letter(g, r, "B", FontStyle.Bold, fg); break;
                case "i": Letter(g, r, "I", FontStyle.Italic, fg); break;
                case "s": Letter(g, r, "S", FontStyle.Strikeout, fg); break;
                case "h": Letter(g, r, "H", FontStyle.Bold, fg); break;
                case "c": Glyph.Code(g, r, fg, s); break;
                case "l": Glyph.Bullets(g, r, fg, s); break;
                case "t": Glyph.Task(g, r, fg, s); break;
                case "q": Glyph.Quote(g, r, fg, s); break;
                case "k": Glyph.Link(g, r, fg, s); break;
                case "m":
                    // Highlighter: a letter on a soft amber swatch.
                    var sw = new Rectangle(r.X + (int)Math.Round(6 * s), r.Y + (int)Math.Round(6 * s),
                        r.Width - (int)Math.Round(12 * s), r.Height - (int)Math.Round(12 * s));
                    using (var path = Theme.Round(sw, (int)Math.Round(3 * s)))
                    using (var b = new SolidBrush(Theme.HiBg)) g.FillPath(b, path);
                    Letter(g, r, "A", FontStyle.Regular, Theme.Mix(Theme.HiText, fg, 0.3f));
                    break;
            }
        }

        static readonly Dictionary<FontStyle, Font> Fonts = new Dictionary<FontStyle, Font>();

        void Letter(Graphics g, Rectangle r, string t, FontStyle fs, Color c)
        {
            Font f;
            if (!Fonts.TryGetValue(fs, out f))
            {
                f = new Font("Segoe UI", 10.5f, fs, GraphicsUnit.Point);
                Fonts[fs] = f;
            }
            using (var b = new SolidBrush(c))
            using (var sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                g.DrawString(t, f, b, new RectangleF(r.X, r.Y + 0.5f, r.Width, r.Height), sf);
            }
        }
    }

    // Quiet notice at the bottom of the editor with an optional action ("Undo").
    // Fades in, holds, fades out; replaces MessageBox for everything non-blocking.
    class Toast : Control
    {
        string text = "", action = "";
        Action onAction;
        Rectangle actRect;
        bool actHot;
        float alpha;
        int holdTicks;
        readonly Timer timer;

        public Toast()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            Visible = false;
            TabStop = false;
            timer = new Timer();
            timer.Interval = 16;
            timer.Tick += delegate { Step(); };
        }

        float Sc { get { return DeviceDpi / 96f; } }

        internal void Show(string message, string actionText, Action act, int seconds)
        {
            text = message ?? "";
            action = actionText ?? "";
            onAction = act;
            holdTicks = Math.Max(1, seconds) * 60;
            float s = Sc;
            int tw = TextRenderer.MeasureText(text, Theme.UiFont, new Size(int.MaxValue, 40), TextFormatFlags.NoPadding).Width;
            int aw = action.Length == 0 ? 0 : TextRenderer.MeasureText(action, Theme.UiFont, new Size(int.MaxValue, 40), TextFormatFlags.NoPadding).Width;
            int pad = (int)Math.Round(16 * s);
            int gap = action.Length == 0 ? 0 : (int)Math.Round(22 * s);
            Size = new Size(pad + tw + gap + aw + pad, (int)Math.Round(36 * s));
            actRect = action.Length == 0 ? Rectangle.Empty
                : new Rectangle(Width - pad - aw - (int)Math.Round(6 * s), 0, aw + (int)Math.Round(12 * s), Height);
            if (Parent != null)
            {
                Location = new Point((Parent.ClientSize.Width - Width) / 2,
                    Parent.ClientSize.Height - Height - (int)Math.Round(22 * s));
            }
            alpha = 0f;
            Visible = true;
            BringToFront();
            timer.Start();
            Invalidate();
        }

        internal void Dismiss() { holdTicks = 0; timer.Start(); }

        void Step()
        {
            if (holdTicks > 0 && alpha < 1f) alpha = Math.Min(1f, alpha + 0.12f);
            else if (holdTicks > 0) { if (!actHot) holdTicks--; }
            else
            {
                alpha -= 0.08f;
                if (alpha <= 0f) { alpha = 0f; timer.Stop(); Visible = false; onAction = null; return; }
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool h = actRect.Contains(e.Location);
            if (h != actHot) { actHot = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (actHot) { actHot = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (actRect.Contains(e.Location) && onAction != null)
            {
                var a = onAction;
                onAction = null;
                Dismiss();
                a();
            }
            else Dismiss();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
            float s = Sc;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(r, (int)Math.Round(10 * s)))
            {
                using (var b = new SolidBrush(Theme.Mix(Theme.Bg, Theme.Panel, alpha))) g.FillPath(b, path);
                using (var p = new Pen(Theme.Mix(Theme.Bg, Theme.PanelBorder, alpha))) g.DrawPath(p, path);
            }
            int pad = (int)Math.Round(16 * s);
            TextRenderer.DrawText(g, text, Theme.UiFont, new Rectangle(pad, 0, Width - pad, Height),
                Theme.Mix(Theme.Bg, Theme.Text, alpha),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            if (!actRect.IsEmpty)
            {
                if (actHot)
                    using (var path = Theme.Round(Rectangle.Inflate(actRect, 0, -(int)Math.Round(6 * s)), (int)Math.Round(6 * s)))
                    using (var b = new SolidBrush(Theme.Mix(Theme.Bg, Theme.AccentWash, alpha))) g.FillPath(b, path);
                TextRenderer.DrawText(g, action, Theme.UiFont, actRect, Theme.Mix(Theme.Bg, Theme.Accent, alpha),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }
}
