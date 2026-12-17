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
        class Done { internal int At; internal string Was, Fixed, Snapshot; }

        Done lastFix;
        volatile string liveText = "";
        string lastChecked;
        int lastCheckedAt = -1;
        volatile int checkGen;
        readonly Timer pause = new Timer { Interval = 700 };
        readonly Timer glow = new Timer { Interval = 1200 };

        static readonly Regex LineMarker = new Regex(@"^[ \t]*(?:#{1,3} |[-*+] \[[ xX]\] |[-*+] |\d+[.)] |> )*", RegexOptions.Compiled);

        void ResetGrammarState()
        {
            checkGen++;
            pause.Stop();
            glow.Stop();
            glowing = false;
            lastFix = null;
            lastChecked = null;
            lastCheckedAt = -1;
        }

        void HookGrammar()
        {
            // Grammar was on, but a new Sharp wants a newer model: fetch it in the background.
            if (Program.GrammarOn && !Grammar.Installed && System.IO.Directory.Exists(Grammar.Dir)) Grammar.StartDownload();
            ed.FixRuns = FixRunsList;
            glow.Tick += delegate { glow.Stop(); if (lastFix != null) ed.Invalidate(); glowing = false; };
            ed.KeyPress += delegate(object o, KeyPressEventArgs e)
            {
                if (e.KeyChar != '.' && e.KeyChar != '?' && e.KeyChar != '!') return;
                int gen = checkGen;
                BeginInvoke(new Action(delegate { if (gen == checkGen) CheckBefore(ed.SelectionStart); }));
            };
            ed.TextChanged += delegate
            {
                // OnTextChanged has just read the text into lastText (it skips loads).
                liveText = loading ? ed.Text : lastText;
                pause.Stop();
                if (loading || !GrammarReady) return;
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
            int gen = checkGen;
            BeginInvoke(new Action(delegate { if (gen == checkGen) CheckBefore(caret); }));
        }

        // Finds the sentence that ends at pos and checks it in the background.
        void CheckBefore(int pos)
        {
            if (!GrammarReady) return;
            string v = ed.Text;
            pos = Math.Min(pos, v.Length);
            int ls = pos == 0 ? 0 : v.LastIndexOf('\n', pos - 1) + 1;
            if (pos <= ls) return;
            var fm = FenceFor(v);
            if (fm[ls] || IsTableLine(v, ls, pos)) return;
            int start = ls + LineMarker.Match(v, ls, pos - ls).Length;
            for (int i = pos - 2; i > start; i--)
            {
                char c = v[i];
                if ((c == '.' || c == '?' || c == '!') && v[i + 1] == ' ') { start = i + 2; break; }
            }
            while (start < pos && v[start] == ' ') start++;
            string sentence = v.Substring(start, pos - start).TrimEnd();
            if (sentence.Length == 0) return;

            int end = start + sentence.Length;
            if (!SentenceBoundaryAfter(v, end) || !Unstyled(start, end)) return;
            if (sentence == lastChecked && start == lastCheckedAt) return;   // the pause after a period would check it again
            lastChecked = sentence;
            lastCheckedAt = start;

            string context = TextBefore(v, start, fm);
            int gen = checkGen;
            Func<bool> still = delegate { return gen == checkGen && SamePrefixThrough(liveText, v, end); };
            Task.Factory.StartNew(delegate { return Grammar.Fix(sentence, context, still); }).ContinueWith(delegate(Task<string> t)
            {
                if (t.IsFaulted || t.Result == null || IsDisposed) return;
                try { BeginInvoke(new Action(delegate { if (gen == checkGen) Apply(start, sentence, t.Result, v); })); } catch { }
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

        static bool IsTableLine(string text, int start, int end)
        {
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            return start < end && text[start] == '|';
        }

        bool Unstyled(int start, int end)
        {
            EnsureStyles();
            if (end > styles.Count) return false;
            for (int i = start; i < end; i++) if (styles[i] != 0) return false;
            return true;
        }

        static bool SentenceBoundaryAfter(string s, int end)
        {
            return end >= s.Length || char.IsWhiteSpace(s[end]);
        }

        static bool SamePrefixThrough(string live, string snapshot, int end)
        {
            return end <= live.Length && end <= snapshot.Length &&
                string.CompareOrdinal(live, 0, snapshot, 0, end) == 0;
        }

        // Puts the fix in place, if the sentence is still there and not being edited.
        void Apply(int at, string was, string corrected, string snapshot)
        {
            if (!GrammarReady || ed.SelectionLength != 0) return;
            // A line written without a final stop keeps it that way.
            char last = was[was.Length - 1];
            if (last != '.' && last != '?' && last != '!' && corrected.EndsWith(".") && !corrected.EndsWith(".."))
                corrected = corrected.Substring(0, corrected.Length - 1);
            if (corrected == was) return;

            string v = ed.Text;
            int end = at + was.Length;
            if (!SamePrefixThrough(v, snapshot, end) || !SentenceBoundaryAfter(v, end)) return;
            int caret = ed.SelectionStart;
            if (caret > at && caret < end) return;   // the writer is in the middle of it

            // The sentence may have been styled, fenced or put in a table since it was checked.
            int ls = LineStart(v, at);
            if (FenceFor(v)[ls] || IsTableLine(v, ls, end) || !Unstyled(at, end)) return;

            lastChecked = corrected;   // no need to check the fix itself
            lastCheckedAt = at;
            ReplaceSpan(at, end, corrected, Zeros(corrected.Length), false);
            ed.Select(caret >= end ? caret + corrected.Length - was.Length : caret, 0);

            lastFix = new Done { At = at, Was = was, Fixed = corrected, Snapshot = lastText };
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
            glow.Stop();
            glowing = false;
            ed.Invalidate();
            if (f == null || ed.ReadOnly) return;
            string v = ed.Text;
            int at = f.At, end = at + f.Fixed.Length;
            if (!SamePrefixThrough(v, f.Snapshot, end) || !SentenceBoundaryAfter(v, end) || !Unstyled(at, end)) return;
            int caret = ed.SelectionStart;
            MarkRestored(f);
            ReplaceSpan(at, end, f.Was, Zeros(f.Was.Length), false);
            ed.Select(caret >= end ? caret + f.Was.Length - f.Fixed.Length : Math.Min(caret, at + f.Was.Length), 0);
        }

        void MarkRestored(Done f)
        {
            checkGen++;   // discard corrections queued before Undo
            lastChecked = f.Was;
            lastCheckedAt = f.At;
        }

        // A native edit (usually Ctrl+Z) that exactly put the last fix's original sentence
        // back at its own offset: forget the fix and mark the original text as checked.
        void CheckRestoredFix(string before, string after)
        {
            var f = lastFix;
            if (f == null) return;
            int oldEnd = f.At + f.Fixed.Length, newEnd = f.At + f.Was.Length;
            int suffix = before.Length - oldEnd;
            if (suffix < 0 || suffix != after.Length - newEnd) return;
            if (!SamePrefixThrough(before, f.Snapshot, oldEnd) ||
                !SamePrefixThrough(after, f.Snapshot, f.At) ||
                string.CompareOrdinal(after, f.At, f.Was, 0, f.Was.Length) != 0 ||
                string.CompareOrdinal(before, oldEnd, after, newEnd, suffix) != 0) return;
            lastFix = null;
            glowing = false;
            glow.Stop();
            MarkRestored(f);
        }

        // The span just fixed glows for a moment, so the change is seen.
        List<int> FixRunsList()
        {
            var r = new List<int>();
            if (glowing && lastFix != null)
            {
                int end = lastFix.At + lastFix.Fixed.Length;
                if (SamePrefixThrough(lastText, lastFix.Snapshot, end))
                { r.Add(lastFix.At); r.Add(end); }
            }
            return r;
        }
    }
}
