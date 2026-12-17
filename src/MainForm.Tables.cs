using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        static readonly Regex TableRowRe = new Regex(@"^[ \t]*\|.*\|[ \t]*$", RegexOptions.Compiled);
        static readonly Regex TableSepRe = new Regex(@"^[ \t]*\|([ \t]*:?-+:?[ \t]*\|)+[ \t]*$", RegexOptions.Compiled);

        class TRow { internal int Ls, Le; internal string Indent = ""; internal List<int> Pipes = new List<int>(); internal bool Sep; }

        static TRow ParseRow(string v, int ls, int le)
        {
            var r = new TRow { Ls = ls, Le = le };
            string line = v.Substring(ls, le - ls);
            int i = 0;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            r.Indent = line.Substring(0, i);
            for (int k = 0; k < line.Length; k++)
                if (line[k] == '|' && (k == 0 || line[k - 1] != '\\')) r.Pipes.Add(k);
            r.Sep = TableSepRe.IsMatch(line);
            return r;
        }

        // First line start of the table holding pos, or -1.
        static int TableStart(string v, int pos)
        {
            pos = Math.Max(0, Math.Min(pos, v.Length));
            int ls = pos == 0 ? 0 : v.LastIndexOf('\n', pos - 1) + 1;
            int le = v.IndexOf('\n', ls);
            if (le < 0) le = v.Length;
            if (!TableRowRe.IsMatch(v.Substring(ls, le - ls))) return -1;
            var fm = Md.FenceMask(v);
            if (ls < fm.Length && fm[ls]) return -1;
            while (ls > 0)
            {
                int ps = ls >= 2 ? v.LastIndexOf('\n', ls - 2) + 1 : 0;
                if (TableRowRe.IsMatch(v.Substring(ps, ls - 1 - ps))) ls = ps; else break;
            }
            return ls;
        }

        static List<TRow> TableRows(string v, int start)
        {
            var rows = new List<TRow>();
            int ls = start;
            while (ls <= v.Length)
            {
                int le = v.IndexOf('\n', ls);
                if (le < 0) le = v.Length;
                if (!TableRowRe.IsMatch(v.Substring(ls, le - ls))) break;
                rows.Add(ParseRow(v, ls, le));
                if (le >= v.Length) break;
                ls = le + 1;
            }
            return rows;
        }

        // Trimmed content of cell c (absolute positions); an empty cell sits after "| ".
        static void CellSpan(string v, TRow r, int c, out int s0, out int e0)
        {
            int a = r.Ls + r.Pipes[c] + 1, b = r.Ls + r.Pipes[c + 1];
            s0 = a;
            while (s0 < b && (v[s0] == ' ' || v[s0] == '\t')) s0++;
            e0 = b;
            while (e0 > s0 && (v[e0 - 1] == ' ' || v[e0 - 1] == '\t')) e0--;
            if (s0 >= b) { s0 = e0 = Math.Min(a + 1, b); }
        }

        static int RowAt(List<TRow> rows, int pos)
        {
            for (int k = 0; k < rows.Count; k++) if (pos >= rows[k].Ls && pos <= rows[k].Le) return k;
            return rows.Count - 1;
        }

        static int ColAt(TRow r, int pos, int cols)
        {
            int rel = pos - r.Ls, c = -1;
            foreach (int p in r.Pipes) if (p < rel) c++;
            return Math.Max(0, Math.Min(cols - 1, c));
        }

        // Pads every cell so the pipes line up; cell text keeps its styles. Returns the
        // column widths.
        int[] AlignTable(int start)
        {
            string v = ed.Text;
            var rows = TableRows(v, start);
            int cols = 0;
            foreach (var r in rows) cols = Math.Max(cols, r.Pipes.Count - 1);
            if (cols <= 0) return new int[0];
            var w = new int[cols];
            for (int c = 0; c < cols; c++) w[c] = 3;
            foreach (var r in rows)
            {
                if (r.Sep) continue;
                for (int c = 0; c < r.Pipes.Count - 1; c++)
                {
                    int s0, e0;
                    CellSpan(v, r, c, out s0, out e0);
                    w[c] = Math.Max(w[c], e0 - s0);
                }
            }
            string indent = rows[0].Indent;
            EnsureStyles();
            Freeze();
            try
            {
                for (int k = rows.Count - 1; k >= 0; k--)
                {
                    var r = rows[k];
                    var sb2 = new StringBuilder(indent);
                    var st = new List<byte>();
                    for (int i = 0; i < indent.Length; i++) st.Add(0);
                    for (int c = 0; c < cols; c++)
                    {
                        sb2.Append('|'); st.Add(0);
                        if (r.Sep)
                        {
                            string cell = c < r.Pipes.Count - 1 ? v.Substring(r.Ls + r.Pipes[c] + 1, r.Pipes[c + 1] - r.Pipes[c] - 1).Trim() : "";
                            bool L = cell.StartsWith(":"), R = cell.Length > 1 && cell.EndsWith(":");
                            string d = (L ? ":" : "") + new string('-', Math.Max(1, w[c] - (L ? 1 : 0) - (R ? 1 : 0))) + (R ? ":" : "");
                            sb2.Append(' ').Append(d).Append(' ');
                            for (int i = 0; i < d.Length + 2; i++) st.Add(0);
                        }
                        else
                        {
                            sb2.Append(' '); st.Add(0);
                            int len = 0;
                            if (c < r.Pipes.Count - 1)
                            {
                                int s0, e0;
                                CellSpan(v, r, c, out s0, out e0);
                                for (int p = s0; p < e0; p++) { sb2.Append(v[p]); st.Add(p < styles.Count ? styles[p] : (byte)0); }
                                len = e0 - s0;
                            }
                            sb2.Append(' ', w[c] - len + 1);
                            for (int i = 0; i < w[c] - len + 1; i++) st.Add(0);
                        }
                    }
                    sb2.Append('|'); st.Add(0);
                    string nl = sb2.ToString();
                    if (nl != v.Substring(r.Ls, r.Le - r.Ls)) ReplaceSpan(r.Ls, r.Le, nl, st, false);
                }
            }
            finally { Thaw(); }
            return w;
        }

        static string EmptyRow(string indent, int[] w)
        {
            var sb2 = new StringBuilder(indent);
            foreach (int x in w) sb2.Append("| ").Append(' ', x).Append(' ');
            return sb2.Append('|').ToString();
        }

        static string SepRow(string indent, int[] w)
        {
            var sb2 = new StringBuilder(indent);
            foreach (int x in w) sb2.Append("| ").Append('-', x).Append(' ');
            return sb2.Append('|').ToString();
        }

        static List<byte> Zeros(int n) { var z = new List<byte>(n); for (int i = 0; i < n; i++) z.Add(0); return z; }

        // Enter in a table row: line the table up and start an empty row below (after the
        // header, a separator is added first). Enter on an empty row leaves the table.
        bool TableEnter()
        {
            if (ed.SelectionLength != 0) return false;
            string v = ed.Text;
            int c = ed.SelectionStart;
            int start = TableStart(v, c);
            if (start < 0) return false;
            var rows = TableRows(v, start);
            int kr = RowAt(rows, c);
            var r = rows[kr];
            if (!r.Sep && kr > 0)
            {
                bool blank = true;
                for (int k = 0; k < r.Pipes.Count - 1 && blank; k++)
                {
                    int s0, e0;
                    CellSpan(v, r, k, out s0, out e0);
                    if (e0 > s0) blank = false;
                }
                if (blank) { ReplaceSpan(r.Ls, r.Le, "", new List<byte>(), false); return true; }
            }
            var w = AlignTable(start);
            if (w.Length == 0) return false;
            v = ed.Text;
            rows = TableRows(v, start);
            kr = Math.Min(kr, rows.Count - 1);
            string indent = rows[0].Indent;
            var ins = new StringBuilder();
            int at = rows[kr].Le;
            if (kr == 0)
            {
                if (rows.Count > 1 && rows[1].Sep) at = rows[1].Le;
                else ins.Append('\n').Append(SepRow(indent, w));
            }
            string row = EmptyRow(indent, w);
            ins.Append('\n').Append(row);
            ReplaceSpan(at, at, ins.ToString(), Zeros(ins.Length), false);
            ed.Select(at + ins.Length - row.Length + indent.Length + 2, 0);
            return true;
        }

        // Tab / Shift+Tab in a table: line it up and move to the next / previous cell;
        // Tab in the last cell adds a row.
        bool TableTab(bool back)
        {
            if (ed.SelectionLength > 0 && ed.SelectedText.IndexOf('\n') >= 0) return false;
            string v = ed.Text;
            int c = ed.SelectionStart;
            int start = TableStart(v, c);
            if (start < 0) return false;
            var rows = TableRows(v, start);
            int kr = RowAt(rows, c);
            var w = AlignTable(start);
            int cols = w.Length;
            if (cols == 0) return false;
            int kc = ColAt(rows[kr], c, cols);
            v = ed.Text;
            rows = TableRows(v, start);
            int row = kr, col = kc;
            do
            {
                col += back ? -1 : 1;
                if (col >= cols) { col = 0; row++; }
                if (col < 0) { col = cols - 1; row--; }
            } while (row >= 0 && row < rows.Count && rows[row].Sep);
            if (row < 0) { row = 0; col = 0; }
            if (row >= rows.Count)
            {
                string add = "\n" + EmptyRow(rows[0].Indent, w);
                int at = rows[rows.Count - 1].Le;
                ReplaceSpan(at, at, add, Zeros(add.Length), false);
                v = ed.Text;
                rows = TableRows(v, start);
                row = rows.Count - 1;
                col = 0;
            }
            var tr = rows[row];
            if (col >= tr.Pipes.Count - 1) col = Math.Max(0, tr.Pipes.Count - 2);
            int a0, b0;
            CellSpan(v, tr, col, out a0, out b0);
            ed.Select(a0, b0 - a0);
            return true;
        }

        // Everything that changes how the first frame looks happens here, while the
        // window is still hidden, so it opens fully styled instead of repainting.
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Darkify();
            LayoutAll();
            SetMargins();
            if (file != null) { LoadFile(); return; }
            LoadNote(Program.Pos, false);
            titles.Clear();
            RefreshDrawer(true);
            if (Program.Background || Program.StartInTray) EnsureTray();
        }

        void OnShown(object sender, EventArgs e)
        {
            Theme.TaskbarIcon(Handle);
            ActiveControl = ed;
            ed.Focus();
            if (Program.StartInTray) { Hide(); return; }
            Uncloak();

            if (Environment.GetEnvironmentVariable("NOTES_TIMING") == "1")
            {
                try
                {
                    long ms = (long)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "notes-timing.txt"),
                        ms.ToString() + " ms to first show\r\n", new UTF8Encoding(false));
                }
                catch { }
            }
        }

        void Darkify()
        {
            try
            {
                SetWindowTheme(ed.Handle, "DarkMode_Explorer", null);
                SetWindowTheme(Handle, "DarkMode_Explorer", null);
            }
            catch { }
        }

        void LayoutAll()
        {
            if (drawer == null || bar == null || ed == null) return;
            float s = DeviceDpi / 96f;
            int barH = (int)Math.Round(40 * s);
            int w = ClientSize.Width, h = ClientSize.Height;
            bar.Bounds = new Rectangle(0, 0, Math.Max(10, w), barH);
            if (file != null) LayoutFileButtons();
            else bar.Relayout();
            int top = barH + (int)Math.Round((file == null ? 20 : 10) * s);
            int bottom = (int)Math.Round(24 * s);
            int sideW = (int)Math.Round(260 * s);
            if (drawerW > sideW || (slideOpen && (slide == null || !slide.Enabled))) drawerW = slideOpen ? sideW : drawerW;
            int left = drawerW;
            host.Bounds = new Rectangle(left, top, Math.Max(10, w - left), Math.Max(20, h - top - bottom));
            int sysBar = SystemInformation.VerticalScrollBarWidth;
            ed.Bounds = new Rectangle(0, 0, host.Width + sysBar, host.Height);
            int thin = (int)Math.Round(12 * s);
            sb.Bounds = new Rectangle(host.Width - thin, 0, thin, host.Height);
            sb.Sync();
            drawer.Bounds = new Rectangle(drawerW - sideW, 0, sideW, Math.Max(20, h));
            PositionFind();
        }

        void SetMargins()
        {
            try
            {
                // Text column capped at ~720 px and centred, so lines stay readable on a
                // wide window; never narrower than the 28 px gutter on either side.
                float sc = (float)DeviceDpi / 96f;
                int min = (int)Math.Round(28 * sc);
                int col = (int)Math.Round(720 * sc);
                int hx = IsSource ? min : Math.Max(min, (host.Width - col) / 2);
                SendMessage(ed.Handle, EM_SETMARGINS,
                    (IntPtr)(EC_LEFTMARGIN | EC_RIGHTMARGIN),
                    (IntPtr)((hx << 16) | hx));
                sb.Sync();
            }
            catch { }
        }

        // Spacing goes on through the selection, so it runs frozen: otherwise the whole
        // range flashes selected and the view follows it.
        void ApplyPara() { ApplyPara(0, -1, null); }

        void ApplyPara(int from, int len) { ApplyPara(from, len, null); }

        // t is the editor's text as it is now, or null to read it.
        void ApplyPara(int from, int len, string t)
        {
            Freeze(len < 0 || len > 4000);
            ed.PauseUndo();
            try
            {
                int a = ed.SelectionStart, l = ed.SelectionLength;
                if (t == null) t = ed.Text;
                int lo = 0, hi = t.Length;
                if (len >= 0)
                {
                    // Only the paragraphs the edit touched.
                    from = Math.Max(0, Math.Min(from, t.Length));
                    int to = Math.Min(t.Length, from + len);
                    lo = from == 0 ? 0 : t.LastIndexOf('\n', from - 1) + 1;
                    hi = t.IndexOf('\n', to);
                    hi = hi < 0 ? t.Length : hi;
                }
                // Typed or pasted text takes its paragraph's spacing along, so it is set
                // only where it is not 1.55x throughout already: on a long paste that
                // saves RichEdit laying the whole range out again.
                if (!SpacingIs(lo, Math.Max(1, hi - lo), 5, 31))
                    SetLineSpacing(lo, Math.Max(1, hi - lo), 5, 31);   // 1.55x

                // Paragraphs holding a picture keep natural spacing, otherwise the wide
                // line spacing pads the image with dead space.
                int lastStart = -1;
                for (int i = lo; i < hi; i++)
                {
                    if (t[i] != Md.Mark) continue;
                    int start = i == 0 ? 0 : t.LastIndexOf('\n', i - 1) + 1;
                    if (start == lastStart) continue;
                    lastStart = start;
                    int end = i;
                    while (end < t.Length && t[end] != '\n') end++;
                    SetLineSpacing(start, Math.Max(1, end - start), 0, 0);
                }
                ed.Select(a, l);
            }
            catch { }
            finally { ed.ResumeUndo(); Thaw(); }
            // Thaw puts the view back where it was; after typing, the caret may have
            // moved past the bottom, so bring it into view.
            if (len >= 0 && frozen == 0 && ed.IsHandleCreated)
            {
                var c = ed.GetPositionFromCharIndex(ed.SelectionStart);
                int lh = ed.Font.Height * 2;
                if (c.Y < 0 || c.Y + lh > ed.ClientSize.Height)
                    SendMessage(ed.Handle, EM_SCROLLCARET, IntPtr.Zero, IntPtr.Zero);
            }
        }

        const int EM_SCROLLCARET = 0x00B7;

        bool SpacingIs(int start, int len, byte rule, int twips)
        {
            var pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.rgxTabs = new int[0x20];
            ed.Select(start, len);
            SendPara(ed.Handle, EM_GETPARAFORMAT, IntPtr.Zero, ref pf);
            return (pf.dwMask & PFM_LINESPACING) != 0 && pf.bLineSpacingRule == rule && pf.dyLineSpacing == twips;
        }

        void SetLineSpacing(int start, int len, byte rule, int twips)
        {
            var pf = new PARAFORMAT2();
            pf.cbSize = Marshal.SizeOf(typeof(PARAFORMAT2));
            pf.dwMask = PFM_LINESPACING;
            pf.bLineSpacingRule = rule;
            pf.dyLineSpacing = twips;
            pf.rgxTabs = new int[0x20];
            IntPtr p = Marshal.AllocHGlobal(pf.cbSize);
            try
            {
                Marshal.StructureToPtr(pf, p, false);
                ed.Select(start, len);
                SendMessage(ed.Handle, EM_SETPARAFORMAT, IntPtr.Zero, p);
            }
            finally { Marshal.FreeHGlobal(p); }
        }
    }
}
