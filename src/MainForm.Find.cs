using System;
using System.Collections.Generic;
using System.Drawing;

namespace Sharp
{
    partial class MainForm
    {
        bool findDirty, replacingHits;

        void InvalidateFind()
        {
            if (findDirty || find == null || !find.Visible) return;
            findDirty = true;
            hits.Clear();
            hitEnds.Clear();
            hitCur = -1;
        }

        // A text change invalidates the match offsets; rescans happen at the end of the
        // edit, never during paint or while a batch of replacements is in flight.
        void RefreshFindIfDirty()
        {
            if (!findDirty) return;
            if (loading || replacingHits || find == null || !find.Visible) return;
            FindRun(false);
        }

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

        // Finds every match (case-insensitive; Arabic with or without its short vowels,
        // and alef, yeh and teh marbuta written either way: see Bidi.Fold). jump: select
        // the first match at or after the caret and scroll to it.
        void FindRun(bool jump)
        {
            findDirty = false;
            hits.Clear();
            hitEnds.Clear();
            hitCur = -1;
            string q = find != null && find.Visible ? Bidi.Fold(find.Box.Text, null) : "";
            if (q.Length > 0)
            {
                string t = ed.Text;
                var at = new List<int>(t.Length);
                string ft = Bidi.Fold(t, at);
                int i = 0;
                while (i <= ft.Length - q.Length)
                {
                    int k = ft.IndexOf(q, i, StringComparison.Ordinal);
                    if (k < 0) break;
                    // The match runs up to the next kept character, so the vowel marks
                    // on its last letter are part of it.
                    int e = k + q.Length;
                    hits.Add(at[k]);
                    hitEnds.Add(e < at.Count ? at[e] : t.Length);
                    i = e;
                    if (hits.Count >= 9999) break;
                }
            }
            if (hits.Count > 0)
            {
                hitCur = SelectedHit();
                if (jump)
                {
                    if (hitCur < 0) hitCur = NextHit(1);
                    SelectHit();
                }
            }
            FindCount();
            ed.Invalidate();
        }

        // Index of the hit exactly matching the current selection, or -1.
        int SelectedHit()
        {
            if (ed.SelectionLength == 0) return -1;
            int a = ed.SelectionStart;
            int i = hits.BinarySearch(a);
            return i >= 0 && hitEnds[i] == a + ed.SelectionLength ? i : -1;
        }

        // Next hit in direction (+1/-1), wrapping at both ends. An exact selection steps
        // from its own index; otherwise the caret's insertion point decides.
        int NextHit(int direction)
        {
            int a = ed.SelectionStart;
            int i = hits.BinarySearch(a);
            bool exact = i >= 0 && hitEnds[i] == a + ed.SelectionLength;
            if (i < 0) i = ~i;
            if (direction < 0) return i == 0 ? hits.Count - 1 : i - 1;
            if (exact) i++;
            return i == hits.Count ? 0 : i;
        }

        void SelectHit()
        {
            if (hitCur < 0 || hitCur >= hits.Count) return;
            ed.Select(hits[hitCur], hitEnds[hitCur] - hits[hitCur]);
            ed.ScrollToCaret();
        }

        void FindCount()
        {
            if (find == null) return;
            if (find.Box.Text.Length == 0) { find.Count = ""; return; }
            if (hits.Count == 0) { find.Count = "No results"; return; }
            find.Count = hitCur >= 0 ? (hitCur + 1) + " of " + hits.Count
                : (hits.Count == 1 ? "1 match" : hits.Count + " matches");
        }

        void FindStep(int d)
        {
            RefreshFindIfDirty();
            if (hits.Count == 0) return;
            hitCur = NextHit(d);
            SelectHit();
            FindCount();
            ed.Invalidate();
        }

        void CloseFind()
        {
            if (find == null || !find.Visible) return;
            find.Visible = false;
            hits.Clear();
            hitEnds.Clear();
            hitCur = -1;
            findDirty = false;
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
            for (int k = 0; k < hits.Count; k++)
            {
                int h = hits[k], e = hitEnds[k];
                if (e < first - 200 || h > last + 200) continue;
                r.Add(h);
                r.Add(e);
            }
            return r;
        }

        void ReplaceOne(string with)
        {
            RefreshFindIfDirty();
            if (ed.ReadOnly || hits.Count == 0) return;
            int cur = SelectedHit();
            if (cur < 0) { FindStep(1); return; }
            int h = hits[cur], end = hitEnds[cur];
            byte st0 = h < styles.Count ? (byte)(styles[h] & ~Md.Pic) : (byte)0;
            var st = new List<byte>();
            for (int i = 0; i < with.Length; i++) st.Add(st0);
            replacingHits = true;
            try { ReplaceSpan(h, end, with, st, false); }
            finally { replacingHits = false; }
            FindRun(true);
            find.With.Focus();
        }

        void ReplaceAllHits(string with)
        {
            RefreshFindIfDirty();
            if (ed.ReadOnly || hits.Count == 0) return;
            int n = hits.Count;
            var at = new List<int>(hits);
            var ends = new List<int>(hitEnds);
            replacingHits = true;
            Freeze();
            try
            {
                for (int k = at.Count - 1; k >= 0; k--)
                {
                    int h = at[k];
                    byte st0 = h < styles.Count ? (byte)(styles[h] & ~Md.Pic) : (byte)0;
                    var st = new List<byte>();
                    for (int i = 0; i < with.Length; i++) st.Add(st0);
                    ReplaceSpan(h, ends[k], with, st, false);
                }
            }
            finally
            {
                replacingHits = false;
                Thaw();
            }
            FindRun(false);
            find.With.Focus();
            Notify("Replaced " + n + (n == 1 ? " match" : " matches"));
        }
    }
}
