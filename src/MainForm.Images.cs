using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        List<int> ScanMarks() { return ScanMarks(ed.Text); }

        List<int> ScanMarks(string t)
        {
            var list = new List<int>();
            for (int i = 0; i < t.Length; i++) if (t[i] == Md.Mark) list.Add(i);
            return list;
        }

        int MarksBefore(int pos)
        {
            int n = 0;
            string t = ed.Text;
            int end = Math.Min(pos, t.Length);
            for (int i = 0; i < end; i++) if (t[i] == Md.Mark) n++;
            return n;
        }

        // Keeps imageRefs aligned with the sentinels after any text edit.
        void SyncImagePositions(int p, int del, int ins, string now)
        {
            if (imgPos.Count > 0)
            {
                if (del > 0)
                {
                    for (int k = imgPos.Count - 1; k >= 0; k--)
                    {
                        int pos = imgPos[k];
                        if (pos >= p && pos < p + del)
                        {
                            imgPos.RemoveAt(k);
                            if (k < imgRefs.Count) imgRefs.RemoveAt(k);
                        }
                        else if (pos >= p + del) imgPos[k] = pos + ins - del;
                    }
                }
                else if (ins > 0)
                {
                    for (int k = 0; k < imgPos.Count; k++) if (imgPos[k] >= p) imgPos[k] += ins;
                }
            }
            imgPos = ScanMarks(now);
            if (imgRefs.Count > imgPos.Count)
                imgRefs.RemoveRange(imgPos.Count, imgRefs.Count - imgPos.Count);
        }

        // A picture's display width: its chosen width if it has one, capped by the column.
        int FitWidth(int want) { return want > 0 ? Math.Min(ImageWidth(), want) : ImageWidth(); }

        // Dragging a picture's corner (RichEdit's own handles) only stretches the bitmap.
        // The new size is read back through IRichEditOle, kept as the image's width in
        // the markdown, and the picture is re-rendered sharp at that width.
        [ComImport, Guid("00020D00-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IRichEditOle
        {
            [PreserveSig] int GetClientSite(out IntPtr site);
            [PreserveSig] int GetObjectCount();
            [PreserveSig] int GetLinkCount();
            [PreserveSig] int GetObject(int iob, ref REOBJECT obj, int flags);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct REOBJECT
        {
            public int cbStruct;
            public int cp;
            public Guid clsid;
            public IntPtr poleobj, pstg, polesite;
            public int cx, cy;           // HIMETRIC
            public int dvaspect, dwFlags, dwUser;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessage")]
        static extern IntPtr SendMessageRef(IntPtr h, int msg, IntPtr w, ref IntPtr l);
        const int EM_GETOLEINTERFACE = 0x043C;

        IRichEditOle reOle;
        IntPtr reOleFor;
        readonly List<REOBJECT> picSizes = new List<REOBJECT>();
        bool picCheckQueued, picBusy;

        IRichEditOle Ole()
        {
            if (!ed.IsHandleCreated) return null;
            if (reOle != null && reOleFor == ed.Handle) return reOle;
            reOle = null;
            IntPtr p = IntPtr.Zero;
            try
            {
                SendMessageRef(ed.Handle, EM_GETOLEINTERFACE, IntPtr.Zero, ref p);
                if (p == IntPtr.Zero) return null;
                reOle = Marshal.GetObjectForIUnknown(p) as IRichEditOle;
                reOleFor = ed.Handle;
            }
            catch { reOle = null; }
            finally { if (p != IntPtr.Zero) Marshal.Release(p); }
            return reOle;
        }

        List<REOBJECT> ReadPics()
        {
            var list = new List<REOBJECT>();
            var ole = Ole();
            if (ole == null) return list;
            try
            {
                int n = ole.GetObjectCount();
                for (int i = 0; i < n; i++)
                {
                    var o = new REOBJECT();
                    o.cbStruct = Marshal.SizeOf(typeof(REOBJECT));
                    if (ole.GetObject(i, ref o, 0) == 0) list.Add(o);
                }
            }
            catch { }
            return list;
        }

        List<KeyValuePair<Rectangle, Bitmap>> PicturesIn(int a, int b)
        {
            var list = new List<KeyValuePair<Rectangle, Bitmap>>();
            if (imgRefs.Count == 0 || picBusy || frozen > 0) return list;
            bool any = false;
            for (int i = Math.Max(0, a); i < b && i < styles.Count; i++)
                if ((styles[i] & Md.Pic) != 0) { any = true; break; }
            if (!any) return list;
            float dpi = DeviceDpi;
            var all = ReadPics();
            for (int k = 0; k < all.Count; k++)
            {
                var o = all[k];
                if (o.cp < a || o.cp >= b) continue;
                if (k < 0 || k >= imgRefs.Count) continue;
                var at = ed.GetPositionFromCharIndex(o.cp);
                int w = (int)Math.Round(o.cx * dpi / 2540.0), h = (int)Math.Round(o.cy * dpi / 2540.0);
                if (w < 2 || h < 2) continue;
                string path = Media.Resolve(Media.RefPath(imgRefs[k]));
                var bmp = Media.RenderedAt(path, w);
                // A stretched-but-not-yet-redrawn picture keeps RichEdit's own pixels.
                if (bmp == null || Math.Abs(bmp.Height - h) > 2) bmp = null;
                list.Add(new KeyValuePair<Rectangle, Bitmap>(new Rectangle(at.X, at.Y, w, h), bmp));
            }
            return list;
        }

        void RecordPicSizes()
        {
            picSizes.Clear();
            if (imgRefs.Count == 0) return;
            picSizes.AddRange(ReadPics());
        }

        void QueuePicCheck()
        {
            if (picCheckQueued || picBusy || loading || imgRefs.Count == 0 || !IsHandleCreated) return;
            picCheckQueued = true;
            BeginInvoke(new Action(delegate { picCheckQueued = false; CheckPicResize(); }));
        }

        void CheckPicResize()
        {
            if (picBusy || loading || frozen > 0 || imgRefs.Count == 0) return;
            if (Control.MouseButtons != MouseButtons.None) { QueuePicLater(); return; }
            var now = ReadPics();
            if (now.Count != picSizes.Count) { picSizes.Clear(); picSizes.AddRange(now); return; }
            int hit = -1;
            for (int i = 0; i < now.Count; i++)
            {
                var a = picSizes[i]; var b = now[i];
                if (Math.Abs(a.cx - b.cx) > a.cx / 50 + 20 || Math.Abs(a.cy - b.cy) > a.cy / 50 + 20) { hit = i; break; }
            }
            if (hit < 0) { picSizes.Clear(); picSizes.AddRange(now); return; }

            var old = picSizes[hit]; var cur = now[hit];
            int at = cur.cp;
            if (at < 0 || at >= styles.Count || (styles[at] & Md.Pic) == 0) { RecordPicSizes(); return; }
            int k = MarksBefore(at + 1);
            if (k < 0 || k >= imgRefs.Count) { RecordPicSizes(); return; }
            string path = Media.Resolve(Media.RefPath(imgRefs[k]));
            if (path == null) { RecordPicSizes(); return; }

            // HIMETRIC to logical pixels; a pure height drag scales the width with it.
            double w = Math.Abs(old.cx - cur.cx) > old.cx / 50 + 20
                ? cur.cx * 96.0 / 2540
                : old.cx * 96.0 / 2540 * cur.cy / Math.Max(1, old.cy);
            int want = Math.Max(48, Math.Min(Media.MaxWidth, (int)Math.Round(w)));
            ResizePicture(at, k, path, want);
        }

        Timer picLater;
        void QueuePicLater()
        {
            if (picLater == null)
            {
                picLater = new Timer();
                picLater.Interval = 120;
                picLater.Tick += delegate { picLater.Stop(); CheckPicResize(); };
            }
            picLater.Stop();
            picLater.Start();
        }

        void ResizePicture(int at, int k, string path, int want)
        {
            string rtf = Media.BuildRtf(path, FitWidth(want), DeviceDpi / 96f);
            if (rtf == null) { RecordPicSizes(); return; }
            picBusy = true;
            Freeze();
            int a = ed.SelectionStart, l = ed.SelectionLength;
            try
            {
                ed.Select(at, 1);
                try { ed.SelectedRtf = rtf; } catch { }
                if (at < styles.Count) styles[at] = Md.Pic;
                string alt = Media.RefAlt(imgRefs[k]);
                imgRefs[k] = Media.RefPath(imgRefs[k]) + "\t" + Regex.Replace(alt, @"(?:^|\|)\s*\d{2,4}(?:\s*x\s*\d+)?\s*$", "") + "|" + want;
                ed.Select(at, 0);
                ed.Select(Math.Min(a, ed.TextLength), Math.Min(l, Math.Max(0, ed.TextLength - a)));
            }
            finally { Thaw(); picBusy = false; }
            RecordPicSizes();
            saveTimer.Stop();
            saveTimer.Start();
        }

        // Widest picture, in logical pixels, that fits the current text column.
        int ImageWidth()
        {
            float sc = DeviceDpi / 96f;
            int min = (int)Math.Round(28 * sc);
            int col = (int)Math.Round(720 * sc);
            int hx = Math.Max(min, (host.Width - col) / 2);
            int px = host.Width - 2 * hx - (int)Math.Round(8 * sc);
            return Math.Max(120, Math.Min(Media.MaxWidth, (int)(px / sc)));
        }

        void PickImage()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Insert images";
                dlg.Multiselect = true;
                dlg.Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All files (*.*)|*.*";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                InsertFiles(dlg.FileNames);
            }
        }

        // Inserts image files in order at the caret; reports anything skipped in a toast.
        int InsertFiles(IEnumerable<string> files)
        {
            int ok = 0, bad = 0;
            foreach (var f in files)
            {
                byte[] data = null;
                try { if (Media.IsImageFile(f) || File.Exists(f)) data = File.ReadAllBytes(f); }
                catch { }
                if (data != null && InsertImage(data)) ok++;
                else bad++;
            }
            if (bad > 0)
                Notify(bad == 1 ? "One file is not an image Sharp can show" : bad + " files are not images Sharp can show");
            ed.Focus();
            return ok;
        }

        static List<string> DroppedImages(IDataObject d)
        {
            var list = new List<string>();
            if (d == null || !d.GetDataPresent(DataFormats.FileDrop)) return list;
            var files = d.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return list;
            foreach (var f in files) if (Media.IsImageFile(f)) list.Add(f);
            return list;
        }

        // Double-click on a picture opens the original file in the default viewer.
        void OpenImageAt(Point p)
        {
            int idx = ed.GetCharIndexFromPosition(p);
            for (int at = Math.Max(0, idx - 1); at <= idx + 1 && at < styles.Count; at++)
            {
                if ((styles[at] & Md.Pic) == 0) continue;
                int k = MarksBefore(at + 1);
                if (k < 0 || k >= imgRefs.Count) return;
                string path = Media.Resolve(Media.RefPath(imgRefs[k]));
                if (path == null) { Notify("The image file is missing"); return; }
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch { Notify("No app is set to open this image"); }
                return;
            }
        }

        internal bool InsertImage(byte[] data)
        {
            if (data == null || data.Length == 0) return false;
            try
            {
                using (var input = new MemoryStream(data))
                using (var decoded = Image.FromStream(input, false, true))
                    if (decoded.Width <= 0 || decoded.Height <= 0) return false;
            }
            catch (ArgumentException) { return false; }
            catch (OutOfMemoryException) { return false; }
            string reference = Media.Store(data);
            if (reference == null) return false;
            string path = Media.Resolve(reference);
            string rtf = path == null ? null : Media.BuildRtf(path, ImageWidth(), DeviceDpi / 96f);
            if (rtf == null) return false;
            InsertPicture(rtf, reference);
            return true;
        }

        void InsertPicture(string rtf, string reference)
        {
            if (raw)
            {
                // Raw markdown: the reference goes in as text, on its own line.
                int a0 = ed.SelectionStart, l0 = ed.SelectionLength;
                string v0 = ed.Text;
                int ls0 = a0 == 0 ? 0 : v0.LastIndexOf('\n', a0 - 1) + 1;
                bool after = a0 + l0 >= v0.Length || v0[a0 + l0] != '\n';
                string ins0 = (a0 > ls0 ? "\n" : "") + "![](" + Media.RefPath(reference) + ")" + (after ? "\n" : "");
                ReplaceSpan(a0, a0 + l0, ins0, Zeros(ins0.Length), false);
                RefreshDrawer(false);
                return;
            }
            int at = ed.SelectionStart;
            if (ed.SelectionLength > 0)
            {
                ed.Select(at, ed.SelectionLength);
                ed.SelectedText = "";
            }
            // Block-level image: the reference sits on its own line. If the caret is
            // mid-line the rest of the line is pushed below; a following line is added
            // at end of document or before text on the same line. No blank lines.
            string v = ed.Text;
            int lineStart = at == 0 ? 0 : v.LastIndexOf('\n', at - 1) + 1;
            bool prefix = at > lineStart;
            bool suffix = at >= v.Length || v[at] != '\n';
            var ins = new StringBuilder();
            if (prefix) ins.Append('\n');
            int slot = at + ins.Length;
            ins.Append(' ').Append(Md.Mark);
            if (suffix) ins.Append('\n');

            ed.Select(at, 0);
            ed.SelectedText = ins.ToString();
            EnsureStyles();
            for (int i = 0; i < ins.Length; i++)
            {
                int p = at + i;
                if (p < styles.Count) styles[p] = (byte)(p == slot ? Md.Pic : 0);
            }
            ed.Select(slot, 1);
            try { ed.SelectedRtf = rtf; } catch { }
            imgRefs.Insert(Math.Min(MarksBefore(slot + 1), imgRefs.Count), reference);
            imgPos = ScanMarks();
            RecordPicSizes();
            ApplyAllStyles();
            int caret = Math.Min(at + ins.Length, ed.TextLength);
            if (caret < ed.TextLength && ed.Text[caret] == '\n') caret++;
            ed.Select(caret, 0);
            saveTimer.Stop();
            saveTimer.Start();
            RefreshDrawer(false);
            ed.Focus();
        }

        // Ctrl+V: images become inline media, everything else is pasted as plain text.
        void PasteSmart()
        {
            if (ed.ReadOnly) return;
            try
            {
                if (Clipboard.ContainsData(MdFormat))
                {
                    var md = Clipboard.GetData(MdFormat) as string;
                    if (md != null) { PasteMarkdown(md); return; }
                }
            }
            catch { }
            if (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList())
            {
                if (PasteClipboardImage()) return;
            }
            if (Clipboard.ContainsText()) ed.SelectedText = Clipboard.GetText();
        }

        bool PasteClipboardImage()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var imgs = new List<string>();
                    foreach (string f in Clipboard.GetFileDropList()) if (Media.IsImageFile(f)) imgs.Add(f);
                    if (imgs.Count > 0) return InsertFiles(imgs) > 0;
                }
                if (!Clipboard.ContainsImage()) return false;
                using (var img = Clipboard.GetImage())
                {
                    if (img == null) return false;
                    using (var ms = new MemoryStream())
                    {
                        img.Save(ms, ImageFormat.Png);
                        return InsertImage(ms.ToArray());
                    }
                }
            }
            catch { return false; }
        }

        void ApplyFont(int px, bool persist)
        {
            px = Math.Max(12, Math.Min(32, px));
            if (px == Program.FontSize) return;
            Program.FontSize = px;
            int a = ed.SelectionStart, l = ed.SelectionLength;
            ed.Font = Theme.EditorFont(px, FontStyle.Regular);
            ApplyAllStyles();
            ed.Select(a, l);
            if (persist) Program.SaveSettings(CurrentBounds());
            if (pop.Visible) UpdatePopover();
        }
    }
}
