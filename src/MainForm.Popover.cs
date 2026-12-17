using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        void HidePopover() { if (pop.Visible) pop.Visible = false; }

        // Block kind of the line holding `pos`, as the popover's ids: h l t q or "".
        string BlockAt(int pos)
        {
            string v = ed.Text;
            pos = Math.Max(0, Math.Min(pos, v.Length));
            int ls = pos == 0 ? 0 : v.LastIndexOf('\n', pos - 1) + 1;
            int le = v.IndexOf('\n', ls);
            if (le < 0) le = v.Length;
            string line = v.Substring(ls, le - ls);
            if (HeadRe.IsMatch(line)) return "h";
            if (TaskRe.IsMatch(line)) return "t";
            if (BulletRe.IsMatch(line) || OrderedRe.IsMatch(line)) return "l";
            if (QuoteRe.IsMatch(line)) return "q";
            return "";
        }

        internal void Notify(string message, string action = null, Action act = null, int seconds = 4)
        {
            if (string.IsNullOrEmpty(message)) return;
            toast.Show(message, action, act, seconds);
        }

        void ExportCurrent(IWin32Window owner)
        {
            if (!loadedReadable) { Notify("Could not read this note."); return; }
            Notify(Program.Export(CurrentMarkdown(), owner));
            ed.Focus();
        }

        void OnSelectionChanged(object sender, EventArgs e)
        {
            if (loading || popBusy) return;
            if (frozen == 0 && find != null && find.Visible && !findDirty && !replacingHits)
            {
                int selected = SelectedHit();
                if (selected != hitCur) { hitCur = selected; FindCount(); }
            }
            if (ed.SelectionLength == 0) { HidePopover(); if (frozen == 0) SetInsertFormat(); return; }
            if (pop.Visible) UpdatePopover();
        }

        byte ActiveFlags(int a, int l)
        {
            byte res = 0;
            byte[] flags = new byte[] { 1, 2, 4, 8, 32 };
            if (l <= 0) return 0;
            for (int k = 0; k < flags.Length; k++)
            {
                bool every = true;
                int real = 0;
                for (int i = a; i < a + l && i < styles.Count; i++)
                {
                    if (i < lastText.Length && char.IsWhiteSpace(lastText[i])) continue;
                    real++;
                    if ((styles[i] & flags[k]) == 0) { every = false; break; }
                }
                if (every && real > 0) res |= flags[k];
            }
            return res;
        }

        // Height of one editor line, measured from the live control where possible.
        int LineHeight()
        {
            int h = (int)Math.Ceiling(ed.Font.GetHeight());
            string t = ed.Text;
            int nl = t.IndexOf('\n');
            if (nl >= 0 && nl + 1 < t.Length)
            {
                int d = ed.GetPositionFromCharIndex(nl + 1).Y - ed.GetPositionFromCharIndex(0).Y;
                if (d > 4) h = d;
            }
            return Math.Max(1, h);
        }

        // Selection box in form coordinates (approximate for wrapped lines, exact for one line).
        Rectangle SelectionRect()
        {
            int a = ed.SelectionStart, l = ed.SelectionLength;
            int last = a + Math.Max(0, l - 1);
            if (last >= ed.TextLength) last = Math.Max(0, ed.TextLength - 1);
            Point p0 = ed.GetPositionFromCharIndex(a);
            Point p1 = ed.GetPositionFromCharIndex(last);
            int lh = LineHeight();
            int top = Math.Min(p0.Y, p1.Y) + host.Top;
            int bottom = Math.Max(p0.Y, p1.Y) + host.Top + lh;
            int left, right;
            if (p0.Y == p1.Y)
            {
                left = p0.X + host.Left;
                right = p1.X + host.Left + Math.Max(4, lh / 3);
            }
            else
            {
                left = host.Left;
                right = host.Right;
            }
            if (right <= left) right = left + Math.Max(8, lh / 3);
            return new Rectangle(left, top, right - left, Math.Max(lh, bottom - top));
        }

        void UpdatePopover()
        {
            if (loading || popBusy) return;
            int a = ed.SelectionStart, l = ed.SelectionLength;
            if (l <= 0) { HidePopover(); return; }
            // A selected picture gets its resize handles, not text formatting.
            if (l <= 2 && a < styles.Count && (styles[a] & Md.Pic) != 0) { HidePopover(); return; }

            byte act = ActiveFlags(a, l);
            string blk = BlockAt(a);
            if (act != pop.Active || blk != pop.Block) { pop.Active = act; pop.Block = blk; pop.Invalidate(); }

            Rectangle sel = SelectionRect();
            float s = DeviceDpi / 96f;
            int gap = Math.Max(10, (int)Math.Round(Program.FontSize * 0.7));
            int edge = (int)Math.Round(8 * s);

            int minX = host.Left + edge;
            if (drawer.Visible && drawer.Right + edge > minX) minX = drawer.Right + edge;
            int maxX = host.Right - pop.Width - edge;
            int minY = host.Top + (int)Math.Round(4 * s);
            int maxY = host.Bottom - pop.Height - (int)Math.Round(4 * s);
            if (maxX < minX) maxX = minX;
            if (maxY < minY) maxY = minY;

            int x = Math.Min(Math.Max(sel.Left, minX), maxX);
            int y = sel.Top - pop.Height - gap;
            if (y < minY) y = sel.Bottom + gap;
            if (y > maxY) y = maxY;
            if (y < minY) y = minY;
            var r = new Rectangle(x, y, pop.Width, pop.Height);

            if (r.IntersectsWith(sel))
            {
                int alt = (r.Top >= sel.Top) ? sel.Top - pop.Height - gap : sel.Bottom + gap;
                if (alt >= minY && alt <= maxY) { r.Y = alt; }
            }
            if (r.IntersectsWith(sel))
            {
                if (sel.Bottom + gap <= maxY) r.Y = sel.Bottom + gap;
                else if (sel.Top - pop.Height - gap >= minY) r.Y = sel.Top - pop.Height - gap;
            }

            pop.Location = r.Location;
            pop.Visible = true;
            pop.BringToFront();
        }

        void OnFormat(string id)
        {
            if (id == "b") Toggle(1);
            else if (id == "i") Toggle(2);
            else if (id == "s") Toggle(4);
            else if (id == "c") ToggleCode();
            else if (id == "m") Toggle(32);
            else if (id == "h") ApplyBlock("h");
            else if (id == "l") ApplyBlock("l");
            else if (id == "t") ApplyBlock("t");
            else if (id == "q") ApplyBlock("q");
            else if (id == "k") MakeLink();
        }

        void Toggle(byte flag)
        {
            int a = ed.SelectionStart, l = ed.SelectionLength;
            if (l <= 0) return;
            if (raw) { WrapRaw(flag, a, l); return; }
            EnsureStyles();
            bool all = true;
            for (int i = a; i < a + l && i < styles.Count; i++)
                if ((styles[i] & flag) == 0) { all = false; break; }
            for (int i = a; i < a + l && i < styles.Count; i++)
                styles[i] = (byte)(all ? (styles[i] & ~flag) : (styles[i] | flag));

            popBusy = true;
            StyleRange(a, l);
            popBusy = false;
            ed.Select(a, l);
            ed.Focus();
            saveTimer.Stop();
            saveTimer.Start();
            UpdatePopover();
        }

        // Raw mode: Ctrl+B and friends wrap the selection in the markdown markers, or
        // unwrap it when it is already wrapped.
        void WrapRaw(byte flag, int a, int l)
        {
            string mk = flag == 1 ? "**" : flag == 2 ? "*" : flag == 4 ? "~~" : flag == 8 ? "`" : flag == 32 ? "==" : null;
            if (mk == null || ed.ReadOnly) return;
            string v = ed.Text;
            int n = mk.Length;
            bool wrapped = a >= n && a + l + n <= v.Length && v.Substring(a - n, n) == mk && v.Substring(a + l, n) == mk;
            if (wrapped)
            {
                ReplaceSpan(a + l, a + l + n, "", new List<byte>(), false);
                ReplaceSpan(a - n, a, "", new List<byte>(), false);
                ed.Select(a - n, l);
            }
            else
            {
                string inner = v.Substring(a, l);
                ReplaceSpan(a, a + l, mk + inner + mk, Zeros(inner.Length + 2 * n), false);
                ed.Select(a + n, l);
            }
            saveTimer.Stop();
            saveTimer.Start();
            UpdatePopover();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (drawer.SearchFocused) return base.ProcessCmdKey(ref msg, keyData);
                if (drawer.Visible) { CloseDrawer(); return true; }
                if (find.Visible) { CloseFind(); return true; }
                HidePopover();
                return false;
            }
            if (keyData == Keys.F3 || keyData == (Keys.F3 | Keys.Shift))
            {
                if (!find.Visible) OpenFind();
                else FindStep((keyData & Keys.Shift) == Keys.Shift ? -1 : 1);
                return true;
            }
            if (keyData == (Keys.Control | Keys.O)) { LaunchFile(false); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.N)) { LaunchFile(true); return true; }
            if (file != null && (keyData == (Keys.Control | Keys.S) || keyData == (Keys.Control | Keys.Shift | Keys.S)))
            {
                SaveFile((keyData & Keys.Shift) != 0);
                return true;
            }
            if ((keyData & Keys.Control) == Keys.Control && (keyData & Keys.Alt) == 0)
            {
                Keys k = keyData & Keys.KeyCode;
                bool shift = (keyData & Keys.Shift) == Keys.Shift;
                if (drawer.SearchFocused && k != Keys.F && k != Keys.P && k != Keys.N)
                    return base.ProcessCmdKey(ref msg, keyData);
                if (find.ContainsFocus && k != Keys.F && k != Keys.P && k != Keys.N && k != Keys.OemQuestion)
                    return base.ProcessCmdKey(ref msg, keyData);
                if (k == Keys.F && !shift) { OpenFind(); return true; }
                if (loadedReadable)
                {
                    if (k == Keys.Oemplus || k == Keys.Add) { ApplyFont(Program.FontSize + 1, file == null); return true; }
                    if (k == Keys.OemMinus || k == Keys.Subtract) { ApplyFont(Program.FontSize - 1, file == null); return true; }
                    if (k == Keys.D0 || k == Keys.NumPad0) { ApplyFont(15, file == null); return true; }
                }
                if (file != null)
                {
                    if (k == Keys.V && ed.Focused)
                    {
                        if (Clipboard.ContainsText()) ed.SelectedText = Clipboard.GetText();
                        return true;
                    }
                    return base.ProcessCmdKey(ref msg, keyData);
                }
                if (k == Keys.F || k == Keys.P) { OpenDrawer(); drawer.FocusSearch(); return true; }
                if (k == Keys.OemQuestion) { SetFormatting(!Program.Formatting); return true; }
                if (ed.Focused && !shift && (k == Keys.C || k == Keys.Insert)) { CopySelection(false); return true; }
                if (ed.Focused && shift && k == Keys.C && CopyCodeBlock()) return true;
                if (ed.Focused && !shift && k == Keys.X) { CopySelection(true); return true; }
                if (!loadedReadable && k != Keys.N && k != Keys.PageUp && k != Keys.PageDown)
                    return base.ProcessCmdKey(ref msg, keyData);
                if (k == Keys.PageUp) { Go(-1); return true; }
                if (k == Keys.PageDown) { Go(1); return true; }
                if (k == Keys.N) { OnAdd(); return true; }
                if (k == Keys.S && !shift) { ExportCurrent(this); return true; }
                if (k == Keys.V) { PasteSmart(); return true; }
                if (k == Keys.B) { Toggle(1); return true; }
                if (k == Keys.I) { Toggle(2); return true; }
                if (k == Keys.E) { ToggleCode(); return true; }
                if (k == Keys.H && shift) { Toggle(32); return true; }
                if (k == Keys.H) { ApplyBlock("h"); return true; }
                if (k == Keys.X && shift) { Toggle(4); return true; }
                if (k == Keys.L && shift) { ApplyBlock("l"); return true; }
                if (k == Keys.K) { MakeLink(); return true; }
                if (k == Keys.Enter) { ToggleTasks(); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
