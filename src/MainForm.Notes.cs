using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        void OnPin(int index)
        {
            if (index < 0 || index >= Program.Ids.Count) return;
            int id = Program.Ids[index];
            if (Program.Pins.Contains(id)) Program.Pins.Remove(id);
            else Program.Pins.Add(id);
            Program.SaveSettings(CurrentBounds());
            RefreshDrawer(false);
        }

        void OnBar(string id)
        {
            if (id == "list") { ToggleDrawer(); return; }
            CloseDrawer();
            if (id == "amin") { ApplyFont(Program.FontSize - 1, true); ed.Focus(); }
            else if (id == "aplus") { ApplyFont(Program.FontSize + 1, true); ed.Focus(); }
            else if (id == "code") LaunchFile(true);
            else if (id == "img") { ed.Focus(); PickImage(); }
            else if (id == "set")
            {
                using (var dlg = new SettingsForm())
                {
                    dlg.FontStep = delegate(int d) { ApplyFont(Program.FontSize + d, true); };
                    dlg.FormattingChanged = SetFormatting;
                    dlg.BackgroundChanged = ApplyBackground;
                    dlg.OpenWelcome = delegate { dlg.Close(); AddNote(Program.WelcomeText()); };
                    dlg.SaveBeforeSync = SaveNow;
                    dlg.ShowDialog(this);
                }
                ed.Focus();
            }
            else if (id == "exp") ExportCurrent(this);
        }

        string TitleNow(int index)
        {
            if (index >= 0 && index < drawer.Titles.Count) return drawer.Titles[index];
            return Program.TitleOf(Program.Ids[index]);
        }

        static NoteEntry EntryFor(int id, string md)
        {
            var e = new NoteEntry();
            e.Title = Md.Title(md);
            e.Preview = Md.Preview(md);
            e.Body = Bidi.Fold(Md.Parse(md).Text.Replace(Md.Mark.ToString(), ""), null);
            try { e.When = File.GetLastWriteTime(Path.Combine(Program.NotesDir, id + ".md")); }
            catch { e.When = DateTime.MinValue; }
            if (e.When.Year < 1990) e.When = DateTime.MinValue;
            return e;
        }

        void RefreshDrawer(bool resetScroll)
        {
            var list = new List<NoteEntry>(Program.Ids.Count);
            for (int i = 0; i < Program.Ids.Count; i++)
            {
                int id = Program.Ids[i];
                NoteEntry t;
                if (!titles.TryGetValue(id, out t))
                {
                    t = EntryFor(id, Program.ReadNote(id));
                    titles[id] = t;
                }
                t.Pinned = Program.Pins.Contains(id);
                list.Add(t);
            }
            int cur = Program.Ids.Count == 0 ? 0 : Math.Max(0, Math.Min(Program.Pos, Program.Ids.Count - 1));
            drawer.Fill(list, cur, !resetScroll);
            if (resetScroll) drawer.EnsureVisible(cur);
        }

        void OnAdd() { AddNote(""); }

        void AddNote(string text)
        {
            if (!SaveNow()) return;
            if (!Program.NewNote(text)) { Notify("Could not create a new note."); return; }
            OpenNewNote();
        }

        void OpenNewNote()
        {
            drawer.ClearSearch();
            Program.SaveSettings(CurrentBounds());
            LoadNote(Program.Pos, true);
            RefreshDrawer(false);
            drawer.EnsureVisible(Program.Pos);
            ed.Focus();
        }

        void OnPick(int index)
        {
            if (index < 0 || index >= Program.Ids.Count) return;
            if (index != Program.Pos)
            {
                if (!SaveNow()) return;
                Program.Pos = index;
                Program.SaveSettings(CurrentBounds());
                LoadNote(Program.Pos, true);
            }
            RefreshDrawer(false);
            ed.Focus();
        }

        void OnDelete(int index)
        {
            if (index < 0 || index >= Program.Ids.Count) return;

            if (!SaveNow()) return;
            RefreshDrawer(false);
            string title = TitleNow(index);
            bool wasCurrent = (index == Program.Pos);

            // No confirmation: the note goes to the trash and the toast offers Undo.
            int gone = Program.Ids[index];
            var trashed = Program.DeleteAt(index);
            if (trashed == null) { Notify("Could not move note to Trash. Nothing was deleted."); return; }
                Notify("Deleted \u201c" + title + "\u201d", "Undo", delegate { UndoDelete(trashed); }, 6);
            titles.Remove(gone);
            if (Program.Ids.Count == 0) BlankNote();
            else if (wasCurrent) LoadNote(Program.Pos, true);
            Program.SaveSettings(CurrentBounds());
            RefreshDrawer(false);
            drawer.EnsureVisible(Program.Pos);
            ed.Focus();
        }

        void UndoDelete(Program.Trashed t)
        {
            if (!SaveNow()) return;
            if (!Program.Restore(t)) { Notify("That note could not be restored"); return; }
            titles.Remove(t.Id);
            Program.SaveSettings(CurrentBounds());
            LoadNote(Program.Pos, true);
            RefreshDrawer(false);
            drawer.EnsureVisible(Program.Pos);
        }

        void Go(int delta)
        {
            if (!SaveNow()) return;
            if (Program.Ids.Count > 0)
            {
                int c = Program.Ids.Count;
                Program.Pos = ((Program.Pos + delta) % c + c) % c;
            }
            Program.SaveSettings(CurrentBounds());
            LoadNote(Program.Pos, true);
            RefreshDrawer(false);
            drawer.EnsureVisible(Program.Pos);
        }

        void LoadNote(int pos, bool focusAtEnd)
        {
            Freeze();
            loading = true;
            HidePopover();
            ResetGrammarState();
            loadedReadable = Program.TryReadNote(Program.CurrentId(), out loadedDisk, out loadedExists);
            string md = loadedReadable ? loadedDisk : "";
            ed.ReadOnly = !loadedReadable;
            raw = !Program.Formatting;
            string text;
            List<byte> st;
            if (raw)
            {
                // Raw markdown: the file's text as it is, no styles, no pictures.
                text = md;
                st = Zeros(md.Length);
            }
            else
            {
                var doc = Md.Parse(md);
                text = doc.Text;
                st = new List<byte>(doc.Styles);
            }

            // Drop any stray sentinels left in the markdown, then swap every resolvable
            // image reference for a picture slot (" " + marker) before styling.
            StripMarks(ref text, st);
            // Images are block-level: an old note that kept text on the image line is
            // normalized so the picture gets its own line before it is rendered.
            if (!raw) BlockImages(ref text, st);
            var slots = new List<ImageSlot>();
            if (!raw && text.IndexOf('!') >= 0)
            {
                var ms = Md.ImageRefs(text);
                for (int k = 0; k < ms.Count; k++)
                {
                    string rtf = null;
                    string path = Media.Resolve(ms[k].Groups[1].Value);
                    int want = Media.AltToWidth(ms[k].Groups["alt"].Value);
                    if (path != null) rtf = Media.BuildRtf(path, FitWidth(want), DeviceDpi / 96f);
                    if (rtf == null) continue;                  // unreadable: leave literal text
                    var slot = new ImageSlot();
                    slot.Index = ms[k].Index;
                    slot.Length = ms[k].Length;
                    slot.Rtf = rtf;
                    string rel = ms[k].Groups[1].Value.Trim().Replace('\\', '/');
                    string mediaRoot = Media.Dir + Path.DirectorySeparatorChar;
                    if (path.StartsWith(mediaRoot, StringComparison.OrdinalIgnoreCase))
                        rel = "../media/" + Path.GetFileName(path);
                    slot.Ref = rel + "\t" + ms[k].Groups["alt"].Value;
                    slots.Add(slot);
                }
            }

            builtImgW = ImageWidth();
            imgRefs.Clear();
            for (int k = slots.Count - 1; k >= 0; k--)
            {
                var slot = slots[k];
                text = text.Substring(0, slot.Index) + " " + Md.Mark + text.Substring(slot.Index + slot.Length);
                int cut = Math.Min(slot.Length, Math.Max(0, st.Count - slot.Index));
                if (cut > 0) st.RemoveRange(slot.Index, cut);
                st.Insert(Math.Min(slot.Index, st.Count), 0);
                st.Insert(Math.Min(slot.Index + 1, st.Count), Md.Pic);
            }
            for (int k = 0; k < slots.Count; k++) imgRefs.Add(slots[k].Ref);

            styles.Clear();
            styles.AddRange(st);
            while (styles.Count < text.Length) styles.Add(0);
            if (styles.Count > text.Length) styles.RemoveRange(text.Length, styles.Count - text.Length);
            InvalidateFind();
            lastText = liveText = text;
            ed.Text = text;
            ed.Select(ed.TextLength, 0);
            EnsureStyles();
            // Slot positions come from the rebuilt text, not the original match indices
            // (replacing a long ![](ref) with two chars shifts everything to its right).
            var marks = new List<int>();
            string live = ed.Text;
            for (int i = 0; i < live.Length; i++) if (live[i] == Md.Mark) marks.Add(i);
            int fit = Math.Min(marks.Count, slots.Count);
            for (int k = fit - 1; k >= 0; k--)
            {
                int at = marks[k] - 1;
                if (at < 0 || at >= ed.TextLength) continue;
                ed.Select(at, 1);
                try { ed.SelectedRtf = slots[k].Rtf; } catch { }
                if (at < styles.Count) styles[at] = Md.Pic;
            }
            if (imgRefs.Count > fit) imgRefs.RemoveRange(fit, imgRefs.Count - fit);
            ed.Select(ed.TextLength, 0);
            loading = false;
            imgPos = ScanMarks();
            ApplyAllStyles();
            Darkify();
            SetMargins();
            // A note opens at its top, with the caret at the start.
            frozenScroll = Point.Empty;
            Thaw();
            ed.Select(0, 0);
            ed.ScrollToCaret();
            SetInsertFormat();
            RecordPicSizes();
            editorBaseline = CurrentMarkdown();
            if (!loadedReadable) Notify("Could not read this note. It was not changed.", "Retry",
                delegate { LoadNote(Program.Pos, true); }, 10);
            if (find != null && find.Visible) FindRun(false);
            if (focusAtEnd) ed.Focus();
        }

        class ImageSlot
        {
            internal int Index;
            internal int Length;
            internal string Rtf;
            internal string Ref;
        }

        // Put every markdown image reference on a line of its own so a picture can
        // never render beside text. Works right-to-left so earlier indices stay valid.
        static void BlockImages(ref string text, List<byte> st)
        {
            var ms = Md.ImageRefs(text);
            for (int k = ms.Count - 1; k >= 0; k--)
            {
                int start = ms[k].Index, end = start + ms[k].Length;
                if (start > 0 && text[start - 1] != '\n')
                {
                    text = text.Insert(start, "\n");
                    st.Insert(Math.Min(start, st.Count), 0);
                    end++;
                }
                if (end < text.Length && text[end] != '\n')
                {
                    text = text.Insert(end, "\n");
                    st.Insert(Math.Min(end, st.Count), 0);
                }
            }
        }

        static void StripMarks(ref string text, List<byte> st)
        {
            for (int i = text.Length - 1; i >= 0; i--)
            {
                if (text[i] != Md.Mark) continue;
                text = text.Remove(i, 1);
                if (i < st.Count) st.RemoveAt(i);
            }
        }

        void BlankNote()
        {
            loading = true;
            HidePopover();
            ResetGrammarState();
            styles.Clear();
            imgRefs.Clear();
            imgPos.Clear();
            loadedReadable = true;
            loadedExists = false;
            ed.ReadOnly = false;
            loadedDisk = editorBaseline = "";
            InvalidateFind();
            lastText = liveText = "";
            ed.Text = "";
            ed.Select(0, 0);
            loading = false;
            ApplyAllStyles();
            ed.Select(0, 0);
            ed.ScrollToCaret();
            ApplyPara();
            Darkify();
            SetMargins();
            ed.Focus();
            RefreshFindIfDirty();
        }

        void OnTextChanged(object sender, EventArgs e)
        {
            InvalidateFind();
            if (loading) return;
            editLen = -1;
            SyncStyles();
            if (editLen >= 0)
            {
                // Capture NoteEdit's pre-edit values before styling changes anything.
                string prev = prevText;
                int at = editAt, len = editLen, del = prevDel;
                StyleRange(at, len, lastText);
                if (prev != null) RestyleFenceShift(prev, at, at + del, len);
                if (len > 0 && lastText.IndexOf('\n', at, len) >= 0) ApplyPara(at, len, lastText);
                SetInsertFormat(lastText);
            }
            EditFinished();
        }

        void EditFinished()
        {
            if (file == null)
            {
                saveTimer.Stop();
                saveTimer.Start();
            }
            else if (fileDirty != (lastText != editorBaseline)) UpdateFileCaption();
            RefreshFindIfDirty();
        }

        bool SaveNow()
        {
            saveTimer.Stop();
            if (loading || !loadedReadable) return true;
            string md = CurrentMarkdown();
            if (md == editorBaseline) return true;
            bool conflict;
            if (!Program.SaveAt(Program.Pos + 1, md, loadedDisk, loadedExists, out conflict))
            {
                if (conflict)
                {
                    int originalId = Program.CurrentId();
                    Notify("Note changed on disk.", "Save copy",
                        delegate { SaveConflictCopy(originalId); }, 10);
                    return false;
                }
                Notify("Could not save. Your edits are still open.", "Retry", delegate { SaveNow(); }, 10);
                return false;
            }
            loadedExists = true;
            loadedDisk = editorBaseline = md;
            UpdateEntry(Program.CurrentId(), md);
            return true;
        }

        // The file changed outside Sharp: keep the writer's buffer by saving it as a new
        // note. Nothing from the cancelled navigation is replayed afterwards.
        void SaveConflictCopy(int originalId)
        {
            if (Program.CurrentId() != originalId || !loadedReadable) return;
            string md = CurrentMarkdown();
            if (md == editorBaseline) return;
            // The conflict already established that the implicit 1.md belongs to someone else.
            if (Program.Ids.Count == 0) Program.Ids.Add(originalId);
            if (!Program.NewNote(md)) { Notify("Could not create a new note."); return; }
            titles.Remove(originalId);
            entryGen.Remove(originalId);
            OpenNewNote();
            Notify("Saved edits as a new note.");
        }

        // The drawer's title, preview and search text each parse the whole note: on a long
        // note that took longer than the save itself, every pause in typing. They are
        // worked out off the UI thread; the drawer keeps the old ones until they arrive.
        readonly Dictionary<int, int> entryGen = new Dictionary<int, int>();
        int nextEntryGen;

        void UpdateEntry(int id, string md)
        {
            // Removing a stale entry must not let an old worker match a later save of this id.
            int gen = ++nextEntryGen;
            entryGen[id] = gen;
            Task.Run(() => EntryFor(id, md)).ContinueWith(done =>
            {
                if (done.IsFaulted || IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        int now;
                        if (!entryGen.TryGetValue(id, out now) || now != gen || !Program.Ids.Contains(id)) return;
                        titles[id] = done.Result;
                        RefreshDrawer(false);
                    }));
                }
                catch (InvalidOperationException) { }   // window already gone
            });
        }

        Rectangle CurrentBounds()
        {
            return WindowState == FormWindowState.Maximized ? RestoreBounds : Bounds;
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            // Closing the window keeps Sharp in the tray (quick open stays live); Quit
            // from the tray menu, or Windows shutting down, really exits.
            if (!quitting && Program.Background && tray != null && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (!SaveNow()) { e.Cancel = true; quitting = false; return; }
            Program.SaveSettings(CurrentBounds());
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        }
    }
}
