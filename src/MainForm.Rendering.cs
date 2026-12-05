using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Sharp
{
    partial class MainForm
    {
        void EnsureStyles()
        {
            int n = ed.TextLength;
            while (styles.Count < n) styles.Add(0);
            while (styles.Count > n) styles.RemoveAt(styles.Count - 1);
        }

        void SyncStyles()
        {
            string now = ed.Text;
            if (now == lastText) return;
            if (styles.Count != lastText.Length) EnsureStyles();

            int maxP = Math.Min(lastText.Length, now.Length);
            int p = 0;
            while (p < maxP && lastText[p] == now[p]) p++;
            int suffix = 0;
            while (suffix < maxP - p && lastText[lastText.Length - 1 - suffix] == now[now.Length - 1 - suffix]) suffix++;

            int del = lastText.Length - p - suffix;
            int ins = now.Length - p - suffix;
            byte inherit = (p > 0 && p - 1 < styles.Count && lastText[p - 1] != '\n')
                ? (byte)(styles[p - 1] & ~Md.Pic) : (byte)0;

            if (del > 0 && p < styles.Count) styles.RemoveRange(p, Math.Min(del, styles.Count - p));
            if (ins > 0)
            {
                var added = new byte[ins];
                for (int k = 0; k < ins; k++)
                {
                    if (now[p + k] == '\n' || now[p + k] == '\r') inherit = 0;
                    added[k] = inherit;
                }
                styles.InsertRange(p, added);
            }
            lastText = now;
            EnsureStyles();
            SyncImagePositions(p, del, ins);
            editAt = p;
            editLen = ins;
            editFence = CountFences(now);
        }

        int editAt, editLen, editFence = -1, fences;

        static int CountFences(string t)
        {
            int n = 0, ls = 0;
            while (ls < t.Length)
            {
                int k = ls;
                while (k < t.Length && (t[k] == ' ' || t[k] == '\t')) k++;
                if (k + 2 < t.Length && t[k] == '`' && t[k + 1] == '`' && t[k + 2] == '`') n++;
                int le = t.IndexOf('\n', ls);
                if (le < 0) break;
                ls = le + 1;
            }
            return n;
        }

        // Block syntax stays in the text (so it round-trips as typed) and is drawn quiet:
        // markers faint, headings larger, tasks with a live checkbox, quotes muted, code
        // blocks tinted. Inline syntax (**, *, ~~, `, ==) is hidden and kept in `styles`.
        static readonly Regex HeadRe = new Regex(@"^(#{1,6})[ \t]+", RegexOptions.Compiled);
        static readonly Regex TaskRe = new Regex(@"^([ \t]*)([-*+])[ \t]+\[([ xX])\][ \t]+", RegexOptions.Compiled);
        static readonly Regex BulletRe = new Regex(@"^([ \t]*)([-*+])[ \t]+", RegexOptions.Compiled);
        static readonly Regex OrderedRe = new Regex(@"^([ \t]*)(\d{1,9})([.)])[ \t]+", RegexOptions.Compiled);
        static readonly Regex QuoteRe = new Regex(@"^[ \t]*>[ \t]?", RegexOptions.Compiled);
        static readonly Regex RuleRe = new Regex(@"^[ \t]*([-*_])([ \t]*\1){2,}[ \t]*$", RegexOptions.Compiled);
        static readonly Regex LinkRe = new Regex(@"\[([^\]\n]+)\]\(([^)\s]+)\)|(https?://[^\s)\]>]+)", RegexOptions.Compiled);

        enum Blk { Text, H1, H2, H3, Bullet, Ordered, Task, TaskDone, Quote, Rule, Fence, FenceBody, Table, TableSep }

        class LineInfo
        {
            internal Blk Kind;
            internal int Marker;            // length of the block marker at the line start
            internal int BoxAt = -1;        // offset of '[' in a task marker
            internal bool[] LinkText;       // visible text of a [text](url) or a bare URL
            internal bool[] LinkSyntax;     // the brackets and (url) part of a markdown link
            internal bool[] Pipe;           // table cell borders
            internal bool Header;           // table row followed by its |---| line
        }

        struct Fmt
        {
            internal int Px;
            internal FontStyle Style;
            internal Color Fore, Back;
            internal bool Same(Fmt o) { return Px == o.Px && Style == o.Style && Fore == o.Fore && Back == o.Back; }
        }

        string pxText;
        bool[] pxFence;

        // `code` runs (outside fences) as start,end pairs.
        List<int> CodeSpanRuns()
        {
            var r = new List<int>();
            int n = Math.Min(styles.Count, ed.TextLength);
            for (int i = 0; i < n; i++)
            {
                if ((styles[i] & Md.Code) == 0) continue;
                int j = i;
                while (j < n && (styles[j] & Md.Code) != 0) j++;
                r.Add(i); r.Add(j);
                i = j;
            }
            return r;
        }

        // Whole ``` blocks, opening fence to closing fence, as start,end pairs.
        List<int> FencedBlocks()
        {
            var r = new List<int>();
            if (raw) return r;
            string t = lastText ?? "";
            if (t.IndexOf("```", StringComparison.Ordinal) < 0) return r;
            if (!ReferenceEquals(pxText, t)) { pxText = t; pxFence = Md.FenceMask(t); }
            var f = pxFence;
            int n = Math.Min(f.Length, t.Length);
            for (int i = 0; i < n; i++)
            {
                if (!f[i]) continue;
                int j = i;
                while (j < n && f[j]) j++;
                // Trim a trailing newline so the panel ends at the closing fence.
                int e = j;
                while (e > i && (t[e - 1] == '\n' || t[e - 1] == '\r')) e--;
                r.Add(i); r.Add(e);
                i = j;
            }
            return r;
        }

        // ==highlight== runs as start,end pairs.
        List<int> HighlightRuns()
        {
            var r = new List<int>();
            string text = ed.Text;
            int n = Math.Min(styles.Count, text.Length);
            int i = 0;
            while (i < n)
            {
                if ((styles[i] & Md.Hi) == 0 || char.IsWhiteSpace(text[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && (styles[j] & Md.Hi) != 0 && text[j] != '\n' && text[j] != '\r') j++;
                int end = j;
                while (end > i && char.IsWhiteSpace(text[end - 1])) end--;
                r.Add(i); r.Add(end);
                i = j;
            }
            return r;
        }

        // Font size of the line that holds `idx`, as the styler would set it; -1 when the
        // line is a picture.
        int LinePxAt(int idx)
        {
            string t = lastText ?? "";
            if (t.Length == 0) return Program.FontSize;
            idx = Math.Max(0, Math.Min(idx, t.Length - 1));
            int ls = idx == 0 ? 0 : t.LastIndexOf('\n', idx - 1) + 1;
            if (t[idx] == '\n' && idx > 0 && idx == ls) { }
            int le = t.IndexOf('\n', ls);
            if (le < 0) le = t.Length;
            for (int k = ls; k < le && k < styles.Count; k++) if ((styles[k] & Md.Pic) != 0) return -1;
            if (!ReferenceEquals(pxText, t)) { pxText = t; pxFence = Md.FenceMask(t); }
            var li = Analyze(t, ls, le, pxFence);
            return FormatFor(li, Math.Min(li.Marker, Math.Max(0, le - ls - 1)), 0).Px;
        }

        LineInfo Analyze(string t, int ls, int le, bool[] fence)
        {
            var li = new LineInfo();
            string line = t.Substring(ls, le - ls).Replace(Md.Mark, ' ');
            int n = line.Length;
            li.LinkText = new bool[n];
            li.LinkSyntax = new bool[n];
            if (ls < fence.Length && fence[ls])
            {
                string tr = line.TrimStart();
                li.Kind = tr.StartsWith("```") ? Blk.Fence : Blk.FenceBody;
                return li;
            }
            // Raw markdown: every line is plain text.
            if (raw) return li;
            Match m;
            if (TableRowRe.IsMatch(line))
            {
                if (TableSepRe.IsMatch(line)) { li.Kind = Blk.TableSep; li.Marker = n; return li; }
                li.Kind = Blk.Table;
                li.Pipe = new bool[n];
                for (int k = 0; k < n; k++) if (line[k] == '|' && (k == 0 || line[k - 1] != '\\')) li.Pipe[k] = true;
                if (le < t.Length)
                {
                    int ns = le + 1, ne = t.IndexOf('\n', ns);
                    if (ne < 0) ne = t.Length;
                    li.Header = TableSepRe.IsMatch(t.Substring(ns, ne - ns));
                }
            }
            else if ((m = HeadRe.Match(line)).Success)
            {
                int lvl = m.Groups[1].Length;
                li.Kind = lvl == 1 ? Blk.H1 : (lvl == 2 ? Blk.H2 : Blk.H3);
                li.Marker = m.Length;
            }
            else if ((m = TaskRe.Match(line)).Success)
            {
                li.Kind = m.Groups[3].Value == " " ? Blk.Task : Blk.TaskDone;
                li.Marker = m.Length;
                li.BoxAt = m.Groups[3].Index - 1;
            }
            else if (RuleRe.IsMatch(line)) { li.Kind = Blk.Rule; li.Marker = n; }
            else if ((m = BulletRe.Match(line)).Success) { li.Kind = Blk.Bullet; li.Marker = m.Length; }
            else if ((m = OrderedRe.Match(line)).Success) { li.Kind = Blk.Ordered; li.Marker = m.Length; }
            else if ((m = QuoteRe.Match(line)).Success) { li.Kind = Blk.Quote; li.Marker = m.Length; }

            foreach (Match lm in LinkRe.Matches(line))
            {
                if (lm.Index < li.Marker) continue;
                if (lm.Groups[3].Success)
                {
                    for (int k = lm.Index; k < lm.Index + lm.Length; k++) li.LinkText[k] = true;
                    continue;
                }
                var txt = lm.Groups[1];
                for (int k = lm.Index; k < lm.Index + lm.Length; k++)
                {
                    if (k >= txt.Index && k < txt.Index + txt.Length) li.LinkText[k] = true;
                    else li.LinkSyntax[k] = true;
                }
            }
            return li;
        }

        Fmt FormatFor(LineInfo li, int i, byte st)
        {
            var f = new Fmt();
            int basePx = Program.FontSize;
            f.Px = basePx;
            f.Fore = Theme.Text;
            f.Back = Theme.Bg;
            f.Style = FontStyle.Regular;
            if ((st & Md.Bold) != 0) f.Style |= FontStyle.Bold;
            if ((st & Md.Italic) != 0) f.Style |= FontStyle.Italic;
            if ((st & Md.Strike) != 0) f.Style |= FontStyle.Strikeout;

            switch (li.Kind)
            {
                case Blk.Fence:
                    f.Fore = Theme.Faint; return f;           // block panel is drawn by the editor
                case Blk.FenceBody:
                    f.Fore = Theme.Accent; return f;
                case Blk.Rule:
                    f.Fore = Theme.Faint; return f;
                case Blk.H1: f.Px = (int)Math.Round(basePx * 1.55); f.Style |= FontStyle.Bold; f.Fore = Theme.TextBright; break;
                case Blk.H2: f.Px = (int)Math.Round(basePx * 1.3); f.Style |= FontStyle.Bold; f.Fore = Theme.TextBright; break;
                case Blk.H3: f.Px = (int)Math.Round(basePx * 1.12); f.Style |= FontStyle.Bold; f.Fore = Theme.TextBright; break;
            }

            if (li.Kind == Blk.Table && i != int.MaxValue)
            {
                if (li.Pipe != null && i < li.Pipe.Length && li.Pipe[i]) { f.Fore = Theme.Faint; f.Style = FontStyle.Regular; return f; }
                if (li.Header) { f.Style |= FontStyle.Bold; f.Fore = Theme.TextBright; }
            }

            if (i < li.Marker)
            {
                f.Style &= ~(FontStyle.Italic | FontStyle.Strikeout);
                if (li.Kind == Blk.Task || li.Kind == Blk.TaskDone)
                {
                    bool box = i >= li.BoxAt && i <= li.BoxAt + 2;
                    f.Fore = !box ? Theme.Faint : (li.Kind == Blk.Task ? Theme.Accent : Theme.Ok);
                    f.Style = box ? FontStyle.Bold : FontStyle.Regular;
                }
                else if (li.Kind == Blk.Bullet || li.Kind == Blk.Ordered) f.Fore = Theme.Accent;
                else f.Fore = Theme.Faint;
                return f;
            }

            if (li.Kind == Blk.Quote) { f.Fore = Theme.Label; f.Style |= FontStyle.Italic; }
            if (li.Kind == Blk.TaskDone) { f.Fore = Theme.Faint; f.Style |= FontStyle.Strikeout; }
            if (i < li.LinkSyntax.Length && li.LinkSyntax[i]) { f.Fore = Theme.Faint; return f; }
            if (i < li.LinkText.Length && li.LinkText[i]) { f.Fore = Theme.Accent; f.Style |= FontStyle.Underline; }
            if ((st & Md.Code) != 0) f.Fore = Theme.Accent;   // its box is drawn by the editor
            if ((st & Md.Hi) != 0) f.Fore = Theme.HiText;     // its wash is drawn by the editor
            return f;
        }

        void ApplyFmt(int start, int len, Fmt f)
        {
            ed.Select(start, len);
            ed.SelectionFont = Theme.EditorFont(f.Px, f.Style);
            ed.SelectionColor = f.Fore;
            ed.SelectionBackColor = f.Back;
        }

        // Restyles every line touched by [start, start+len).
        void StyleRange(int start, int len)
        {
            string t = ed.Text;
            EnsureStyles();
            if (t.Length == 0) return;
            start = Math.Max(0, Math.Min(start, t.Length));
            int end = Math.Max(start, Math.Min(t.Length, start + Math.Max(0, len)));
            int ls = start == 0 ? 0 : t.LastIndexOf('\n', start - 1) + 1;
            // One line back too: a table header turns bold when the |---| line under it
            // is typed.
            if (ls > 0) ls = ls >= 2 ? t.LastIndexOf('\n', ls - 2) + 1 : 0;
            int stop = t.IndexOf('\n', end);
            if (stop < 0) stop = t.Length;
            bool[] fence = Md.FenceMask(t);

            Freeze();
            int a = ed.SelectionStart, l = ed.SelectionLength;
            try
            {
                while (ls <= stop && ls <= t.Length)
                {
                    int le = t.IndexOf('\n', ls);
                    if (le < 0) le = t.Length;
                    var li = Analyze(t, ls, le, fence);
                    // The line break takes the line's look so a caret after it starts clean.
                    int runStart = -1;
                    Fmt run = new Fmt();
                    for (int p = ls; p <= le && p < t.Length; p++)
                    {
                        byte st = p < styles.Count ? styles[p] : (byte)0;
                        bool skip = (st & Md.Pic) != 0 || t[p] == Md.Mark;
                        if (skip)
                        {
                            if (runStart >= 0) { ApplyFmt(runStart, p - runStart, run); runStart = -1; }
                            continue;
                        }
                        Fmt f = t[p] == '\n' ? FormatFor(li, int.MaxValue, 0) : FormatFor(li, p - ls, st);
                        if (t[p] == '\n') { f.Back = Theme.Bg; f.Style &= ~(FontStyle.Underline | FontStyle.Strikeout); }
                        if (runStart >= 0 && !f.Same(run)) { ApplyFmt(runStart, p - runStart, run); runStart = -1; }
                        if (runStart < 0) { runStart = p; run = f; }
                    }
                    int last = Math.Min(le + 1, t.Length);
                    if (runStart >= 0 && last > runStart) ApplyFmt(runStart, last - runStart, run);
                    if (le >= t.Length) break;
                    ls = le + 1;
                }
            }
            finally
            {
                ed.Select(a, l);
                Thaw();
            }
        }

        // Typing at a caret uses the format the caret's spot would get, so a character
        // typed right after "- " or inside a heading never flashes in the marker colour.
        void SetInsertFormat()
        {
            if (loading || ed.SelectionLength != 0) return;
            string t = ed.Text;
            int c = ed.SelectionStart;
            int ls = c == 0 ? 0 : t.LastIndexOf('\n', c - 1) + 1;
            int le = t.IndexOf('\n', c);
            if (le < 0) le = t.Length;
            var li = Analyze(t, ls, le, Md.FenceMask(t));
            byte st = (c > 0 && c - 1 < styles.Count && t[c - 1] != '\n') ? (byte)(styles[c - 1] & ~Md.Pic) : (byte)0;
            int i = Math.Max(c - ls, li.Marker);
            var f = FormatFor(li, i, st);
            try
            {
                ed.SelectionFont = Theme.EditorFont(f.Px, f.Style);
                ed.SelectionColor = f.Fore;
                ed.SelectionBackColor = f.Back;
            }
            catch { }
        }

        int frozen;
        IntPtr savedMask;
        Point frozenScroll;
        const int WM_SETREDRAW = 0x000B, EM_SETEVENTMASK = 0x0445, EM_GETEVENTMASK = 0x043B;
        const uint RDW_INVALIDATE = 0x1, RDW_ERASE = 0x4, RDW_FRAME = 0x400, RDW_ALLCHILDREN = 0x80, RDW_UPDATENOW = 0x100;
        [DllImport("user32.dll")]
        static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr rgn, uint flags);
        const int EM_GETSCROLLPOS = 0x04DD, EM_SETSCROLLPOS = 0x04DE;
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref Point p);

        // Styling works through the selection; with painting and change events paused
        // the user never sees the selection jump, the view never scrolls, and the whole
        // pass lands as one repaint.
        void Freeze()
        {
            if (frozen++ > 0 || !ed.IsHandleCreated) return;
            SendMessage(ed.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref frozenScroll);
            savedMask = SendMessage(ed.Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
            SendMessage(ed.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        }

        void Thaw()
        {
            if (frozen == 0 || --frozen > 0 || !ed.IsHandleCreated) return;
            SendMessage(ed.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref frozenScroll);
            SendMessage(ed.Handle, EM_SETEVENTMASK, IntPtr.Zero, savedMask);
            SendMessage(ed.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            ed.Invalidate();
            if (sb != null) sb.Sync();
        }
    }
}
