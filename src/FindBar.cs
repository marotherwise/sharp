using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Sharp
{
    // Find (and optionally replace) for the open note: a small panel under the top bar.
    // Enter / Shift+Enter step through matches, Esc closes.
    class FindBar : Control
    {
        internal Action<string> Changed;
        internal Action<int> Step;
        internal Action Closed;
        internal Action<string> ReplaceOne, ReplaceAll;
        internal Action Moved;
        internal readonly TextBox Box, With;
        string count = "";
        bool open;
        int hot = -1;          // 0 replace toggle, 1 up, 2 down, 3 close, 4 replace, 5 all

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        internal FindBar(string cue)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            TabStop = false;
            Visible = false;
            Box = MakeBox(cue);
            With = MakeBox("Replace with");
            With.Visible = false;
            Box.TextChanged += delegate { if (Changed != null) Changed(Box.Text); };
            Box.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (Step != null) Step(e.Shift ? -1 : 1); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; if (Closed != null) Closed(); }
            };
            With.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    if (e.Control) { if (ReplaceAll != null) ReplaceAll(With.Text); }
                    else if (ReplaceOne != null) ReplaceOne(With.Text);
                }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; if (Closed != null) Closed(); }
            };
            Box.GotFocus += delegate { Invalidate(); };
            Box.LostFocus += delegate { Invalidate(); };
            With.GotFocus += delegate { Invalidate(); };
            With.LostFocus += delegate { Invalidate(); };
            Controls.Add(Box);
            Controls.Add(With);
            Relayout();
        }

        TextBox MakeBox(string cue)
        {
            var t = new TextBox();
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Theme.Bg;
            t.ForeColor = Theme.Text;
            t.Font = Theme.Ui(9.5f);
            t.HandleCreated += delegate { SendMessage(t.Handle, 0x1501, (IntPtr)1, cue); };
            return t;
        }

        float Sc { get { return DeviceDpi / 96f; } }
        int S(float v) { return (int)Math.Round(v * Sc); }

        internal string Count { set { if (count != value) { count = value; Invalidate(); } } }

        internal void ShowReplace(bool on)
        {
            if (open == on) return;
            open = on;
            Relayout();
            if (open) With.Focus(); else Box.Focus();
        }

        Rectangle Btn(int k)
        {
            int b = S(28), y = S(7);
            switch (k)
            {
                case 0: return new Rectangle(S(6), y, S(22), b);
                case 1: return new Rectangle(Width - S(8) - 3 * b, y, b, b);
                case 2: return new Rectangle(Width - S(8) - 2 * b, y, b, b);
                case 3: return new Rectangle(Width - S(8) - b, y, b, b);
                case 4: return new Rectangle(Width - S(8) - S(98), S(43), S(62), b);
                default: return new Rectangle(Width - S(8) - S(34), S(43), S(34), b);
            }
        }

        const int CountWidth = 86;   // room for "9999 matches" and "9999 of 9999"
        Rectangle Field1 { get { return new Rectangle(S(32), S(7), Btn(1).Left - S(CountWidth + 8) - S(32), S(28)); } }
        Rectangle CountRect { get { var f = Field1; return new Rectangle(f.Right + S(6), f.Y, S(CountWidth), f.Height); } }
        Rectangle Field2 { get { return new Rectangle(S(32), S(43), Btn(4).Left - S(8) - S(32), S(28)); } }

        internal void Relayout()
        {
            Size = new Size(S(380), open ? S(78) : S(42));
            int h = Box.PreferredHeight;
            var f = Field1;
            Box.Bounds = new Rectangle(f.X + S(8), f.Y + (f.Height - h) / 2, f.Width - S(16), h);
            var f2 = Field2;
            With.Bounds = new Rectangle(f2.X + S(8), f2.Y + (f2.Height - h) / 2, f2.Width - S(16), h);
            With.Visible = open;
            Invalidate();
            if (Moved != null) Moved();
        }

        int HitAt(Point p)
        {
            for (int k = 0; k < 6; k++)
            {
                if (k >= 4 && !open) break;
                if (Btn(k).Contains(p)) return k;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitAt(e.Location);
            if (h != hot) { hot = h; Invalidate(); }
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int h = HitAt(e.Location);
            if (h == 0) ShowReplace(!open);
            else if (h == 1 && Step != null) Step(-1);
            else if (h == 2 && Step != null) Step(1);
            else if (h == 3 && Closed != null) Closed();
            else if (h == 4 && ReplaceOne != null) ReplaceOne(With.Text);
            else if (h == 5 && ReplaceAll != null) ReplaceAll(With.Text);
            else if (Field1.Contains(e.Location)) Box.Focus();
            else if (open && Field2.Contains(e.Location)) With.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = Sc;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, ClientRectangle);
            using (var path = Theme.Round(new Rectangle(0, 0, Width - 1, Height - 1), S(10)))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                using (var p = new Pen(Theme.PanelBorder)) g.DrawPath(p, path);
            }
            DrawField(g, Field1, Box.Focused);
            if (open) DrawField(g, Field2, With.Focused);
            for (int k = 0; k < 6; k++)
            {
                if (k >= 4 && !open) break;
                var r = Btn(k);
                if (hot == k)
                    using (var path = Theme.Round(r, S(6)))
                    using (var b = new SolidBrush(Theme.HoverPanel)) g.FillPath(b, path);
                Color c = hot == k ? Theme.TextBright : Theme.Muted;
                if (k == 0) Glyph.Arrow(g, r, c, s, open ? 1 : 0);
                else if (k == 1) Glyph.Arrow(g, r, c, s, -1);
                else if (k == 2) Glyph.Arrow(g, r, c, s, 1);
                else if (k == 3) Glyph.Cross(g, r, c, s);
                else
                    TextRenderer.DrawText(g, k == 4 ? "Replace" : "All", Theme.Ui(9f), r, c,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            TextRenderer.DrawText(g, count, Theme.Ui(8.5f), CountRect,
                count == "No results" ? Theme.Danger : Theme.Faint,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        void DrawField(Graphics g, Rectangle r, bool focused)
        {
            using (var path = Theme.Round(r, S(6)))
            {
                using (var b = new SolidBrush(Theme.Bg)) g.FillPath(b, path);
                using (var p = new Pen(focused ? Theme.BtnBorderHot : Theme.BtnBorder)) g.DrawPath(p, path);
            }
        }
    }
}
