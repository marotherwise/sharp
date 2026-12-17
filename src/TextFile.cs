using System;
using System.IO;
using System.Text;

namespace Sharp
{
    // External documents never pass through Markdown serialization or the notes folder.
    sealed class TextFile
    {
        internal string FileName { get; private set; }
        internal FileType Type = FileType.Generic;
        string disk = "";
        string newline = Environment.NewLine;
        Encoding encoding = new UTF8Encoding(false, true);

        internal string Text { get { return disk.Replace("\r\n", "\n").Replace('\r', '\n'); } }

        // Strict decoding: never turn binary data or an invalid byte sequence into a
        // document the user might inadvertently save over the original.
        static string Read(string path, out Encoding enc)
        {
            byte[] b = File.ReadAllBytes(path);
            int n = b.Length;
            if (n >= 4 && b[0] == 255 && b[1] == 254 && b[2] == 0 && b[3] == 0) enc = new UTF32Encoding(false, true, true);
            else if (n >= 4 && b[0] == 0 && b[1] == 0 && b[2] == 254 && b[3] == 255) enc = new UTF32Encoding(true, true, true);
            else if (n >= 2 && b[0] == 255 && b[1] == 254) enc = new UnicodeEncoding(false, true, true);
            else if (n >= 2 && b[0] == 254 && b[1] == 255) enc = new UnicodeEncoding(true, true, true);
            else enc = new UTF8Encoding(n >= 3 && b[0] == 239 && b[1] == 187 && b[2] == 191, true);
            int skip = enc.GetPreamble().Length;
            string text;
            try { text = enc.GetString(b, skip, n - skip); }
            catch (DecoderFallbackException) { throw new IOException("Sharp needs a UTF-8 file or Unicode text with a byte order mark."); }
            if (text.IndexOf('\0') >= 0) throw new IOException("This does not look like a text file.");
            return text;
        }

        internal static TextFile Open(string path)
        {
            var file = new TextFile { FileName = Path.GetFullPath(path), Type = FileType.ForPath(path) };
            file.disk = Read(file.FileName, out file.encoding);
            int i = file.disk.IndexOfAny(new[] { '\r', '\n' });
            if (i >= 0) file.newline = file.disk[i] == '\n' ? "\n" :
                (i + 1 < file.disk.Length && file.disk[i + 1] == '\n' ? "\r\n" : "\r");
            return file;
        }

        internal sealed class Conflict : IOException { }

        internal void Save(string path, string text)
        {
            bool same = string.Equals(FileName, path, StringComparison.OrdinalIgnoreCase);
            string output = newline == "\n" ? text : text.Replace("\n", newline);
            if (same && disk == output) return;
            string tmp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(tmp, output, encoding);
                if (same)
                {
                    Encoding current;
                    if (Read(path, out current) != disk || current.CodePage != encoding.CodePage ||
                        current.GetPreamble().Length != encoding.GetPreamble().Length)
                        throw new Conflict();
                }
                // For a new destination the Save dialog has already confirmed replacement.
                if (same || File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            disk = output;
            if (!same) Type = FileType.ForPath(path);
            FileName = path;
        }
    }
}
