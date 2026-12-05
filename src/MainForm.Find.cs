using System;
using System.Collections.Generic;
using System.Drawing;

namespace Sharp
{
    partial class MainForm
    {
        void OpenFind()
        {
            string sel = ed.SelectionLength > 0 && ed.SelectionLength < 200 ? ed.SelectedText : "";
            if (sel.IndexOf('\n') >= 0 || sel.IndexOf(Md.Mark) >= 0 || sel.IndexOf('\uFFFC') >= 0) sel = "";
            find.Visible = true;
            PositionFind();
            find.BringToFront();
            if (sel.Length > 0 && sel != find.Box.Text) find.Box.Text = sel;
            else FindRun(false);
            find.Box.Focus();
            find.Box.SelectAll();
        }

        void PositionFind()
        {
            if (find == null || !find.Visible || bar == null || host == null) return;
            float s = DeviceDpi / 96f;
            find.Location = new Point(host.Right - find.Width - (int)Math.Round(22 * s), bar.Bottom + (int)Math.Round(2 * s));
        }

        // Finds every match (case-insensitive). jump: select the first match at or after
        // the caret and scroll to it.
        void FindRun(bool jump)
        {
            hits.Clear();
            hitCur = -1;
            string q = find != null && find.Visible ? find.Box.Text : "";
            hitLen = q.Length;
            if (q.Length > 0)
            {
                string t = ed.Text;
                int i = 0;
                while (i <= t.Length - q.Length)
                {
                    int k = t.IndexOf(q, i, StringComparison.OrdinalIgnoreCase);
                    if (k < 0) break;
                    hits.Add(k);
                    i = k + q.Length;
                    if (hits.Count >= 9999) break;
                }
            }
            if (hits.Count > 0)
            {
                int c = ed.SelectionStart;
                hitCur = 0;
                for (int k = 0; k < hits.Count; k++) if (hits[k] >= c) { hitCur = k; break; }
                if (jump) SelectHit();
            }
            FindCount();
            ed.Invalidate();
        }

        void SelectHit()
        {
            if (hitCur < 0 || hitCur >= hits.Count) return;
            ed.Select(hits[hitCur], hitLen);
            ed.ScrollToCaret();
        }

        void FindCount()
        {
            if (find == null) return;
            find.Count = find.Box.Text.Length == 0 ? "" : (hits.Count == 0 ? "No results" : (hitCur + 1) + " of " + hits.Count);
        }

        void FindStep(int d)
        {
            if (hits.Count == 0) return;
            hitCur = ((hitCur + d) % hits.Count + hits.Count) % hits.Count;
            SelectHit();
            FindCount();
            ed.Invalidate();
        }

        void CloseFind()
        {
            if (find == null || !find.Visible) return;
            find.Visible = false;
            hits.Clear();
            ed.Invalidate();
            ed.Focus();
        }

        // Matches on screen only, as start,end pairs for the editor's wash.
        List<int> FindRunsList()
        {
            var r = new List<int>();
            if (find == null || !find.Visible || hits.Count == 0 || !ed.IsHandleCreated) return r;
            int first = ed.GetCharIndexFromPosition(new Point(0, 0));
            int last = ed.GetCharIndexFromPosition(new Point(ed.ClientSize.Width, ed.ClientSize.Height));
            foreach (int h in hits)
            {
                if (h + hitLen < first - 200 || h > last + 200) continue;
                r.Add(h);
                r.Add(h + hitLen);
            }
            return r;
        }

        void ReplaceOne(string with)
        {
            if (ed.ReadOnly || hits.Count == 0 || hitCur < 0) return;
            int h = hits[hitCur];
            if (!(ed.SelectionStart == h && ed.SelectionLength == hitLen)) { SelectHit(); return; }
            byte st0 = h < styles.Count ? (byte)(styles[h] & ~Md.Pic) : (byte)0;
            var st = new List<byte>();
            for (int i = 0; i < with.Length; i++) st.Add(st0);
            ReplaceSpan(h, h + hitLen, with, st, false);
            ed.Select(h + with.Length, 0);
            FindRun(true);
            find.With.Focus();
        }

        void ReplaceAllHits(string with)
        {
            if (ed.ReadOnly || hits.Count == 0) return;
            int n = hits.Count;
            var at = new List<int>(hits);
            int len = hitLen;
            Freeze();
            try
            {
                for (int k = at.Count - 1; k >= 0; k--)
                {
                    int h = at[k];
                    byte st0 = h < styles.Count ? (byte)(styles[h] & ~Md.Pic) : (byte)0;
                    var st = new List<byte>();
                    for (int i = 0; i < with.Length; i++) st.Add(st0);
                    ReplaceSpan(h, h + len, with, st, false);
                }
            }
            finally { Thaw(); }
            FindRun(false);
            find.With.Focus();
            Notify("Replaced " + n + (n == 1 ? " match" : " matches"));
        }
    }
}
