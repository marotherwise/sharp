using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Sharp
{
    // Small rounded button; with Link set it is just a word that brightens on hover.
    class FlatButton : Control
    {
        internal Action Act;
        internal bool Primary;
        internal bool Link;
        internal GraphicsPath Icon;   // drawn instead of text, in a 16 by 16 box
        bool hot;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            TabStop = true;
            Cursor = Cursors.Hand;
            Font = Theme.Ui(9f);
        }

        internal int TextWidth
        {
            get { return TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, 100), TextFormatFlags.NoPadding).Width + 2; }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && Act != null) Act();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            if (Icon != null)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = Math.Min(Width, Height) / 16f;
                var st = g.Save();
                g.TranslateTransform((Width - 16 * k) / 2, (Height - 16 * k) / 2);
                g.ScaleTransform(k, k);
                using (var b = new SolidBrush(hot ? Theme.Text : Theme.Faint)) g.FillPath(b, Icon);
                g.Restore(st);
                return;
            }
            if (Link)
            {
                var lc = !Enabled ? Theme.Faint : (hot ? Theme.Accent : Theme.Muted);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, lc,
                    flags | TextFormatFlags.Left);
                return;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = DeviceDpi / 96f;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(r, (int)Math.Round(6 * s)))
            {
                Color fill = Primary ? (Enabled ? (hot ? Theme.AccentWash : Color.FromArgb(28, 35, 42)) : Theme.Panel)
                                     : (hot && Enabled ? Theme.HoverPanel : Theme.HoverBg);
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(Primary && Enabled ? Theme.BtnBorderHot : Theme.BtnBorder)) g.DrawPath(p, path);
            }
            var tc = !Enabled ? Theme.Faint : (Primary ? Theme.Accent : Theme.Text);
            TextRenderer.DrawText(g, Text, Font, r, tc, flags | TextFormatFlags.HorizontalCenter);
        }
    }

    // A small switch: knob left is off, knob right (on an accent track) is on.
    class Check : Control
    {
        internal Action Changed;
        bool on, hot;

        public Check()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        internal bool Checked
        {
            get { return on; }
            set { if (on == value) return; on = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            on = !on;
            Invalidate();
            if (Changed != null) Changed();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = DeviceDpi / 96f;
            float w = 34 * s, h = 18 * s;
            var track = new RectangleF(Width - w - 1, (Height - h) / 2f, w, h);
            using (var path = Theme.RoundF(track, h / 2))
            {
                Color fill = on ? (Enabled ? Color.FromArgb(46, 74, 94) : Theme.Panel) : Theme.Panel;
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var p = new Pen(on && Enabled ? Color.FromArgb(70, 104, 128) : (hot ? Theme.BtnBorderHot : Theme.BtnBorder)))
                    g.DrawPath(p, path);
            }
            float k = h - 6 * s;
            float kx = on ? track.Right - 3 * s - k : track.X + 3 * s;
            using (var b = new SolidBrush(!Enabled ? Theme.Faint : (on ? Theme.Accent : Theme.Muted)))
                g.FillEllipse(b, kx, track.Y + 3 * s, k, k);
        }
    }

    class SettingsForm : Form
    {
        const int Pad = 24;
        const int Row = 40;

        // Supplied by the editor window.
        internal Action<int> FontStep;
        internal Action<bool> FormattingChanged;
        internal Action<bool> BackgroundChanged;
        internal Action OpenWelcome;
        internal Func<bool> SaveBeforeSync;
        FlatButton smaller, larger;
        Check fmt, copy, quick, explorer, gram;
        FlatButton getGram, dropGram;

        TextBox name;
        Check priv;
        FlatButton go, link, welcome, repo;
        string statusText = "Checking\u2026";
        Color statusColor = Theme.Faint;
        string hint = "";
        string progress = "";
        string error = "";
        string url = "";
        Sync.Gh gh;
        bool busy;

        static Font Body { get { return Theme.Ui(9.5f); } }
        static Font Small { get { return Theme.Ui(8.5f); } }
        static Font Head { get { return Theme.Ui(9f, FontStyle.Bold); } }

        internal SettingsForm()
        {
            Text = "Settings";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            KeyPreview = true;
            DoubleBuffered = true;
            Icon = Theme.AppIcon;
            ClientSize = new Size(S(440), S(RFoot + 40));

            smaller = new FlatButton();
            smaller.Text = "\u2212";
            smaller.Act = delegate { if (FontStep != null) FontStep(-1); Invalidate(); };
            Controls.Add(smaller);

            larger = new FlatButton();
            larger.Text = "+";
            larger.Act = delegate { if (FontStep != null) FontStep(1); Invalidate(); };
            Controls.Add(larger);

            fmt = new Check();
            fmt.Checked = Program.Formatting;
            fmt.Changed = delegate { if (FormattingChanged != null) FormattingChanged(fmt.Checked); Invalidate(); };
            Controls.Add(fmt);

            copy = new Check();
            copy.Checked = Program.CopyRich;
            copy.Changed = delegate { Program.CopyRich = copy.Checked; Save(); Invalidate(); };
            Controls.Add(copy);

            quick = new Check();
            quick.Checked = Program.Background;
            quick.Changed = delegate { if (BackgroundChanged != null) BackgroundChanged(quick.Checked); Invalidate(); };
            Controls.Add(quick);

            explorer = new Check { AccessibleName = "Open with Sharp in File Explorer" };
            explorer.Changed = delegate { ExplorerOption(true); };
            Controls.Add(explorer);
            ExplorerOption(false);

            gram = new Check();
            gram.Checked = Program.GrammarOn;
            gram.Changed = delegate { Program.GrammarOn = gram.Checked; Save(); Invalidate(); };
            Controls.Add(gram);

            getGram = new FlatButton();
            getGram.Link = true;
            getGram.Act = delegate
            {
                if (Grammar.Percent >= 0) Grammar.CancelDownload();
                else Grammar.StartDownload();
            };
            Controls.Add(getGram);

            dropGram = new FlatButton();
            dropGram.Text = "Remove";
            dropGram.Link = true;
            dropGram.Act = delegate
            {
                Grammar.Remove();
                Program.GrammarOn = false;
                Save();
                GrammarState();
            };
            Controls.Add(dropGram);

            Action changed = delegate { try { if (IsHandleCreated) BeginInvoke(new Action(GrammarState)); } catch { } };
            Grammar.Changed += changed;
            FormClosed += delegate { Grammar.Changed -= changed; };

            name = new TextBox();
            name.BorderStyle = BorderStyle.None;
            name.BackColor = Theme.Panel;
            name.ForeColor = Theme.TextBright;
            name.Font = Body;
            name.Text = Program.RepoName;
            name.TextChanged += delegate { OnName(); };
            name.GotFocus += delegate { Invalidate(); };
            name.LostFocus += delegate { Invalidate(); };
            Controls.Add(name);

            priv = new Check();
            priv.Checked = Program.RepoPrivate;
            priv.Changed = delegate
            {
                Program.RepoPrivate = priv.Checked;
                Save();
            };
            Controls.Add(priv);

            go = new FlatButton();
            go.Text = "Push to GitHub";
            go.Primary = true;
            go.Act = StartSync;
            Controls.Add(go);

            welcome = new FlatButton();
            welcome.Text = "How to use Sharp";
            welcome.Link = true;
            welcome.Act = delegate { if (OpenWelcome != null) OpenWelcome(); };
            Controls.Add(welcome);

            repo = new FlatButton();
            repo.Icon = Svg.Path(Svg.GitHub);
            repo.AccessibleName = "Sharp on GitHub";
            new ToolTip().SetToolTip(repo, "Sharp on GitHub");
            repo.Act = delegate { try { Process.Start(new ProcessStartInfo(Program.Repo) { UseShellExecute = true }); } catch { } };
            Controls.Add(repo);

            link = new FlatButton();
            link.Visible = false;
            link.Link = true;
            link.Act = OpenLink;
            Controls.Add(link);

            Shown += OnShown;
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
            GrammarState();
            OnName();
        }

        void ExplorerOption(bool change)
        {
            try
            {
                if (change) ExplorerMenu.SetEnabled(explorer.Checked);
                else explorer.Checked = ExplorerMenu.Enabled;
                if (!string.IsNullOrEmpty(ExplorerMenu.LastWarning))
                    MessageBox.Show(this, ExplorerMenu.LastWarning, "Sharp",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
            if (!change) explorer.Enabled = false;
            else
            {
                explorer.Checked = !explorer.Checked;
                MessageBox.Show(this, "Windows could not update the File Explorer menu.", "Sharp",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void GrammarState()
        {
            bool have = Grammar.Installed, loading = Grammar.Percent >= 0;
            if (have && Grammar.Error.Length == 0 && !gram.Checked && Program.GrammarOn) gram.Checked = true;
            gram.Visible = have && !loading;
            dropGram.Visible = have && !loading;
            getGram.Visible = !have || loading;
            getGram.Text = loading ? "Cancel" : "Download";
            if (have) Save();
            LayoutAll();
            Invalidate();
        }

        string GrammarNote()
        {
            if (Grammar.Percent >= 0) return "Downloading\u2026 " + Grammar.Percent + "%";
            if (Grammar.Error.Length > 0 && !Grammar.Installed) return Grammar.Error;
            if (!Grammar.Installed) return "English only. Works on your PC. " + (Grammar.DownloadMb * 1048576.0 / 1e9).ToString("0.0") + " GB download.";
            return gram.Checked ? "Fixes each sentence as you type. Works offline." : "Off. No need to download it again.";
        }

        int S(int v) { return (int)Math.Round(v * DeviceDpi / 96f); }

        // Layout, in 96-dpi units: plain rows first (each switch with one line saying what
        // it does), then the GitHub backup under a single hairline.
        const int Tall = 48;
        const int RSize = 14, RFmt = RSize + Row + 4, RCopy = RFmt + Tall, RQuick = RCopy + Tall,
                  RExplorer = RQuick + Tall, RGram = RExplorer + Tall,
                  Split = RGram + Tall + 14,
                  HGit = Split + 20, RRepo = HGit + 22, RPriv = RRepo + Row, RGo = RPriv + Row + 18,
                  RMsg = RGo + 44, RFoot = RMsg + 52;

        Rectangle RowRect(int top) { return new Rectangle(S(Pad), S(top), ClientSize.Width - 2 * S(Pad), S(Row)); }

        Rectangle SwitchRect(int top, int h) { return new Rectangle(ClientSize.Width - S(Pad) - S(60), S(top) + (S(h) - S(28)) / 2, S(60), S(28)); }

        Rectangle InputRect
        {
            get
            {
                var r = RowRect(RRepo);
                int w = S(190), h = S(26);
                return new Rectangle(r.Right - w, r.Y + (r.Height - h) / 2, w, h);
            }
        }

        void LayoutAll()
        {
            if (name == null) return;
            int right = ClientSize.Width - S(Pad);
            int bh = S(26);
            smaller.Link = larger.Link = true;
            name.BackColor = Theme.Bg;
            name.TextAlign = HorizontalAlignment.Right;

            var r = RowRect(RSize);
            int by = r.Y + (r.Height - bh) / 2;
            larger.Bounds = new Rectangle(right - S(14), by, S(14), bh);
            smaller.Bounds = new Rectangle(larger.Left - S(56) - S(14), by, S(14), bh);

            var f = InputRect;
            int nh = name.PreferredHeight;
            name.Bounds = new Rectangle(f.X, f.Y + (f.Height - nh) / 2, f.Width, nh);

            priv.Bounds = SwitchRect(RPriv, Row);
            fmt.Bounds = SwitchRect(RFmt, Tall);
            copy.Bounds = SwitchRect(RCopy, Tall);
            quick.Bounds = SwitchRect(RQuick, Tall);
            explorer.Bounds = SwitchRect(RExplorer, Tall);
            gram.Bounds = SwitchRect(RGram, Tall);
            var gr = SwitchRect(RGram, Tall);
            getGram.Bounds = new Rectangle(right - getGram.TextWidth, gr.Y, getGram.TextWidth, gr.Height);
            dropGram.Bounds = new Rectangle(gr.X - S(14) - dropGram.TextWidth, gr.Y, dropGram.TextWidth, gr.Height);

            welcome.Bounds = new Rectangle(S(Pad), S(RFoot) + S(8), welcome.TextWidth, S(24));
            repo.Bounds = new Rectangle(right - S(18), S(RFoot) + S(11), S(18), S(18));

            int gw = Math.Max(S(132), go.TextWidth + S(36));
            go.Bounds = new Rectangle(right - gw, S(RGo), gw, S(32));

            if (link.Visible)
                link.Bounds = new Rectangle(S(Pad), S(RMsg + 22), Math.Min(link.TextWidth, right - S(Pad)), S(20));
        }

        void Save() { Program.SaveSettings(Program.LastBounds); }

        // Set before the first paint so the caption never flashes the default grey.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkCaption(Handle);
            Theme.Cloak(Handle, true);   // shown once it has painted, in OnShown
        }

        void OnShown(object sender, EventArgs e)
        {
            Theme.Reveal(this);
            Task.Factory.StartNew(delegate { return Sync.Probe(); })
                .ContinueWith(delegate(Task<Sync.Gh> t)
                {
                    try { BeginInvoke(new Action(delegate { ApplyProbe(t.Result); })); } catch { }
                });
        }

        void ApplyProbe(Sync.Gh g)
        {
            gh = g;
            if (g.Ready)
            {
                statusText = "Signed in as " + g.Login;
                statusColor = Theme.Text;
            }
            else
            {
                statusText = g.Error;
                statusColor = Theme.Danger;
            }
            UpdateEnabled();
            Invalidate();
        }

        bool NameValid()
        {
            string t = name.Text.Trim();
            if (t.Length < 1 || t.Length > 64) return false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                          (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        void OnName()
        {
            string t = name.Text.Trim();
            hint = "";
            if (!NameValid()) hint = "Use letters, numbers, dots, underscores or dashes.";
            else if (gh != null && gh.Login != null && t.Equals(gh.Login, StringComparison.OrdinalIgnoreCase))
                hint = "Use a different name from your GitHub username.";
            if (t.Length > 0 && hint.Length == 0) { Program.RepoName = t; Save(); }
            UpdateEnabled();
            Invalidate();
        }

        void UpdateEnabled()
        {
            bool ready = gh != null && gh.Ready;
            bool valid = NameValid() && hint.Length == 0;
            go.Enabled = !busy && ready && valid;
            name.Enabled = !busy;
            priv.Enabled = !busy;
        }

        void StartSync()
        {
            if (busy || gh == null || !gh.Ready || hint.Length > 0 || !NameValid()) return;
            url = "";
            link.Visible = false;
            if (SaveBeforeSync == null || !SaveBeforeSync())
            {
                progress = "";
                error = "Save your edits before backing up.";
                Invalidate();
                return;
            }
            busy = true;
            error = "";
            progress = "Preparing\u2026";
            UpdateEnabled();
            Invalidate();

            string repo = name.Text.Trim();
            bool makePrivate = priv.Checked;
            var g = gh;
            Task.Factory.StartNew(delegate
            {
                return Sync.Push(g, repo, makePrivate, delegate(string step)
                {
                    try { BeginInvoke(new Action(delegate { if (!busy) return; progress = step; Invalidate(); })); }
                    catch { }
                });
            }).ContinueWith(delegate(Task<Sync.Result> t)
            {
                try { BeginInvoke(new Action(delegate { Done(t); })); } catch { }
            });
        }

        void Done(Task<Sync.Result> task)
        {
            busy = false;
            Sync.Result r;
            try { r = task.Result; }
            catch (Exception ex) { r = new Sync.Result { Ok = false, Message = ex.Message }; }
            if (r.Ok)
            {
                progress = r.Message;
                url = r.Url;
                link.Text = r.Url.Replace("https://", "");
                link.Visible = true;
                LayoutAll();
            }
            else
            {
                progress = "";
                error = r.Message;
            }
            UpdateEnabled();
            Invalidate();
        }

        void OpenLink()
        {
            if (url.Length == 0) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { if (!busy) Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Label(Graphics g, string text, int top)
        {
            TextRenderer.DrawText(g, text, Body, RowRect(top), Theme.Label,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        // A switch row: its name, and under it one quiet line saying what it does.
        void Option(Graphics g, string title, string sub, int top, int reserve = 76)
        {
            var flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int w = ClientSize.Width - 2 * S(Pad) - S(reserve);
            int th = TextRenderer.MeasureText(g, "Ag", Body, new Size(w, 100), TextFormatFlags.NoPadding).Height;
            int sh = TextRenderer.MeasureText(g, "Ag", Small, new Size(w, 100), TextFormatFlags.NoPadding).Height;
            int y = S(top) + (S(Tall) - th - S(3) - sh) / 2;
            TextRenderer.DrawText(g, title, Body, new Rectangle(S(Pad), y, w, th), Theme.Label, flags);
            TextRenderer.DrawText(g, sub, Small, new Rectangle(S(Pad), y + th + S(3), w, sh), Theme.Faint, flags);
        }

        void Heading(Graphics g, string text, int top)
        {
            TextRenderer.DrawText(g, text, Head, new Rectangle(S(Pad), S(top), ClientSize.Width - 2 * S(Pad), S(18)), Theme.Faint,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, ClientRectangle);
            int pad = S(Pad);
            int right = ClientSize.Width - pad;
            var vc = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

            Label(g, "Text size", RSize);
            var sz = RowRect(RSize);
            TextRenderer.DrawText(g, Program.FontSize + " px", Body,
                new Rectangle(smaller.Right, sz.Y, larger.Left - smaller.Right, sz.Height), Theme.Text,
                vc | TextFormatFlags.HorizontalCenter);
            Option(g, "Show formatting", fmt.Checked ? "Use Ctrl+/ to switch to plain text." : "Show plain text. Press Ctrl+/ to switch.", RFmt);
            Option(g, "Keep formatting when copying", copy.Checked ? "Keep bold text when you paste." : "Paste as plain text in other apps.", RCopy);
            Option(g, "Keep running", quick.Checked ? "Press Ctrl+Alt+N to reopen Sharp." : "Close the window to quit Sharp.", RQuick);
            Option(g, "Open with Sharp", "Right-click text and code files in File Explorer.", RExplorer);
            Option(g, "Fix spelling and grammar", GrammarNote(), RGram, dropGram.Visible ? 140 : 90);

            using (var pen = new Pen(Theme.Hairline))
                g.DrawLine(pen, pad, S(Split), right, S(Split));

            // The GitHub heading carries the account state on its right.
            Heading(g, "Back up to GitHub", HGit);
            TextRenderer.DrawText(g, statusText, Small, new Rectangle(pad + S(80), S(HGit), right - pad - S(80), S(18)),
                statusColor == Theme.Text ? Theme.Faint : statusColor, vc | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);

            Label(g, "Backup name", RRepo);
            var f = InputRect;
            using (var pen = new Pen(name.Focused ? Theme.BtnBorderHot : Theme.Hairline))
                g.DrawLine(pen, f.X, f.Bottom, f.Right, f.Bottom);

            Label(g, "Private", RPriv);

            if (hint.Length > 0)
                TextRenderer.DrawText(g, hint, Small, new Rectangle(pad, S(RGo), go.Left - pad - S(12), S(32)),
                    Theme.Danger, vc | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

            using (var pen = new Pen(Theme.Hairline))
                g.DrawLine(pen, pad, S(RFoot), right, S(RFoot));
            TextRenderer.DrawText(g, "Sharp " + Program.Version, Small, new Rectangle(pad, S(RFoot) + S(8), right - pad - S(30), S(24)),
                Theme.Faint, vc | TextFormatFlags.Right);

            string msg = error.Length > 0 ? error : progress;
            if (msg.Length > 0)
                TextRenderer.DrawText(g, msg, Small, new Rectangle(pad, S(RMsg), right - pad, S(link.Visible ? 20 : 40)),
                    error.Length > 0 ? Theme.Danger : Theme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }
    }
}
