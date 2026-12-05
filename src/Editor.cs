using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Sharp
{
    class DarkEditor : RichTextBox
    {
        const int WM_MOUSEWHEEL = 0x020A;
        const int WM_VSCROLL = 0x0115;
        const int WM_HSCROLL = 0x0114;
        const int WM_PASTE = 0x0302;

        internal EventHandler ScrollChanged;
        internal Func<int, bool> WheelZoom;
        internal Func<bool> PasteImage;
        // Font size in px of the line holding a character; -1 for a picture line.
        internal Func<int, int> LinePx;

        const int WM_PAINT = 0x000F, EM_HIDESELECTION = 0x043F;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool GetUpdateRect(IntPtr h, out RECT r, bool erase);
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }

        Rectangle lastSel;          // area the highlight was last drawn in

        public DarkEditor()
        {
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            // Always present so the text column never shifts; it sits outside the visible
            // host and ThinScroll draws the slim thumb instead.
            ScrollBars = RichTextBoxScrollBars.ForcedVertical;
            WordWrap = true;
            HideSelection = false;
            AcceptsTab = true;
            DetectUrls = false;
            EnableAutoDragDrop = false;
            ShortcutsEnabled = true;
        }

        // The system highlight is a fixed Windows blue at full line height. It is hidden
        // and replaced by a soft accent wash sized to each line's own text.
        void HideNative() { if (IsHandleCreated) SendMessage(Handle, EM_HIDESELECTION, (IntPtr)1, IntPtr.Zero); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); HideNative(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); HideNative(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); HideNative(); }

        protected override void OnSelectionChanged(EventArgs e)
        {
            base.OnSelectionChanged(e);
            var now = ShapeBounds(SelectionShapes());
            var dirty = Rectangle.Union(lastSel, now);
            lastSel = now;
            if (dirty.Width > 0 && dirty.Height > 0) Invalidate(dirty);
        }

        static Rectangle ShapeBounds(List<RectangleF> rs)
        {
            if (rs.Count == 0) return Rectangle.Empty;
            var u = rs[0];
            for (int i = 1; i < rs.Count; i++) u = RectangleF.Union(u, rs[i]);
            return Rectangle.Inflate(Rectangle.Round(u), 2, 2);
        }

        // One rounded box per visible line of the selection. Height, padding and corner
        // radius all scale with that line's font size, so headings get a taller, rounder
        // wash and body text a slimmer one.
        // Runs of ==highlighted== text as start,end pairs, supplied by the editor window.
        internal Func<List<int>> HiRuns;
        // `code` runs and whole ``` blocks, as start,end pairs.
        internal Func<List<int>> CodeRuns;
        internal Func<List<int>> FenceBlocks;
        // Find-in-note matches, as start,end pairs.
        internal Func<List<int>> FindRuns;
        // A sentence with a grammar fix waiting, as start,end.
        internal Func<List<int>> FixRuns;
        // Pictures whose character lies in [a, b): screen box and clean rendering.
        internal Func<int, int, List<KeyValuePair<Rectangle, Bitmap>>> Pictures;

        const int EM_GETRECT = 0x00B2;
        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        static extern IntPtr SendRect(IntPtr h, int msg, IntPtr w, out RECT r);

        // A fenced block is one panel: the line boxes of its rows joined top to bottom,
        // stretched across the whole text column.
        RectangleF BlockShape(int a, int b, string t)
        {
            var rows = Shapes(a, b, t);
            if (rows.Count == 0) return RectangleF.Empty;
            var u = rows[0];
            for (int i = 1; i < rows.Count; i++) u = RectangleF.Union(u, rows[i]);
            RECT fr;
            SendRect(Handle, EM_GETRECT, IntPtr.Zero, out fr);
            float pad = Math.Max(4f, (u.Height / Math.Max(1, rows.Count)) * 0.35f);
            return RectangleF.FromLTRB(fr.L - pad, u.Top - pad * 0.4f, fr.R + pad, u.Bottom + pad * 0.4f);
        }

        internal List<RectangleF> SelectionShapes() { return Shapes(SelectionStart, SelectionStart + SelectionLength, null); }

        internal List<RectangleF> Shapes(int a, int b, string text)
        {
            var list = new List<RectangleF>();
            if (b <= a || !IsHandleCreated) return list;
            string t = text ?? Text;
            int n = t.Length;
            if (n == 0) return list;
            b = Math.Min(b, n);
            int first = GetLineFromCharIndex(a), last = GetLineFromCharIndex(Math.Max(a, b - 1));
            int topLine = GetLineFromCharIndex(GetCharIndexFromPosition(new Point(1, 1)));
            int endLine = GetLineFromCharIndex(GetCharIndexFromPosition(new Point(1, ClientSize.Height - 1)));
            first = Math.Max(first, topLine - 1);
            last = Math.Min(last, endLine + 1);
            for (int L = first; L <= last; L++)
            {
                int ls = GetFirstCharIndexFromLine(L);
                if (ls < 0) break;
                int nx = GetFirstCharIndexFromLine(L + 1);
                int le = nx < 0 ? n : nx;
                int s0 = Math.Max(a, ls), e0 = Math.Min(b, le);
                if (e0 <= s0) continue;

                int px = LinePx != null ? LinePx(ls) : (int)Math.Round(Font.Size);
                Point top = GetPositionFromCharIndex(ls);
                int lineH;
                if (nx >= 0) lineH = GetPositionFromCharIndex(nx).Y - top.Y;
                else lineH = (int)Math.Round((px > 0 ? px : Font.Height) * 1.55);
                if (lineH <= 0) continue;

                if (px < 0) continue;              // pictures are never washed
                float cw = px * 0.55f;                       // Consolas advance
                float x0 = GetPositionFromCharIndex(s0).X;
                float x1;
                char lastCh = t[e0 - 1];
                if (lastCh == '\n' || lastCh == '\r')
                {
                    // A selected line break shows as a short tail after the text.
                    x1 = (e0 - 1 > s0 ? GetPositionFromCharIndex(e0 - 2).X + cw : x0) + cw * 0.6f;
                }
                else if (lastCh == Md.Mark) x1 = GetPositionFromCharIndex(e0 - 1).X;
                else x1 = GetPositionFromCharIndex(e0 - 1).X + cw;
                if (x1 - x0 < cw * 0.5f) x1 = x0 + cw * 0.5f;

                // Line spacing is shared out around the text, a little more of it below;
                // the wash hugs the glyphs, not the spaced-out line.
                float textH = px * 1.18f;
                float padY = px * 0.10f, padX = px * 0.14f;
                float y0 = top.Y + Math.Max(0f, lineH - textH) * 0.30f - padY;
                list.Add(new RectangleF(x0 - padX, y0, x1 - x0 + 2 * padX, textH + 2 * padY));
            }
            return list;
        }

        void PaintWashes(Rectangle clip)
        {
            var sel = SelectionShapes();
            lastSel = ShapeBounds(sel);
            List<int> runs = HiRuns != null ? HiRuns() : null;
            List<int> code = CodeRuns != null ? CodeRuns() : null;
            List<int> blocks = FenceBlocks != null ? FenceBlocks() : null;
            List<int> found = FindRuns != null ? FindRuns() : null;
            List<int> fixes = FixRuns != null ? FixRuns() : null;
            int sa = SelectionStart, sl = SelectionLength;
            var pics = sl > 0 && Pictures != null ? Pictures(sa, sa + sl) : null;
            if (pics != null && pics.Count > 0)
                using (var g = Graphics.FromHwnd(Handle))
                {
                    g.SetClip(clip);
                    foreach (var pr in pics)
                    {
                        var r = pr.Key;
                        if (!r.IntersectsWith(clip)) continue;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        if (pr.Value != null) g.DrawImage(pr.Value, r);
                        if (sl == 1) PaintHandles(g, r);
                    }
                }
            bool none = sel.Count == 0 && (runs == null || runs.Count == 0) && (found == null || found.Count == 0) &&
                        (fixes == null || fixes.Count == 0) &&
                        (code == null || code.Count == 0) && (blocks == null || blocks.Count == 0);
            if (none) return;
            using (var g = Graphics.FromHwnd(Handle))
            {
                g.SetClip(clip);
                g.SmoothingMode = SmoothingMode.None;
                string t = Text;
                using (var b = new SolidBrush(Color.FromArgb(16, Theme.CodeWash)))
                {
                    if (blocks != null)
                        for (int k = 0; k + 1 < blocks.Count; k += 2)
                        {
                            var r = BlockShape(blocks[k], blocks[k + 1], t);
                            if (r.Width > 0) g.FillRectangle(b, Rectangle.Round(r));
                        }
                }
                using (var b = new SolidBrush(Color.FromArgb(26, Theme.CodeWash)))
                {
                    if (code != null)
                        for (int k = 0; k + 1 < code.Count; k += 2)
                            foreach (var r in Shapes(code[k], code[k + 1], t))
                                g.FillRectangle(b, Rectangle.Round(r));
                }
                if (found != null && found.Count > 0)
                {
                    using (var b = new SolidBrush(Color.FromArgb(46, Theme.Accent)))
                        for (int k = 0; k + 1 < found.Count; k += 2)
                            foreach (var r in Shapes(found[k], found[k + 1], t))
                                g.FillRectangle(b, Rectangle.Round(r));
                }
                if (fixes != null && fixes.Count > 0)
                {
                    using (var p = new Pen(Color.FromArgb(210, Theme.HiWash), 1.5f) { DashStyle = DashStyle.Dot })
                        for (int k = 0; k + 1 < fixes.Count; k += 2)
                            foreach (var r in Shapes(fixes[k], fixes[k + 1], t))
                                g.DrawLine(p, r.Left + 2, r.Bottom - 2, r.Right - 2, r.Bottom - 2);
                }
                if (runs != null && runs.Count > 0)
                {
                    using (var b = new SolidBrush(Color.FromArgb(58, Theme.HiWash)))
                        for (int k = 0; k + 1 < runs.Count; k += 2)
                            foreach (var r in Shapes(runs[k], runs[k + 1], t))
                                g.FillRectangle(b, Rectangle.Round(r));
                }
                using (var b = new SolidBrush(Color.FromArgb(Focused ? 62 : 32, Theme.SelWash)))
                    foreach (var r in sel) g.FillRectangle(b, Rectangle.Round(r));
            }
        }

        // A selected picture: a hairline frame and small square grips where RichEdit's own
        // handles sit, so dragging them still resizes.
        static void PaintHandles(Graphics g, Rectangle r)
        {
            g.SmoothingMode = SmoothingMode.None;
            using (var p = new Pen(Color.FromArgb(150, Theme.Accent), 1f))
                g.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
            int s = 7;
            int[] xs = { r.Left, r.Left + r.Width / 2, r.Right - 1 };
            int[] ys = { r.Top, r.Top + r.Height / 2, r.Bottom - 1 };
            using (var fill = new SolidBrush(Theme.Accent))
            using (var edge = new Pen(Theme.Bg, 1f))
                foreach (int y in ys)
                    foreach (int x in xs)
                    {
                        if (x == xs[1] && y == ys[1]) continue;
                        var h = new Rectangle(Math.Max(r.Left, Math.Min(r.Right - s, x - s / 2)),
                                              Math.Max(r.Top, Math.Min(r.Bottom - s, y - s / 2)), s, s);
                        g.FillRectangle(fill, h);
                        g.DrawRectangle(edge, h.X, h.Y, h.Width - 1, h.Height - 1);
                    }
        }

        // RichEdit can redraw a line it just edited without a WM_PAINT; repaint the caret
        // line so washes on it come back.
        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (!IsHandleCreated || HiRuns == null) return;
            var p = GetPositionFromCharIndex(SelectionStart);
            Invalidate(new Rectangle(0, p.Y - 4, ClientSize.Width, (int)(Font.Height * 3)));
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_PAINT)
            {
                RECT u;
                bool any = GetUpdateRect(Handle, out u, false);
                base.WndProc(ref m);
                if (any) PaintWashes(Rectangle.FromLTRB(u.L, u.T, u.R, u.B));
                return;
            }
            if (m.Msg == WM_MOUSEWHEEL)
            {
                if ((ModifierKeys & Keys.Control) == Keys.Control && WheelZoom != null)
                {
                    int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                    WheelZoom(delta < 0 ? -1 : 1);
                    return;
                }
                base.WndProc(ref m);
                if (ScrollChanged != null) ScrollChanged(this, EventArgs.Empty);
                return;
            }
            if (m.Msg == WM_PASTE)
            {
                if (PasteImage != null && (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()) && PasteImage()) return;
                if (Clipboard.ContainsText())
                {
                    SelectedText = Clipboard.GetText();
                    return;
                }
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_VSCROLL || m.Msg == WM_HSCROLL)
            {
                if (ScrollChanged != null) ScrollChanged(this, EventArgs.Empty);
            }
        }
    }

    // Thin overlay scrollbar. The editor's own scrollbar is pushed outside the visible
    // host (the editor is wider than its host by one scrollbar width); this strip reads
    // the native scroll info and draws a slim thumb only while the note overflows.
    class ThinScroll : Control
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SCROLLINFO
        {
            public int cbSize;
            public uint fMask;
            public int nMin, nMax;
            public uint nPage;
            public int nPos, nTrackPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct SCROLLBARINFO
        {
            public int cbSize;
            public int l, t, r, b;
            public int dxyLineButton, xyThumbTop, xyThumbBottom, reserved;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public int[] rgstate;
        }

        [DllImport("user32.dll")]
        static extern bool GetScrollBarInfo(IntPtr h, int idObject, ref SCROLLBARINFO sbi);
        const int OBJID_VSCROLL = unchecked((int)0xFFFFFFFB), STATE_SYSTEM_UNAVAILABLE = 0x1;

        [DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref POINT p);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        const int SB_VERT = 1, SIF_ALL = 0x17;
        const int EM_GETSCROLLPOS = 0x04DD, EM_SETSCROLLPOS = 0x04DE;
        const int WM_VSCROLL = 0x0115, SB_LINEUP = 0, SB_LINEDOWN = 1;

        readonly RichTextBox ed;
        int range, page, pos;       // pixels: content height, visible height, top offset
        bool hot, dragging;
        // The thumb appears only once the note has overflowed for a moment: while the
        // drawer slides or pictures refit, the text briefly measures taller than it is.
        bool shown;
        Timer settle;
        int grab;                   // pointer offset inside the thumb while dragging

        internal ThinScroll(RichTextBox editor)
        {
            ed = editor;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            TabStop = false;
        }

        float Sc { get { return DeviceDpi / 96f; } }
        bool Overflow { get { return page > 0 && range > page; } }
        int Pad { get { return (int)Math.Round(6 * Sc); } }

        internal void Sync()
        {
            if (!ed.IsHandleCreated) return;
            var si = new SCROLLINFO();
            si.cbSize = Marshal.SizeOf(typeof(SCROLLINFO));
            si.fMask = SIF_ALL;
            int r = 0, pg = 0;
            // A forced (always shown) bar keeps its last range after it is disabled, so
            // a disabled bar means "fits in the window" whatever GetScrollInfo says.
            var sbi = new SCROLLBARINFO();
            sbi.cbSize = Marshal.SizeOf(typeof(SCROLLBARINFO));
            bool disabled = GetScrollBarInfo(ed.Handle, OBJID_VSCROLL, ref sbi) &&
                            sbi.rgstate != null && (sbi.rgstate[0] & STATE_SYSTEM_UNAVAILABLE) != 0;
            if (!disabled && GetScrollInfo(ed.Handle, SB_VERT, ref si))
            {
                r = si.nMax - si.nMin + 1;
                pg = (int)si.nPage;
            }
            var pt = new POINT();
            SendMessage(ed.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref pt);
            if (r != range || pg != page || pt.Y != pos)
            {
                range = r; page = pg; pos = pt.Y;
                Invalidate();
            }
            if (!Overflow)
            {
                if (settle != null) settle.Stop();
                if (shown) { shown = false; Invalidate(); }
            }
            else if (!shown)
            {
                if (settle == null)
                {
                    settle = new Timer();
                    settle.Interval = 450;
                    settle.Tick += delegate
                    {
                        settle.Stop();
                        if (!Overflow) return;
                        shown = true;
                        Invalidate();
                    };
                }
                settle.Stop();
                settle.Start();
            }
        }

        Rectangle Thumb()
        {
            int track = Height - 2 * Pad;
            if (!Overflow || track <= 0) return Rectangle.Empty;
            int th = Math.Max((int)Math.Round(28 * Sc), (int)((long)track * page / range));
            th = Math.Min(th, track);
            int span = Math.Max(1, range - page);
            int ty = Pad + (int)((long)(track - th) * Math.Max(0, Math.Min(pos, span)) / span);
            return new Rectangle(0, ty, Width, th);
        }

        void ScrollToThumbTop(int thumbTop)
        {
            var t = Thumb();
            int track = Height - 2 * Pad;
            int free = Math.Max(1, track - t.Height);
            int span = Math.Max(0, range - page);
            int y = (int)((long)Math.Max(0, Math.Min(free, thumbTop - Pad)) * span / free);
            var pt = new POINT();
            SendMessage(ed.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref pt);
            pt.Y = y;
            SendMessage(ed.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref pt);
            Sync();
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Overflow) return;
            var t = Thumb();
            // A click on the track jumps the thumb's centre there, then drags from it.
            grab = t.Contains(e.Location) ? e.Y - t.Y : t.Height / 2;
            dragging = true;
            Capture = true;
            ScrollToThumbTop(e.Y - grab);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) ScrollToThumbTop(e.Y - grab);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int lines = Math.Max(1, SystemInformation.MouseWheelScrollLines) * Math.Max(1, Math.Abs(e.Delta) / 120);
            for (int i = 0; i < lines; i++)
                SendMessage(ed.Handle, WM_VSCROLL, (IntPtr)(e.Delta > 0 ? SB_LINEUP : SB_LINEDOWN), IntPtr.Zero);
            Sync();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, ClientRectangle);
            var t = Thumb();
            if (t.IsEmpty || !shown) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool wide = hot || dragging;
            int w = (int)Math.Round((wide ? 6 : 3) * Sc);
            var r = new Rectangle(Width - w - (int)Math.Round(3 * Sc), t.Y, w, t.Height);
            using (var path = Theme.Round(r, w / 2))
            using (var b = new SolidBrush(wide ? Theme.Faint : Theme.HoverPanel))
                g.FillPath(b, path);
        }
    }
}
