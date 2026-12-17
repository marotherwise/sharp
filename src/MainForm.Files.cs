using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Sharp
{
    partial class MainForm
    {
        readonly TextFile file;
        FlatButton language, openFile, findFile, saveAs, saveFile;
        bool fileDirty;
        bool IsSource { get { return file != null && file.Type.Syntax != null; } }

        // The notes window remains the sole owner of its data, tray and global shortcut.
        // Each document gets an independent lifetime, just like Explorer's Document verb.
        void LaunchFile(bool create)
        {
            string arg = Program.NewCode;
            if (!create)
            {
                using (var dialog = new OpenFileDialog { Title = "Open text or code", CheckFileExists = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    arg = "\"" + dialog.FileName + "\"";
                }
            }
            try
            {
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, arg) { UseShellExecute = false })) { }
            }
            catch (System.ComponentModel.Win32Exception ex) { Notify("Could not open Sharp: " + ex.Message); }
        }

        FlatButton FileButton(string label, Action act)
        {
            var button = new FlatButton { Text = label, Act = act, Link = true };
            Controls.Add(button);
            return button;
        }

        void SetupFile()
        {
            raw = true;
            bar.Visible = false;
            language = FileButton(file.Type.Name + "  \u2304", ChooseLanguage);
            openFile = FileButton("Open\u2026", delegate { LaunchFile(false); });
            findFile = FileButton("Find", OpenFind);
            saveAs = FileButton("Save as\u2026", delegate { SaveFile(true); });
            saveFile = FileButton("Save", delegate { SaveFile(false); });
            saveFile.Link = false;
            saveFile.Primary = true;
            UpdateFileCaption();
            FormClosing += CloseFile;
        }

        void LayoutFileButtons()
        {
            int pad = DeviceDpi / 4, h = DeviceDpi * 28 / 96, y = (bar.Height - h) / 2;
            language.Bounds = new Rectangle(pad, y, language.TextWidth, h);
            int right = ClientSize.Width - pad;
            saveFile.Bounds = new Rectangle(right - saveFile.TextWidth - pad, y, saveFile.TextWidth + pad, h);
            saveAs.Bounds = new Rectangle(saveFile.Left - pad - saveAs.TextWidth, y, saveAs.TextWidth, h);
            findFile.Bounds = new Rectangle(saveAs.Left - pad - findFile.TextWidth, y, findFile.TextWidth, h);
            openFile.Bounds = new Rectangle(findFile.Left - pad - openFile.TextWidth, y, openFile.TextWidth, h);
        }

        void ChooseLanguage()
        {
            var menu = new ContextMenuStrip {
                Renderer = new ToolStripProfessionalRenderer(new DarkMenu()) { RoundedEdges = false },
                BackColor = Theme.Panel, ForeColor = Theme.Text, Font = Theme.Ui(9f)
            };
            foreach (var type in FileType.All)
            {
                var item = new ToolStripMenuItem(type.Name) { Checked = file.Type == type, ForeColor = Theme.Text };
                item.Click += delegate
                {
                    if (file.Type != type)
                    {
                        file.Type = type;
                        RefreshLanguage();
                    }
                    ed.Focus();
                };
                menu.Items.Add(item);
            }
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(language, new Point(0, language.Height));
        }

        void RefreshLanguage()
        {
            language.Text = file.Type.Name + "  \u2304";
            LayoutFileButtons();
            SetMargins();
            memoText = null;
            sourceLine = sourceState = 0;
            ApplyAllStyles();
            SetInsertFormat();
        }

        void LoadFile()
        {
            loading = true;
            try
            {
                lastText = editorBaseline = file.Text;
                ed.Text = lastText;
                ed.ClearUndo();
                ed.Select(0, 0);
            }
            finally { loading = false; }
            ApplyAllStyles();
            ed.ScrollToCaret();
            SetInsertFormat();
        }

        void UpdateFileCaption()
        {
            fileDirty = lastText != editorBaseline;
            Text = (fileDirty ? "*" : "") + (file.FileName ?? "Untitled") + " \u2014 Sharp";
            saveFile.Enabled = fileDirty || file.FileName == null;
        }

        bool SaveFile(bool choose)
        {
            string path = file.FileName;
            if (choose || path == null)
            {
                using (var dialog = new SaveFileDialog { Title = "Save as", FileName = Path.GetFileName(path) ?? "Untitled" })
                {
                    if (file.Type.Extensions.Length > 0) dialog.DefaultExt = file.Type.Extensions[0];
                    if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                    path = dialog.FileName;
                }
            }
            else if (!fileDirty) return true;
            var before = file.Type;
            try { file.Save(path, lastText); }
            catch (IOException ex)
            {
                string message = ex is TextFile.Conflict ? "File changed on disk." : "Could not save. Your edits are still open.";
                Notify(message, "Save as", delegate { SaveFile(true); }, 10);
                return false;
            }
            catch (UnauthorizedAccessException) { Notify("Cannot write here.", "Save as", delegate { SaveFile(true); }, 10); return false; }
            catch (System.Text.EncoderFallbackException) { Notify("Could not encode the text. Your edits are still open."); return false; }
            editorBaseline = lastText;
            UpdateFileCaption();
            if (before != file.Type) RefreshLanguage();
            Notify("File saved");
            return true;
        }

        void CloseFile(object sender, FormClosingEventArgs e)
        {
            if (!fileDirty) return;
            var answer = MessageBox.Show(this, "Save changes to " + (file.FileName ?? "Untitled") + "?", "Sharp",
                MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            e.Cancel = answer == DialogResult.Cancel || (answer == DialogResult.Yes && !SaveFile(false));
        }
    }
}
