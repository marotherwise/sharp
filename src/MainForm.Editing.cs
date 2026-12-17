using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        static readonly Regex AnyBlockRe = new Regex(@"^([ \t]*)(#{1,6}[ \t]+|>[ \t]?|[-*+][ \t]+\[[ xX]\][ \t]+|[-*+][ \t]+|\d{1,9}[.)][ \t]+)?", RegexOptions.Compiled);

        // Rewrites the block marker of every selected line. mode: "h" (cycle # / ## /
        // ### / none), "l" bullet, "n" numbered, "t" task, "q" quote. Applying a mode
        // every line already has removes it. Inline styles of the text are kept.
        void ApplyBlock(string mode)
        {
            string v = ed.Text;
            int a = ed.SelectionStart, b = a + ed.SelectionLength;
            int ls = a == 0 ? 0 : v.LastIndexOf('\n', a - 1) + 1;
            int le = v.IndexOf('\n', b);
            if (le < 0) le = v.Length;
            if (b > a && b <= v.Length && v[b - 1] == '\n') le = b - 1;
            if (le < ls) le = ls;

            string block = v.Substring(ls, le - ls);
            string[] lines = block.Split('\n');
            var have = new List<string>();
            bool all = true;
            int real = 0, firstLvl = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var m = AnyBlockRe.Match(lines[i]);
                string mk = m.Groups[2].Success ? m.Groups[2].Value : "";
                have.Add(mk);
                if (lines[i].Trim().Length == 0 && lines.Length > 1) continue;
                real++;
                if (real == 1 && mk.StartsWith("#")) firstLvl = mk.TrimEnd().Length;
                if (!IsMode(mk, mode)) all = false;
            }
            if (real == 0) all = false;

            var sb2 = new StringBuilder();
            var ns = new List<byte>(block.Length + 16);
            int p = ls, num = 1;
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) { sb2.Append('\n'); ns.Add(0); p++; }
                string ln = lines[i];
                var m = AnyBlockRe.Match(ln);
                string indent = m.Groups[1].Value;
                int oldLen = m.Length;
                bool blank = ln.Trim().Length == 0 && lines.Length > 1;
                string mk;
                if (blank) mk = null;
                else if (mode == "h") mk = firstLvl >= 3 ? "" : new string('#', firstLvl + 1) + " ";
                else if (all) mk = "";
                else if (mode == "l") mk = "- ";
                else if (mode == "n") mk = (num++) + ". ";
                else if (mode == "t") mk = "- [ ] ";
                else mk = "> ";

                if (mk == null)
                {
                    sb2.Append(ln);
                    for (int k = 0; k < ln.Length; k++) ns.Add(p + k < styles.Count ? styles[p + k] : (byte)0);
                }
                else
                {
                    string head = (mode == "h" ? "" : indent) + mk;
                    sb2.Append(head).Append(ln, oldLen, ln.Length - oldLen);
                    for (int k = 0; k < head.Length; k++) ns.Add(0);
                    for (int k = oldLen; k < ln.Length; k++) ns.Add(p + k < styles.Count ? styles[p + k] : (byte)0);
                }
                p += ln.Length;
            }
            ReplaceSpan(ls, le, sb2.ToString(), ns, true);
        }

        static bool IsMode(string mk, string mode)
        {
            if (mode == "l") return mk.Length > 0 && "-*+".IndexOf(mk[0]) >= 0 && mk.IndexOf('[') < 0;
            if (mode == "n") return mk.Length > 0 && char.IsDigit(mk[0]);
            if (mode == "t") return mk.IndexOf('[') >= 0;
            if (mode == "q") return mk.StartsWith(">");
            return false;
        }

        // Replaces text [from, to) with `text` whose per-char styles are `st`, keeping
        // every other style, then restyles and saves. Optionally selects the new span.
        void ReplaceSpan(int from, int to, string text, List<byte> st, bool select)
        {
            string v = ed.Text;
            EnsureStyles();
            Freeze();
            popBusy = true;
            loading = true;
            try
            {
                // Freeze masks native change notifications, so don't depend on TextChanged here.
                InvalidateFind();
                ed.Select(from, to - from);
                ed.SelectedText = text;
                lastText = liveText = ed.Text;
                NoteEdit(v, lastText, from, to - from, text.Length);
                if (file == null)
                {
                    styles.RemoveRange(from, to - from);
                    styles.InsertRange(from, st);
                    EnsureStyles();
                    imgPos = ScanMarks(lastText);
                }
            }
            finally
            {
                loading = false;
                popBusy = false;
            }
            if (select) ed.Select(from, text.Length);
            else ed.Select(from + text.Length, 0);
            StyleRange(from, text.Length, lastText);
            RestyleFenceShift(v, from, to, text.Length);
            // Spacing only for the paragraphs the new text sits in, not the whole note.
            ApplyPara(from, text.Length, lastText);
            Thaw();
            ed.Focus();
            if (select && file == null) UpdatePopover();
            EditFinished();
        }

        // Walk back over the unchanged suffix. A delimiter swap can turn a later
        // closing line into code even when every character stays inside a block.
        static bool FenceRolesChanged(List<Md.Fence> old, int oldEnd, List<Md.Fence> now, int newEnd)
        {
            int shift = newEnd - oldEnd;
            for (int i = old.Count - 1, j = now.Count - 1; ; i--, j--)
            {
                bool was = i >= 0 && old[i].Close >= oldEnd;
                bool isNow = j >= 0 && now[j].Close >= newEnd;
                if (!was || !isNow) return was != isNow;
                var a = old[i];
                var b = now[j];
                if (a.Closed != b.Closed || a.Close + shift != b.Close) return true;
                if (a.Open < oldEnd || b.Open < newEnd)
                    return (a.Open < oldEnd) != (b.Open < newEnd);
                if (a.Open + shift != b.Open) return true;
            }
        }

        // A ``` or ~~~ that opens or closes a block changes lines after the text that
        // brought it: those now in or out of a block where they were not before are
        // restyled. A changed delimiter may also leave mask membership alone while
        // changing later opener/closer roles; then restyle from the edit to the end once.
        void RestyleFenceShift(string before, int from, int to, int ins)
        {
            string t = lastText;
            if (file != null || (!HasFence(t) && !HasFence(before))) return;
            var old = prevText != null ? OldFences() : Md.Fences(before);
            if (FenceRolesChanged(old, to, FencesFor(t), from + ins))
            {
                StyleRange(from, t.Length - from, t);
                return;
            }
            bool[] was = prevMask ?? Md.FenceMask(before), now = FenceFor(t);
            int shift = ins - (to - from), a = -1, b = -1;
            for (int i = Math.Max(0, from + ins); i < t.Length && i < now.Length; i++)
            {
                int o = i - shift;
                if (o < 0 || o >= was.Length) break;
                if (was[o] != now[i]) { if (a < 0) a = i; b = i; }
            }
            if (a >= 0) StyleRange(a, b - a + 1, t);
        }

        static bool HasFence(string t)
        {
            return t.IndexOf("```", StringComparison.Ordinal) >= 0 || t.IndexOf("~~~", StringComparison.Ordinal) >= 0;
        }

        static readonly Regex ContinueRe =new Regex(@"^([ \t]*)([-*+][ \t]+\[[ xX]\][ \t]+|[-*+][ \t]+|(\d{1,9})([.)])[ \t]+|>[ \t]?)", RegexOptions.Compiled);

        // Enter inside a list, task list or quote starts the next item; Enter on an empty
        // item ends the list. Returns true when the key was handled.
        bool ContinueBlock()
        {
            if (ed.SelectionLength != 0) return false;
            string v = ed.Text;
            int c = ed.SelectionStart;
            int ls = c == 0 ? 0 : v.LastIndexOf('\n', c - 1) + 1;
            int le = v.IndexOf('\n', c);
            if (le < 0) le = v.Length;
            if (ls < v.Length && Md.FenceMask(v)[ls]) return false;
            string line = v.Substring(ls, le - ls);
            var m = ContinueRe.Match(line);
            if (!m.Success || c < ls + m.Length) return false;

            if (line.Substring(m.Length).Trim().Length == 0)
            {
                ReplaceSpan(ls, ls + m.Length, "", new List<byte>(), false);
                return true;
            }
            string mk = m.Groups[2].Value;
            string next;
            if (m.Groups[3].Success)
            {
                // ١. is followed by ٢. : the next number keeps the digits the list uses.
                string d = m.Groups[3].Value;
                long n = Math.Max(0, Bidi.Number(d));
                next = Bidi.Digits(n + 1, d[0]) + m.Groups[4].Value + " ";
            }
            else if (mk.IndexOf('[') >= 0) next = mk[0] + " [ ] ";
            else next = mk;
            string ins = "\n" + m.Groups[1].Value + next;
            var st = new List<byte>();
            for (int k = 0; k < ins.Length; k++) st.Add(0);
            ReplaceSpan(c, c, ins, st, false);
            return true;
        }

        // Flips the checkbox of a task line; false when the line is not a task.
        bool ToggleTaskAt(int lineStart)
        {
            string v = ed.Text;
            int le = v.IndexOf('\n', lineStart);
            if (le < 0) le = v.Length;
            var m = TaskRe.Match(v.Substring(lineStart, le - lineStart));
            if (!m.Success) return false;
            int at = lineStart + m.Groups[3].Index;
            bool done = m.Groups[3].Value != " ";
            int a = ed.SelectionStart, l = ed.SelectionLength;
            ReplaceSpan(at, at + 1, done ? " " : "x", new List<byte> { 0 }, false);
            ed.Select(a, l);
            return true;
        }

        void ToggleTasks()
        {
            string v = ed.Text;
            int a = ed.SelectionStart;
            int ls = a == 0 ? 0 : v.LastIndexOf('\n', a - 1) + 1;
            if (!ToggleTaskAt(ls)) ApplyBlock("t");
        }

        // Click on a task's box toggles it; Ctrl+click on a link opens it.
        void OnEditorClick(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || ed.SelectionLength != 0) return;
            int idx = ed.GetCharIndexFromPosition(e.Location);
            string v = ed.Text;
            if (idx < 0 || idx > v.Length) return;
            int ls = idx == 0 ? 0 : v.LastIndexOf('\n', Math.Max(0, idx - 1)) + 1;
            if (idx > 0 && idx <= v.Length && v[idx - 1] == '\n') ls = idx;
            int le = v.IndexOf('\n', ls);
            if (le < 0) le = v.Length;
            string line = v.Substring(ls, le - ls);

            var tm = TaskRe.Match(line);
            if (tm.Success)
            {
                int box = ls + tm.Groups[3].Index - 1;
                if (idx >= box && idx <= box + 3) { ToggleTaskAt(ls); return; }
            }
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                foreach (Match lm in LinkRe.Matches(line))
                {
                    if (idx < ls + lm.Index || idx > ls + lm.Index + lm.Length) continue;
                    string url = lm.Groups[3].Success ? lm.Groups[3].Value : lm.Groups[2].Value;
                    if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
                    }
                    return;
                }
            }
        }

        // Wraps the selection as [text](https://) and selects the URL part to type over.
        void MakeLink()
        {
            int a = ed.SelectionStart, l = ed.SelectionLength;
            string v = ed.Text;
            if (l == 0 || v.Substring(a, l).IndexOf('\n') >= 0 || v.Substring(a, l).IndexOf(Md.Mark) >= 0) return;
            EnsureStyles();
            var st = new List<byte>();
            st.Add(0);
            for (int k = a; k < a + l; k++) st.Add(k < styles.Count ? styles[k] : (byte)0);
            string tail = "](https://)";
            for (int k = 0; k < tail.Length; k++) st.Add(0);
            ReplaceSpan(a, a + l, "[" + v.Substring(a, l) + tail, st, false);
            ed.Select(a + 1 + l + 2, "https://".Length);
            HidePopover();
        }

        void ApplyAllStyles()
        {
            EnsureStyles();
            Freeze(true);
            try { StyleRange(0, ed.TextLength); ApplyPara(); }
            finally { Thaw(); }
        }
    }
}
