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
            if (file != null) return;
            int n = ed.TextLength;
            while (styles.Count < n) styles.Add(0);
            while (styles.Count > n) styles.RemoveAt(styles.Count - 1);
        }

        void SyncStyles()
        {
            string now = ed.Text;
            if (now == lastText) return;
            if (file == null && styles.Count != lastText.Length) EnsureStyles();

            int maxP = Math.Min(lastText.Length, now.Length);
            int p = 0;
            while (p < maxP && lastText[p] == now[p]) p++;
            int suffix = 0;
            while (suffix < maxP - p && lastText[lastText.Length - 1 - suffix] == now[now.Length - 1 - suffix]) suffix++;

            int del = lastText.Length - p - suffix;
            int ins = now.Length - p - suffix;
            if (file == null)
            {
                SyncNoteStyles(now, p, del, ins);
                CheckRestoredFix(lastText, now);
                SyncImagePositions(p, del, ins, now);
            }
            NoteEdit(lastText, now, p, del, ins);
            lastText = now;
            editAt = p;
            editLen = ins;
        }

        void SyncNoteStyles(string now, int p, int del, int ins)
        {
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
            EnsureStyles();
        }

        int editAt, editLen;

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

        enum Blk { Text, H1, H2, H3, Bullet, Ordered, Task, TaskDone, Quote, Rule, Fence, Code, Table, TableSep }

        class LineInfo
        {
            internal Blk Kind;
            internal int Marker;            // length of the block marker at the line start
            internal int BoxAt = -1;        // offset of '[' in a task marker
            internal bool[] LinkText;       // visible text of a [text](url) or a bare URL
            internal bool[] LinkSyntax;     // the brackets and (url) part of a markdown link
            internal bool[] Pipe;           // table cell borders
            internal bool Header;           // table row followed by its |---| line
            internal byte[] Kinds;          // syntax colours of a code line (Code.Keyword...)
        }

        struct Fmt
        {
            internal int Px;
            internal FontStyle Style;
            internal Color Fore, Back;
            internal bool Rtl;              // set in the right-to-left font
            internal bool Same(Fmt o) { return Px == o.Px && Style == o.Style && Fore == o.Fore && Back == o.Back && Rtl == o.Rtl; }
        }

        string pxText;
        bool[] pxFence;

        static readonly bool[] NoFlags = new bool[0];

        // The fence mask of t, worked out once per version of a note. Files are literal.
        bool[] FenceFor(string t)
        {
            if (file != null) return NoFlags;
            if (!ReferenceEquals(pxText, t)) { pxText = t; pxFence = Md.FenceMask(t); }
            return pxFence;
        }

        // `code` runs (outside fences) as start,end pairs, those that cross the view.
        List<int> CodeSpanRuns(DarkEditor.View v)
        {
            var r = new List<int>();
            int n = Math.Min(Math.Min(styles.Count, v.Total), v.B);
            for (int i = v.A; i < n; i++)
            {
                if ((styles[i] & Md.Code) == 0) continue;
                int j = i;
                while (j < n && (styles[j] & Md.Code) != 0) j++;
                r.Add(i); r.Add(j);
                i = j;
            }
            return r;
        }

        // Whole ``` blocks, opening fence to closing fence, as start,end pairs; a block
        // that runs off the view is cut at its edge, where the panel is off screen anyway.
        List<int> FencedBlocks(DarkEditor.View v)
        {
            var r = new List<int>();
            if (raw) return r;
            string t = lastText ?? "";
            if (!HasFence(t)) return r;
            var f = FenceFor(t);
            int n = Math.Min(Math.Min(f.Length, t.Length), v.B);
            for (int i = v.A; i < n; i++)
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

        // ==highlight== runs as start,end pairs, those that cross the view.
        List<int> HighlightRuns(DarkEditor.View v)
        {
            var r = new List<int>();
            int n = Math.Min(Math.Min(styles.Count, v.Total), v.B);
            int i = v.A;
            while (i < n)
            {
                if ((styles[i] & Md.Hi) == 0 || char.IsWhiteSpace(v[i])) { i++; continue; }
                int j = i + 1;
                while (j < n && (styles[j] & Md.Hi) != 0 && v[j] != '\n' && v[j] != '\r') j++;
                int end = j;
                while (end > i && char.IsWhiteSpace(v[end - 1])) end--;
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
            var li = Analyze(t, ls, le, FenceFor(t));
            return FormatFor(li, Math.Min(li.Marker, Math.Max(0, le - ls - 1)), 0).Px;
        }

        LineInfo Analyze(string t, int ls, int le, bool[] fence)
        {
            var li = new LineInfo();
            if (file != null)
            {
                li.Kind = IsSource ? Blk.Code : Blk.Text;
                li.LinkText = li.LinkSyntax = NoFlags;
                return li;
            }
            string line = t.Substring(ls, le - ls).Replace(Md.Mark, ' ');
            int n = line.Length;
            li.LinkText = new bool[n];
            li.LinkSyntax = new bool[n];
            if (ls < fence.Length && fence[ls])
            {
                var fs = FencesFor(t);
                int b = LastOpeningAt(fs, ls);
                li.Kind = b >= 0 && (fs[b].Open == ls || (fs[b].Closed && fs[b].Close == ls))
                    ? Blk.Fence : Blk.Code;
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
                case Blk.Code:
                    if (li.Kinds == null) { f.Fore = Theme.Accent; return f; }
                    byte kind = i < li.Kinds.Length ? li.Kinds[i] : Code.Plain;
                    f.Fore = CodeColor(kind);
                    if (kind == Code.Comment) f.Style |= FontStyle.Italic;
                    return f;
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
            SetSelFormat(f);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CHARFORMAT2
        {
            public int cbSize;
            public uint dwMask, dwEffects;
            public int yHeight, yOffset, crTextColor;
            public byte bCharSet, bPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szFaceName;
            public short wWeight, sSpacing;
            public int crBackColor, lcid, dwReserved;
            public short sStyle, wKerning;
            public byte bUnderlineType, bAnimation, bRevAuthor, bReserved1;
        }
        [DllImport("user32.dll", EntryPoint = "SendMessage", CharSet = CharSet.Unicode)]
        static extern IntPtr SendCharFormat(IntPtr h, int msg, IntPtr w, ref CHARFORMAT2 cf);
        const int EM_SETCHARFORMAT = 0x0444, SCF_SELECTION = 0x0001;
        const uint CFM_BOLD = 0x1, CFM_ITALIC = 0x2, CFM_UNDERLINE = 0x4, CFM_STRIKEOUT = 0x8,
                   CFM_BACKCOLOR = 0x04000000, CFM_CHARSET = 0x08000000, CFM_FACE = 0x20000000,
                   CFM_COLOR = 0x40000000, CFM_SIZE = 0x80000000;
        static readonly int CfSize = Marshal.SizeOf(typeof(CHARFORMAT2));
        // A font's height in twips; Font.SizeInPoints asks GDI+ every time.
        static readonly Dictionary<Font, int> Twips = new Dictionary<Font, int>();

        // Font, colour and background of the selection in one message. The SelectionFont,
        // SelectionColor and SelectionBackColor setters cost five, and a long paste
        // sets thousands of runs.
        void SetSelFormat(Fmt f)
        {
            var cf = MakeCf(f);
            SendCharFormat(ed.Handle, EM_SETCHARFORMAT, (IntPtr)SCF_SELECTION, ref cf);
        }

        static CHARFORMAT2 MakeCf(Fmt f)
        {
            var font = f.Rtl ? Theme.RtlFont(f.Px, f.Style) : Theme.EditorFont(f.Px, f.Style);
            int tw;
            if (!Twips.TryGetValue(font, out tw)) Twips[font] = tw = (int)(font.SizeInPoints * 20);
            var cf = new CHARFORMAT2();
            cf.cbSize = CfSize;
            cf.dwMask = CFM_FACE | CFM_SIZE | CFM_CHARSET | CFM_BOLD | CFM_ITALIC | CFM_UNDERLINE |
                        CFM_STRIKEOUT | CFM_COLOR | CFM_BACKCOLOR;
            if (font.Bold) cf.dwEffects |= CFM_BOLD;
            if (font.Italic) cf.dwEffects |= CFM_ITALIC;
            if (font.Underline) cf.dwEffects |= CFM_UNDERLINE;
            if (font.Strikeout) cf.dwEffects |= CFM_STRIKEOUT;
            cf.yHeight = tw;
            cf.bCharSet = font.GdiCharSet;
            cf.szFaceName = font.Name;
            cf.crTextColor = ColorTranslator.ToWin32(f.Fore);
            cf.crBackColor = ColorTranslator.ToWin32(f.Back);
            return cf;
        }

        // What a long range looks like before it is restyled, read in one go. Where all of
        // it shares one character format and one paragraph direction (a plain paste, a
        // note just opened), every run and line that already looks right is left alone:
        // moving the selection to each of them was most of the time a long paste took.
        class Known
        {
            internal int From, To;              // the range read
            internal bool CharOk;               // one character format throughout
            internal CHARFORMAT2 Cf;
            internal bool ParaOk, Rtl;          // one direction and alignment throughout
            internal short Align;
            internal int ParaFrom, ParaTo;      // starts of its first and last paragraph
            internal Fmt Last;                  // the last format compared, and the answer
            internal bool LastSame, Compared;
        }

        const int EM_GETCHARFORMAT = 0x043A;
        const uint CFE_AUTOCOLOR = 0x40000000, CFE_AUTOBACKCOLOR = 0x04000000;
        const uint CfEffects = CFM_BOLD | CFM_ITALIC | CFM_UNDERLINE | CFM_STRIKEOUT;
        const uint CfAll = CFM_FACE | CFM_SIZE | CFM_CHARSET | CfEffects | CFM_COLOR | CFM_BACKCOLOR;

        static int LineStart(string t, int i) { return i <= 0 ? 0 : t.LastIndexOf('\n', i - 1) + 1; }

        Known ReadKnown(string t, int from, int to)
        {
            if (to <= from) return null;
            var k = new Known { From = from, To = to };
            ed.Select(from, to - from);
            var cf = new CHARFORMAT2();
            cf.cbSize = CfSize;
            SendCharFormat(ed.Handle, EM_GETCHARFORMAT, (IntPtr)SCF_SELECTION, ref cf);
            k.CharOk = (cf.dwMask & CfAll) == CfAll && (cf.dwEffects & (CFE_AUTOCOLOR | CFE_AUTOBACKCOLOR)) == 0;
            k.Cf = cf;
            if (!k.CharOk && !HasPictures(t, from, to))
            {
                // Mixed (a long paste arrives in pieces that do not all share one format):
                // make it all plain text in one go. Every run that should look different
                // is set below anyway; pictures are never touched, so a range with one is
                // left as it is.
                var plain = FormatFor(new LineInfo { LinkText = new bool[0], LinkSyntax = new bool[0] }, 0, 0);
                SetSelFormat(plain);
                k.Cf = MakeCf(plain);
                k.CharOk = true;
            }
            var pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.rgxTabs = new int[0x20];
            SendPara(ed.Handle, EM_GETPARAFORMAT, IntPtr.Zero, ref pf);
            k.ParaOk = (pf.dwMask & (PFM_RTLPARA | PFM_ALIGNMENT)) == (PFM_RTLPARA | PFM_ALIGNMENT);
            k.Rtl = (pf.wReserved & PFE_RTLPARA) != 0;
            k.Align = pf.wAlignment;
            k.ParaFrom = LineStart(t, from);
            k.ParaTo = LineStart(t, to - 1);
            return k;
        }

        bool HasPictures(string t, int from, int to)
        {
            to = Math.Min(to, t.Length);
            if (from < to && t.IndexOf(Md.Mark, from, to - from) >= 0) return true;
            for (int i = from; i < to && i < styles.Count; i++) if ((styles[i] & Md.Pic) != 0) return true;
            return false;
        }

        static bool Looks(Known k, Fmt f)
        {
            if (k.Compared && f.Same(k.Last)) return k.LastSame;
            var w = MakeCf(f);
            var c = k.Cf;
            bool same = (c.dwEffects & CfEffects) == w.dwEffects && c.yHeight == w.yHeight &&
                        c.bCharSet == w.bCharSet && c.crTextColor == w.crTextColor &&
                        c.crBackColor == w.crBackColor && string.Equals(c.szFaceName, w.szFaceName, StringComparison.Ordinal);
            k.Last = f; k.LastSame = same; k.Compared = true;
            return same;
        }

        // Formats [s, e) as f, unless it is known to look that way already.
        void Put(int s, int e, Fmt f, Known k)
        {
            if (k != null && k.CharOk && s >= k.From && e <= k.To && Looks(k, f)) return;
            ApplyFmt(s, e - s, f);
        }

        // Arabic and Hebrew letters always take the right-to-left font. On a right-to-left
        // line so do the spaces, digits and punctuation around them; Latin words keep
        // Consolas, and so does code, apart from any Arabic inside it.
        static bool RtlFontFor(char c, bool rtlLine, LineInfo li, byte st)
        {
            if (Bidi.IsRtl(c)) return true;
            if (!rtlLine || Bidi.IsLtrLetter(c)) return false;
            if ((st & Md.Code) != 0 || li.Kind == Blk.Fence || li.Kind == Blk.Code) return false;
            return true;
        }

        // Each line runs the way its first letter reads, as dir="auto" does in a browser.
        // A line with no letters (blank, a lone marker, a rule) follows the line above, so
        // Enter after Arabic stays on the right. Code blocks and picture lines always run
        // left to right.
        bool LineRtl(string t, int ls, int le, bool[] fence, bool above)
        {
            if (IsSource || (ls < fence.Length && fence[ls])) return false;
            for (int k = ls; k < le; k++)
                if (t[k] == Md.Mark || (k < styles.Count && (styles[k] & Md.Pic) != 0)) return false;
            int d = Bidi.LineDir(t, ls, le);
            return d == 0 ? above : d > 0;
        }

        // The direction the line before ls ends up with: the nearest line above that has
        // letters, looking back a few dozen lines at most.
        bool RtlAbove(string t, int ls, bool[] fence)
        {
            int le = ls - 1;
            for (int n = 0; n < 50 && le >= 0; n++)
            {
                int s = le == 0 ? 0 : t.LastIndexOf('\n', le - 1) + 1;
                if (s < fence.Length && fence[s]) return false;
                int d = Bidi.LineDir(t, s, le);
                if (d != 0) return d > 0;
                le = s - 1;
            }
            return false;
        }

        const uint PFM_RTLPARA = 0x00010000, PFM_ALIGNMENT = 0x00000008;
        const short PFE_RTLPARA = 0x0001, PFA_LEFT = 1, PFA_RIGHT = 2;
        const int EM_GETPARAFORMAT = 0x043D;
        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        static extern IntPtr SendPara(IntPtr h, int msg, IntPtr w, ref PARAFORMAT2 p);

        // Sets the paragraph at ls to run right to left (right aligned) or left to right.
        // Leaves it alone when it already does, so typing never reflows the line.
        void SetDirection(int ls, bool rtl) { SetDirection(ls, rtl, null); }

        void SetDirection(int ls, bool rtl, Known k)
        {
            var pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.rgxTabs = new int[0x20];
            if (k != null && k.ParaOk && ls >= k.ParaFrom && ls <= k.ParaTo)
            {
                if (k.Rtl == rtl && k.Align == (rtl ? PFA_RIGHT : PFA_LEFT)) return;
                ed.Select(ls, 0);
            }
            else
            {
                ed.Select(ls, 0);
                SendPara(ed.Handle, EM_GETPARAFORMAT, IntPtr.Zero, ref pf);
                bool now = (pf.wReserved & PFE_RTLPARA) != 0;
                if (now == rtl && pf.wAlignment == (rtl ? PFA_RIGHT : PFA_LEFT)) return;
            }
            pf.dwMask = PFM_RTLPARA | PFM_ALIGNMENT;
            pf.wReserved = rtl ? PFE_RTLPARA : (short)0;        // wEffects
            pf.wAlignment = rtl ? PFA_RIGHT : PFA_LEFT;
            SendPara(ed.Handle, EM_SETPARAFORMAT, IntPtr.Zero, ref pf);
        }

        // Restyles every line touched by [start, start+len).
        void StyleRange(int start, int len) { StyleRange(start, len, ed.Text); }

        // t is the editor's text as it is now, from a caller that has just read it.
        void StyleRange(int start, int len, string t)
        {
            EnsureStyles();
            if (t.Length == 0) return;
            start = Math.Max(0, Math.Min(start, t.Length));
            int end = Math.Max(start, Math.Min(t.Length, start + Math.Max(0, len)));
            int ls = start == 0 ? 0 : t.LastIndexOf('\n', start - 1) + 1;
            // One line back too: a table header turns bold when the |---| line under it
            // is typed.
            if (file == null && ls > 0) ls = ls >= 2 ? t.LastIndexOf('\n', ls - 2) + 1 : 0;
            int stop = t.IndexOf('\n', end);
            if (stop < 0) stop = t.Length;
            bool[] fence = FenceFor(t);
            bool many = ManyLines(t, ls, stop);

            Freeze(many);
            ed.PauseUndo();
            int a = ed.SelectionStart, l = ed.SelectionLength;
            try
            {
                Known k = many ? ReadKnown(t, start, end) : null;
                bool rtl = !IsSource && RtlAbove(t, ls, fence);
                var cur = new CodeCursor();
                int recolourTo = -1;
                while (ls <= stop && ls <= t.Length)
                {
                    int le = t.IndexOf('\n', ls);
                    if (le < 0) le = t.Length;
                    var li = Analyze(t, ls, le, fence);
                    if (li.Kind == Blk.Code) li.Kinds = CodeKinds(t, ls, le, cur);
                    else if (li.Kind == Blk.Fence) recolourTo = Math.Max(recolourTo, RecolourTo(t, ls));
                    rtl = LineRtl(t, ls, le, fence, rtl);
                    SetDirection(ls, rtl, k);
                    StyleLine(t, ls, le, li, rtl, k);
                    if (le >= t.Length) { ls = -1; break; }
                    ls = le + 1;
                }
                if (ls >= 0) ls = RunOnCode(t, ls, recolourTo, cur, fence, many);
                // Lines below with no letters of their own (blank lines, a lone "- ")
                // follow the direction the edit may just have changed.
                for (int n = 0; !IsSource && n < 50 && ls >= 0 && ls <= t.Length; n++)
                {
                    int le = t.IndexOf('\n', ls);
                    if (le < 0) le = t.Length;
                    if (Bidi.LineDir(t, ls, le) != 0 || (ls < fence.Length && fence[ls])) break;
                    SetDirection(ls, LineRtl(t, ls, le, fence, rtl), k);
                    if (le >= t.Length) break;
                    ls = le + 1;
                }
            }
            finally
            {
                ed.Select(a, l);
                ed.ResumeUndo();
                Thaw();
            }
        }

        // Formats one line, its line break included, run by run. The line break takes the
        // line's look so a caret after it starts clean.
        void StyleLine(string t, int ls, int le, LineInfo li, bool rtl, Known k)
        {
            int runStart = -1;
            Fmt run = new Fmt();
            for (int p = ls; p <= le && p < t.Length; p++)
            {
                byte st = p < styles.Count ? styles[p] : (byte)0;
                bool skip = file == null && ((st & Md.Pic) != 0 || t[p] == Md.Mark);
                if (skip)
                {
                    if (runStart >= 0) { Put(runStart, p, run, k); runStart = -1; }
                    continue;
                }
                Fmt f = t[p] == '\n' ? FormatFor(li, int.MaxValue, 0) : FormatFor(li, p - ls, st);
                if (t[p] == '\n') { f.Back = Theme.Bg; f.Style &= ~(FontStyle.Underline | FontStyle.Strikeout); }
                f.Rtl = RtlFontFor(t[p], rtl, li, st);
                if (runStart >= 0 && !f.Same(run)) { Put(runStart, p, run, k); runStart = -1; }
                if (runStart < 0) { runStart = p; run = f; }
            }
            int last = Math.Min(le + 1, t.Length);
            if (runStart >= 0 && last > runStart) Put(runStart, last, run, k);
        }

        static Color CodeColor(byte k)
        {
            switch (k)
            {
                case Code.Keyword: return Theme.CodeKeyword;
                case Code.Type: return Theme.CodeType;
                case Code.Str: return Theme.CodeString;
                case Code.Comment: return Theme.CodeComment;
                case Code.Number: return Theme.CodeNumber;
                case Code.Func: return Theme.CodeFunc;
                case Code.Removed: return Theme.CodeRemoved;
                default: return Theme.CodeText;
            }
        }

        // The ``` blocks of t, worked out once per version of the text.
        string fbText;
        List<Md.Fence> fbList;

        List<Md.Fence> FencesFor(string t)
        {
            if (!ReferenceEquals(fbText, t)) { fbText = t; fbList = Md.Fences(t); }
            return fbList;
        }

        // The last block whose opening line starts at or before x; -1 for none.
        static int LastOpeningAt(List<Md.Fence> fs, int x)
        {
            int lo = 0, hi = fs.Count - 1, b = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (fs[mid].Open <= x) { b = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return b;
        }

        // The block that x is in (its opening line or body, not its closing line); -1 for
        // none.
        static int BlockAt(List<Md.Fence> fs, int x)
        {
            int b = LastOpeningAt(fs, x);
            return b >= 0 && x < fs[b].Close ? b : -1;
        }

        // How far a pass over the lines of code blocks has got: the block, its language and
        // the state the line at Next starts in.
        class CodeCursor
        {
            internal int Next = -1, Block = -1, State;
            internal Code.Lang Lang;
        }

        // The start state of the last code line worked out, for the caret's format that
        // follows each restyle.
        string memoText;
        int memoLine = -1, memoBlock, memoState;

        // Syntax colours of the characters of code line [ls, le); null when its block names
        // no language. Carried on from the line above when that one was just done, else
        // read from the top of the block.
        byte[] CodeKinds(string t, int ls, int le, CodeCursor cur)
        {
            var fs = file == null ? FencesFor(t) : null;
            int b = fs == null ? 0 : BodyBlockAt(fs, ls);
            if (b < 0) { cur.Next = -1; cur.Block = -1; return null; }
            if (cur.Next != ls || cur.Block != b)
            {
                cur.Block = b;
                cur.Lang = Code.Find(fs == null ? file.Type.Syntax : fs[b].Info);
                if (cur.Lang == null) cur.State = Code.Normal;
                else if (ReferenceEquals(memoText, t) && memoLine == ls && memoBlock == b) cur.State = memoState;
                else if (file != null) cur.State = SourceState(cur.Lang, t, ls);
                else cur.State = Code.Skip(cur.Lang, t, fs[b].Body, ls, Code.Normal);
            }
            cur.Next = le + 1;
            if (cur.Lang == null) return null;
            memoText = t; memoLine = ls; memoBlock = b; memoState = cur.State;
            var kinds = new byte[le - ls];
            cur.State = Code.Line(cur.Lang, t, ls, le, cur.State, kinds);
            return kinds;
        }

        // Keep the scanner state at the start of the active line. Edits there don't
        // change its incoming state, even in a multi-line string or comment.
        int sourceLine, sourceState;

        int SourceState(Code.Lang lang, string t, int ls)
        {
            if (ls < sourceLine) sourceLine = sourceState = 0;
            sourceState = Code.Skip(lang, t, sourceLine, ls, sourceState);
            sourceLine = ls;
            return sourceState;
        }

        // The last edit, so a restyle can tell how lines after it looked before: the text
        // before (prevText) and after it (prevNew), and the span replaced.
        string prevText, prevNew;
        int prevAt, prevDel, prevIns;
        List<Md.Fence> prevFences;
        bool[] prevMask;

        void NoteEdit(string before, string after, int at, int del, int ins)
        {
            bool fits = before != null && after != null && before.Length - del + ins == after.Length;
            prevText = fits ? before : null;
            prevNew = fits ? after : null;
            prevAt = at; prevDel = del; prevIns = ins;
            if (at < sourceLine) sourceLine = sourceState = 0;
            prevFences = ReferenceEquals(before, fbText) ? fbList : null;
            prevMask = ReferenceEquals(before, pxText) ? pxFence : null;
        }

        // Where the line start x of t was before the last edit; -1 when it is new text, or
        // when t is not what that edit left.
        int OldOffset(string t, int x)
        {
            if (prevText == null || !ReferenceEquals(t, prevNew)) return -1;
            if (x <= prevAt) return x;
            if (x >= prevAt + prevIns) return x - prevIns + prevDel;
            return -1;
        }

        List<Md.Fence> OldFences()
        {
            if (prevFences == null) prevFences = Md.Fences(prevText);
            return prevFences;
        }

        // When the line at ls opens a block whose language the last edit changed, the end of
        // that block: all of it takes the new colours. Otherwise -1.
        int RecolourTo(string t, int ls)
        {
            if (prevText == null || !ReferenceEquals(t, prevNew)) return -1;
            var fs = FencesFor(t);
            int b = BlockAt(fs, ls);
            if (b < 0 || fs[b].Open != ls) return -1;
            var now = Code.Find(fs[b].Info);
            int x = OldOffset(t, ls);
            if (x >= 0)
            {
                var old = OldFences();
                int ob = BlockAt(old, x);
                if (ob >= 0 && old[ob].Open == x && Code.Find(old[ob].Info) == now) return -1;
            }
            return fs[b].Close;
        }

        // The state code line x of t started in before the last edit; -1 when unknown.
        int OldState(string t, int x, Code.Lang lang)
        {
            int ox = OldOffset(t, x);
            if (ox < 0) return -1;
            if (file != null)
                return sourceLine <= prevAt ? Code.Skip(lang, prevText, sourceLine, ox, sourceState)
                                            : Code.Skip(lang, prevText, 0, ox, Code.Normal);
            var old = OldFences();
            int b = BlockAt(old, ox);
            if (b < 0 || ox < old[b].Body || Code.Find(old[b].Info) != lang) return -1;
            return Code.Skip(lang, prevText, old[b].Body, ox, Code.Normal);
        }

        // An edit that opens or closes a comment or a string running over lines changes the
        // lines after it too, up to the end of its block; so does a new language on the
        // opening ```. Those lines are restyled until one starts the way it did before.
        // Returns the line start the pass stopped at, -1 at the end of the text.
        int RunOnCode(string t, int ls, int recolourTo, CodeCursor cur, bool[] fence, bool many)
        {
            var fs = file == null ? FencesFor(t) : null;
            int old = -2, n = 0;
            while (ls < t.Length)
            {
                if (ls >= recolourTo)
                {
                    if (cur.Next != ls || cur.Lang == null || (fs != null && ls >= fs[cur.Block].Close)) break;
                    if (prevText == null || !ReferenceEquals(t, prevNew)) break;
                    if (old == -2) old = OldState(t, ls, cur.Lang);
                    if (old == cur.State) break;
                }
                // Past a few dozen lines this is a long pass: see Freeze.
                if (++n == 40 && !many) ed.Blur();
                int le = t.IndexOf('\n', ls);
                if (le < 0) le = t.Length;
                var li = Analyze(t, ls, le, fence);
                if (li.Kind == Blk.Code)
                {
                    li.Kinds = CodeKinds(t, ls, le, cur);
                    if (old >= 0 && cur.Lang != null) old = Code.Line(cur.Lang, t, ls, le, old, null);
                }
                StyleLine(t, ls, le, li, false, null);
                if (le >= t.Length) return -1;
                ls = le + 1;
            }
            return ls;
        }

        // More than a few dozen lines in [a, b): a paste or a whole note, not typing.
        static bool ManyLines(string t, int a, int b)
        {
            int n = 0;
            b = Math.Min(b, t.Length);
            for (int i = Math.Max(0, a); i < b; i++)
                if (t[i] == '\n' && ++n > 40) return true;
            return false;
        }

        // Typing at a caret uses the format the caret's spot would get, so a character
        // typed right after "- " or inside a heading never flashes in the marker colour.
        void SetInsertFormat()
        {
            if (loading || ed.SelectionLength != 0) return;
            SetInsertFormat(ed.Text);
        }

        void SetInsertFormat(string t)
        {
            if (loading || ed.SelectionLength != 0) return;
            int c = Math.Min(ed.SelectionStart, t.Length);
            int ls = c == 0 ? 0 : t.LastIndexOf('\n', c - 1) + 1;
            int le = t.IndexOf('\n', c);
            if (le < 0) le = t.Length;
            bool[] fence = FenceFor(t);
            var li = Analyze(t, ls, le, fence);
            byte st = (c > 0 && c - 1 < styles.Count && t[c - 1] != '\n') ? (byte)(styles[c - 1] & ~Md.Pic) : (byte)0;
            int i = Math.Max(c - ls, li.Marker);
            if (li.Kind == Blk.Code)
            {
                // In code the next letter most likely carries on the word before it.
                li.Kinds = CodeKinds(t, ls, le, new CodeCursor());
                if (li.Kinds != null && c > ls) i = c - ls - 1;
            }
            var f = FormatFor(li, i, st);
            // On a right-to-left line the next letter is most likely Arabic too.
            bool rtl = li.Kind != Blk.Fence && li.Kind != Blk.Code && (st & Md.Code) == 0 &&
                       LineRtl(t, ls, le, fence, RtlAbove(t, ls, fence));
            f.Rtl = rtl;
            try { SetSelFormat(f); }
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
        // A long pass (a paste, a whole note) also takes the editor's focus off for its
        // duration: see DarkEditor.Blur.
        void Freeze() { Freeze(false); }

        void Freeze(bool longPass)
        {
            if (frozen++ == 0 && ed.IsHandleCreated)
            {
                SendMessage(ed.Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref frozenScroll);
                savedMask = SendMessage(ed.Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
                SendMessage(ed.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            }
            if (longPass && ed.IsHandleCreated) ed.Blur();
        }

        void Thaw()
        {
            if (frozen == 0 || --frozen > 0) return;
            ed.Unblur();
            if (!ed.IsHandleCreated) return;
            SendMessage(ed.Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref frozenScroll);
            SendMessage(ed.Handle, EM_SETEVENTMASK, IntPtr.Zero, savedMask);
            SendMessage(ed.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            ed.Invalidate();
            if (sb != null) sb.Sync();
        }
    }
}
