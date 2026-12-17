using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Sharp
{
    class NoteEntry
    {
        internal string Title = "";
        internal string Preview = "";
        internal string Body = "";      // plain text folded by Bidi.Fold, for search
        internal DateTime When;
        internal bool Pinned;
    }

    // The sidebar: pinned notes, then the rest newest first. Typing in the search
    // field filters the list; Pick and Remove always get the note's real index.
    class NoteDrawer : Control
    {
        internal Action Add;
        internal Action Toggle;
        internal Func<bool> Sliding;
        internal Action Flip;
        internal Action<int> Pick;
        internal Action<int> Remove;
        internal Action<int> PinToggle;
        internal Action Escape;
        internal ToolTip Tip;
        internal readonly List<string> Titles = new List<string>();
        readonly List<NoteEntry> entries = new List<NoteEntry>();

        class Line { internal int Index = -1; internal int Top, H; }
        readonly List<Line> lines = new List<Line>();
        readonly List<int> order = new List<int>();     // note indexes in display order

        internal int Current;
        int hot = -1, delHot = -1, pinHot = -1, scroll, down = -1, contentH;
        bool addHot, listHot;
        readonly TextBox search;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        const int EM_SETCUEBANNER = 0x1501;

        public NoteDrawer()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            TabStop = false;
            Visible = false;

            search = new TextBox();
            search.BorderStyle = BorderStyle.None;
            search.BackColor = Theme.Panel;
            search.ForeColor = Theme.Text;
            search.Font = Theme.Ui(9.5f);
            search.TextChanged += delegate { scroll = 0; Build(); Invalidate(); };
            search.GotFocus += delegate { Invalidate(); };
            search.LostFocus += delegate { Invalidate(); };
            search.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (order.Count > 0 && Pick != null) Pick(order.Contains(Current) ? Current : order[0]);
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    if (search.Text.Length > 0) search.Text = "";
                    else if (Escape != null) Escape();
                }
                else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
                {
                    e.SuppressKeyPress = true;
                    Step(e.KeyCode == Keys.Down ? 1 : -1);
                }
            };
            search.HandleCreated += delegate { SendMessage(search.Handle, EM_SETCUEBANNER, (IntPtr)1, "Search"); };
            Controls.Add(search);
        }

        float Sc { get { return DeviceDpi / 96f; } }
        int S(float v) { return (int)Math.Round(v * Sc); }
        int HeaderH { get { return S(40); } }
        int SearchH { get { return S(38); } }
        int ListTop { get { return HeaderH + SearchH + S(6); } }
        Rectangle FieldRect { get { return new Rectangle(S(12), HeaderH + S(4), Width - S(24), S(30)); } }
        int Inset { get { return S(22); } }          // text column inside the drawer

        internal Rectangle ListRect
        {
            get
            {
                // Pinned to the window, not the panel: while the drawer slides, its toggle
                // stays exactly over the top bar's, so there is only ever one button.
                int b = S(28);
                return new Rectangle(S(14) - Math.Min(0, Left), (HeaderH - b) / 2, b, b);
            }
        }

        internal Rectangle AddRect
        {
            get
            {
                int b = S(28);
                return new Rectangle(Width - S(12) - b, (HeaderH - b) / 2, b, b);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int h = search.PreferredHeight;
            var f = FieldRect;
            search.Bounds = new Rectangle(f.X + S(10), f.Y + (f.Height - h) / 2, Math.Max(20, f.Width - S(20)), h);
        }

        internal void FocusSearch() { search.Focus(); search.SelectAll(); }

        internal void Fill(List<NoteEntry> list, int current, bool keepScroll)
        {
            entries.Clear();
            entries.AddRange(list);
            Titles.Clear();
            foreach (var e in list) Titles.Add(e.Title);
            Current = current;
            if (!keepScroll) scroll = 0;
            Build();
            Invalidate();
        }

        // An Arabic title or preview reads right to left and sits on the right of its
        // space, as the note itself does; the ellipsis then goes on its left end.
        static TextFormatFlags Dir(TextFormatFlags f, string s)
        {
            if (!Bidi.StartsRtl(s)) return f;
            return (f & ~TextFormatFlags.Left) | TextFormatFlags.Right | TextFormatFlags.RightToLeft;
        }

        static string Stamp(DateTime t)
        {
            if (t == DateTime.MinValue) return "";
            var d = t.Date;
            if (d == DateTime.Today || d == DateTime.Today.AddDays(-1)) return t.ToString("HH:mm");
            if (d > DateTime.Today.AddDays(-7)) return t.ToString("ddd");
            if (d.Year == DateTime.Today.Year) return t.ToString("MMM d");
            return t.ToString("yyyy");
        }

        // Fixed order: newest note first, by when it was created. Editing or opening a
        // note never moves it.
        void Build()
        {
            order.Clear();
            string q = Bidi.Fold(search.Text.Trim(), null);
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (q.Length == 0 || Bidi.Fold(e.Title, null).Contains(q) || e.Body.Contains(q)) order.Add(i);
            }
            order.Reverse();
            // Pinned notes sit on top, in the same newest-first order, with a small gap
            // before the rest.
            var pinned = new List<int>();
            var rest = new List<int>();
            foreach (int i in order) (entries[i].Pinned ? pinned : rest).Add(i);
            order.Clear();
            order.AddRange(pinned);
            order.AddRange(rest);

            lines.Clear();
            int y = 0;
            for (int k = 0; k < order.Count; k++)
            {
                if (k == pinned.Count && pinned.Count > 0 && rest.Count > 0) y += S(10);
                lines.Add(new Line { Index = order[k], Top = y, H = S(48) });
                y += S(48);
            }
            contentH = y;
            if (hot >= lines.Count) hot = -1;
            if (delHot >= lines.Count) delHot = -1;
            ClampScroll();
        }

        internal bool SearchFocused { get { return search.Focused; } }
        internal void ClearSearch() { search.Clear(); }

        void Step(int dir)
        {
            if (order.Count == 0 || Pick == null) return;
            int at = order.IndexOf(Current);
            at = at < 0 ? (dir > 0 ? 0 : order.Count - 1) : Math.Max(0, Math.Min(order.Count - 1, at + dir));
            int selected = order[at];
            Pick(selected);
            EnsureVisible(Current);
            search.Focus();
        }

        int MaxScroll { get { return Math.Max(0, contentH + S(12) - (Height - ListTop)); } }

        void ClampScroll()
        {
            int m = MaxScroll;
            if (scroll > m) scroll = m;
            if (scroll < 0) scroll = 0;
        }

        internal void EnsureVisible(int index)
        {
            foreach (var l in lines)
            {
                if (l.Index != index) continue;
                int view = Height - ListTop;
                if (view <= 0) return;
                if (l.Top - scroll < 0) scroll = l.Top;
                else if (l.Top + l.H - scroll > view) scroll = l.Top + l.H - view;
                ClampScroll();
                Invalidate();
                return;
            }
        }

        int LineAt(Point p)
        {
            if (p.Y < ListTop || p.X < 0 || p.X >= Width) return -1;
            int y = p.Y - ListTop + scroll;
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].Index >= 0 && y >= lines[i].Top && y < lines[i].Top + lines[i].H) return i;
            return -1;
        }

        Rectangle DeleteRect(Line l)
        {
            int b = S(18);
            return new Rectangle(Width - S(14) - b, ListTop + l.Top - scroll + S(15) - b / 2, b, b);
        }

        Rectangle PinRect(Line l)
        {
            var d = DeleteRect(l);
            d.X -= S(24);
            return d;
        }

        void SyncTip()
        {
            if (Tip == null) return;
            Tip.SetToolTip(this, listHot ? "Hide notes  Esc" : (addHot ? "New note  Ctrl+N" : ""));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool lh = ListRect.Contains(e.Location);
            bool ah = AddRect.Contains(e.Location);
            if (lh != listHot || ah != addHot) { listHot = lh; addHot = ah; SyncTip(); Invalidate(); }
            int r = (lh || ah) ? -1 : LineAt(e.Location);
            int d = (r >= 0 && DeleteRect(lines[r]).Contains(e.Location)) ? r : -1;
            int pn = (r >= 0 && PinRect(lines[r]).Contains(e.Location)) ? r : -1;
            if (r != hot || d != delHot || pn != pinHot) { hot = r; delHot = d; pinHot = pn; Invalidate(); }
            Cursor = r >= 0 || lh || ah ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = -1; delHot = -1; pinHot = -1; addHot = false; listHot = false; down = -1;
            SyncTip();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // While the drawer slides its header moves under the pointer: a quick click
            // on the toggle spot can land on + or a row. Mid-slide any click just turns
            // the slide around.
            if (Sliding != null && Sliding()) { down = -1; if (Flip != null) Flip(); return; }
            if (ListRect.Contains(e.Location)) { down = 0; Invalidate(); return; }
            if (AddRect.Contains(e.Location)) { down = 1; Invalidate(); return; }
            if (e.Y >= HeaderH && e.Y < HeaderH + SearchH) { search.Focus(); return; }
            int r = LineAt(e.Location);
            if (r < 0) return;
            if (PinRect(lines[r]).Contains(e.Location)) { if (PinToggle != null) PinToggle(lines[r].Index); return; }
            if (DeleteRect(lines[r]).Contains(e.Location)) { if (Remove != null) Remove(lines[r].Index); return; }
            if (Pick != null) Pick(lines[r].Index);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) { down = -1; return; }
            int was = down;
            down = -1;
            Invalidate();
            if (was == 0 && ListRect.Contains(e.Location)) { if (Toggle != null) Toggle(); }
            else if (was == 1 && AddRect.Contains(e.Location)) { if (Add != null) Add(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (MaxScroll <= 0) return;
            scroll -= Math.Sign(e.Delta) * S(60);
            ClampScroll();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = Sc;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, ClientRectangle);

            // Header: toggle, the word "Notes" with a count, and a plus.
            var list = ListRect;
            // The title stays docked beside the fixed toggle and fades in as the panel
            // arrives, so nothing ever slides under the button.
            Glyph.List(g, list, listHot ? Theme.Text : Theme.Muted, s);
            float t = Width <= 0 ? 1f : Math.Max(0f, Math.Min(1f, 1f + Left / (float)Width));
            t = t * t;
            int titleX = list.Right + S(6);
            // The + rides in with the panel edge; the title never shows past it.
            var clipWas = g.Clip;
            g.SetClip(new Rectangle(0, 0, Math.Max(0, AddRect.Left - S(8)), HeaderH));
            TextRenderer.DrawText(g, "Notes", Theme.Ui(10f, FontStyle.Bold), new Rectangle(titleX, 0, S(80), HeaderH),
                Theme.Mix(Theme.Bg, Theme.Text, t), TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int nw = TextRenderer.MeasureText("Notes", Theme.Ui(10f, FontStyle.Bold), new Size(999, 99), TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, entries.Count.ToString(), Theme.Ui(8.5f), new Rectangle(titleX + nw + S(6), 0, S(40), HeaderH),
                Theme.Mix(Theme.Bg, Theme.Faint, t), TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            g.Clip = clipWas;
            var add = AddRect;
            Glyph.Plus(g, add, addHot ? Theme.TextBright : Theme.Muted, s);

            // Search field: a soft panel; the border lifts while it has focus.
            bool active = search.Focused || search.Text.Length > 0;
            using (var path = Theme.Round(FieldRect, S(7)))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                using (var p = new Pen(active ? Theme.BtnBorderHot : Theme.BtnBorder)) g.DrawPath(p, path);
            }

            int listTop = ListTop;
            int listH = Math.Max(0, Height - listTop);
            if (listH > 0 && Width > 0)
            {
                // Composed off-screen so a half-scrolled line stops under the filter line
                // (TextRenderer ignores GDI+ clipping).
                using (var strip = new Bitmap(Width, listH, PixelFormat.Format32bppRgb))
                using (var lg = Graphics.FromImage(strip))
                {
                    // Clear, not an anti-aliased fill: a smoothed fill leaves the top row
                    // half-blended with the empty bitmap, a dark line under the search.
                    lg.Clear(Theme.Bg);
                    lg.SmoothingMode = SmoothingMode.AntiAlias;
                    var mono = Theme.Ui(9.75f);
                    var small = Theme.Ui(8.5f);
                    int right = Width - S(16);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        var l = lines[i];
                        int y = l.Top - scroll;
                        if (y + l.H <= 0 || y >= listH) continue;
                        if (l.Index < 0) continue;
                        var en = entries[l.Index];
                        bool cur = l.Index == Current;
                        bool hov = i == hot;

                        string stamp = Stamp(en.When);
                        int sw = stamp.Length == 0 ? 0 : TextRenderer.MeasureText(stamp, small, new Size(int.MaxValue, l.H), TextFormatFlags.NoPadding).Width;
                        int titleRight = right - (hov ? S(50) : sw + S(12) + (en.Pinned ? S(20) : 0));
                        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                        // The open note keeps a subtle row highlight instead of an accent bar.
                        if (cur)
                        {
                            var sm = lg.SmoothingMode;
                            lg.SmoothingMode = SmoothingMode.None;
                            using (var b = new SolidBrush(Theme.RowSel)) lg.FillRectangle(b, 0, y, Width, l.H);
                            lg.SmoothingMode = sm;
                        }
                        TextRenderer.DrawText(lg, en.Title, mono, new Rectangle(Inset, y + S(6), Math.Max(10, titleRight - Inset), S(18)),
                            cur ? Theme.TextBright : Theme.Text, Dir(flags, en.Title));
                        if (en.Preview.Length > 0)
                            TextRenderer.DrawText(lg, en.Preview, small, new Rectangle(Inset, y + S(25), Math.Max(10, right - Inset), S(16)),
                                cur ? Theme.Muted : Theme.Faint, Dir(flags, en.Preview));
                        if (hov)
                        {
                            var pr = PinRect(l);
                            pr.Y -= listTop;
                            Glyph.Pin(lg, pr, pinHot == i ? Theme.Text : (en.Pinned ? Theme.Accent : Theme.Faint), s * 0.9f, en.Pinned);
                            var dr = DeleteRect(l);
                            dr.Y -= listTop;
                            Glyph.Cross(lg, dr, delHot == i ? Theme.Danger : Theme.Faint, s);
                        }
                        else
                        {
                            if (sw > 0)
                                TextRenderer.DrawText(lg, stamp, small, new Rectangle(right - sw, y + S(6), sw + 1, S(18)), Theme.Faint,
                                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                            if (en.Pinned)
                                Glyph.Pin(lg, new Rectangle(right - (sw > 0 ? sw + S(6) : 0) - S(16), y + S(6), S(16), S(18)),
                                    Theme.Mix(Theme.Bg, Theme.Accent, 0.75f), s * 0.8f, true);
                        }
                    }
                    if (order.Count == 0)
                        TextRenderer.DrawText(lg, entries.Count == 0 ? "No notes yet" : "No matches", mono,
                            new Rectangle(Inset, S(10), Width - Inset, S(24)), Theme.Faint,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.PixelOffsetMode = PixelOffsetMode.None;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.DrawImage(strip, new Rectangle(0, listTop, strip.Width, strip.Height), 0, 0, strip.Width, strip.Height, GraphicsUnit.Pixel);
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingMode = CompositingMode.SourceOver;
                }
            }

            int ms = MaxScroll;
            if (ms > 0 && (hot >= 0 || search.Focused))
            {
                int view = Height - ListTop;
                int track = Math.Max(2, (int)Math.Round(2 * s));
                int thumbH = Math.Max((int)Math.Round(24 * s), view * view / (view + ms));
                int thumbY = ListTop + (view - thumbH) * scroll / ms;
                using (var path = Theme.Round(new Rectangle(Width - (int)Math.Round(4 * s) - 1, thumbY, track, thumbH), track / 2))
                using (var b = new SolidBrush(Theme.HoverPanel)) g.FillPath(b, path);
            }

            using (var pen = new Pen(Theme.Hairline))
                g.DrawLine(pen, Width - 0.5f, 0, Width - 0.5f, Height);
        }
    }
}
