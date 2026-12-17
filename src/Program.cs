using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Sharp")]
[assembly: System.Reflection.AssemblyProduct("Sharp")]
[assembly: System.Reflection.AssemblyVersion(Sharp.Program.Version + ".0")]
[assembly: System.Reflection.AssemblyFileVersion(Sharp.Program.Version + ".0")]

namespace Sharp
{
    static class Program
    {
        internal const string Version = "1.2.1";
        internal const string Repo = "https://github.com/marotherwise/sharp";

        internal static string DataDir;
        internal static string NotesDir;
        internal static string SettingsPath;
        internal static int FontSize = 15;
        internal static string RepoName = "notes";
        internal static bool RepoPrivate = true;
        // Rendered markdown (bold, big headings, pictures) or the raw source text.
        internal static bool Formatting = true;
        // Copy puts formatting on the clipboard too; off copies plain text only.
        internal static bool CopyRich = false;
        // Stay in the tray after the window closes, with the global quick-open key.
        internal static bool Background = true;
        // Grammar fixes, once the model is downloaded.
        internal static bool GrammarOn;
        internal static bool TrayHinted;
        // Started with --tray (at sign-in): stay hidden in the tray until asked for.
        internal static bool StartInTray;
        // Posted by a second launch so the running window (even hidden in the tray) shows.
        internal static int ShowMsg;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string s);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);
        internal static readonly List<int> Pins = new List<int>();
        internal static Rectangle Bounds;
        internal static Rectangle LastBounds;
        internal static readonly List<int> Ids = new List<int>();
        internal static int Pos;
        static int savedIndex;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        static System.Threading.Mutex single;

        internal const string NewCode = "--new-code";

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var files = new List<string>();
            foreach (string a in args)
            {
                if (string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase)) StartInTray = true;
                else files.Add(a);
            }
            // File windows don't participate in the notes mutex or initialize note storage.
            if (files.Count != 0)
            {
                if (files.Count != 1)
                {
                    MessageBox.Show("Open one file per Sharp window.", "Sharp");
                    return;
                }
                TextFile file;
                try { file = files[0] == NewCode ? new TextFile() : TextFile.Open(files[0]); }
                catch (IOException ex) { OpenError(ex); return; }
                catch (UnauthorizedAccessException ex) { OpenError(ex); return; }
                catch (ArgumentException ex) { OpenError(ex); return; }
                catch (NotSupportedException ex) { OpenError(ex); return; }

                string dir = Environment.GetEnvironmentVariable("SHARP_DATA");
                if (string.IsNullOrEmpty(dir))
                    dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Sharp");
                SettingsPath = Path.Combine(dir, "settings.ini");
                LoadSettings();
                Application.Run(new MainForm(file));
                return;
            }

            bool first;
            ShowMsg = RegisterWindowMessage("Local-Sharp-6f1d2c47-show");
            single = new System.Threading.Mutex(true, "Local\\Sharp-6f1d2c47", out first);
            if (!first)
            {
                // Second launch: ask the running copy to show itself (it may be hidden in
                // the tray, with no main window handle) instead of starting another editor
                // over the same note files.
                AllowSetForegroundWindow(-1);
                if (ShowMsg != 0) PostMessage((IntPtr)0xFFFF, ShowMsg, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            DataDir = FindDataDir();
            // For testing: SHARP_DATA points the app at a throwaway data folder.
            string over = Environment.GetEnvironmentVariable("SHARP_DATA");
            if (!string.IsNullOrEmpty(over)) DataDir = over;
            NotesDir = Path.Combine(DataDir, "notes");
            SettingsPath = Path.Combine(DataDir, "settings.ini");
            try { Directory.CreateDirectory(NotesDir); } catch { }
            LoadSettings();
            LastBounds = Bounds;
            LoadIds();
            // First run: start with the "Start with Sharp" note, pinned, instead of an empty page.
            if (Ids.Count == 0 && !File.Exists(SettingsPath) && NewNote(WelcomeText())) Pins.Add(Ids[Pos]);
            Pos = savedIndex > 0 ? Ids.IndexOf(savedIndex) : 0;
            if (Pos < 0) Pos = 0;

            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show("Sharp could not start.\n\n" + ex.Message, "Sharp",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void OpenError(Exception ex)
        {
            MessageBox.Show("Could not open the file.\n\n" + ex.Message, "Sharp",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        static string FindDataDir()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(roaming, "Sharp");
            string old = Path.Combine(roaming, "Notes");
            if (Directory.Exists(dir) || !Directory.Exists(Path.Combine(old, "notes"))) return dir;
            // Sharp used to be called Notes. Its data moves over once, unless the old
            // app is still open, in which case both keep using the old folder for now.
            bool oldClosed;
            using (new System.Threading.Mutex(true, "Local\\Notes-6f1d2c47", out oldClosed)) { }
            if (!oldClosed) return old;
            try { Directory.Move(old, dir); return dir; }
            catch { return old; }
        }

        internal static int CurrentId()
        {
            if (Ids.Count == 0) return 1;
            int p = Pos < 0 ? 0 : (Pos >= Ids.Count ? Ids.Count - 1 : Pos);
            return Ids[p];
        }

        static void LoadSettings()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Bounds = new Rectangle(wa.X + (wa.Width - 980) / 2, wa.Y + (wa.Height - 640) / 2, 980, 640);
            if (!File.Exists(SettingsPath)) return;
            int x = int.MinValue, y = int.MinValue, w = 0, h = 0, f = 15, idx = 0;
            string repo = null;
            int priv = -1;
            try
            {
                foreach (var raw in File.ReadAllLines(SettingsPath))
                {
                    var line = raw.Trim();
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();
                    if (k == "repo") { repo = val; continue; }
                    if (k == "pins")
                    {
                        foreach (var part in val.Split(','))
                        {
                            int pid;
                            if (int.TryParse(part.Trim(), out pid) && pid > 0 && !Pins.Contains(pid)) Pins.Add(pid);
                        }
                        continue;
                    }
                    int n;
                    if (!int.TryParse(val, out n)) continue;
                    if (k == "font") f = n;
                    else if (k == "x") x = n;
                    else if (k == "y") y = n;
                    else if (k == "w") w = n;
                    else if (k == "h") h = n;
                    else if (k == "index") idx = n;
                    else if (k == "private") priv = n;
                    else if (k == "formatting") Formatting = n != 0;
                    else if (k == "copyrich") CopyRich = n != 0;
                    else if (k == "background") Background = n != 0;
                    else if (k == "trayhint") TrayHinted = n != 0;
                    else if (k == "grammar") GrammarOn = n != 0;
                }
            }
            catch { return; }
            FontSize = Math.Max(12, Math.Min(32, f));
            if (!string.IsNullOrEmpty(repo) && repo.Length <= 64) RepoName = repo;
            if (priv >= 0) RepoPrivate = priv != 0;
            savedIndex = idx;
            if (w < 680 || h < 420 || x == int.MinValue || y == int.MinValue) return;
            var r = new Rectangle(x, y, w, h);
            if (Screen.GetWorkingArea(r).IntersectsWith(r)) Bounds = r;
        }

        internal static void SaveSettings(Rectangle b)
        {
            LastBounds = b;
            try
            {
                var sb = new StringBuilder();
                sb.Append("font=").Append(FontSize).Append("\r\n");
                sb.Append("repo=").Append(RepoName).Append("\r\n");
                sb.Append("private=").Append(RepoPrivate ? 1 : 0).Append("\r\n");
                sb.Append("index=").Append(CurrentId()).Append("\r\n");
                sb.Append("formatting=").Append(Formatting ? 1 : 0).Append("\r\n");
                sb.Append("copyrich=").Append(CopyRich ? 1 : 0).Append("\r\n");
                sb.Append("background=").Append(Background ? 1 : 0).Append("\r\n");
                sb.Append("trayhint=").Append(TrayHinted ? 1 : 0).Append("\r\n");
                sb.Append("grammar=").Append(GrammarOn ? 1 : 0).Append("\r\n");
                var live = new List<string>();
                foreach (int pid in Pins) if (Ids.Contains(pid)) live.Add(pid.ToString());
                sb.Append("pins=").Append(string.Join(",", live.ToArray())).Append("\r\n");
                sb.Append("x=").Append(b.X).Append("\r\n");
                sb.Append("y=").Append(b.Y).Append("\r\n");
                sb.Append("w=").Append(b.Width).Append("\r\n");
                sb.Append("h=").Append(b.Height).Append("\r\n");
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(SettingsPath, sb.ToString(), Utf8);
            }
            catch { }
        }

        static void LoadIds()
        {
            Ids.Clear();
            try
            {
                foreach (var f in Directory.GetFiles(NotesDir, "*.md"))
                {
                    int n;
                    if (int.TryParse(Path.GetFileNameWithoutExtension(f), out n) && n > 0 && !Ids.Contains(n))
                        Ids.Add(n);
                }
            }
            catch { }
            Ids.Sort();
        }

        static string NoteFile(int id) { return Path.Combine(NotesDir, id.ToString() + ".md"); }

        internal static bool TryReadNote(int id, out string text, out bool exists)
        {
            text = ""; exists = false;
            try
            {
                text = File.ReadAllText(NoteFile(id), Utf8).Replace("\r\n", "\n").Replace('\r', '\n');
                exists = true;
                return true;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static string ReadNote(int id)
        {
            string text; bool exists;
            return TryReadNote(id, out text, out exists) ? text : "";
        }

        internal static string TitleOf(int id) { return Md.Title(ReadNote(id)); }

        static bool WriteNote(int id, string text, string expected, bool hadFile, out bool conflict)
        {
            conflict = false;
            string path = NoteFile(id);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string current; bool exists;
                if (!TryReadNote(id, out current, out exists)) return false;
                // Changed or created outside Sharp: don't overwrite it. A note whose file is
                // gone (even the whole data folder) is simply written again.
                if (exists && (!hadFile || current != expected)) { conflict = true; return false; }
                if (exists && current == text) return true;
                Directory.CreateDirectory(NotesDir);
                File.WriteAllText(tmp, text, Utf8);
                if (exists) File.Replace(tmp, path, path + ".bak", false);
                else File.Move(tmp, path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally { try { File.Delete(tmp); } catch { } }
        }

        internal static bool SaveAt(int index, string md, string expected, bool hadFile, out bool conflict)
        {
            int id = CurrentId();
            if (!WriteNote(id, md, expected, hadFile, out conflict)) return false;
            if (Ids.Count == 0) { Ids.Add(id); Pos = 0; }
            return true;
        }

        internal class Trashed
        {
            internal int Id;
            internal string Path;
        }

        // Deleting moves the note to <data>\trash (outside the synced folder) so
        // the Undo toast can bring it back; the trash is never emptied automatically.
        internal static Trashed DeleteAt(int index)
        {
            if (index < 0 || index >= Ids.Count) return null;
            int id = Ids[index];
            Trashed t = null;
            try
            {
                string dir = Path.Combine(DataDir, "trash");
                Directory.CreateDirectory(dir);
                string dst = Path.Combine(dir, id + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".md");
                File.Move(NoteFile(id), dst);
                t = new Trashed { Id = id, Path = dst };
            }
            catch { return null; }
            Ids.RemoveAt(index);
            if (index < Pos) Pos--;
            if (Ids.Count == 0) Pos = 0;
            else if (Pos >= Ids.Count) Pos = Ids.Count - 1;
            if (Pos < 0) Pos = 0;
            return t;
        }

        // Puts a trashed note back (under a new id if its old one was reused) and makes
        // it current. Returns false if the file is gone.
        internal static bool Restore(Trashed t)
        {
            if (t == null || !File.Exists(t.Path)) return false;
            int id = t.Id;
            if (Ids.Contains(id) || File.Exists(NoteFile(id)))
                id = (Ids.Count == 0 ? 0 : Ids[Ids.Count - 1]) + 1;
            try { File.Move(t.Path, NoteFile(id)); }
            catch { return false; }
            Ids.Add(id);
            Ids.Sort();
            Pos = Ids.IndexOf(id);
            return true;
        }

        internal static bool NewNote() { return NewNote(""); }

        internal static bool NewNote(string text)
        {
            bool conflict;
            int next = Ids.Count == 0 ? 1 : Ids[Ids.Count - 1] + 1;
            if (next <= 0 || !WriteNote(next, text, "", false, out conflict)) return false;
            Ids.Add(next);
            Pos = Ids.Count - 1;
            return true;
        }

        internal static string WelcomeText()
        {
            using (var s = typeof(Program).Assembly.GetManifestResourceStream("Sharp.welcome.md"))
            {
                if (s == null) return "";
                using (var r = new StreamReader(s, Utf8)) return r.ReadToEnd().Replace("\r\n", "\n");
            }
        }

        static string ExportAssets(string text, string destination)
        {
            var matches = Md.ImageRefs(text);
            if (matches.Count == 0) return text;
            string leaf = Path.GetFileNameWithoutExtension(destination) + "-assets-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string folder = Path.Combine(Path.GetDirectoryName(destination), leaf);
            var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                var pathGroup = matches[i].Groups[1];
                string file = Media.Resolve(pathGroup.Value);
                if (file == null) continue;
                string output;
                if (!copied.TryGetValue(file, out output))
                {
                    Directory.CreateDirectory(folder);
                    string filename = (copied.Count + 1) + Path.GetExtension(file);
                    File.Copy(file, Path.Combine(folder, filename), false);
                    output = Uri.EscapeDataString(leaf) + "/" + filename;
                    copied.Add(file, output);
                }
                text = text.Substring(0, pathGroup.Index) + output + text.Substring(pathGroup.Index + pathGroup.Length);
            }
            return text;
        }

        // Returns a status line for a toast, or null when the dialog was cancelled.
        internal static string Export(string text, IWin32Window owner)
        {
            using (var dlg = new SaveFileDialog())
            {
                dlg.Title = "Export note";
                dlg.Filter = "Markdown (*.md)|*.md|Text file (*.txt)|*.txt|All files (*.*)|*.*";
                dlg.DefaultExt = "md";
                dlg.AddExtension = true;
                string name = Md.Title(text);
                foreach (char bad in Path.GetInvalidFileNameChars()) name = name.Replace(bad, ' ');
                name = name.Replace("\u2026", "").Trim();
                if (name.Length == 0 || name == "Untitled") name = "note-" + DateTime.Now.ToString("yyyy-MM-dd-HHmm");
                dlg.FileName = name;
                if (dlg.ShowDialog(owner) != DialogResult.OK) return null;
                try
                {
                    if (string.Equals(Path.GetExtension(dlg.FileName), ".txt", StringComparison.OrdinalIgnoreCase))
                        text = Md.ImageRefs(Md.Parse(text).Text).Count == 0
                            ? Md.Parse(text).Text
                            : Regex.Replace(Md.Parse(text).Text, @"!\[([^\]]*)\]\([^)]*\)", "$1");
                    else text = ExportAssets(text, dlg.FileName);
                    File.WriteAllText(dlg.FileName, text, Utf8);
                }
                catch (Exception ex) { return "Could not write the file: " + ex.Message; }
                return "Exported " + Path.GetFileName(dlg.FileName);
            }
        }
    }
}
