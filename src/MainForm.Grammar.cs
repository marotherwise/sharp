using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        // Grammar fix works as you type: each sentence is checked when you finish it (or
        // pause at the end of a line) and the fix is put in place right away. The fixed text
        // glows for a moment, and Undo on the toast (or Ctrl+Z) puts the original back.
        class Done { internal int At; internal string Was, Fixed; }

        Done lastFix;
        volatile string liveText = "";
        string lastChecked;
        volatile int checkGen;
        readonly Timer pause = new Timer { Interval = 700 };
        readonly Timer glow = new Timer { Interval = 1200 };

        static readonly Regex LineMarker = new Regex(@"^[ \t]*(?:#{1,3} |[-*+] \[[ xX]\] |[-*+] |\d+[.)] |> )*", RegexOptions.Compiled);

        void HookGrammar()
        {
            // Grammar was on, but a new Sharp wants a newer model: fetch it in the background.
            if (Program.GrammarOn && !Grammar.Installed && System.IO.Directory.Exists(Grammar.Dir)) Grammar.StartDownload();
            ed.FixRuns = FixRunsList;
            glow.Tick += delegate { glow.Stop(); if (lastFix != null) ed.Invalidate(); glowing = false; };
            ed.KeyPress += delegate(object o, KeyPressEventArgs e)
            {
                if (e.KeyChar == '.' || e.KeyChar == '?' || e.KeyChar == '!')
                    BeginInvoke(new Action(delegate { CheckBefore(ed.SelectionStart); }));
            };
            ed.TextChanged += delegate
            {
                // OnTextChanged has just read the text into lastText (it skips loads).
                liveText = loading ? ed.Text : lastText;
                pause.Stop();
                if (!GrammarReady) return;
                Grammar.Warm();   // typing: have the model ready by the end of the sentence
                pause.Start();
            };
            // A short pause after typing checks the sentence being written, so a line without
            // a final period gets fixed too. Only at the end of a line, never mid-edit.
            pause.Tick += delegate
            {
                pause.Stop();
                if (!GrammarReady || ed.SelectionLength != 0) return;
                int c = ed.SelectionStart;
                string v = ed.Text;
                int le = v.IndexOf('\n', c);
                if ((le < 0 ? v.Substring(c) : v.Substring(c, le - c)).Trim().Length == 0) CheckBefore(c);
            };
        }

        bool glowing;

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
            int gen = checkGen;
            Func<bool> still = delegate { return gen == checkGen && liveText.Contains(sentence); };   // skip it if it was edited away meanwhile
            Task.Factory.StartNew(delegate { return Grammar.Fix(sentence, context, still); }).ContinueWith(delegate(Task<string> t)
            {
                if (t.IsFaulted || t.Result == null || IsDisposed) return;
                try { BeginInvoke(new Action(delegate { if (gen == checkGen) Apply(start, sentence, t.Result); })); } catch { }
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

        // Puts the fix in place, if the sentence is still there and not being edited.
        void Apply(int at, string was, string corrected)
        {
            if (!GrammarReady || ed.SelectionLength != 0) return;
            // A line written without a final stop keeps it that way.
            char last = was[was.Length - 1];
            if (last != '.' && last != '?' && last != '!' && corrected.EndsWith(".") && !corrected.EndsWith(".."))
                corrected = corrected.Substring(0, corrected.Length - 1);
            if (corrected == was) return;

            string v = ed.Text;
            if (at + was.Length > v.Length || v.Substring(at, was.Length) != was)
            {
                // Text above it moved the sentence: find it nearby.
                int from = Math.Max(0, at - 400);
                at = v.IndexOf(was, from, Math.Min(v.Length - from, was.Length + 800), StringComparison.Ordinal);
                if (at < 0) return;
            }
            int caret = ed.SelectionStart;
            if (caret > at && caret < at + was.Length) return;   // the writer is in the middle of it

            var st = new List<byte>();
            for (int i = 0; i < corrected.Length; i++) st.Add(0);
            lastChecked = corrected;   // no need to check the fix itself
            ReplaceSpan(at, at + was.Length, corrected, st, false);
            ed.Select(caret >= at + was.Length ? caret + corrected.Length - was.Length : caret, 0);

            lastFix = new Done { At = at, Was = was, Fixed = corrected };
            glowing = true;
            glow.Stop(); glow.Start();
            ed.Invalidate();
            Notify("Fixed", "Undo", UndoFix, 4);
        }

        // Puts the writer's own text back, if the fixed text is still there.
        void UndoFix()
        {
            var f = lastFix;
            lastFix = null;
            if (f == null || ed.ReadOnly) return;
            string v = ed.Text;
            int at = f.At;
            if (at + f.Fixed.Length > v.Length || v.Substring(at, f.Fixed.Length) != f.Fixed)
            {
                int from = Math.Max(0, at - 400);
                at = v.IndexOf(f.Fixed, from, Math.Min(v.Length - from, f.Fixed.Length + 800), StringComparison.Ordinal);
                if (at < 0) return;
            }
            int caret = ed.SelectionStart;
            var st = new List<byte>();
            for (int i = 0; i < f.Was.Length; i++) st.Add(0);
            lastChecked = f.Was;   // kept as written: don't fix it again
            ReplaceSpan(at, at + f.Fixed.Length, f.Was, st, false);
            ed.Select(caret >= at + f.Fixed.Length ? caret + f.Was.Length - f.Fixed.Length : Math.Min(caret, at + f.Was.Length), 0);
            ed.Invalidate();
        }

        // The span just fixed glows for a moment, so the change is seen.
        List<int> FixRunsList()
        {
            var r = new List<int>();
            if (glowing && lastFix != null)
            {
                string v = ed.Text;
                int at = lastFix.At;
                if (at + lastFix.Fixed.Length <= v.Length && v.Substring(at, lastFix.Fixed.Length) == lastFix.Fixed)
                { r.Add(at); r.Add(at + lastFix.Fixed.Length); }
            }
            return r;
        }
    }
}
