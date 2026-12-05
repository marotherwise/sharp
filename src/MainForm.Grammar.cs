using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        // A fix waiting for Tab: where the sentence sits, what it said, what it should say.
        class Suggestion { internal int At; internal string Was, Fixed; }

        Suggestion fix;
        int checkGen;
        string lastChecked;
        readonly Timer pause = new Timer { Interval = 1500 };

        static readonly Regex LineMarker = new Regex(@"^[ \t]*(?:#{1,3} |[-*+] \[[ xX]\] |[-*+] |\d+[.)] |> )*", RegexOptions.Compiled);

        void HookGrammar()
        {
            // Grammar was on, but a new Sharp wants a newer model: fetch it in the background.
            if (Program.GrammarOn && !Grammar.Installed && System.IO.Directory.Exists(Grammar.Dir)) Grammar.StartDownload();
            ed.FixRuns = FixRunsList;
            ed.KeyPress += delegate(object o, KeyPressEventArgs e)
            {
                if (e.KeyChar == '.' || e.KeyChar == '?' || e.KeyChar == '!')
                    BeginInvoke(new Action(delegate { CheckBefore(ed.SelectionStart); }));
            };
            ed.TextChanged += delegate
            {
                KeepFix();
                pause.Stop();
                if (Program.GrammarOn) pause.Start();   // the full check, with its file look-ups, waits for the pause
            };
            // A short pause after typing checks the sentence being written, so text without
            // a final period gets checked too. Only at the end of a line, never mid-edit.
            pause.Tick += delegate
            {
                pause.Stop();
                if (!GrammarReady || ed.SelectionLength != 0 || fix != null) return;
                int c = ed.SelectionStart;
                string v = ed.Text;
                int le = v.IndexOf('\n', c);
                if ((le < 0 ? v.Substring(c) : v.Substring(c, le - c)).Trim().Length == 0) CheckBefore(c);
            };
        }

        bool GrammarReady { get { return Program.GrammarOn && Grammar.Installed && loadedReadable && !ed.ReadOnly; } }

        // Enter ends a sentence too; check the line it leaves behind.
        void GrammarOnEnter(int caret)
        {
            if (!GrammarReady) return;
            BeginInvoke(new Action(delegate { CheckBefore(caret); }));
        }

        // Finds the sentence that ends at pos and checks it in the background.
        void CheckBefore(int pos)
        {
            if (!GrammarReady) return;
            string v = ed.Text;
            pos = Math.Min(pos, v.Length);
            int ls = pos == 0 ? 0 : v.LastIndexOf('\n', pos - 1) + 1;
            if (pos <= ls) return;
            var fm = Md.FenceMask(v);
            if (ls < fm.Length && fm[ls]) return;
            string line = v.Substring(ls, pos - ls);
            if (line.TrimStart().StartsWith("|")) return;

            int start = ls + LineMarker.Match(line).Length;
            for (int i = pos - 2; i > start; i--)
            {
                char c = v[i];
                if ((c == '.' || c == '?' || c == '!') && v[i + 1] == ' ') { start = i + 2; break; }
            }
            while (start < pos && v[start] == ' ') start++;
            string sentence = v.Substring(start, pos - start).TrimEnd();
            if (sentence.Length == 0) return;

            EnsureStyles();
            if (!raw)
                for (int i = start; i < start + sentence.Length && i < styles.Count; i++)
                    if (styles[i] != 0) return;
            if (sentence == lastChecked) return;   // the pause after a period would check it again
            lastChecked = sentence;

            string context = TextBefore(v, start, fm);
            int gen = ++checkGen;
            Task.Factory.StartNew(delegate { return Grammar.Fix(sentence, context); }).ContinueWith(delegate(Task<string> t)
            {
                if (t.IsFaulted || t.Result == null || IsDisposed) return;
                try { BeginInvoke(new Action(delegate { Offer(gen, start, sentence, t.Result); })); } catch { }
            });
        }

        // The prose just before a sentence, so the model knows the names and words in use:
        // no code blocks or tables, and no list or heading markers.
        static string TextBefore(string v, int start, bool[] fenced)
        {
            int from = Math.Max(0, start - 1200);
            var sb = new System.Text.StringBuilder();
            foreach (string line in v.Substring(from, start - from).Split('\n'))
            {
                int at = from;
                from += line.Length + 1;
                if (at < fenced.Length && fenced[at]) continue;
                string t = line.TrimEnd('\r');
                if (t.TrimStart().StartsWith("|") || t.TrimStart().StartsWith("```")) continue;
                sb.Append(t.Substring(LineMarker.Match(t).Length)).Append(' ');
            }
            return Grammar.Context(sb.ToString());
        }

        void Offer(int gen, int at, string was, string corrected)
        {
            if (gen != checkGen || !GrammarReady) return;
            string v = ed.Text;
            if (at + was.Length > v.Length || v.Substring(at, was.Length) != was) return;
            fix = new Suggestion { At = at, Was = was, Fixed = corrected };
            ed.Invalidate();
            string shown = corrected.Length > 70 ? corrected.Substring(0, 67) + "…" : corrected;
            Notify(shown, "Tab to fix", ApplyFix, 8);
        }

        // Tab with a fix waiting near the caret applies it.
        bool TabFix()
        {
            if (fix == null || ed.SelectionLength != 0) return false;
            int c = ed.SelectionStart;
            if (c < fix.At || c > fix.At + fix.Was.Length + 2) return false;
            ApplyFix();
            return true;
        }

        void ApplyFix()
        {
            var f = fix;
            DropFix();
            if (f == null || ed.ReadOnly) return;
            string v = ed.Text;
            if (f.At + f.Was.Length > v.Length || v.Substring(f.At, f.Was.Length) != f.Was) return;
            int caret = ed.SelectionStart;
            var st = new List<byte>();
            for (int i = 0; i < f.Fixed.Length; i++) st.Add(0);
            lastChecked = f.Fixed;   // no need to check the fix itself
            ReplaceSpan(f.At, f.At + f.Was.Length, f.Fixed, st, false);
            int end = f.At + f.Was.Length;
            ed.Select(caret >= end ? caret + f.Fixed.Length - f.Was.Length : Math.Min(caret, f.At + f.Fixed.Length), 0);
            toast.Dismiss();
        }

        bool EscFix()
        {
            if (fix == null) return false;
            DropFix();
            toast.Dismiss();
            return true;
        }

        void DropFix()
        {
            if (fix == null) return;
            fix = null;
            ed.Invalidate();
        }

        // Edits elsewhere move the sentence; edits inside it cancel the fix.
        void KeepFix()
        {
            if (fix == null) return;
            string v = ed.Text;
            int from = Math.Max(0, fix.At - 400);
            int k = v.IndexOf(fix.Was, from, Math.Min(v.Length - from, fix.Was.Length + 800), StringComparison.Ordinal);
            if (k < 0) { DropFix(); return; }
            fix.At = k;
        }

        List<int> FixRunsList()
        {
            var r = new List<int>();
            if (fix != null) { r.Add(fix.At); r.Add(fix.At + fix.Was.Length); }
            return r;
        }
    }
}
