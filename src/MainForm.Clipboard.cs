using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        // Rendered markdown or raw source. The caret keeps its line and column.
        void SetFormatting(bool on)
        {
            if (Program.Formatting == on) return;
            if (!SaveNow()) return;
            string t = ed.Text;
            int c = Math.Min(ed.SelectionStart, t.Length);
            int line = 0, ls = 0;
            for (int i = 0; i < c; i++) if (t[i] == '\n') { line++; ls = i + 1; }
            int col = c - ls;
            Program.Formatting = on;
            Program.SaveSettings(CurrentBounds());
            LoadNote(Program.Pos, false);
            t = ed.Text;
            int p = 0;
            for (int k = 0; k < line; k++) { int nx = t.IndexOf('\n', p); if (nx < 0) break; p = nx + 1; }
            int le = t.IndexOf('\n', p);
            if (le < 0) le = t.Length;
            ed.Select(Math.Min(p + col, le), 0);
            ed.ScrollToCaret();
            ed.Focus();
            Notify(on ? "Formatting on" : "Raw markdown");
        }

        // The note as markdown, whichever way it is shown.
        string CurrentMarkdown()
        {
            EnsureStyles();
            return raw ? ed.Text : Md.Serialize(ed.Text, styles, imgRefs);
        }

        // Copy always puts plain text on the clipboard, plus the note's own markdown so a
        // paste back into Sharp keeps bold, lists and pictures. With "Copy with
        // formatting" on, other apps also get rich text (colours dropped).
        void CopySelection(bool cut)
        {
            int a = ed.SelectionStart, l = ed.SelectionLength;
            string t = ed.Text;
            if (a < 0 || a >= t.Length) return;
            if (a + l > t.Length) l = t.Length - a;
            if (l <= 0) return;
            string sub = t.Substring(a, l);
            string md;
            if (raw) md = sub;
            else
            {
                EnsureStyles();
                var st = styles.GetRange(a, Math.Min(l, Math.Max(0, styles.Count - a)));
                while (st.Count < l) st.Add(0);
                int k0 = Math.Min(MarksBefore(a), imgRefs.Count), kc = 0;
                foreach (char ch in sub) if (ch == Md.Mark) kc++;
                kc = Math.Min(kc, imgRefs.Count - k0);
                md = Md.Serialize(sub, st, imgRefs.GetRange(k0, kc));
            }
            var plain = new StringBuilder(sub.Length);
            foreach (char ch in sub) if (ch != Md.Mark && ch != '\uFFFC') plain.Append(ch);
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, plain.ToString().Replace("\n", "\r\n"));
            data.SetData(MdFormat, md);
            if (Program.CopyRich && !raw)
            {
                try
                {
                    string rtf = ed.SelectedRtf;
                    rtf = Regex.Replace(rtf, @"\\(cf|cb|highlight|chcbpat)\d+ ?", "");
                    data.SetData(DataFormats.Rtf, rtf);
                }
                catch { }
            }
            try { Clipboard.SetDataObject(data, true); }
            catch { Notify("Could not copy."); return; }
            if (cut && !ed.ReadOnly) ed.SelectedText = "";
        }

        void PasteMarkdown(string md)
        {
            md = md.Replace("\r\n", "\n");
            if (raw) { ed.SelectedText = md; return; }
            var ms = Md.ImageRefs(md);
            int pos = 0;
            for (int k = 0; k < ms.Count; k++)
            {
                var m = ms[k];
                string before = md.Substring(pos, m.Index - pos);
                if (before.EndsWith("\n")) before = before.Substring(0, before.Length - 1);
                InsertParsed(before);
                string path = Media.Resolve(m.Groups[1].Value);
                string alt = m.Groups["alt"].Value;
                string rtf = path == null ? null : Media.BuildRtf(path, FitWidth(Media.AltToWidth(alt)), DeviceDpi / 96f);
                if (rtf != null) InsertPicture(rtf, m.Groups[1].Value.Trim() + "\t" + alt);
                else InsertParsed(m.Value);
                pos = m.Index + m.Length;
                if (pos < md.Length && md[pos] == '\n') pos++;
            }
            InsertParsed(md.Substring(pos));
        }

        void InsertParsed(string part)
        {
            if (ed.SelectionLength > 0) ed.SelectedText = "";
            if (part.Length == 0) return;
            var doc = Md.Parse(part);
            var st = new List<byte>(doc.Styles);
            while (st.Count < doc.Text.Length) st.Add(0);
            if (st.Count > doc.Text.Length) st.RemoveRange(doc.Text.Length, st.Count - doc.Text.Length);
            int a = ed.SelectionStart;
            ReplaceSpan(a, a, doc.Text, st, false);
        }
    }
}
