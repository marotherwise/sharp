using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm : Form
    {
        DarkEditor ed;
        FindBar find;
        readonly List<int> hits = new List<int>();      // match starts
        readonly List<int> hitEnds = new List<int>();   // and ends: Arabic matches vary in length
        int hitCur = -1;
        bool raw;                    // the open note is shown as raw markdown
        NotifyIcon tray;
        bool quitting, hotOn;
        const int HotId = 0x4E31;
        const string MdFormat = "Sharp.Markdown";
        [DllImport("user32.dll")]
        static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        Toast toast;
        Panel host;
        ThinScroll sb;
        Point lastMouse;
        TopBar bar;
        NoteDrawer drawer;
        Popover pop;
        Timer saveTimer;
        readonly List<byte> styles = new List<byte>();
        readonly List<string> imgRefs = new List<string>();
        List<int> imgPos = new List<int>();
        readonly Dictionary<int, NoteEntry> titles = new Dictionary<int, NoteEntry>();
        int drawerW;                 // animated visible width of the drawer
        int builtImgW;               // column width the current pictures were rendered for
        Timer refit;
        Timer slide;
        bool slideOpen;
        string lastText = "";
        bool loading;
        bool loadedReadable = true, loadedExists;
        string loadedDisk = "", editorBaseline = "";
        bool popBusy;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        // No white flash when the window appears: see Theme.Cloak.
        void Cloak(bool on) { Theme.Cloak(Handle, on); }
        void Uncloak() { Theme.Reveal(this); }
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string sub, string id);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int EM_SETMARGINS = 0xD3;
        const int EC_LEFTMARGIN = 0x1;
        const int EC_RIGHTMARGIN = 0x2;
        const int EM_SETPARAFORMAT = 0x447;
        const int PFM_LINESPACING = 0x00000100;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PARAFORMAT2
        {
            public int cbSize;
            public uint dwMask;
            public short wNumbering;
            public short wReserved;
            public int dxStartIndent;
            public int dxRightIndent;
            public int dxOffset;
            public short wAlignment;
            public short cTabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 0x20)]
            public int[] rgxTabs;
            public int dySpaceBefore;
            public int dySpaceAfter;
            public int dyLineSpacing;
            public short sStyle;
            public byte bLineSpacingRule;
            public byte bOutlineLevel;
            public short wShadingWeight;
            public short wShadingStyle;
            public ushort wNumberingStart;
            public ushort wNumberingStyle;
            public ushort wNumberingTab;
            public ushort wBorderSpace;
            public ushort wBorderWidth;
            public ushort wBorders;
        }

        internal MainForm(TextFile file = null)
        {
            this.file = file;
            Text = "Sharp";
            BackColor = Theme.Bg;
            StartPosition = FormStartPosition.Manual;
            Bounds = Program.Bounds;
            MinimumSize = new Size(680, 420);
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            DoubleBuffered = true;
            Icon = Theme.AppIcon;

            var tip = new ToolTip();
            tip.InitialDelay = 550;
            tip.ReshowDelay = 150;
            tip.AutoPopDelay = 8000;

            ed = new DarkEditor();
            ed.Font = Theme.EditorFont(Program.FontSize, FontStyle.Regular);
            host = new Panel();
            host.BackColor = Theme.Bg;
            host.Controls.Add(ed);
            sb = new ThinScroll(ed);
            host.Controls.Add(sb);
            sb.BringToFront();
            Controls.Add(host);

            drawer = new NoteDrawer();
            drawer.Tip = tip;
            drawer.Add = OnAdd;
            drawer.Toggle = CloseDrawer;
            drawer.Sliding = delegate { return slide != null && slide.Enabled; };
            drawer.Flip = ToggleDrawer;
            drawer.Pick = OnPick;
            drawer.Remove = OnDelete;
            drawer.PinToggle = OnPin;
            drawer.Escape = delegate { CloseDrawer(); };
            Controls.Add(drawer);

            bar = new TopBar();
            bar.Tip = tip;
            bar.Act = OnBar;
            Controls.Add(bar);

            pop = new Popover();
            pop.Act = OnFormat;
            pop.Tip = tip;
            pop.Relayout();
            Controls.Add(pop);

            find = new FindBar(file == null ? "Find in note" : "Find in file");
            find.Changed = delegate { FindRun(true); };
            find.Step = FindStep;
            find.Closed = CloseFind;
            find.ReplaceOne = ReplaceOne;
            find.ReplaceAll = ReplaceAllHits;
            find.Moved = PositionFind;
            Controls.Add(find);

            toast = new Toast();
            Controls.Add(toast);

            ed.TextChanged += OnTextChanged;
            ed.SelectionChanged += OnSelectionChanged;
            ed.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (!loadedReadable) return;
                bool done = false;
                if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None)
                {
                    if (file != null) done = IsSource && CodeEnter();
                    else { GrammarOnEnter(ed.SelectionStart); done = TableEnter() || CodeEnter() || ContinueBlock(); }
                }
                else if (e.KeyCode == Keys.Tab && (e.Modifiers == Keys.None || e.Modifiers == Keys.Shift))
                    done = file != null ? IsSource && CodeTab(e.Shift) : TableTab(e.Shift) || CodeTab(e.Shift);
                if (done)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            ed.KeyPress += delegate(object o, KeyPressEventArgs e)
            {
                if (loadedReadable && (file == null || IsSource) &&
                    (e.KeyChar == '}' || e.KeyChar == ']' || e.KeyChar == ')') && CodeCloser(e.KeyChar))
                    e.Handled = true;
            };
            ed.ScrollChanged = delegate { HidePopover(); sb.Sync(); };
            ed.FindRuns = FindRunsList;
            ed.VScroll += delegate { sb.Sync(); };
            ed.TextChanged += delegate { sb.Sync(); };
            ed.SizeChanged += delegate { sb.Sync(); };
            ed.WheelZoom = delegate(int dir) { ApplyFont(Program.FontSize + dir, file == null); return true; };
            Shown += OnShown;
            Resize += delegate { HidePopover(); LayoutAll(); SetMargins(); if (file == null) QueueRefit(); };

            if (file != null) { SetupFile(); return; }

            saveTimer = new Timer();
            saveTimer.Interval = 200;
            saveTimer.Tick += delegate { SaveNow(); RefreshDrawer(false); };
            ed.MouseUp += delegate(object o, MouseEventArgs e) { OnEditorClick(e); UpdatePopover(); QueuePicCheck(); };
            ed.TextChanged += delegate { QueuePicCheck(); };
            ed.KeyUp += delegate { UpdatePopover(); };
            ed.KeyPress += delegate { HidePopover(); };
            ed.LinePx = LinePxAt;
            ed.HiRuns = HighlightRuns;
            ed.Pictures = PicturesIn;
            ed.CodeRuns = CodeSpanRuns;
            ed.FenceBlocks = FencedBlocks;
            HookGrammar();

            // Chrome steps back while typing and returns as soon as the mouse moves.
            ed.KeyPress += delegate(object o, KeyPressEventArgs e) { if (!char.IsControl(e.KeyChar)) bar.Dim(true); };
            ed.MouseMove += delegate { WakeChrome(); };
            bar.MouseMove += delegate { WakeChrome(); };
            sb.MouseMove += delegate { WakeChrome(); };
            MouseMove += delegate { WakeChrome(); };
            host.MouseMove += delegate { WakeChrome(); };
            Deactivate += delegate { bar.Dim(false); };
            ed.PasteImage = PasteClipboardImage;
            ed.AllowDrop = true;
            ed.DragEnter += delegate(object o, DragEventArgs e) { e.Effect = DroppedImages(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None; };
            ed.DragOver += delegate(object o, DragEventArgs e)
            {
                if (DroppedImages(e.Data).Count == 0) { e.Effect = DragDropEffects.None; return; }
                e.Effect = DragDropEffects.Copy;
                int at = ed.GetCharIndexFromPosition(ed.PointToClient(new Point(e.X, e.Y)));
                if (at >= 0) ed.Select(at, 0);
            };
            ed.DragDrop += delegate(object o, DragEventArgs e)
            {
                var files = DroppedImages(e.Data);
                if (files.Count == 0) return;
                Activate();
                InsertFiles(files);
            };
            ed.MouseDoubleClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) OpenImageAt(e.Location); };
            ed.MouseDown += delegate { HidePopover(); CloseDrawer(); };

            Deactivate += delegate { HidePopover(); };
            FormClosing += OnClosing;
        }

        // Set before the first paint so the caption never flashes the default grey.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkCaption(Handle);
            // Hide the window from the screen until it has painted once (see OnShown):
            // otherwise the toolbar and editor show white for a moment on start.
            Cloak(true);
            if (file == null && (Program.Background || Program.StartInTray)) RegisterQuickKey();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterQuickKey();
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (file == null && m.Msg == 0x0312 && (int)m.WParam == HotId)
            {
                if (Visible && WindowState != FormWindowState.Minimized && GetForegroundWindow() == Handle) HideToTray();
                else ShowFromTray();
                return;
            }
            if (Program.ShowMsg != 0 && m.Msg == Program.ShowMsg) { ShowFromTray(); return; }
            base.WndProc(ref m);
        }

        // Bring the toolbar back only for real pointer movement: RichEdit also sends
        // WM_MOUSEMOVE when the text under a still cursor scrolls.
        void WakeChrome()
        {
            Point p = Cursor.Position;
            if (Math.Abs(p.X - lastMouse.X) + Math.Abs(p.Y - lastMouse.Y) < 3) return;
            lastMouse = p;
            bar.Dim(false);
        }

        // Pictures are rendered for one column width; when the column changes (sidebar,
        // resize, maximise) they are rebuilt once things settle, keeping caret and view.
        void QueueRefit()
        {
            if (refit == null)
            {
                refit = new Timer();
                refit.Interval = 180;
                refit.Tick += delegate { refit.Stop(); RefitImages(); };
            }
            refit.Stop();
            refit.Start();
        }

        void RefitImages()
        {
            if (imgRefs.Count == 0 || loading) return;
            if (Math.Abs(ImageWidth() - builtImgW) < 8) return;
            bool popWas = pop.Visible;
            Freeze();
            int a = ed.SelectionStart, l = ed.SelectionLength;
            try
            {
                if (!SaveNow()) return;
                LoadNote(Program.Pos, false);
                ed.Select(Math.Min(a, ed.TextLength), Math.Min(l, Math.Max(0, ed.TextLength - a)));
            }
            finally { Thaw(); }
            if (popWas) UpdatePopover();
        }

        void ToggleDrawer()
        {
            if (slideOpen) { CloseDrawer(); return; }
            OpenDrawer();
        }

        void OpenDrawer()
        {
            if (slideOpen) return;
            RefreshDrawer(false);
            drawer.EnsureVisible(Program.Pos);
            slideOpen = true;
            drawer.Visible = true;
            bar.BringToFront();
            drawer.BringToFront();
            toast.BringToFront();
            Animate();
        }

        void CloseDrawer()
        {
            if (!slideOpen) return;
            slideOpen = false;
            Animate();
            if (drawer.ContainsFocus) ed.Focus();
        }

        // Slides the drawer in or out over ~140 ms with an ease-out; the editor column
        // follows along so the text never jumps at the end.
        void Animate()
        {
            HidePopover();
            if (slide == null)
            {
                slide = new Timer();
                slide.Interval = 15;
                slide.Tick += delegate
                {
                    int full = (int)Math.Round(260 * DeviceDpi / 96f);
                    int target = slideOpen ? full : 0;
                    int diff = target - drawerW;
                    int step = Math.Sign(diff) * Math.Max(2, (int)Math.Ceiling(Math.Abs(diff) * 0.35));
                    if (Math.Abs(diff) <= Math.Abs(step)) drawerW = target; else drawerW += step;
                    // One step moves the drawer, the editor host and the editor itself.
                    // Painted piecemeal, the editor's hidden system scrollbar shows for a
                    // moment and the drawer leaves a copy behind; so draw nothing until
                    // all of it has moved, then repaint the window once.
                    SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
                    try
                    {
                        SuspendLayout();
                        LayoutAll();
                        SetMargins();
                        ResumeLayout(false);
                    }
                    finally
                    {
                        SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                        RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                            RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
                    }
                    if (drawerW == target)
                    {
                        slide.Stop();
                        QueueRefit();
                        if (!slideOpen) drawer.Visible = false;
                        if (pop.Visible) UpdatePopover();
                    }
                };
            }
            slide.Start();
        }
    }
}
