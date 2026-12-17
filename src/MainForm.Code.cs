using System;
using System.Collections.Generic;
using System.Text;
using System.Windows.Forms;

namespace Sharp
{
    // Writing code in a source file or a ``` block: Enter keeps the indent, Tab and Shift+Tab indent and
    // outdent, a closing bracket finds its level, Ctrl+E turns lines into a block and
    // Ctrl+Shift+C copies one.
    partial class MainForm
    {
        // The block whose body holds the line at ls, or -1.
        static int BodyBlockAt(List<Md.Fence> fs, int ls)
        {
            int b = BlockAt(fs, ls);
            return b >= 0 && ls >= fs[b].Body ? b : -1;
        }

        // A source file has no delimiter lines. The empty last line is editable too.
        bool CodeAt(string t, int ls, out Md.Fence region)
        {
            if (file != null)
            {
                region = new Md.Fence { Open = -1, Body = 0, Close = t.Length, Info = file.Type.Syntax };
                return IsSource;
            }
            if (HasFence(t))
            {
                var blocks = FencesFor(t);
                int i = BlockAt(blocks, ls);
                if (i >= 0) { region = blocks[i]; return true; }
            }
            region = new Md.Fence();
            return false;
        }

        static int IndentOf(string t, int ls)
        {
            int k = ls;
            while (k < t.Length && (t[k] == ' ' || t[k] == '\t')) k++;
            return k - ls;
        }

        // The indent a block uses: a tab when a line of it starts with one, two spaces when
        // its smallest indent is two, else four.
        static string IndentUnit(string t, Md.Fence f)
        {
            int min = int.MaxValue;
            int ls = f.Body;
            while (ls < f.Close && ls < t.Length)
            {
                int le = t.IndexOf('\n', ls);
                if (le < 0) le = t.Length;
                if (t[ls] == '\t') return "\t";
                int w = IndentOf(t, ls);
                if (w > 0 && ls + w < le) min = Math.Min(min, w);
                ls = le + 1;
            }
            return min == 2 ? "  " : "    ";
        }

        // How many characters at the start of line take one level of indent off it.
        static int OutdentLength(string line, string unit)
        {
            if (line.Length > 0 && line[0] == '\t') return 1;
            int max = unit == "\t" ? 4 : unit.Length, n = 0;
            while (n < max && n < line.Length && line[n] == ' ') n++;
            return n;
        }

        static char CloserOf(char c) { return c == '{' ? '}' : c == '[' ? ']' : c == '(' ? ')' : '\0'; }

        // Enter in a code block keeps the line's indent and adds a level after an opening
        // bracket (or a colon, in Python and YAML); between a pair of brackets it opens an
        // empty line between them. Enter at the end of an opening ``` line that nothing
        // closes yet writes the closing ``` too.
        bool CodeEnter()
        {
            if (ed.SelectionLength != 0 || ed.ReadOnly) return false;
            string t = ed.Text;
            int c = ed.SelectionStart;
            int ls = LineStart(t, c);
            int le = t.IndexOf('\n', c);
            if (le < 0) le = t.Length;
            Md.Fence f;
            if (!CodeAt(t, ls, out f)) return false;
            string ind = t.Substring(ls, Math.Min(IndentOf(t, ls), c - ls));
            if (ls == f.Open)
            {
                if (c != le || !OpensForGood(t, f)) return false;
                int k = ls + IndentOf(t, ls);
                int r = k;
                while (r < le && t[r] == t[k]) r++;
                string ins = "\n" + ind + "\n" + ind + t.Substring(k, r - k);
                ReplaceSpan(c, c, ins, Zeros(ins.Length), false);
                ed.Select(c + 1 + ind.Length, 0);
                return true;
            }
            if (ls < f.Body) return false;
            string before = t.Substring(ls, c - ls).TrimEnd();
            char last = before.Length > 0 ? before[before.Length - 1] : '\0';
            var lang = Code.Find(f.Info);
            bool opens = CloserOf(last) != '\0' || (last == ':' && lang != null && lang.ColonBlocks);
            string text = "\n" + ind + (opens ? IndentUnit(t, f) : "");
            int caret = c + text.Length;
            if (opens && c < le && t[c] == CloserOf(last)) text += "\n" + ind;
            ReplaceSpan(c, c, text, Zeros(text.Length), false);
            ed.Select(caret, 0);
            return true;
        }

        // An opening ``` that no ``` closes, or whose "closing" line names a language and so
        // is really the start of the next block: Enter after it writes its own closing line.
        static bool OpensForGood(string t, Md.Fence f)
        {
            if (!f.Closed) return true;
            int le = t.IndexOf('\n', f.Close);
            if (le < 0) le = t.Length;
            string line = t.Substring(f.Close, le - f.Close).Trim();
            int k = 0;
            while (k < line.Length && (line[k] == '`' || line[k] == '~')) k++;
            return k < line.Length;
        }

        // Tab in a code block: spaces to the next indent stop (or a tab, where the block
        // uses tabs); over several lines, a level more for each. Shift+Tab takes a level off.
        bool CodeTab(bool back)
        {
            if (ed.ReadOnly) return false;
            string t = ed.Text;
            int a = ed.SelectionStart, l = ed.SelectionLength, b = Math.Min(a + l, t.Length);
            int ls = LineStart(t, a);
            Md.Fence f;
            if (!CodeAt(t, ls, out f) || ls < f.Body) return false;
            int lastLs = LineStart(t, l > 0 && t[b - 1] == '\n' ? b - 1 : b);
            if (file == null && lastLs >= f.Close) return false;
            int le = t.IndexOf('\n', lastLs);
            if (le < 0) le = t.Length;
            if (file == null && HasPictures(t, ls, le)) return false;
            string unit = IndentUnit(t, f);
            bool multi = lastLs > ls;
            if (!back && !multi)
            {
                string ins = unit == "\t" ? unit : new string(' ', unit.Length - (a - ls) % unit.Length);
                ReplaceSpan(a, b, ins, Zeros(ins.Length), false);
                return true;
            }
            string[] lines = t.Substring(ls, le - ls).Split('\n');
            var sb = new StringBuilder(le - ls + lines.Length * unit.Length);
            int firstDelta = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i], nl;
                if (back) nl = ln.Substring(OutdentLength(ln, unit));
                else nl = multi && ln.Trim().Length == 0 ? ln : unit + ln;
                if (i == 0) firstDelta = nl.Length - ln.Length;
                if (i > 0) sb.Append('\n');
                sb.Append(nl);
            }
            string text = sb.ToString();
            if (text.Length == le - ls && text == t.Substring(ls, le - ls)) return true;
            int delta = text.Length - (le - ls);
            ReplaceSpan(ls, le, text, Zeros(text.Length), false);
            // The selection keeps to the same text.
            int na = Math.Max(ls, a + firstDelta);
            int nb = Math.Max(na, b + delta);
            ed.Select(na, l == 0 ? 0 : nb - na);
            return true;
        }

        // Typing }, ] or ) on a code line of nothing but indent puts it at the indent of the
        // line its pair opened on.
        bool CodeCloser(char ch)
        {
            if (ed.ReadOnly || ed.SelectionLength != 0) return false;
            string t = ed.Text;
            int c = ed.SelectionStart;
            int ls = LineStart(t, c);
            if (c == ls || IndentOf(t, ls) < c - ls) return false;
            Md.Fence f;
            if (!CodeAt(t, ls, out f) || ls < f.Body) return false;
            char open = ch == '}' ? '{' : ch == ']' ? '[' : '(';
            int depth = 0, at = -1;
            for (int k = ls - 1; k >= f.Body; k--)
            {
                if (t[k] == ch) depth++;
                else if (t[k] == open) { if (depth == 0) { at = k; break; } depth--; }
            }
            if (at < 0) return false;
            int ols = LineStart(t, at);
            string target = t.Substring(ols, IndentOf(t, ols));
            if (target == t.Substring(ls, c - ls)) return false;
            ReplaceSpan(ls, c, target + ch, Zeros(target.Length + 1), false);
            return true;
        }

        // Ctrl+E: `code` within a line. Over several lines it puts them in a ``` block (the
        // caret waits after the ``` for a language), or, when they are a block's code
        // already, takes the block's ``` lines away.
        void ToggleCode()
        {
            int a = ed.SelectionStart, l = ed.SelectionLength;
            string t = ed.Text;
            if (l > 0 && a + l <= t.Length && t.Substring(a, l).TrimEnd('\n').IndexOf('\n') >= 0 && CodeBlockOver(t, a, a + l))
                return;
            Toggle(8);
        }

        bool CodeBlockOver(string t, int a, int b)
        {
            int ls = LineStart(t, a);
            int le = t.IndexOf('\n', b > a && t[b - 1] == '\n' ? b - 1 : b);
            if (le < 0) le = t.Length;
            if (HasPictures(t, ls, le)) return false;
            var fs = Md.Fences(t);
            int bi = BodyBlockAt(fs, ls);
            if (bi >= 0)
            {
                var f = fs[bi];
                if (le > f.Close) return false;
                int end = f.Closed ? t.IndexOf('\n', f.Close) : t.Length;
                if (end < 0) end = t.Length;
                string body = t.Substring(f.Body, f.Close - f.Body);
                if (f.Closed && body.EndsWith("\n")) body = body.Substring(0, body.Length - 1);
                ReplaceSpan(f.Open, end, body, Zeros(body.Length), false);
                ed.Select(f.Open, body.Length);
                return true;
            }
            // Lines that hold a ``` of their own are left to the inline toggle.
            foreach (var f in fs)
                if (f.Open < le && (f.Closed ? f.Close : t.Length) >= ls) return false;
            EnsureStyles();
            string src = Md.Source(t.Substring(ls, le - ls), styles.GetRange(ls, Math.Min(le, styles.Count) - ls));
            string text = "```\n" + src + "\n```";
            ReplaceSpan(ls, le, text, Zeros(text.Length), false);
            ed.Select(ls + 3, 0);
            return true;
        }

        // Ctrl+Shift+C in a code block: its code, without the ``` lines.
        bool CopyCodeBlock()
        {
            string t = ed.Text;
            int ls = LineStart(t, Math.Min(ed.SelectionStart, t.Length));
            var fs = Md.Fences(t);
            int b = BlockAt(fs, ls);
            if (b < 0) return false;
            var f = fs[b];
            string body = t.Substring(f.Body, Math.Max(0, f.Close - f.Body)).Replace(Md.Mark.ToString(), "");
            if (body.EndsWith("\n")) body = body.Substring(0, body.Length - 1);
            if (body.Trim().Length == 0) { Notify("This code block is empty."); return true; }
            try { Clipboard.SetText(body.Replace("\n", "\r\n")); }
            catch { Notify("Could not copy."); return true; }
            Notify("Code copied");
            return true;
        }
    }
}
